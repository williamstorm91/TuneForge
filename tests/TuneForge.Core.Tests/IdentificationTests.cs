using System;
using System.Linq;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Identification;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// ECU identification from what a binary says about itself. The synthetic cases pin down the rules (a type token in a
/// string beats one that merely appears in the bytes; part numbers are recognised in their various shapes); the real ones
/// check that the reference ROMs are identified as what they are.
/// </summary>
public class IdentificationTests
{
    private static BinaryImage Rom(params string[] strings)
    {
        var data = new byte[0x4000];
        new Random(3).NextBytes(data);
        int at = 0x100;
        foreach (var s in strings)
        {
            var bytes = Encoding.Latin1.GetBytes(s);
            bytes.CopyTo(data, at);
            at += bytes.Length + 8;
        }
        return new BinaryImage(data);
    }

    [Fact]
    public void ATokenInAStringIdentifiesTheFamily()
    {
        var id = EcuIdentifier.Identify(Rom("...4,41/1/ME7.5/5/4019.XX//X24bi/Dst5i/050302/"));
        Assert.Equal("Bosch", id.Manufacturer);
        Assert.Equal("ME7.5", id.Family);
        Assert.True(id.Confidence >= 80, $"confidence {id.Confidence}");
        Assert.Contains(id.Evidence, e => e.Contains("ME7.5"));
    }

    [Theory]
    [InlineData("EDC17CP46 software", "Bosch", "EDC17")]
    [InlineData("MS43 M54B30", "Siemens/Continental", "MS43")]
    [InlineData("MED17.8.33", "Bosch", "MED17.8")]
    [InlineData("MJD 6JF", "Magneti Marelli", "MJD")]
    [InlineData("MJD6F3HW03P    ", "Magneti Marelli", "MJD")]
    [InlineData("s2 310795 iaw1af0", "Magneti Marelli", "IAW")]
    [InlineData("55181132   IAW59FHW303", "Magneti Marelli", "IAW")]
    public void KnownTypeTokensAreRecognised(string text, string manufacturer, string family)
    {
        var id = EcuIdentifier.Identify(Rom(text));
        Assert.Equal(manufacturer, id.Manufacturer);
        Assert.Equal(family, id.Family);
    }

    /// <summary>Map data from real 32 KB EPROMs that the old rule tagged as Marelli: letters, not a type code.</summary>
    [Theory]
    [InlineData("XXURMJD@:4-")]
    [InlineData("LHB?;:8=KSSRMJD?;:9=KSSPJEA>;87=")]
    [InlineData("TZpWMM8")]
    [InlineData("..+(..++>>2/MM84")]
    [InlineData("~siaWMB????")]
    [InlineData("tqlf|rniawoke\\tpfXRnU<<")]
    public void MarelliLettersInsideMapDataAreNotAType(string text)
    {
        var id = EcuIdentifier.Identify(Rom(text));
        Assert.NotEqual("Magneti Marelli", id.Manufacturer);
        Assert.Equal("", id.Family);
    }

    [Fact]
    public void TheMarelliSoftwareHeaderNamesTheManufacturer()
    {
        var rom = Rom("no type string here");
        rom.WriteBytes(0x2000, [0xFF, 0xFF, 0xFF, 0xFF, 0xAA, 0x55, 0xCC, 0x33, 0x50, 0x96, 0x02, 0x54, 0x01, 0x11, 0x95, 0x02, 0x01, 0xAA]);

        var id = EcuIdentifier.Identify(rom);

        Assert.Equal("Magneti Marelli", id.Manufacturer);
        Assert.Contains(id.Evidence, e => e.Contains("AA55CC33"));
    }

    [Fact]
    public void TheLongestTypeTokenWins()
    {
        // a ROM that mentions both ME7 and ME7.5 must not be reported as plain ME7
        var id = EcuIdentifier.Identify(Rom("ME7 generic text", "ME7.5 specific"));
        Assert.Equal("ME7.5", id.Family);
    }

    [Theory]
    [InlineData("0261206795", "0261206795")]
    [InlineData("0 261 206 795", "0 261 206 795")]
    [InlineData("03L906018CG", "03L906018CG")]
    [InlineData("8N0906018CB", "8N0906018CB")]
    public void PartNumbersAreRecognisedInTheirShapes(string text, string expected)
    {
        var id = EcuIdentifier.Identify(Rom("some header " + text + " more"));
        Assert.Contains(id.PartNumbers, p => p.Replace(" ", "") == expected.Replace(" ", ""));
    }

    [Theory]
    [InlineData("61330037MS")]      // letters and a counter, which is what scrambled text produces
    [InlineData("69Y50843006")]
    [InlineData("34567890AB")]
    [InlineData("0224534569")]      // digits, but not a Bosch range
    public void CountersAndNoiseAreNotReportedAsPartNumbers(string text)
    {
        Assert.Empty(EcuIdentifier.FindPartNumbers(text));
    }

