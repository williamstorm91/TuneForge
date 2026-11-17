using System.IO.Compression;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// WinOLS map pack import. The synthetic pack is written field by field in the tests, so the reader is checked against
/// the format rather than against its own output; the real 8N0906018CB pack (external reference data, not part of the
/// repository) is read when it is present.
/// </summary>
public class KpTests
{
    [Fact]
    public void ReadsAValueACurveAndAMap()
    {
        var pack = KpReader.Parse(Pack.Build());
        Assert.Equal("WinOLS File", pack.Signature);
        Assert.Equal(292, pack.HeaderId);
        Assert.Equal("Original", pack.Project);
        Assert.Equal("1", pack.ProjectVersion);
        Assert.Equal(0x100000, pack.ImageSize);
        Assert.Equal(["Maps"], pack.Folders.Select(f => f.Name));
        Assert.Equal(7, pack.Maps.Count);

        var value = pack.Maps.Single(m => m.Name == "KWERT");
        Assert.Equal(MapKind.Value, value.Kind);
        Assert.Equal(0x10020, value.Address);
        Assert.Equal(CellType.UInt16, value.CellType);
        Assert.Equal(Endianness.Little, value.Endianness); // data organisation 3 is 16-bit LoHi
        Assert.Equal(0.0625, value.Scaling.Factor, 9);
        Assert.Equal(-40, value.Scaling.Offset, 9);
        Assert.Equal("Grad C", value.Unit);
        Assert.Equal("Maps", value.Folder);

        var curve = pack.Maps.Single(m => m.Name == "KCUR");
        Assert.Equal(MapKind.Curve, curve.Kind);
        Assert.Equal(8, curve.Columns);
        Assert.Equal(0x10100, curve.Address);
        Assert.Equal(CellType.UInt8, curve.CellType);
        Assert.Equal(AxisSource.Image, curve.XAxis.Source);
        Assert.Equal(0x100F0, curve.XAxis.Address);

        var map = pack.Maps.Single(m => m.Name == "KMAP");
        Assert.Equal(MapKind.Map, map.Kind);
        Assert.Equal(8, map.Rows);
        Assert.Equal(8, map.Columns);
        Assert.Equal(0x10400, map.Address);
        Assert.Equal(AxisSource.Index, map.XAxis.Source); // an ordinal axis is not stored
    }

    [Fact]
    public void ReadsAReciprocalConversion()
    {
        var pack = KpReader.Parse(Pack.Build());
        var reciprocal = pack.Maps.Single(m => m.Name == "KRECIP");
        Assert.False(reciprocal.Scaling.IsLinear);
        Assert.Equal(3.0, reciprocal.Scaling.ToPhysical(100), 6); // physical = factor / raw = 300 / 100
        Assert.Equal(100.0, reciprocal.Scaling.ToRaw(3.0), 6);
    }

    [Fact]
    public void ReadsAFreeEditableAxis()
    {
        var pack = KpReader.Parse(Pack.Build());
        var editable = pack.Maps.Single(m => m.Name == "KEDIT");
        Assert.Equal(AxisSource.Fixed, editable.XAxis.Source);
        Assert.Equal([0.0, 10.0, 20.0, 30.0], editable.XAxis.FixedValues);
    }

    [Fact]
    public void ReadsAMapStoredTransposed()
    {
        var pack = KpReader.Parse(Pack.Build());
        var inverse = pack.Maps.Single(m => m.Name == "KINV");
        Assert.True(inverse.ColumnMajor); // type 5: 2D inverse, stored columns first
    }

    [Fact]
    public void KeepsASharedSeriesOnce()
    {
        // The same address listed by two functions is one map; importing both would define the same bytes twice.
        var pack = KpReader.Parse(Pack.Build(duplicate: true));
        Assert.Single(pack.Maps, m => m.Name == "KWERT");
        Assert.Contains(pack.Warnings, w => w.Contains("repeat a map"));
    }

    [Fact]
    public void ReadsTheDegreeSignOfAUnit()
    {
        var pack = KpReader.Parse(Pack.Build());
        Assert.Equal("°KW", pack.Maps.Single(m => m.Name == "KDEG").Unit);
    }

