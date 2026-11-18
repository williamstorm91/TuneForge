using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;
using TuneForge.Core.Projects;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// Updating a project's definitions from a corrected file: matched by name, because the address is what may have changed.
/// A project map the file does not mention is reported, never deleted — a definition list is often partial.
/// </summary>
public class MapListSyncTests
{
    private static Project Build() => Project.FromBinary(new byte[0x1000], "Audi");

    private static MapDefinition Map(string name, int address, int columns = 4, int rows = 4) => new()
    {
        Name = name, Address = address, Columns = columns, Rows = rows, CellType = CellType.UInt8, Endianness = Endianness.Big,
        Scaling = new Scaling(1, 0), Unit = "%", Folder = "Injection",
    };

    [Fact]
    public void ACorrectedAddressScalingAndShapeAreTaken()
    {
        var project = Build();
        project.Maps.Add(Map("KFMIOP", 0x100));

        var corrected = Map("KFMIOP", 0x200, columns: 8, rows: 8);
        corrected.Scaling = new Scaling(0.5, -10);
        var report = MapListSync.Apply(project, [corrected]);

        Assert.Single(project.Maps);
        Assert.Equal(0x200, project.Maps[0].Address);
        Assert.Equal((8, 8), (project.Maps[0].Columns, project.Maps[0].Rows));
        Assert.Equal(0.5, project.Maps[0].Scaling.Factor, 9);
        Assert.Single(report.Updated);
        Assert.Contains("address", report.Updated[0]);
        Assert.Contains("scaling", report.Updated[0]);
    }

    [Fact]
    public void NamesAreMatchedIgnoringCaseAndNothingElseIsTouched()
    {
        var project = Build();
        project.Maps.Add(Map("KFMIOP", 0x100));
        project.Maps.Add(Map("CWESWEZ", 0x300, columns: 1, rows: 1));

        var report = MapListSync.Apply(project, [Map("kfmIOP", 0x100)]);

        Assert.Equal(2, project.Maps.Count);
        Assert.Single(report.Unchanged);
        Assert.Contains("CWESWEZ", report.Missing);        // reported, not deleted
    }

    [Fact]
    public void NewDefinitionsCanBeAddedOrLeftOut()
    {
        var project = Build();
        project.Maps.Add(Map("KFMIOP", 0x100));

        var added = MapListSync.Apply(project, [Map("KFMIOP", 0x100), Map("KFLDRL", 0x200)]);
        Assert.Equal(2, project.Maps.Count);
        Assert.Single(added.Added);

        var other = Build();
        other.Maps.Add(Map("KFMIOP", 0x100));
        var kept = MapListSync.Apply(other, [Map("KFMIOP", 0x100), Map("KFLDRL", 0x200)],
            new MapListSync.Options { AddMissing = false });
        Assert.Single(other.Maps);
        Assert.Contains("KFLDRL", kept.Missing);
    }

    [Fact]
    public void ScalingCanBeKeptWhenOnlyThePositionIsCorrected()
    {
        var project = Build();
        var existing = Map("KFMIOP", 0x100);
        existing.Scaling = new Scaling(3, 7);              // a conversion the tuner worked out by hand
        project.Maps.Add(existing);

        MapListSync.Apply(project, [Map("KFMIOP", 0x200)], new MapListSync.Options { UpdateScaling = false });
        Assert.Equal(0x200, project.Maps[0].Address);
        Assert.Equal(3, project.Maps[0].Scaling.Factor, 9);   // kept
        Assert.Equal(7, project.Maps[0].Scaling.Offset, 9);
    }

    [Fact]
    public void AxesFromTheFileReplaceIndexAxes()
    {
        var project = Build();
        project.Maps.Add(Map("KFMIOP", 0x100));

        var corrected = Map("KFMIOP", 0x100);
        corrected.XAxis = new AxisDefinition { Name = "nmot", Source = AxisSource.Image, Address = 0x50 };
        MapListSync.Apply(project, [corrected]);

        Assert.Equal(AxisSource.Image, project.Maps[0].XAxis.Source);
        Assert.Equal(0x50, project.Maps[0].XAxis.Address);
    }

    [Fact]
    public void ARepeatedNameInTheFileTakesTheFirstEntry()
    {
        var project = Build();
        project.Maps.Add(Map("KFMIOP", 0x100));
        MapListSync.Apply(project, [Map("KFMIOP", 0x200), Map("KFMIOP", 0x300)]);
        Assert.Equal(0x200, project.Maps[0].Address);
    }

    [Fact]
    public void ItReadsEveryDefinitionFormatTheEngineKnows()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tf_sync_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string json = Path.Combine(dir, "maps.json");
            MapListJson.Save(json, [Map("KFMIOP", 0x100)]);
            var fromJson = MapListSync.Load(json);
            Assert.Single(fromJson);
            Assert.Equal(0x100, fromJson[0].Address);

            string csv = Path.Combine(dir, "maps.csv");
            WinOlsCsv.Save(csv, [Map("KFMIOP", 0x100), Map("KFLDRL", 0x200)]);
            Assert.Equal(2, MapListSync.Load(csv).Count);

            Assert.Throws<FormatException>(() => MapListSync.Load(Path.Combine(dir, "maps.txt")));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void ARealPackUpdatesAProjectBuiltFromAnotherSource()
    {
        string? kp = ReferenceData.File("kp", "8N0906018CB.kp");
        if (kp == null) return;

        var project = Project.FromBinary(new byte[0x100000], "Reference");
        project.Maps.Add(new MapDefinition { Name = "WESSOT", Address = 0x999999, Columns = 1, Rows = 1, CellType = CellType.UInt8 });
        var report = MapListSync.Apply(project, MapListSync.Load(kp, 0x100000));

        var wessot = project.Maps.Single(m => m.Name == "WESSOT");
        Assert.Equal(0x010004, wessot.Address);            // corrected from the pack
        Assert.True(report.Added.Count > 4000, $"{report.Added.Count} added");
    }
}