    [Fact]
    public void AVinLikeOrEmptyImageYieldsNothingRatherThanAGuess()
    {
        var random = new BinaryImage(new byte[0x1000]);
        new Random(9).NextBytes(random.ToArray());
        var id = EcuIdentifier.Identify(random);
        // random bytes may contain a token by chance; if a family is claimed it must say it came from the raw bytes
        if (id.Family.Length > 0)
        {
            Assert.Contains(id.Evidence, e => e.Contains("raw bytes"));
            Assert.True(id.Confidence <= 60);
        }
    }

    [Fact]
    public void StringsAreExtractedWithoutNoise()
    {
        var image = Rom("SHORT", "a long enough string here", "x");
        var strings = EcuIdentifier.ExtractStrings(image.Span, minLength: 6);
        Assert.Contains("a long enough string here", strings);
        Assert.DoesNotContain("SHORT", strings);       // too short
        Assert.All(strings, s => Assert.True(s.Length >= 6));
    }

    [Fact]
    public void TheReferenceMe7RomIsIdentifiedAsBoschMe75()
    {
        string? path = ReferenceData.File("roms", "8N0906018CB.bin");
        if (path == null) return;
        var id = EcuIdentifier.Identify(new BinaryImage(File.ReadAllBytes(path)));

        Assert.Equal("Bosch", id.Manufacturer);
        Assert.Equal("ME7.5", id.Family);
        // the part numbers are in the image in more than one form
        Assert.Contains(id.PartNumbers, p => p.Replace(" ", "").Contains("0261206795"));
        Assert.Contains(id.PartNumbers, p => p.Replace(" ", "").Contains("8N0906018CB"));
        Assert.True(id.Confidence >= 80, $"confidence {id.Confidence}");
    }

    [Fact]
    public void TheSiemensMs43RomIsIdentifiedAsSiemensMs43()
    {
        string? path = ReferenceData.File("corpus", "ecu", "ms43-base.bin");
        if (path == null) return;
        var id = EcuIdentifier.Identify(new BinaryImage(File.ReadAllBytes(path)));
        Assert.Equal("Siemens/Continental", id.Manufacturer);
        Assert.Equal("MS43", id.Family);
    }
}

public class FolderScanTests
{
    [Fact]
    public void AFolderIsScannedAndReportedAsCsv()
    {
        string? rom = ReferenceData.File("roms", "8N0906018CB.bin");
        string? ms43 = ReferenceData.File("corpus", "ecu", "ms43-base.bin");
        if (rom == null || ms43 == null) return;

        string dir = Path.Combine(Path.GetTempPath(), "tf_scan_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "bmw"));
        try
        {
            File.Copy(rom, Path.Combine(dir, "audi.bin"));
            File.Copy(ms43, Path.Combine(dir, "bmw", "ms43.bin"));
            File.WriteAllText(Path.Combine(dir, "notes.txt"), "not a binary");

            var files = FolderScan.Run(dir);
            Assert.Equal(2, files.Count);                       // the text file is not a binary extension
            Assert.Contains(files, f => f.Identity.Family == "ME7.5");
            Assert.Contains(files, f => f.Identity.Family == "MS43");
            Assert.All(files, f => Assert.Equal(16, f.Sha256.Length));

            string csv = FolderScan.ToCsv(files, dir);
            Assert.Contains("manufacturer,family", csv);
            Assert.Contains("ME7.5", csv);
            Assert.Contains("bmw", csv);                        // the subfolder path, relative to the root
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void ADatabaseTellsYouWhichFilesYouAlreadyHaveDefinitionsFor()
    {
        string? rom = ReferenceData.File("roms", "8N0906018CB.bin");
        string? kp = ReferenceData.File("kp", "8N0906018CB.kp");
        string? ms43 = ReferenceData.File("corpus", "ecu", "ms43-base.bin");
        if (rom == null || kp == null || ms43 == null) return;

        var image = new BinaryImage(File.ReadAllBytes(rom));
        var db = Maps.MapDatabase.Learn(Import.KpReader.Load(kp, new Import.KpReader.Options { ImageLength = image.Length }).Maps, image);

        string dir = Path.Combine(Path.GetTempPath(), "tf_scan_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.Copy(rom, Path.Combine(dir, "known.bin"));
            File.Copy(ms43, Path.Combine(dir, "other.bin"));

            var files = FolderScan.Run(dir, db);
            var known = files.Single(f => f.Path.EndsWith("known.bin"));
            var other = files.Single(f => f.Path.EndsWith("other.bin"));
            Assert.True(known.MapsNamed > 4000, $"{known.MapsNamed} maps named in the file the database knows");
            Assert.Equal(0, other.MapsNamed);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
