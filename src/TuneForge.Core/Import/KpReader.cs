using System.IO.Compression;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Import;

/// <summary>What a WinOLS map pack contains besides the maps themselves.</summary>
public sealed class KpPack
{
    public string Signature { get; set; } = "";
    public int HeaderId { get; set; }
    public string FileName { get; set; } = "";
    public string Version { get; set; } = "";
    public string Project { get; set; } = "";
    public string ProjectVersion { get; set; } = "";
    /// <summary>Length of the ROM the pack was made for (from its map records), not the length of the pack file.</summary>
    public int ImageSize { get; set; }

    /// <summary>Length of the pack file itself.</summary>
    public int FileLength { get; set; }
    public List<(int Id, string Name)> Folders { get; } = [];
    public List<MapDefinition> Maps { get; } = [];
    public List<string> Warnings { get; } = [];

    public ImportResult ToImportResult()
    {
        var result = new ImportResult();
        result.Maps.AddRange(Maps);
        result.Warnings.AddRange(Warnings);
        return result;
    }
}

/// <summary>
/// Reads a WinOLS map pack (<c>.kp</c>): the project header, the folder tree and one record per map with its scaling,
/// units, limits, view settings and both axes.
/// <para>
/// Only the 2xx/3xx series is read, which is what WinOLS 2.24 writes (header id 292) and therefore what most packs in
/// circulation are. The 5xx and 8xx series use a different record walk per field and a different container; those packs
/// are reported as unsupported rather than half-read. The map records live in a zlib-compressed "intern" entry.
/// </para>
/// <para>
/// The format stores no checksums and no ECU identity beyond the file name; <see cref="MapDefinition.Address"/> is the
/// file offset of the values, which is what a dump has to be opened as.
/// </para>
/// </summary>
public static class KpReader
{
    private const int EnumSize = 4; // the enums (Type, DataOrg, DataSource) are stored as int32

    /// <summary>Ceiling on the inflated map block: the real 1 MB pack's is 2.2 MB, so 64 MB is generous.</summary>
    private const long MaxIntern = 64L * 1024 * 1024;

    public sealed class Options
    {
        /// <summary>Image length; records outside it are reported and skipped.</summary>
        public int ImageLength { get; set; }
    }

    public static KpPack Load(string path, Options? options = null) => Parse(File.ReadAllBytes(path), options);

    public static KpPack Parse(byte[] data, Options? options = null)
    {
        options ??= new Options();
        var r = new Reader(data);
        var pack = new KpPack { Signature = r.String() };
        if (!pack.Signature.StartsWith("WinOLS", StringComparison.Ordinal))
            throw new FormatException("Not a WinOLS map pack: the file does not start with \"WinOLS File\".");

        pack.HeaderId = r.I32();
        int headerLength = r.I32();
        pack.FileLength = headerLength;
        if (pack.HeaderId / 100 is not (2 or 3))
            throw new FormatException($"WinOLS header {pack.HeaderId} is not supported: only the 2xx/3xx map packs " +
                                      "(what WinOLS 2.24 writes, header 292) can be read.");
        if (headerLength == 0)
            throw new FormatException($"WinOLS header {pack.HeaderId} with a zero length is a hybrid pack, which uses the " +
                                      "older record layout; it is not supported yet.");

        r.Skip(0x60 - r.Position);           // fixed header: constants and padding
        pack.FileName = Clean(r.String());
        pack.Version = Clean(r.String());
        SkipHeaderBody(r);

        int endOffset = r.I32();
        if (endOffset > 4 && endOffset < data.Length - 4 && data.AsSpan(endOffset, 4).SequenceEqual(new byte[] { 0x33, 0x88, 0x72, 0x98 }))
            pack.Warnings.Add($"end marker found where the header says it is (0x{endOffset:X}).");
        r.Skip(12);                          // end tag

        pack.Project = Clean(r.String());
        r.Skip(4 * EnumSize);                // name tag: a constant type tag
        r.Skip(4);                           // name pad
        pack.ProjectVersion = r.String();
        r.Skip(4 * EnumSize + 4);            // version tag and pad
        r.I32();                             // build id
        r.Skip(1);                           // build flag

        byte[] maps = Intern(r, pack);
        r.Skip(3 * EnumSize);                // maps tag

        int folderCount = r.I32();
        if (folderCount < 0 || folderCount > 10000) throw r.Fail($"folder count {folderCount}");
        for (int i = 0; i < folderCount; i++)
        {
            int id = r.I32();
            r.I32();                         // built-in marker (9000 "My maps", 9001 "Hexdump")
            string name = r.String();
            r.Skip(2 + 4 + 15);              // flags, style, pad
            if (pack.Folders.All(f => f.Id != id)) pack.Folders.Add((id, Clean(name)));
        }

        var mapsReader = new Reader(maps);
        if (mapsReader.U8() != 0) pack.Warnings.Add("the map block does not start with the expected zero byte.");
        int count = mapsReader.I32();
        if (count < 0 || count > 200000) throw mapsReader.Fail($"map count {count}");
        var folders = new Dictionary<int, string>();
        foreach (var (id, name) in pack.Folders) folders.TryAdd(id, name); // a repeated id keeps its first name
        var seen = new HashSet<(string, int, int, int)>();
        int duplicates = 0;
        for (int i = 0; i < count; i++)
        {
            int start = mapsReader.Position;
            var map = ReadMap(mapsReader, folders, pack, options);
            if (map == null) mapsReader.Seek(start);
            if (map == null) continue;
            // A shared axis series or a map used by several functions is stored once and listed per folder. Importing
            // it twice would give two definitions of the same bytes, so the first one wins and the rest are counted.
            if (!seen.Add((map.Name, map.Address, map.Columns, map.Rows)))
            {
                duplicates++;
                continue;
            }
            pack.Maps.Add(map);
        }
        if (duplicates > 0)
            pack.Warnings.Add($"{duplicates} record(s) repeat a map that is already listed (a series shared by several functions); kept once.");
        if (mapsReader.Position != maps.Length)
            pack.Warnings.Add($"{maps.Length - mapsReader.Position} bytes left over after the last map.");
        return pack;
    }

