using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Import;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// XDF export, checked by reading the file back with the importer. Round-tripping is the only claim that can be made
/// honestly without TunerPro to try it in: it proves the writer emits what a reader of this format needs, not that every
/// TunerPro version likes it.
/// </summary>
public class XdfExportTests
{
    private static MapDefinition[] Maps() =>
    [
        new() { Name = "KFMIOP", Folder = "Injection", Unit = "%", Description = "injection quantity",
                Address = 0x1C08E, Columns = 16, Rows = 16, CellType = CellType.UInt16, Endianness = Endianness.Big,
                Scaling = new Scaling(0.0234, 0) },
        new() { Name = "KFLDRL", Folder = "Load", Unit = "mg", Address = 0x1D000, Columns = 8, Rows = 1,
                CellType = CellType.UInt8, Endianness = Endianness.Big, Scaling = new Scaling(2, -100) },
        new() { Name = "CWESWEZ", Folder = "Switches", Address = 0x1E000, Columns = 1, Rows = 1,
                CellType = CellType.UInt8, Endianness = Endianness.Big, Scaling = Scaling.Identity },
        new() { Name = "KFLITTLE", Folder = "Load", Address = 0x1E100, Columns = 4, Rows = 4,
                CellType = CellType.Int16, Endianness = Endianness.Little, Scaling = new Scaling(0.5, 10) },
    ];

    [Fact]
    public void AnExportReadsBackAsTheSameDefinitions()
    {
        string xml = XdfExporter.Format(Maps(), new XdfExporter.Options { Title = "test" });
        var back = XdfImporter.Parse(xml);
        Assert.Empty(back.Warnings);

        foreach (var original in Maps())
        {
            var map = back.Maps.Single(m => m.Name == original.Name);
            Assert.Equal(original.Address, map.Address);
            Assert.Equal(original.Columns, map.Columns);
            Assert.Equal(original.Rows, map.Rows);
            Assert.Equal(original.CellType, map.CellType);
            Assert.Equal(original.Endianness, map.Endianness);
            Assert.Equal(original.Scaling.Factor, map.Scaling.Factor, 9);
            Assert.Equal(original.Scaling.Offset, map.Scaling.Offset, 9);
            Assert.Equal(original.Unit, map.Unit);
            Assert.Equal(original.Folder, map.Folder);
        }
    }

    [Fact]
    public void ACurveKeepsItsShapeAndValue()
    {
        var curve = Maps().Single(m => m.Name == "KFLDRL");
        var back = XdfImporter.Parse(XdfExporter.Format([curve])).Maps.Single();
        Assert.Equal(8, back.Columns);
        Assert.Equal(1, back.Rows);
        Assert.Equal(2, back.Scaling.Factor, 9);
        Assert.Equal(-100, back.Scaling.Offset, 9);
    }

    [Fact]
    public void AValueIsWrittenAsAConstant()
    {
        var xml = XdfExporter.Format(Maps());
        var doc = System.Xml.Linq.XDocument.Parse(xml);
        Assert.Single(doc.Root!.Elements("XDFCONSTANT"));
        Assert.Equal(3, doc.Root.Elements("XDFTABLE").Count());
    }

    [Fact]
    public void ANonLinearScalingIsWrittenAsRawRatherThanInventingAnEquation()
    {
        var table = new MapDefinition
        {
            Name = "TABBED", Address = 0x1000, Columns = 2, Rows = 2, CellType = CellType.UInt8,
            Scaling = Scaling.Identity with { TableRaw = [0, 10], TablePhysical = [5, 25], TableInterpolate = false },
        };
        string xml = XdfExporter.Format([table]);
        Assert.Contains("equation=\"X\"", xml);        // raw, not a made-up formula

        var back = XdfImporter.Parse(xml).Maps.Single();
        // the table conversion cannot be expressed as an XDF MATH expression here, so the export is raw: honest, and
        // documented, rather than a formula that would silently give wrong physical values in the other tool
        Assert.True(back.Scaling.IsLinear);
        Assert.Equal(1, back.Scaling.Factor, 9);
        Assert.Equal(0, back.Scaling.Offset, 9);
    }

    [Fact]
    public void TheFileIsWellFormedXmlWithAHeader()
    {
        string xml = XdfExporter.Format(Maps(), new XdfExporter.Options { Title = "My ECU", Description = "stage 1" });
        var doc = System.Xml.Linq.XDocument.Parse(xml);
        var header = doc.Root!.Element("XDFHEADER");
        Assert.NotNull(header);
        Assert.Equal("stage 1", (string?)header!.Element("description"));
        Assert.Equal("0x200000", (string?)header.Element("REGION")!.Attribute("size"));
        Assert.Contains("Injection", xml);              // folders became categories
    }

    [Fact]
    public void ARealDefinitionSetExportsAndReadsBackWithEveryMap()
    {
        string? kp = ReferenceData.File("kp", "8N0906018CB.kp");
        string? rom = ReferenceData.File("roms", "8N0906018CB.bin");
        if (kp == null || rom == null) return;

        var image = new BinaryImage(File.ReadAllBytes(rom));
        var maps = KpReader.Load(kp, new KpReader.Options { ImageLength = image.Length }).Maps;
        string xml = XdfExporter.Format(maps);
        var back = XdfImporter.Parse(xml);

        Assert.True(maps.Count > 4000, $"{maps.Count} maps");
        Assert.True(back.Maps.Count >= maps.Count * 0.99, $"{back.Maps.Count} of {maps.Count} read back");
        var byName = maps.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First());
        int sameAddress = back.Maps.Count(m => byName.TryGetValue(m.Name, out var k) && k.Address == m.Address);
        Assert.True(sameAddress >= back.Maps.Count * 0.99, $"{sameAddress} of {back.Maps.Count} at the same address");
    }
}
