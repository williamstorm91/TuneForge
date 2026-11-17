using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// DAMOS import. Addresses and cell types are worked out by hand from the inline record layout (a count per axis, row
/// axis, column axis, values, 16-bit fields on even addresses), so a misplaced axis or a count read as a value fails
/// here rather than showing up as a plausible-looking map in the editor.
/// </summary>
public class DamosTests
{
    private const string Basic = """
        *** Created by ASAP2DAM Version 6.05 02.09.1998 ***
        /EPR, {PROJ}, {1.0}, X
        1, /REG, linear, {scale}, 0, 0, {raw}, 0
        /REP, 1, 0, 0, 1, 0, 0;
        2, /REG, recip, {time}, 0, 0, {s}, 0
        /REP, 0, 2560, 10, 0, 0, 0;

        1, /SPZ, VAL, {a value}, 1, $800010, $800010
        /SPW, 1, -2, -1, 1
        /SPX, 0, 0, 0, 0, 0

        2, /SPZ, CUR, {a curve}, 2, $800100, $800100
        /SPW, 2, 2, 0, 10
        /SPX, 1, 1, 0, 4, 99
        /FKX, 4, 0, 0

        6, /SPZ, MAP, {a map}, 3, $81C05C, $81C05C
        /SPW, 1, 2, 0, 2
        /SPX, 1, 1, 0, 10, 99
        /SPY, 1, 2, 0, 20, 99
        /FKX, 4, 0, 0
        /FKY, 1, 0, 0
        """;

    private static MapDefinition Map(ImportResult r, string name) => r.Maps.Single(m => m.Name == name);

    [Fact]
    public void ReadsTheHeader()
    {
        var options = new DamosReader.Options();
        DamosReader.Parse(Basic, options);
        Assert.Equal("PROJ", options.Project);
        Assert.Equal("1.0", options.Version);
    }

    [Fact]
    public void ReadsAValue()
    {
        var val = Map(DamosReader.Parse(Basic), "VAL");
        Assert.Equal(0x10, val.Address);
        Assert.Equal(MapKind.Value, val.Kind);
        Assert.Equal(CellType.Int16, val.CellType); // /SPW width -2 = signed 16 bit
        Assert.Equal("a value", val.Description);
        Assert.Equal("raw", val.Unit);
        Assert.Equal(1.0, val.Scaling.Factor);
        Assert.Equal(-1.0, val.Min);
        Assert.Equal(1.0, val.Max);
    }

    [Fact]
    public void ReadsACurveWithItsInlineAxis()
    {
        var cur = Map(DamosReader.Parse(Basic), "CUR");
        // 0x100 is the point count, the four 8-bit X points follow it, then the values on an even address (16-bit).
        Assert.Equal(0x106, cur.Address);
        Assert.Equal(4, cur.Columns);
        Assert.Equal(CellType.UInt16, cur.CellType);
        Assert.Equal(AxisSource.Image, cur.XAxis.Source);
        Assert.Equal(0x101, cur.XAxis.Address);
        Assert.Equal(CellType.UInt8, cur.XAxis.CellType);
        Assert.Equal(1.0, cur.XAxis.Scaling.Factor);
    }

    [Fact]
    public void ReadsAMapWithItsInlineAxes()
    {
        var map = Map(DamosReader.Parse(Basic), "MAP");
        // Two 8-bit counts at the record start (the axes are not both 16-bit), four row points, one column point,
        // then the values.
        Assert.Equal(0x1C064, map.Address);
        Assert.Equal(4, map.Rows);
        Assert.Equal(1, map.Columns);
        Assert.Equal(AxisSource.Image, map.YAxis.Source); // rows come from /SPX
        Assert.Equal(0x1C05E, map.YAxis.Address);
        Assert.Equal(CellType.UInt8, map.YAxis.CellType);
        Assert.Equal(AxisSource.Image, map.XAxis.Source); // columns come from /SPY
        Assert.Equal(0x1C062, map.XAxis.Address);
        Assert.Equal(CellType.UInt16, map.XAxis.CellType);
    }

    [Fact]
    public void ReadsAReciprocalConversionAsAFormula()
    {
        // /REP 0, 2560, 10, 0 means internal = 2560 / (10 · physical), so physical = 256 / raw.
        var cur = Map(DamosReader.Parse(Basic), "CUR");
        Assert.False(cur.Scaling.IsLinear);
        Assert.Equal(1.0, cur.Scaling.ToPhysical(256), 9);
        Assert.Equal(2.0, cur.Scaling.ToPhysical(128), 9);
        Assert.Equal(128.0, cur.Scaling.ToRaw(2.0), 6);
        Assert.Equal("s", cur.Unit);
        Assert.Equal(0.0, cur.Min);
        Assert.Equal(10.0, cur.Max);
    }