    private static MapDefinition? ReadMap(Reader r, Dictionary<int, string> folders, KpPack pack, Options options)
    {
        byte marked = r.U8();
        r.I32();                             // link id
        string comment = r.String();
        r.U8();                              // comment flag
        string name = r.String();
        var type = (KpOrg)r.Enum();
        r.I32();                             // RWin: hex/bars display
        var dataOrg = (KpDataOrg)r.Enum();
        int width = r.I32();
        int radix = r.I32();
        int folderId = r.I32();
        string id = r.String();
        r.I32();                             // id pad
        r.U8();                              // id flag
        r.I32();                             // id state (carried by both the V2 and the hybrid walk)
        r.Skip(3 * 2 * 8);                   // value range per 8/16/32-bit
        bool reciprocal = r.Bool();
        bool signed = r.Bool();
        bool difference = r.Bool();
        bool percent = r.Bool();
        int cols = r.I32();
        int rows = r.I32();
        r.Skip(8);                           // cursor
        int precision = r.I32();
        var value = ReadValue(r);
        uint startAddress = r.U32();
        uint endAddress = r.U32();
        int imageSize = r.I32();
        if (imageSize > 0) pack.ImageSize = imageSize;
        r.Skip(8);                           // image size pad
        uint address2 = r.U32();
        r.Skip(8 + 4 + 4);                   // address-2 flags, image size, pad
        var x = ReadAxis(r);
        var y = ReadAxis(r);
        r.I32();                             // original-view factor
        r.Skip(2);                           // y pad
        int storedCols = r.I32();
        int storedRows = r.I32();
        r.I32();                             // view mode
        r.Skip(2);                           // view flags
        r.Skip(16 + 4 + 1 + 16 + 8 + 4 + 8);  // 2D scale, reference, flag, 3D rotation, scale, reference, offset
        byte t0 = r.U8(), t1 = r.U8();
        r.U8();                              // the third byte of the terminator varies
        if (t0 != 1 || t1 != 1) throw r.Fail($"map '{id}': unexpected record terminator {t0},{t1}");

        var cell = CellOf(dataOrg, signed);
        if (cell == null)
        {
            pack.Warnings.Add($"'{id}': data organisation {dataOrg} is not a numeric type; skipped");
            return null;
        }
        if (cols < 1 || rows < 1 || cols > 4096 || rows > 4096)
        {
            pack.Warnings.Add($"'{id}': implausible shape {cols}x{rows}; skipped");
            return null;
        }
        if (width != 0 && width != cell.Value.Size())
            pack.Warnings.Add($"'{id}': width {width} does not match data organisation {dataOrg}.");

        var map = new MapDefinition
        {
            Name = Clean(id.Length > 0 ? id : name),
            Description = Clean(name),
            Folder = folders.GetValueOrDefault(folderId, ""),
            Unit = Unit(value.Units),
            Address = (int)startAddress,
            Columns = cols,
            Rows = rows,
            CellType = cell.Value,
            Endianness = EndianOf(dataOrg),
            Scaling = Convert(value, reciprocal),
            ColumnMajor = type == KpOrg.TwoDInverse && storedCols > 0 && storedRows > 0 && storedCols == rows && storedRows == cols,
            XAxis = Axis(x, cols, reciprocal),
            YAxis = Axis(y, rows, reciprocal),
        };
        if (marked == 1) map.Description += "  (marked)";
        if (comment.Length > 0) map.Name = $"{map.Name}";
        if (difference || percent || radix == 16 || radix == 2)
            map.Description += radix switch { 16 => "  [hex]", 2 => "  [binary]", _ => "" }
                             + (difference ? "  [shows difference]" : "") + (percent ? "  [shows percent]" : "");

        if ((int)endAddress > (int)startAddress && map.EndAddress != (int)endAddress)
            pack.Warnings.Add($"'{id}': record says 0x{(int)endAddress:X} but {map.Columns}x{map.Rows} {cell} end at 0x{map.EndAddress:X}.");
        if (address2 != startAddress && address2 != 0)
            pack.Warnings.Add($"'{id}': the second address 0x{address2:X} differs from the data address 0x{startAddress:X}.");
        if (options.ImageLength > 0 && map.EndAddress > options.ImageLength)
        {
            pack.Warnings.Add($"'{id}': ends at 0x{map.EndAddress:X}, beyond the {options.ImageLength:N0}-byte image; skipped");
            return null;
        }
        return map;
    }

