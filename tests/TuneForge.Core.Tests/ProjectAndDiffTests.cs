using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using TuneForge.Core.Compare;
using TuneForge.Core.Maps;
using TuneForge.Core.Projects;

namespace TuneForge.Core.Tests;

public class ProjectAndDiffTests
{
    [Fact]
    public void FromBinary_creates_original_and_working_copy()
    {
        var p = Project.FromBinary(TestData.Dump(), "Test", "base.bin");
        Assert.Equal(2, p.Versions.Count);
        Assert.Equal(Project.OriginalVersionName, p.Original.Name);
        p.Versions[1].Image[0] ^= 0xFF;
        Assert.NotEqual(p.Original.Image[0], p.Versions[1].Image[0]); // independent copies
    }

    [Fact]
    public void Project_file_round_trips_everything()
    {
        var p = Project.FromBinary(TestData.Dump(), "Golf 2.0 TDI", "base.bin");
        p.Info.EcuName = "EDC17C46";
        p.Info.SoftwareNumber = "1037512345";
        var map = TestData.TestMap();
        map.Scaling = new Scaling(0.01, -5);
        map.Folder = "Torque";
        p.Maps.Add(map);
        p.Checksums.Add(new ChecksumBlock { Name = "Main", Algorithm = ChecksumAlgorithm.Crc32, Ranges = [new(0, 0x1000)], StoreAddress = 0x2000 });
        new MapAccessor(p.Versions[1].Image, map).Set(2, 2, 12.34);

        using var ms = new MemoryStream();
        ProjectFile.Save(p, ms);
        ms.Position = 0;
        var q = ProjectFile.Load(ms);

        Assert.Equal("Golf 2.0 TDI", q.Name);
        Assert.Equal("EDC17C46", q.Info.EcuName);
        Assert.Equal(2, q.Versions.Count);
        Assert.Equal(p.Versions[1].Image.Sha256(), q.Versions[1].Image.Sha256());
        var m2 = Assert.Single(q.Maps);
        Assert.Equal(map.Id, m2.Id);
        Assert.Equal(new Scaling(0.01, -5), m2.Scaling);
        Assert.Equal(AxisSource.Image, m2.XAxis.Source);
        Assert.Equal(12.34, new MapAccessor(q.Versions[1].Image, m2).Get(2, 2), 9);
        Assert.Equal(ChecksumAlgorithm.Crc32, Assert.Single(q.Checksums).Algorithm);
    }

    [Fact]
    public void Project_file_detects_corruption()
    {
        var p = Project.FromBinary(new byte[64], "x");
        using var ms = new MemoryStream();
        ProjectFile.Save(p, ms);
        var bytes = ms.ToArray();
        // Flip a byte inside the (stored, possibly compressed) payload region near the end until load fails.
        bool failed = false;
        for (int i = bytes.Length / 2; i < bytes.Length - 30 && !failed; i++)
        {
            var copy = (byte[])bytes.Clone();
            copy[i] ^= 0x55;
            try { ProjectFile.Load(new MemoryStream(copy)); }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException) { failed = true; }
        }
        Assert.True(failed);
    }

    [Fact]
    public void Diff_finds_and_merges_ranges()
    {
        var a = new byte[100];
        var b = (byte[])a.Clone();
        b[10] = 1; b[11] = 1; b[14] = 1; b[50] = 1;
        Assert.Equal([new DiffRange(10, 12), new DiffRange(14, 15), new DiffRange(50, 51)], BinaryDiff.Ranges(a, b));
        Assert.Equal([new DiffRange(10, 15), new DiffRange(50, 51)], BinaryDiff.Ranges(a, b, mergeGap: 4));
        Assert.Equal(4, BinaryDiff.CountDifferentBytes(a, b));
    }

    [Fact]
    public void Diff_reports_changed_maps_and_unmapped_bytes()
    {
        var p = Project.FromBinary(TestData.Dump(), "t");
        var map = TestData.TestMap();
        p.Maps.Add(map);
        var mod = p.Versions[1].Image;
        new MapAccessor(mod, map).Apply([(0, 0), (1, 1), (2, 2)], CellOperation.Add, 100);
        mod[0x7FFF0] ^= 0xFF; // e.g. a checksum byte outside any map

        var changed = Assert.Single(BinaryDiff.ChangedMaps(p.Original.Image, mod, p.Maps));
        Assert.Equal(3, changed.ChangedCells);
        Assert.Equal(100, changed.MaxAbsDelta);
        Assert.Equal([new DiffRange(0x7FFF0, 0x7FFF1)], BinaryDiff.UnmappedChanges(p.Original.Image, mod, p.Maps));
    }
}