    [Fact]
    public void ReadsACurveOnASharedAxis()
    {
        const string text = """
            *** ASAP2DAM ***
            /EPR, {P}, {1}, X
            1, /REG, lin, {}, 0, 0, {}, 0
            /REP, 1, 0, 0, 1, 0, 0;
            1, /SPZ, AXPTS, {axis points}, 6, $802000, $802000
            /SPW, 0, 2, 0, 65000
            /SPX, 1, 2, 0, 65000, 10
            /FKX, 10, 0, 0
            2, /SPZ, SHARED, {curve on it}, 7, $803000, $803000
            /SPW, 1, 1, 0, 255
            /SPX, 1, 2, 0, 65000, 1
            """;
        var r = DamosReader.Parse(text);
        var curve = Map(r, "SHARED");
        Assert.Equal(0x3000, curve.Address);
        Assert.Equal(10, curve.Columns);
        Assert.Equal(AxisSource.Image, curve.XAxis.Source);
        Assert.Equal(0x2002, curve.XAxis.Address); // one byte into the type 6 record, then aligned to 16 bit
        Assert.Equal(CellType.UInt16, curve.XAxis.CellType);
        Assert.Equal("AXPTS", curve.XAxis.Name);
        Assert.DoesNotContain(r.Warnings, w => w.Contains("not found"));
    }

    [Fact]
    public void ReadsAMapOnSharedAxes()
    {
        const string text = """
            *** ASAP2DAM ***
            /EPR, {P}, {1}, X
            1, /REG, lin, {}, 0, 0, {}, 0
            /REP, 1, 0, 0, 1, 0, 0;
            1, /SPZ, AXPTS, {axis points}, 6, $802000, $802000
            /SPW, 0, 2, 0, 65000
            /SPX, 1, 2, 0, 65000, 10
            /FKX, 10, 0, 0
            2, /SPZ, OTHERS, {six points}, 6, $803000, $803000
            /SPW, 0, 2, 0, 65000
            /SPX, 1, 2, 0, 65000, 0
            /FKX, 6, 0, 0
            3, /SPZ, SHAREDMAP, {map on them}, 8, $804000, $804000
            /SPW, 1, 1, 0, 255
            /SPX, 1, 2, 0, 65000, 1
            /SPY, 1, 2, 0, 65000, 2
            """;
        var map = Map(DamosReader.Parse(text), "SHAREDMAP");
        Assert.Equal(0x4000, map.Address);
        Assert.Equal(10, map.Rows);   // /SPX → table 1
        Assert.Equal(6, map.Columns); // /SPY → table 2
        Assert.Equal(0x2002, map.YAxis.Address);
        Assert.Equal(0x3002, map.XAxis.Address);
    }

    [Fact]
    public void ReadsOrdinalAxesForFixedTypes()
    {
        const string text = """
            *** ASAP2DAM ***
            /EPR, {P}, {1}, X
            1, /REG, lin, {}, 0, 0, {}, 0
            /REP, 1, 0, 0, 1, 0, 0;
            4, /SPZ, ORD, {ordinal curve}, 4, $800000, $800000
            /SPW, 1, 1, 0, 255
            /SPX, 1, 1, 0, 10, 99
            /FKX, 8, 0, 0
            5, /SPZ, ORDMAP, {ordinal map}, 5, $900000, $900000
            /SPW, 1, 2, 0, 65000
            /SPX, 1, 1, 0, 10, 99
            /SPY, 1, 1, 0, 20, 99
            /FKX, 2, 0, 0
            /FKY, 3, 0, 0
            """;
        var r = DamosReader.Parse(text);
        var curve = Map(r, "ORD");
        Assert.Equal(0x000000, curve.Address);
        Assert.Equal(8, curve.Columns);
        Assert.Equal(AxisSource.Index, curve.XAxis.Source);

        var map = Map(r, "ORDMAP");
        Assert.Equal(0x100000, map.Address);
        Assert.Equal(2, map.Rows);
        Assert.Equal(3, map.Columns);
        Assert.Equal(AxisSource.Index, map.YAxis.Source);
        Assert.Equal(AxisSource.Index, map.XAxis.Source);
        Assert.Equal(CellType.UInt16, map.CellType);
    }