    private sealed record KpValue(string Description, string Units, double Factor, double Offset);

    private static KpValue ReadValue(Reader r) => new(r.String(), r.String(), r.F64(), r.F64());

    private sealed record KpAxis(int Source, uint Address, KpDataOrg DataOrg, bool Backwards, bool Signed, byte[] Values);

    private static KpAxis ReadAxis(Reader r)
    {
        ReadValue(r);                        // axis description, units, factor, offset
        int source = r.Enum();
        uint address = r.U32();
        var dataOrg = (KpDataOrg)r.Enum();
        r.I32();                             // width
        r.I32();                             // radix
        bool backwards = r.I32() != 0;
        r.Skip(9);                           // backwards padding
        r.Bool();                            // reciprocal
        r.I32();                             // precision
        bool signed = r.Bool();
        int length = r.I32();
        if (length < 0 || length > 1 << 20) throw r.Fail($"axis value list length {length}");
        byte[] values = r.Bytes(length);
        r.I32();                             // data header
        r.I32();                             // signature byte, -1 for none
        return new KpAxis(source, address, dataOrg, backwards, signed, values);
    }

    private static AxisDefinition Axis(KpAxis axis, int count, bool reciprocal)
    {
        var cell = CellOf(axis.DataOrg, axis.Signed) ?? CellType.UInt8;
        // Data source: 0 ordinal, 1 EEPROM, 2 EEPROM add, 3 EEPROM subtract, 4 free editable, 5 EEPROM backwards.
        if (axis.Source is 1 or 2 or 3 or 5)
        {
            return new AxisDefinition
            {
                Name = "X",
                Source = AxisSource.Image,
                Address = (int)axis.Address,
                CellType = cell,
                Endianness = EndianOf(axis.DataOrg),
            };
        }
        if (axis.Source == 4 && axis.Values.Length >= count * cell.Size() && count > 0)
        {
            return new AxisDefinition
            {
                Name = "X",
                Source = AxisSource.Fixed,
                FixedValues = Unpack(axis.Values, cell, EndianOf(axis.DataOrg), count),
            };
        }
        return new AxisDefinition { Name = "Index", Source = AxisSource.Index };
    }

