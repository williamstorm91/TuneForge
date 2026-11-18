using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The drop folder: a workshop drops ECU reads somewhere and wants to know what arrived. State lives in the folder so it
/// travels with it, a changed file counts as new again, and a deleted-then-redropped file is new rather than remembered.
/// </summary>
public class AutoImportTests
{
    private static string Folder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tf_auto_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Write(string path, byte seed)
    {
        var data = new byte[0x400];
        new Random(seed).NextBytes(data);
        File.WriteAllBytes(path, data);
    }

    [Fact]
    public void TheFirstScanFindsEverythingAndTheSecondFindsNothing()
    {
        string dir = Folder();
        try
        {
            Write(Path.Combine(dir, "a.bin"), 1);
            Write(Path.Combine(dir, "b.bin"), 2);
            var state = new AutoImportState();

            var first = AutoImport.Scan(dir, state);
            Assert.Equal(2, first.Count);
            Assert.All(first, f => Assert.Equal("new", f.Kind));

            // nothing was recorded yet, so a second scan still reports them - "seen" means handled, not "looked at"
            Assert.Equal(2, AutoImport.Scan(dir, state).Count);

            AutoImport.Remember(state, first);
            Assert.Empty(AutoImport.Scan(dir, state));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void AChangedFileIsReportedAsChanged()
    {
        string dir = Folder();
        try
        {
            string path = Path.Combine(dir, "a.bin");
            Write(path, 1);
            var state = new AutoImportState();
            AutoImport.Remember(state, AutoImport.Scan(dir, state));

            Write(path, 9);                                  // a different read of the same file
            var again = AutoImport.Scan(dir, state);
            var file = Assert.Single(again);
            Assert.Equal("changed", file.Kind);
            Assert.Equal("a.bin", file.Name);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void OtherExtensionsAndIgnoredNamesAreLeftAlone()
    {
        string dir = Folder();
        try
        {
            Write(Path.Combine(dir, "a.bin"), 1);
            File.WriteAllText(Path.Combine(dir, "notes.txt"), "not a read");
            Write(Path.Combine(dir, "skip-me.ori"), 3);
            var files = AutoImport.Scan(dir, new AutoImportState(), options: new AutoImport.Options { Ignore = ["skip-"] });
            var only = Assert.Single(files);
            Assert.Equal("a.bin", only.Name);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RemovingAFileMakesADroppedCopyNewAgain()
    {
        string dir = Folder();
        try
        {
            string path = Path.Combine(dir, "a.bin");
            Write(path, 1);
            var state = new AutoImportState();
            AutoImport.Remember(state, AutoImport.Scan(dir, state));
            Assert.Single(state.Seen);

            File.Delete(path);
            Assert.Equal(1, AutoImport.ForgetMissing(state, dir));
            Assert.Empty(state.Seen);

            Write(path, 1);
            Assert.Single(AutoImport.Scan(dir, state));      // same content, but it is a new arrival
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void TheStateFileRoundTripsAndRefusesAnotherKindOfFile()
    {
        string dir = Folder();
        try
        {
            var state = new AutoImportState();
            state.Seen["a.bin"] = "ABCDEF0123456789";
            string path = AutoImport.DefaultStatePath(dir);
            state.Save(path);

            var back = AutoImportState.Load(path);
            Assert.Equal("ABCDEF0123456789", back.Seen["a.bin"]);
            Assert.True(back.Updated <= DateTimeOffset.UtcNow);

            // the state file itself is not an ECU read, so it never appears in a scan
            Write(Path.Combine(dir, "b.bin"), 4);
            Assert.Single(AutoImport.Scan(dir, back));

            Assert.Throws<FormatException>(() => AutoImportState.Parse("{\"format\":\"tuneforge-mapdb\"}"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ARealReadIsIdentifiedAndScoredAgainstADatabase()
    {
        string? rom = ReferenceData.File("roms", "8N0906018CB.bin");
        string? kp = ReferenceData.File("kp", "8N0906018CB.kp");
        if (rom == null || kp == null) return;

        string dir = Folder();
        try
        {
            File.Copy(rom, Path.Combine(dir, "customer.bin"));
            var image = new BinaryImage(File.ReadAllBytes(rom));
            var db = MapDatabase.Learn(KpReader.Load(kp, new KpReader.Options { ImageLength = image.Length }).Maps, image);

            var pending = AutoImport.Scan(dir, new AutoImportState(), db);
            var file = Assert.Single(pending);
            Assert.Equal("Bosch", file.Identity.Manufacturer);
            Assert.Equal("ME7.5", file.Identity.Family);
            Assert.True(file.MapsNamed > 4000, $"{file.MapsNamed} maps named");
        }
        finally { Directory.Delete(dir, true); }
    }
}