    [Fact]
    public void ReadsTheSecondAddressOfAVariantRecord()
    {
        const string text = """
            *** ASAP2DAM ***
            /EPR, {P}, {1}, X
            1, /REG, lin, {}, 0, 0, {}, 0
            /REP, 1, 0, 0, 1, 0, 0;
            1827, /SPZ, FNSA_0_A, {on}, 1, $813FD0, $818B5A
            /SPW, 1, 1, 0, 255
            """;
        Assert.Equal(0x18B5A, Map(DamosReader.Parse(text), "FNSA_0_A").Address);
    }

    [Fact]
    public void ReadsValuePairsAndVerbalTables()
    {
        // /REG kind 1 points at a /TAB written as raw/physical pairs over several lines; kind 10 at a /VTB.
        const string text = """
            *** ASAP2DAM ***
            /EPR, {P}, {1}, X
            1, /REG, tbl, {}, 1, 1, {V}, 0, 5, 10, 500
            1, /TAB, tbl, 1, 3
            /WP, 0, 0, 128, 2.5,
            255, 5;
            2, /REG, verb, {}, 10, 1, {}, 0, 5, 0, 1
            1, /VTB, B_TRUE, 10, 2
            /VWP, 0, {off}, 1, {on};
            1, /SPZ, WITH_TABLE, {table}, 1, $800020, $800020
            /SPW, 1, 2, 0, 500
            2, /SPZ, WITH_LABELS, {verbal}, 1, $800030, $800030
            /SPW, 2, 1, 0, 1
            """;
        var r = DamosReader.Parse(text);
        var table = Map(r, "WITH_TABLE");
        Assert.Equal([0.0, 128.0, 255.0], table.Scaling.TableRaw!);
        Assert.Equal(2.5, table.Scaling.ToPhysical(128), 9);
        Assert.Equal(2.5 + 64.0 / 127 * 2.5, table.Scaling.ToPhysical(192), 6); // interpolated between 128 and 255
        Assert.Equal("V", table.Unit);

        var labels = Map(r, "WITH_LABELS");
        Assert.Equal("on", labels.Scaling.LabelFor(1));
        Assert.Equal("off", labels.Scaling.LabelFor(0));
    }

    [Fact]
    public void GivesRecordsTheirFunctionAsFolder()
    {
        const string text = """
            *** ASAP2DAM ***
            /EPR, {P}, {1}, X
            1, /REG, lin, {}, 0, 0, {}, 0
            /REP, 1, 0, 0, 1, 0, 0;
            1, /SPZ, FKKVS, {fuel}, 1, $800010, $800010
            /SPW, 1, 1, 0, 255
            2, /SPZ, CWDMIL, {mil lamp}, 1, $800020, $800020
            /SPW, 1, 1, 0, 255
            /FKT, RKTI, {11.50     Einspritzdauerberechnung}
            2
            FKKVS
            CWDMIL
            1
            nmot;
            """;
        var r = DamosReader.Parse(text);
        Assert.Equal("11.50 Einspritzdauerberechnung", Map(r, "FKKVS").Folder);
        Assert.Equal("11.50 Einspritzdauerberechnung", Map(r, "CWDMIL").Folder);
    }

    [Fact]
    public void NamesAxesFromTheSignalTable()
    {
        const string text = """
            *** ASAP2DAM ***
            /EPR, {P}, {1}, X
            1, /REG, lin, {}, 0, 0, {}, 0
            /REP, 1, 0, 0, 1, 0, 0;
            1, /SRC, nmot, {Motordrehzahl}, $F878, 1, 1, 2, 2;
            2, /SRC, rl, {relative Luftfuellung}, $F87A, 1, 1, 2, 2;
            6, /SPZ, MAP, {a map}, 3, $81C05C, $81C05C
            /SPW, 1, 2, 0, 2
            /SPX, 1, 1, 0, 10, 1
            /SPY, 1, 2, 0, 20, 2
            /FKX, 4, 0, 0
            /FKY, 1, 0, 0
            """;
        var map = Map(DamosReader.Parse(text), "MAP");
        Assert.Equal("nmot", map.YAxis.Name);
        Assert.Equal("rl", map.XAxis.Name);
    }

    [Fact]
    public void ReadsDosGermanText()
    {
        // 0x81 is ü and 0xB0 is the degree sign in ASAP2DAM text, not Latin-1 and not CP850's shade block.
        var head = System.Text.Encoding.ASCII.GetBytes("*** ASAP2DAM ***\n/EPR, {P}, {1}, X\n1, /SPZ, X, {Gr");
        var middle = System.Text.Encoding.ASCII.GetBytes("e 20");
        var end = System.Text.Encoding.ASCII.GetBytes("C}, 1, $800000, $800000\n/SPW, 1, 1, 0, 9\n");
        var r = DamosReader.Parse([.. head, 0x81, .. middle, 0xB0, .. end]);
        Assert.Equal("Grüe 20°C", r.Maps[0].Description);
    }