    /// <summary>Free-editable axis points are 4-byte slots holding the value in the axis's own type.</summary>
    private static List<double> Unpack(byte[] values, CellType cell, Endianness endian, int count)
    {
        var list = new List<double>(count);
        int size = cell.Size();
        for (int i = 0; i < count; i++)
        {
            int at = i * 4;
            if (at + size > values.Length) break;
            var span = values.AsSpan(at, size);
            list.Add(cell switch
            {
                CellType.UInt8 => span[0],
                CellType.Int8 => (sbyte)span[0],
                CellType.UInt16 => endian == Endianness.Big
                    ? (span[0] << 8) | span[1]
                    : span[0] | (span[1] << 8),
                CellType.Int16 => (short)(endian == Endianness.Big ? (span[0] << 8) | span[1] : span[0] | (span[1] << 8)),
                CellType.UInt32 => ReadU32(span, endian),
                CellType.Int32 => (int)ReadU32(span, endian),
                CellType.Float32 => ReadFloat(span, endian),
                _ => 0.0,
            });
        }
        return list;
    }

    private static uint ReadU32(ReadOnlySpan<byte> s, Endianness endian) => endian == Endianness.Big
        ? (uint)(s[0] << 24 | s[1] << 16 | s[2] << 8 | s[3])
        : (uint)(s[3] << 24 | s[2] << 16 | s[1] << 8 | s[0]);

    private static float ReadFloat(ReadOnlySpan<byte> s, Endianness endian) =>
        BitConverter.Int32BitsToSingle((int)ReadU32(s, endian));

    /// <summary>WinOLS stores "reciprocal" as physical = factor / raw + offset.</summary>
    private static Scaling Convert(KpValue value, bool reciprocal)
    {
        if (!reciprocal) return new Scaling(value.Factor, value.Offset);
        string factor = value.Factor.ToString("G9", System.Globalization.CultureInfo.InvariantCulture);
        string offset = value.Offset.ToString("G9", System.Globalization.CultureInfo.InvariantCulture);
        return new Scaling { Formula = value.Offset != 0 ? $"{factor}/X + {offset}" : $"{factor}/X" };
    }

    private enum KpOrg { Single = 2, OneD = 3, TwoD = 4, TwoDInverse = 5 }

    private enum KpDataOrg { Byte = 1, WordBig = 2, WordLittle = 3, DWordBig = 4, DWordLittle = 5, FloatBig = 6, FloatLittle = 7 }

    private static CellType? CellOf(KpDataOrg org, bool signed) => org switch
    {
        KpDataOrg.Byte => signed ? CellType.Int8 : CellType.UInt8,
        KpDataOrg.WordBig or KpDataOrg.WordLittle => signed ? CellType.Int16 : CellType.UInt16,
        KpDataOrg.DWordBig or KpDataOrg.DWordLittle => signed ? CellType.Int32 : CellType.UInt32,
        KpDataOrg.FloatBig or KpDataOrg.FloatLittle => CellType.Float32,
        _ => null,
    };

    private static Endianness EndianOf(KpDataOrg org) =>
        org is KpDataOrg.WordLittle or KpDataOrg.DWordLittle or KpDataOrg.FloatLittle ? Endianness.Little : Endianness.Big;