/// <summary>
/// Saved cell selections travel with the project: a selection is part of how somebody works on a file, not a setting of the
/// program, so it has to survive closing it and moving the file to another machine.
/// </summary>
public class SavedSelectionTests
{
    [Fact]
    public void SelectionsSurviveAProjectRoundTrip()
    {
        var project = Project.FromBinary(new byte[0x100], "Audi");
        var map = new TuneForge.Core.Maps.MapDefinition { Name = "KFMIOP", Address = 0x40, Columns = 8, Rows = 8 };
        project.Maps.Add(map);
        project.Selections.Add(new TuneForge.Core.Projects.SavedSelection
        {
            Name = "top row", MapId = map.Id, Row0 = 0, Col0 = 0, Row1 = 0, Col1 = 7,
        });

        using var stream = new MemoryStream();
        ProjectFile.Save(project, stream);
        stream.Position = 0;
        var back = ProjectFile.Load(stream);

        var saved = Assert.Single(back.Selections);
        Assert.Equal("top row", saved.Name);
        Assert.Equal(map.Id, saved.MapId);
        Assert.Equal((0, 0, 0, 7), (saved.Row0, saved.Col0, saved.Row1, saved.Col1));
    }

    [Fact]
    public void ASelectionDescribesItselfForAList()
    {
        var selection = new TuneForge.Core.Projects.SavedSelection { Row0 = 2, Col0 = 1, Row1 = 5, Col1 = 4 };
        Assert.Equal("4x4 at (2,1)", selection.Describe());
    }
}

/// <summary>
/// Comparing two images with definitions at hand: which bytes changed, and which maps they fall in. This is what
/// `tf-inspect diff` prints, and what a review of a customer's file starts from.
/// </summary>
public class DiffSummaryTests
{
    private static (BinaryImage A, BinaryImage B, MapDefinition[] Maps) Build()
    {
        var a = new byte[0x400];
        var b = new byte[0x400];
        for (int i = 0; i < a.Length; i++) { a[i] = (byte)(i * 3 + 1); b[i] = a[i]; }
        var maps = new[]
        {
            new MapDefinition { Name = "KF1", Address = 0x100, Columns = 8, Rows = 1, CellType = CellType.UInt8 },
            new MapDefinition { Name = "KF2", Address = 0x200, Columns = 8, Rows = 1, CellType = CellType.UInt8 },
        };
        // inside KF1, inside KF2, and between them
        b[0x104] = 0xEE;
        b[0x205] = 0xEF;
        b[0x300] = 0xAA;
        return (new BinaryImage(a), new BinaryImage(b), maps);
    }

    [Fact]
    public void IdenticalFilesSaySo()
    {
        var (a, _, maps) = Build();
        var summary = BinaryDiff.Compare(a, a.Clone(), maps);
        Assert.True(summary.Identical);
        Assert.Empty(summary.Runs);
        Assert.Equal(0, summary.ChangedBytes);
    }

    [Fact]
    public void EachRunNamesTheMapsItFallsInside()
    {
        var (a, b, maps) = Build();
        var summary = BinaryDiff.Compare(a, b, maps);

        Assert.Equal(3, summary.ChangedBytes);
        Assert.Equal(3, summary.Runs.Count);
        Assert.Contains(summary.Runs, r => r.Maps.Contains("KF1"));
        Assert.Contains(summary.Runs, r => r.Maps.Contains("KF2"));
        Assert.Contains(summary.Runs, r => r.Maps.Count == 0);          // the change at 0x300 belongs to nothing
        Assert.Equal(2, summary.MappedBytes);
        Assert.Equal(1, summary.UnmappedBytes);
        Assert.Equal(2, summary.Maps.Count);
        Assert.Contains(summary.Maps, m => m.Map.Name == "KF1" && m.ChangedCells == 1);
    }

    [Fact]
    public void NearbyChangesAreMergedIntoOneRun()
    {
        var (a, b, maps) = Build();
        b[0x100] = 0x11;
        b[0x103] = 0x12;          // three bytes apart: one run with the default gap of 8
        var summary = BinaryDiff.Compare(a, b, maps);
        Assert.Contains(summary.Runs, r => r.Start == 0x100 && r.Length >= 4);
    }

    [Fact]
    public void AMapOverlappingTwoRunsIsListedOnce()
    {
        var a = new byte[0x100];
        var b = new byte[0x100];
        b[0x10] = 1;
        b[0x30] = 2;
        var maps = new[] { new MapDefinition { Name = "WIDE", Address = 0x00, Columns = 0x40, Rows = 1, CellType = CellType.UInt8 } };
        var summary = BinaryDiff.Compare(new BinaryImage(a), new BinaryImage(b), maps, mergeGap: 0);
        Assert.Equal(2, summary.Runs.Count);
        Assert.All(summary.Runs, r => Assert.Equal(["WIDE"], r.Maps));
        Assert.Single(summary.Maps);
    }

    [Fact]
    public void AProjectWhoseManifestIsAbsurdlyLargeIsRefusedBeforeItIsParsed()
    {
        // the size is checked before a single byte is read or deserialised, so the content does not matter: 20 MB of
        // zeros in "project.json" is refused with the reason, instead of being inflated and parsed
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tf_bomb_" + Guid.NewGuid().ToString("N") + ".tfp");
        try
        {
            using (var fs = System.IO.File.Create(path))
            using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
            using (var es = zip.CreateEntry("project.json", System.IO.Compression.CompressionLevel.SmallestSize).Open())
            {
                var padding = new byte[1 << 20];
                for (int i = 0; i < 20; i++) es.Write(padding, 0, padding.Length);
            }

            var error = Assert.Throws<InvalidDataException>(() => ProjectFile.Load(path));

            Assert.Contains("manifest", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }
}