    [Fact]
    public void ReportsRecordsOutsideTheImage()
    {
        var pack = KpReader.Parse(Pack.Build(), new KpReader.Options { ImageLength = 0x1000 });
        Assert.Empty(pack.Maps);
        Assert.Contains(pack.Warnings, w => w.Contains("beyond the 4,096-byte image"));
    }

    [Fact]
    public void RejectsAnotherFormat()
    {
        Assert.Throws<FormatException>(() => KpReader.Parse(Encoding.ASCII.GetBytes("not a pack at all")));
    }

    [Fact]
    public void RejectsAnUnsupportedHeaderSeries()
    {
        byte[] data = Pack.Build();
        BitConverter.GetBytes(503).CopyTo(data, 0x10);
        var ex = Assert.Throws<FormatException>(() => KpReader.Parse(data));
        Assert.Contains("503", ex.Message);
    }

    /// <summary>
    /// The real map pack for the ROM in the external reference data. Its 4,572 records must all be consumed, and the
    /// values of the maps it defines have to be inside the image.
    /// </summary>
    [Fact]
    public void ReadsARealWinolsPack()
    {
        string? path = ReferenceData.File("kp", "8N0906018CB.kp");
        if (path == null) return;

        var pack = KpReader.Load(path, new KpReader.Options { ImageLength = 0x100000 });
        Assert.Equal(292, pack.HeaderId);
        Assert.Equal(0x100000, pack.ImageSize);
        Assert.Equal("Original", pack.Project);
        Assert.True(pack.Folders.Count > 300, $"{pack.Folders.Count} folders");
        Assert.True(pack.Maps.Count > 4000, $"{pack.Maps.Count} maps");
        Assert.DoesNotContain(pack.Warnings, w => w.Contains("bytes left over"));
        Assert.All(pack.Maps, m => Assert.InRange(m.EndAddress, 1, 0x100000));

        // A value every ME7 pack has, with the address and scaling the pack stores for it.
        var wessot = pack.Maps.Single(m => m.Name == "WESSOT");
        Assert.Equal(0x010004, wessot.Address);
        Assert.Equal(CellType.UInt8, wessot.CellType);
        Assert.Equal(2.8125, wessot.Scaling.Factor, 9);

        // 16-bit LoHi data, from the pack's own data organisation field.
        var sixteenBit = pack.Maps.First(m => m.CellType == CellType.UInt16);
        Assert.Equal(Endianness.Little, sixteenBit.Endianness);
    }

    /// <summary>
    /// The A2L and the map pack in the external reference data describe two calibration versions of one ECU (8N0 906
    /// 018 BB and CB), so their addresses differ - but every map both of them define has to come out the same way round.
    /// This is what catches a reader that transposes rows and columns, which no single-file test can see: the A2L's
    /// number of points per axis and the pack's column and row counts have to agree, and none may be the other's swap.
    /// </summary>
    [Fact]
    public void TheA2lAndTheMapPackAgreeOnEveryShapeTheyShare()
    {
        string? a2l = ReferenceData.ExistingFile("a2l", "8N0906018BB-0002.A2L");
        string? kp = ReferenceData.File("kp", "8N0906018CB.kp");
        if (a2l == null || kp == null) return;

        var imported = A2lImporter.Load(a2l);
        var pack = KpReader.Load(kp, new KpReader.Options { ImageLength = 0x100000 });
        var byName = pack.Maps.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First());

        int compared = 0, agree = 0, transposed = 0;
        foreach (var map in imported.Maps)
        {
            if (!byName.TryGetValue(map.Name, out var other)) continue;
            compared++;
            if (map.Columns == other.Columns && map.Rows == other.Rows) agree++;
            else if (map.Columns == other.Rows && map.Rows == other.Columns) transposed++;
        }