    /// <summary>Inflates the "intern" entry, which holds the map records.</summary>
    private static byte[] Intern(Reader r, KpPack pack)
    {
        int length = r.I32();
        if (length < 0 || length > r.Remaining) throw r.Fail($"map block length {length}");
        byte[] zip = r.Bytes(length);
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip, writable: false), ZipArchiveMode.Read);
            var entry = archive.Entries.FirstOrDefault(e => e.FullName == "intern")
                        ?? throw new FormatException("the archive has no \"intern\" entry");
            if (entry.Length > MaxIntern)
                throw new FormatException($"the map records claim {entry.Length:N0} bytes, more than a pack can hold");
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (memory.Length + read > MaxIntern)
                    throw new FormatException($"the map records inflate past {MaxIntern:N0} bytes; not reading further");
                memory.Write(buffer, 0, read);
            }
            return memory.ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException)
        {
            throw new FormatException($"The map records could not be decompressed: {ex.Message}");
        }
    }

    /// <summary>
    /// The header body is a run of constants, four string slots and a few terminators. It carries nothing that a map
    /// definition needs, so it is stepped over with the same fixed lengths the writer used.
    /// </summary>
    private static void SkipHeaderBody(Reader r)
    {
        r.Skip(6 * 4 + 2 + 4);
        r.Expect(-1, "header terminator 1");
        r.Skip(7 * 4 + 3 * 4 + 23 * 4 + 4 + 4 * 4 + 2 * 4 + 2 + 1);
        r.Expect(-1, "header terminator 2");
        r.Skip(1 + 6 * 4);
        r.String();
        r.String();
        r.Skip(10 * 4);
        r.Expect(-1, "header terminator 2a");
        r.Skip(1 + 12 * 4);
        r.String();
        r.Skip(10 * 4 + 1);
        r.Skip(0x14 * 2 + 0x10 * 2 + 18 * 4);
        r.Expect(-1, "header terminator 3");
        r.Skip(4 + 8);
    }

    /// <summary>Little-endian reader that reports where a record stopped making sense.</summary>
    private sealed class Reader(byte[] data)
    {
        private int _position;

        public int Position => _position;
        public int Remaining => data.Length - _position;

        public Exception Fail(string what) => new FormatException($"0x{_position:X}: {what}");

        public void Seek(int p) => _position = p;

        public void Skip(int n)
        {
            if (n < 0 || _position + n > data.Length)
                throw new FormatException($"0x{_position:X}: needed {n} bytes, {Remaining} left");
            _position += n;
        }

        public byte[] Bytes(int n)
        {
            if (n < 0 || _position + n > data.Length)
                throw new FormatException($"0x{_position:X}: needed {n} bytes, {Remaining} left");
            var b = data.AsSpan(_position, n).ToArray();
            _position += n;
            return b;
        }

        public byte U8() => Bytes(1)[0];

        public bool Bool()
        {
            byte b = U8();
            if (b > 1) throw Fail($"flag byte 0x{b:X2}");
            return b == 1;
        }

        public int Enum() => I32();

        public int I32()
        {
            var s = Bytes(4);
            return s[0] | (s[1] << 8) | (s[2] << 16) | (s[3] << 24);
        }

        public uint U32() => (uint)I32();

        public double F64()
        {
            var s = Bytes(8);
            return BitConverter.Int64BitsToDouble((long)ReadU32(s.AsSpan(0, 4), Endianness.Little) |
                                                  ((long)ReadU32(s.AsSpan(4, 4), Endianness.Little) << 32));
        }

        public void Expect(int value, string what)
        {
            int read = I32();
            if (read != value) throw Fail($"{what}: expected {value}, found {read}");
        }

        /// <summary>Length-prefixed ISO-8859-15 text with a trailing NUL; a length of zero is an empty string.</summary>
        public string String()
        {
            int n = I32();
            if (n < 0) throw Fail($"string length {n}");
            if (n == 0) return "";
            if (n > Remaining) throw Fail($"string length {n}");
            byte[] bytes = Bytes(n);
            byte nul = U8();
            if (nul != 0) throw Fail("string is not NUL terminated");
            return Latin9(bytes);
        }
    }

    /// <summary>Collapses runs of spaces and drops the padding WinOLS leaves in folder titles ("ARKME: 5.20      Ansteuerung").</summary>
    private static string Clean(string s)
    {
        if (s.Length == 0) return s;
        var sb = new StringBuilder(s.Length);
        bool space = false;
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c)) { space = sb.Length > 0; continue; }
            if (space) sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// WinOLS writes the degree sign of units such as "°KW" as 0xDD, which no code page maps to a degree: in the real
    /// 8N0906018CB pack 50 units start that way ("°KW", "°C", "°CA"), and the same pack also spells the unit out as
    /// "Grad KW". Only a leading 0xDD is read that way, so a legitimate accented letter elsewhere is left alone.
    /// </summary>
    private static string Unit(string s) => s.Length > 0 && s[0] == '\u00DD' ? "\u00B0" + s[1..] : s;

    /// <summary>ISO-8859-15: Latin-1 with eight positions replaced (euro, S/Z caron, OE, Y diaeresis …).</summary>
    private static string Latin9(byte[] b)
    {
        var chars = new char[b.Length];
        for (int i = 0; i < b.Length; i++)
        {
            chars[i] = b[i] switch
            {
                0xA4 => '\u20AC', 0xA6 => '\u0160', 0xA8 => '\u0161', 0xB4 => '\u017D',
                0xB8 => '\u017E', 0xBC => '\u0152', 0xBD => '\u0153', 0xBE => '\u0178',
                _ => (char)b[i],
            };
        }
        return new string(chars);
    }
}
