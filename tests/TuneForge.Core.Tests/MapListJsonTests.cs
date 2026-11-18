using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The map list as JSON: the same definitions as the WinOLS CSV list, but typed and nested, so a script or another tool
/// does not have to know what column 27 means. Tested by reading back what it writes, which is also what makes it usable as
/// a definition format to keep in a repository.
/// </summary>
public class MapListJsonTests
{
    private static MapDefinition[] Maps() =>
    [
        new() { Name = "KFMIOP", Description = "injection quantity", Folder = "Injection", Unit = "%",
                Address = 0x1C08E, Columns = 16, Rows = 16, CellType = CellType.UInt16, Endianness = Endianness.Big,
                Scaling = new Scaling(0.0234, 0), Min = 0, Max = 100,
                XAxis = new AxisDefinition { Name = "nmot", Unit = "rpm", Source = AxisSource.Image, Address = 0x1C05E,
                                             CellType = CellType.UInt16, Endianness = Endianness.Big, Scaling = new Scaling(0.25, 0) },
                YAxis = new AxisDefinition { Name = "rl", Unit = "mg", Source = AxisSource.Image, Address = 0x1C06E } },
        new() { Name = "KFLDRL", Unit = "mg", Address = 0x1D000, Columns = 8, Rows = 1, CellType = CellType.UInt8,
                Scaling = new Scaling(2, -100),
                XAxis = new AxisDefinition { Name = "rl", Source = AxisSource.Fixed, FixedValues = [0, 10, 20, 30] } },
        new() { Name = "CWESWEZ", Address = 0x1E000, CellType = CellType.UInt8, Scaling = Scaling.Identity },
    ];

    [Fact]
    public void ItRoundTripsEveryFieldThatMatters()
    {
        string json = Path.Combine(Path.GetTempPath(), "tf_maplist_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            MapListJson.Save(json, Maps(), "Audi A3", "ME7.5", "8N0906018CB");
            var back = MapListJson.Load(json);
            Assert.Empty(back.Warnings);
            Assert.Equal(3, back.Maps.Count);

            foreach (var original in Maps())
            {
                var map = back.Maps.Single(m => m.Name == original.Name);
                Assert.Equal(original.Address, map.Address);
                Assert.Equal((original.Columns, original.Rows), (map.Columns, map.Rows));
                Assert.Equal(original.CellType, map.CellType);
                Assert.Equal(original.Endianness, map.Endianness);
                Assert.Equal(original.Scaling.Factor, map.Scaling.Factor, 9);
                Assert.Equal(original.Scaling.Offset, map.Scaling.Offset, 9);
                Assert.Equal(original.Unit, map.Unit);
                Assert.Equal(original.Folder, map.Folder);
                Assert.Equal(original.Description, map.Description);
                Assert.Equal(original.Min, map.Min);
                Assert.Equal(original.Max, map.Max);
            }

            var kfm = back.Maps.Single(m => m.Name == "KFMIOP");
            Assert.Equal(AxisSource.Image, kfm.XAxis.Source);
            Assert.Equal(0x1C05E, kfm.XAxis.Address);
            Assert.Equal("nmot", kfm.XAxis.Name);
            Assert.Equal(0.25, kfm.XAxis.Scaling.Factor, 9);

            var curve = back.Maps.Single(m => m.Name == "KFLDRL");
            Assert.Equal(AxisSource.Fixed, curve.XAxis.Source);
            Assert.Equal(4, curve.XAxis.FixedValues.Count);
        }
        finally { try { File.Delete(json); } catch (IOException) { } }
    }

    [Fact]
    public void TheFileIsReadableJsonWithAFormatMarker()
    {
        string json = Path.Combine(Path.GetTempPath(), "tf_maplist_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            MapListJson.Save(json, Maps(), "Audi");
            string text = File.ReadAllText(json);
            Assert.Contains("\"format\": \"tuneforge-map-list\"", text);
            Assert.Contains("\"addressHex\": \"0x1C08E\"", text);
            Assert.Contains("\"cellType\": \"UInt16\"", text);
            // a person can read it: the name comes before the numbers
            Assert.True(text.IndexOf("\"name\": \"KFLDRL\"", StringComparison.Ordinal) > 0);
        }
        finally { try { File.Delete(json); } catch (IOException) { } }
    }

    [Fact]
    public void ABadEntryIsReportedAndTheRestLoad()
    {
        string text = """
            { "format": "tuneforge-map-list", "version": 1, "maps": [
              { "name": "GOOD", "address": 256, "columns": 4, "rows": 4, "cellType": "UInt8" },
              { "name": "BADTYPE", "address": 512, "columns": 4, "rows": 4, "cellType": "Complex128" },
              { "name": "BADSHAPE", "address": 768, "columns": 0, "rows": 4, "cellType": "UInt8" }
            ] }
            """;
        var result = MapListJson.Parse(text);
        Assert.Single(result.Maps);
        Assert.Equal(2, result.Warnings.Count);
        Assert.Contains(result.Warnings, w => w.Contains("BADTYPE"));
        Assert.Contains(result.Warnings, w => w.Contains("BADSHAPE"));
    }

    [Fact]
    public void AnotherFileIsRefusedByName()
    {
        Assert.Throws<FormatException>(() => MapListJson.Parse("{\"format\":\"tuneforge-mapdb\"}"));
        Assert.Throws<FormatException>(() => MapListJson.Parse("{ nope"));
    }

    [Fact]
    public void ARealPackExportsToJsonAndReadsBack()
    {
        string? kp = ReferenceData.File("kp", "8N0906018CB.kp");
        string? rom = ReferenceData.File("roms", "8N0906018CB.bin");
        if (kp == null || rom == null) return;

        var image = new BinaryImage(File.ReadAllBytes(rom));
        var maps = KpReader.Load(kp, new KpReader.Options { ImageLength = image.Length }).Maps;
        string json = Path.Combine(Path.GetTempPath(), "tf_maplist_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            MapListJson.Save(json, maps);
            var back = MapListJson.Load(json);
            Assert.Equal(maps.Count, back.Maps.Count);
            var byName = maps.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First());
            int same = back.Maps.Count(m => byName.TryGetValue(m.Name, out var k) && k.Address == m.Address && k.Columns == m.Columns);
            Assert.True(same >= maps.Count * 0.99, $"{same} of {maps.Count}");
        }
        finally { try { File.Delete(json); } catch (IOException) { } }
    }
}