        Assert.True(compared > 3900, $"{compared} maps in both sources");
        Assert.True(agree > compared * 0.98, $"{agree} of {compared} agree");
        Assert.Equal(0, transposed);
    }

    /// <summary>Writes the smallest pack the reader accepts: header, project, one zip entry and the map records.</summary>
    private static class Pack
    {
        public static byte[] Build(bool duplicate = false)
        {
            var intern = new MemoryStream();
            var w = new Writer(intern);
            w.U8(0);                                  // map block version

            var records = new List<byte[]>
            {
                Value(0x10020, "KWERT", "ein Kennwert", 3, 0.0625, -40, "Grad C"),
                Curve(0x10100, "KCUR", 8, axisAddress: 0x100F0),
                Map(0x10400, "KMAP", 8, 8),
                Reciprocal(0x10500, "KRECIP"),
                Editable(0x10600, "KEDIT"),
                Inverse(0x10700, "KINV"),
                Value(0x10030, "KDEG", "Grad", 1, 1, 0, "\u00DDKW"),
            };
            if (duplicate) records.Add(Value(0x10020, "KWERT", "ein Kennwert", 3, 0.0625, -40, "Grad C"));
            w.I32(records.Count);
            foreach (var r in records) w.Raw(r);

            byte[] maps = Zip(intern.ToArray());

            var file = new MemoryStream();
            var f = new Writer(file);
            f.Str("WinOLS File");
            f.I32(292);
            f.I32(0);                                 // file length, patched below
            f.Zeros(0x60 - 0x18);                     // fixed header
            f.Str("test.kp");
            f.Str("OLS 5.0 (Windows)");
            HeaderBody(f);
            int endOffsetAt = (int)file.Length;
            f.I32(0);                                 // end offset, patched below
            f.Zeros(12);                              // end tag
            f.Str("Original");                        // project name
            f.Zeros(16 + 4);                          // name tag and pad
            f.Str("1");                               // project version
            f.Zeros(16 + 4);                          // version tag and pad
            f.I32(0);                                 // build
            f.U8(1);                                  // build flag
            f.I32(maps.Length);
            f.Raw(maps);
            f.Zeros(12);                              // maps tag
            f.I32(1);                                 // folder count
            f.I32(100);                               // folder id
            f.I32(0);                                 // built-in marker
            f.Str("Maps");
            f.Zeros(2 + 4 + 15);                      // flags, style, pad
            f.Zeros(16);                              // trailing

            byte[] bytes = file.ToArray();
            BitConverter.GetBytes(bytes.Length).CopyTo(bytes, 0x14);
            BitConverter.GetBytes(bytes.Length - 4).CopyTo(bytes, endOffsetAt);
            return bytes;
        }

        /// <summary>Constants, four string slots and the terminators the reader steps over.</summary>
        private static void HeaderBody(Writer f)
        {
            f.Zeros(6 * 4 + 2 + 4); f.I32(-1);
            f.Zeros(7 * 4 + 3 * 4 + 23 * 4 + 4 + 4 * 4 + 2 * 4 + 2 + 1); f.I32(-1);
            f.Zeros(1 + 6 * 4);
            f.Str("a"); f.Str("b");
            f.Zeros(10 * 4); f.I32(-1);
            f.Zeros(1 + 12 * 4);
            f.Str("c");
            f.Zeros(10 * 4 + 1);
            f.Zeros(0x14 * 2 + 0x10 * 2 + 18 * 4); f.I32(-1);
            f.Zeros(4 + 8);
        }

        private static byte[] Zip(byte[] intern)
        {
            var memory = new MemoryStream();
            using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry("intern", CompressionLevel.Optimal);
                using var stream = entry.Open();
                stream.Write(intern);
            }
            return memory.ToArray();
        }

        /// <summary>One map record, in the order WinOLS 2.24 stores it.</summary>
        private static byte[] Record(uint start, string id, string description, int type, int dataOrg, int cols, int rows,
            double factor, double offset, string unit, bool reciprocal = false, int axisSource = 0,
            uint axisAddress = 0, double[]? axisValues = null)
        {
            int size = dataOrg == 1 ? 1 : 2;
            var m = new MemoryStream();
            var w = new Writer(m);
            w.U8(0);                                  // marked
            w.I32(-1);                                // link id
            w.Str("");                                // comment
            w.U8(0);                                  // comment flag
            w.Str(description);
            w.I32(type);
            w.I32(2);                                 // RWin: bars
            w.I32(dataOrg);
            w.I32(size);                              // width
            w.I32(10);                                // radix
            w.I32(100);                               // folder id
            w.Str(id);
            w.I32(0);                                 // id pad
            w.U8(0);                                  // id flag
            w.I32(0);                                 // id state
            w.I64(0); w.I64(255);                     // value range, 8-bit
            w.I64(0); w.I64(65535);                   // 16-bit
            w.I64(0); w.I64(4294967295);              // 32-bit
            w.U8((byte)(reciprocal ? 1 : 0));
            w.U8(0);                                  // signed
            w.U8(0);                                  // difference
            w.U8(0);                                  // percent
            w.I32(cols);
            w.I32(rows);
            w.I32(0); w.I32(0);                       // cursor
            w.I32(2);                                 // precision
            Value(w, "", unit, factor, offset);
            w.U32(start);
            w.U32(start + (uint)(cols * rows * size));
            w.I32(0x100000);                          // image size
            w.Zeros(8);                               // image size pad
            w.U32(start);                             // second address
            w.Zeros(8 + 4 + 4);                       // second-address flags, image size, pad
            Axis(w, axisSource, axisAddress, 1, axisValues);
            Axis(w, 0, 0, 1, null);                   // Y axis: ordinal on every test map
            w.I32(0);                                 // original-view factor
            w.Zeros(2);                               // y pad
            w.I32(type == 5 ? rows : cols);           // stored columns (swapped on a transposed map)
            w.I32(type == 5 ? cols : rows);           // stored rows
            w.I32(2);                                 // view mode
            w.Zeros(2);                               // view flags
            w.Zeros(16 + 4 + 1 + 16 + 8 + 4 + 8);     // 2D/3D view state
            w.U8(1); w.U8(1); w.U8(0);                // record terminator
            return m.ToArray();
        }

        private static byte[] Value(uint start, string id, string description, int dataOrg, double factor,
            double offset, string unit) =>
            Record(start, id, description, 2, dataOrg, 1, 1, factor, offset, unit);

        private static byte[] Curve(uint start, string id, int points, uint axisAddress) =>
            Record(start, id, "eine Kennlinie", 3, 1, points, 1, 1, 0, "-", axisSource: 1, axisAddress: axisAddress);

        private static byte[] Map(uint start, string id, int rows, int cols) =>
            Record(start, id, "ein Kennfeld", 4, 1, cols, rows, 1, 0, "-");

        private static byte[] Reciprocal(uint start, string id) =>
            Record(start, id, "Kehrwert", 2, 2, 1, 1, 300, 0, "s", reciprocal: true);

        private static byte[] Editable(uint start, string id) =>
            Record(start, id, "Stuetzstellen", 3, 1, 4, 1, 1, 0, "-", axisSource: 4, axisValues: [0, 10, 20, 30]);

        private static byte[] Inverse(uint start, string id) =>
            Record(start, id, "invers gespeichert", 5, 1, 4, 8, 1, 0, "-");

        private static void Value(Writer w, string description, string units, double factor, double offset)
        {
            w.Str(description);
            w.Str(units);
            w.F64(factor);
            w.F64(offset);
        }

        private static void Axis(Writer w, int source, uint address, int dataOrg, double[]? values)
        {
            Value(w, "", "", 1, 0);
            w.I32(source);
            w.U32(address);
            w.I32(dataOrg);
            w.I32(dataOrg == 1 ? 1 : 2);              // width
            w.I32(10);                                // radix
            w.I32(0);                                 // backwards
            w.Zeros(9);                               // backwards pad
            w.U8(0);                                  // reciprocal
            w.I32(0);                                 // precision
            w.U8(0);                                  // signed
            if (values == null)
            {
                w.I32(0);
            }
            else
            {
                w.I32(values.Length * 4);
                foreach (double v in values) { w.U8((byte)v); w.Zeros(3); }
            }
            w.I32(0);                                 // data header
            w.I32(-1);                                // signature byte: none
        }

        private sealed class Writer(Stream stream)
        {
            public void U8(byte v) => stream.WriteByte(v);
            public void I32(int v) => stream.Write(BitConverter.GetBytes(v));
            public void U32(uint v) => stream.Write(BitConverter.GetBytes(v));
            public void I64(long v) => stream.Write(BitConverter.GetBytes(v));
            public void F64(double v) => stream.Write(BitConverter.GetBytes(v));
            public void Raw(byte[] v) => stream.Write(v);
            public void Zeros(int n) => stream.Write(new byte[n]);

            public void Str(string s)
            {
                if (s.Length == 0) { I32(0); return; }
                byte[] bytes = Encoding.Latin1.GetBytes(s);
                I32(bytes.Length);
                stream.Write(bytes);
                U8(0);
            }
        }
    }
}