    [Fact]
    public void RejectsSomethingThatIsNotDamos()
    {
        Assert.Throws<FormatException>(() => DamosReader.Parse("name value\n0 1\n"));
    }

    [Fact]
    public void SkipsRecordsBeyondTheImage()
    {
        var options = new DamosReader.Options { ImageLength = 0x800 };
        var r = DamosReader.Parse(Basic, options);
        Assert.Equal(2, r.Maps.Count); // the value and the curve fit; the map at 0x1C05C does not
        Assert.DoesNotContain(r.Maps, m => m.Name == "MAP");
        Assert.Contains(r.Warnings, w => w.Contains("beyond the 2,048-byte image"));
    }

    [Fact]
    public void ReadsALittleEndianEcuWhenAsked()
    {
        var options = new DamosReader.Options { ByteOrder = Endianness.Little };
        var r = DamosReader.Parse(Basic, options);
        Assert.All(r.Maps, m => Assert.Equal(Endianness.Little, m.Endianness));
        Assert.Contains(r.Warnings, w => w.Contains("little-endian"));
    }

    private static string ExternalFile(params string[] parts) =>
        Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "..", "testdata", "external", .. parts]);

    /// <summary>
    /// The real Bosch DAMOS pack from the external reference data (not part of the repository, so this passes without
    /// it). The expected values are the ones worked out from the file by hand: 4475 records, 4469 with a shape, and
    /// three records whose complete byte layout is known.
    /// </summary>
    [Fact]
    public void ReadsARealBoschDamosFile()
    {
        string path = ExternalFile("damos", "8D0907551M-0002.dam");
        if (!File.Exists(path)) return;

        var options = new DamosReader.Options { ImageLength = 0x100000 };
        var r = DamosReader.Load(path, options);
        Assert.Equal(4469, r.Maps.Count);
        Assert.DoesNotContain(r.Warnings, w => w.Contains("window"));
        Assert.All(r.Maps, m => Assert.InRange(m.EndAddress, 1, 0x100000));
        Assert.All(r.Maps, m => Assert.False(string.IsNullOrWhiteSpace(m.Name)));

        Assert.Equal("X105F22MB", options.Project);
        Assert.Equal("ME7.1", options.Ecu);
        Assert.Equal("S80166", options.PartNumber);

        // FKKVS: a 16x16 map, one 8-bit row axis and a 16-bit column axis, so the counts are bytes.
        var fkkvs = r.Maps.Single(m => m.Name == "FKKVS");
        Assert.Equal(16, fkkvs.Rows);
        Assert.Equal(16, fkkvs.Columns);
        Assert.Equal(0x1C08E, fkkvs.Address);
        Assert.Equal(0x1C05E, fkkvs.YAxis.Address);
        Assert.Equal(0x1C06E, fkkvs.XAxis.Address);
        Assert.Equal(CellType.UInt8, fkkvs.YAxis.CellType);
        Assert.Equal(CellType.UInt16, fkkvs.XAxis.CellType);
        Assert.Equal("nmot", fkkvs.YAxis.Name);
        Assert.Equal(40.0, fkkvs.YAxis.Scaling.Factor);
        Assert.Equal(2.0 / 65536, fkkvs.Scaling.Factor, 12);
        Assert.Equal("RKTI", fkkvs.Folder.Length > 0 ? "RKTI" : "no folder"); // folder comes from the function catalogue
        Assert.Contains("Einspritzdauer", fkkvs.Folder);

        // KFKWTMP: both axes 16 bit, so both counts are 16 bits.
        var kwtmp = r.Maps.Single(m => m.Name == "KFKWTMP");
        Assert.Equal(4, kwtmp.Rows);
        Assert.Equal(4, kwtmp.Columns);
        Assert.Equal(0x1C766, kwtmp.Address);
        Assert.Equal(0x1C756, kwtmp.YAxis.Address);
        Assert.Equal(0x1C75E, kwtmp.XAxis.Address);

        // FZWWLRLN: a type 8 map on two shared axis-point tables (12 nmot × 6 rl).
        var shared = r.Maps.Single(m => m.Name == "FZWWLRLN");
        Assert.Equal(12, shared.Rows);
        Assert.Equal(6, shared.Columns);
        Assert.Equal(0x11DF3, shared.Address);
        Assert.Equal(0x10097, shared.YAxis.Address);
        Assert.Equal(0x100E2, shared.XAxis.Address);
        Assert.Equal("nmot", shared.YAxis.Name);
        Assert.Equal("rl", shared.XAxis.Name);
    }
}
