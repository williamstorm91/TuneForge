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
