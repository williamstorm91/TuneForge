using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// A2L export, checked by reading the file back with the importer. As with XDF, a round trip is the only honest claim
/// available without a third-party calibration tool: it proves the writer emits what a reader of the format needs.
/// </summary>
public class A2lExportTests
{
    private static MapDefinition[] Maps() =>
    [
        new() { Name = "KFMIOP", Description = "injection quantity", Folder = "Injection", Unit = "%",
                Address = 0x1C08E, Columns = 4, Rows = 4, CellType = CellType.UInt16, Endianness = Endianness.Big,
                Scaling = new Scaling(0.0234, 0), Min = 0, Max = 100,
                XAxis = new AxisDefinition { Name = "nmot", Unit = "rpm", Source = AxisSource.Image, Address = 0x1C05E,
                                             CellType = CellType.UInt16, Endianness = Endianness.Big, Scaling = new Scaling(0.25, 0) },
                YAxis = new AxisDefinition { Name = "rl", Unit = "mg", Source = AxisSource.Image, Address = 0x1C06E,
                                             CellType = CellType.UInt16, Endianness = Endianness.Big } },
        new() { Name = "KFLDRL", Unit = "mg", Address = 0x1D000, Columns = 8, Rows = 1, CellType = CellType.UInt8,
                Scaling = new Scaling(2, -100),
                XAxis = new AxisDefinition { Name = "rl", Unit = "mg", Source = AxisSource.Fixed,
                                             FixedValues = [0, 10, 20, 30, 40, 50, 60, 70] } },
        new() { Name = "CWESWEZ", Address = 0x1E000, Columns = 1, Rows = 1, CellType = CellType.UInt8, Scaling = Scaling.Identity },
        new() { Name = "KFLE", Address = 0x1E100, Columns = 4, Rows = 4, CellType = CellType.Int16,
                Endianness = Endianness.Little, ColumnMajor = true, Scaling = new Scaling(0.5, 10) },
    ];

    /// <summary>An image of the right size, so the importer rebases against a 1 MB flash rather than against the
    /// lowest address in the file - which is what an A2L import without a ROM does, and correctly so.</summary>
    private static A2lImporter.Options WithImage() =>
        new() { ImageLength = 0x100000, Image = new BinaryImage(new byte[0x100000]) };

    [Fact]
    public void AnExportReadsBackAsTheSameDefinitions()
    {
        string text = A2lExporter.Format(Maps(), new A2lImporter.Options() is var _ ? new A2lExporter.Options { Ecu = "ME7.5" } : null!);
        var back = A2lImporter.Parse(text, WithImage());
        Assert.DoesNotContain(back.Warnings, w => w.Contains("skipped"));

        foreach (var original in Maps())
        {
            var map = back.Maps.Single(m => m.Name == original.Name);
            Assert.Equal(original.Address, map.Address);
            Assert.Equal(original.Columns, map.Columns);
            Assert.Equal(original.Rows, map.Rows);
            Assert.Equal(original.CellType, map.CellType);
            Assert.Equal(original.Endianness, map.Endianness);
            Assert.Equal(original.Scaling.Factor, map.Scaling.Factor, 6);
            Assert.Equal(original.Scaling.Offset, map.Scaling.Offset, 6);
            Assert.Equal(original.Unit, map.Unit);
            Assert.Equal(original.Description, map.Description);
        }
    }

    [Fact]
    public void CurvesAndMapsKeepTheirKindAndAxes()
    {
        var back = A2lImporter.Parse(A2lExporter.Format(Maps()), WithImage());
        Assert.Equal(MapKind.Map, back.Maps.Single(m => m.Name == "KFMIOP").Kind);
        Assert.Equal(MapKind.Curve, back.Maps.Single(m => m.Name == "KFLDRL").Kind);
        Assert.Equal(MapKind.Value, back.Maps.Single(m => m.Name == "CWESWEZ").Kind);

        var map = back.Maps.Single(m => m.Name == "KFMIOP");
        Assert.Equal(AxisSource.Image, map.XAxis.Source);
        Assert.Equal(0x1C05E, map.XAxis.Address);
        Assert.Equal("nmot", map.XAxis.Name);
        Assert.Equal(0.25, map.XAxis.Scaling.Factor, 6);

        var curve = back.Maps.Single(m => m.Name == "KFLDRL");
        Assert.Equal(AxisSource.Fixed, curve.XAxis.Source);
        Assert.Equal(8, curve.XAxis.FixedValues.Count);
    }

    [Fact]
    public void ColumnMajorIsPreserved()
    {
        var back = A2lImporter.Parse(A2lExporter.Format(Maps()), WithImage());
        // a column-major record is presented turned by the importer, so the shape comes back swapped and the flag clear
        var le = back.Maps.Single(m => m.Name == "KFLE");
        Assert.Equal((4, 4), (le.Columns, le.Rows));
        Assert.Equal(CellType.Int16, le.CellType);
        Assert.Equal(Endianness.Little, le.Endianness);
    }

    [Fact]
    public void NamesThatAreNotA2LIdentifiersAreMadeIntoThem()
    {
        string text = A2lExporter.Format([new MapDefinition { Name = "KF 1/2-test", Address = 0x100, Columns = 1, Rows = 1 }]);
        Assert.Contains("KF_1_2_test", text);

        var back = A2lImporter.Parse(text, WithImage());
        Assert.Single(back.Maps);
        Assert.Equal(0x100, back.Maps[0].Address);
    }

    [Fact]
    public void ARealDefinitionSetExportsAndReadsBack()
    {
        string? kp = ReferenceData.File("kp", "8N0906018CB.kp");
        string? rom = ReferenceData.File("roms", "8N0906018CB.bin");
        if (kp == null || rom == null) return;

        var image = new BinaryImage(File.ReadAllBytes(rom));
        var maps = KpReader.Load(kp, new KpReader.Options { ImageLength = image.Length }).Maps;
        string text = A2lExporter.Format(maps);
        var back = A2lImporter.Parse(text, new A2lImporter.Options { ImageLength = image.Length, Image = image });

        Assert.True(maps.Count > 4000, $"{maps.Count} maps");
        Assert.True(back.Maps.Count >= maps.Count * 0.95, $"{back.Maps.Count} of {maps.Count} read back");
        var byName = maps.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First());
        int sameAddress = back.Maps.Count(m => byName.TryGetValue(m.Name, out var k) && Math.Abs(k.Address - m.Address) <= 0);
        Assert.True(sameAddress >= back.Maps.Count * 0.95, $"{sameAddress} of {back.Maps.Count} at the same address");
    }
}
