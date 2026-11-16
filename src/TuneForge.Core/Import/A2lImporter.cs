using System.Globalization;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Import;

/// <summary>
/// Imports CHARACTERISTIC definitions (VALUE, CURVE, MAP, VAL_BLK) from ASAM MCD-2 MC (A2L) files.
/// Supported: RECORD_LAYOUT FNC_VALUES / AXIS_PTS_X|Y, COMPU_METHOD IDENTICAL / LINEAR / RAT_FUNC (linear subset),
/// AXIS_DESCR STD_AXIS / COM_AXIS (via AXIS_PTS) / FIX_AXIS (PAR, PAR_DIST, PAR_LIST), BYTE_ORDER.
/// </summary>
public static class A2lImporter
{
    public sealed class Options
    {
        /// <summary>Subtracted from every A2L address. Null = detect from the address range and image size.</summary>
        public long? AddressOffset { get; set; }

        /// <summary>Image length, used for automatic address offset detection.</summary>
        public int ImageLength { get; set; }
    }

    private sealed record Layout(CellType FncType, bool ColumnMajor, CellType? AxisXType, CellType? AxisYType,
        List<(int Pos, string Kind, CellType Type)> Items);

    private sealed record Compu(Scaling Scaling, string Unit, bool Linear);

    private sealed record AxisPts(long Address, string Layout, string Conversion, int MaxPoints);

    public static ImportResult Load(string path, Options? options = null) =>
        Parse(File.ReadAllText(path, Encoding.Latin1), options);

    public static ImportResult Parse(string text, Options? options = null)
    {
        options ??= new Options();
        var result = new ImportResult();
        var root = Block.ParseAll(Tokenize(text));

        var all = root.Descendants().ToList();
        Endianness defaultEndian = Endianness.Big;
        foreach (var mc in all.Where(b => b.Keyword == "MOD_COMMON"))
            if (mc.FindValue("BYTE_ORDER") is { } bo) defaultEndian = ParseByteOrder(bo, Endianness.Big);

        var layouts = all.Where(b => b.Keyword == "RECORD_LAYOUT").GroupBy(b => b.Arg(0)).ToDictionary(g => g.Key, g => ParseLayout(g.First()));
        var compus = all.Where(b => b.Keyword == "COMPU_METHOD").GroupBy(b => b.Arg(0)).ToDictionary(g => g.Key, g => ParseCompu(g.First()));
        var axisPts = all.Where(b => b.Keyword == "AXIS_PTS").GroupBy(b => b.Arg(0)).ToDictionary(g => g.Key, g => new AxisPts(
            ParseLong(g.First().Arg(2)), g.First().Arg(4), g.First().Arg(6), (int)ParseLong(g.First().Arg(7))));
        var groups = new Dictionary<string, string>();
        foreach (var grp in all.Where(b => b.Keyword == "GROUP"))
            foreach (var refs in grp.Children.Where(c => c.Keyword == "REF_CHARACTERISTIC"))
                foreach (var name in refs.Args) groups.TryAdd(name, grp.Arg(0));

        var characteristics = all.Where(b => b.Keyword == "CHARACTERISTIC").ToList();

        long offset = options.AddressOffset ?? DetectOffset(characteristics.Select(c => ParseLong(c.Arg(3))), options.ImageLength);

        foreach (var ch in characteristics)
        {
            string name = ch.Arg(0);
            try
            {
                string type = ch.Arg(2);
                long address = ParseLong(ch.Arg(3));
                string layoutName = ch.Arg(4), conv = ch.Arg(6);
                if (!layouts.TryGetValue(layoutName, out var layout)) throw new FormatException($"unknown RECORD_LAYOUT {layoutName}");
                var compu = compus.GetValueOrDefault(conv) ?? new Compu(Scaling.Identity, "", true);
                if (!compu.Linear) result.Warnings.Add($"'{name}': non-linear COMPU_METHOD {conv} imported as raw values.");

                var map = new MapDefinition
                {
                    Name = name,
                    Description = ch.Arg(1),
                    Folder = groups.GetValueOrDefault(name, ""),
                    CellType = layout.FncType,
                    ColumnMajor = layout.ColumnMajor,
                    Endianness = ch.FindValue("BYTE_ORDER") is { } bo ? ParseByteOrder(bo, defaultEndian) : defaultEndian,
                    Scaling = compu.Scaling,
                    Unit = compu.Unit,
                    Min = ParseDoubleOrNull(ch.Arg(7)),
                    Max = ParseDoubleOrNull(ch.Arg(8)),
                };

                var axes = ch.Children.Where(c => c.Keyword == "AXIS_DESCR").ToList();
                switch (type)
                {
                    case "VALUE":
                        break;
                    case "VAL_BLK":
                        var dims = (ch.FindArgs("MATRIX_DIM") ?? ch.FindArgs("NUMBER") ?? ["1"]).Select(a => (int)ParseLong(a)).Where(d => d > 0).ToList();
                        map.Columns = dims.Count > 0 ? dims[0] : 1;
                        map.Rows = dims.Count > 1 ? dims[1] : 1;
                        break;
                    case "CURVE":
                    case "MAP":
                        if (axes.Count < (type == "MAP" ? 2 : 1)) throw new FormatException($"{type} without enough AXIS_DESCR");
                        map.Columns = (int)ParseLong(axes[0].Arg(3));
                        if (type == "MAP") map.Rows = (int)ParseLong(axes[1].Arg(3));
                        break;
                    default:
                        result.Warnings.Add($"'{name}': type {type} not supported, skipped.");
                        continue;
                }

                // Element offsets inside the record (counts, inline axis points, values) in RECORD_LAYOUT position order.
                var offsets = RecordOffsets(layout, map.Columns, map.Rows);
                int baseAddr = checked((int)(address - offset));
                map.Address = baseAddr + offsets.GetValueOrDefault("FNC_VALUES");
                if (axes.Count > 0)
                    map.XAxis = ReadAxis(axes[0], layout.AxisXType, baseAddr + offsets.GetValueOrDefault("AXIS_PTS_X"), map.Endianness, compus, axisPts, layouts, offset);
                if (axes.Count > 1 && type == "MAP")
                    map.YAxis = ReadAxis(axes[1], layout.AxisYType, baseAddr + offsets.GetValueOrDefault("AXIS_PTS_Y"), map.Endianness, compus, axisPts, layouts, offset);
                if (options.ImageLength > 0 && map.EndAddress > options.ImageLength)
                    result.Warnings.Add($"'{name}' (0x{map.Address:X}) lies outside the image.");
                result.Maps.Add(map);
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentOutOfRangeException)
            {
                result.Warnings.Add($"'{name}' skipped: {ex.Message}");
            }
        }
        if (offset != 0) result.Warnings.Insert(0, $"A2L addresses rebased by -0x{offset:X}.");
        return result;
    }

    /// <summary>Byte offset of each record element (FNC_VALUES, AXIS_PTS_X …), laid out in position order.</summary>
    private static Dictionary<string, int> RecordOffsets(Layout layout, int columns, int rows)
    {
        var result = new Dictionary<string, int>();
        int off = 0;
        foreach (var item in layout.Items.OrderBy(i => i.Pos))
        {
            result[item.Kind] = off;
            int count = item.Kind switch
            {
                "AXIS_PTS_X" => columns,
                "AXIS_PTS_Y" => rows,
                "FNC_VALUES" => columns * rows,
                _ => 1,
            };
            off += count * item.Type.Size();
        }
        return result;
    }

    private static AxisDefinition ReadAxis(Block ad, CellType? layoutAxisType, int inlineAddress, Endianness endian,
        Dictionary<string, Compu> compus, Dictionary<string, AxisPts> axisPts, Dictionary<string, Layout> layouts, long offset)
    {
        string attr = ad.Arg(0);
        var compu = compus.GetValueOrDefault(ad.Arg(2)) ?? new Compu(Scaling.Identity, "", true);
        var axis = new AxisDefinition { Name = ad.Arg(1), Unit = compu.Unit, Scaling = compu.Scaling, Endianness = endian };

        switch (attr)
        {
            case "COM_AXIS":
                string? refName = ad.FindValue("AXIS_PTS_REF");
                if (refName != null && axisPts.TryGetValue(refName, out var ap) && layouts.TryGetValue(ap.Layout, out var apLayout))
                {
                    var apCompu = compus.GetValueOrDefault(ap.Conversion) ?? compu;
                    axis.Source = AxisSource.Image;
                    axis.CellType = apLayout.AxisXType ?? CellType.UInt16;
                    int countBytes = apLayout.Items.Where(i => i.Kind.StartsWith("NO_AXIS_PTS")).Sum(i => i.Type.Size());
                    axis.Address = checked((int)(ap.Address - offset + countBytes));
                    axis.Scaling = apCompu.Scaling;
                    axis.Unit = apCompu.Unit;
                    axis.Name = refName;
                }
                break;
            case "STD_AXIS":
                axis.Source = AxisSource.Image;
                axis.CellType = layoutAxisType ?? CellType.UInt16;
                axis.Address = inlineAddress;
                break;
            case "FIX_AXIS":
                axis.Source = AxisSource.Fixed;
                if (ad.FindArgs("FIX_AXIS_PAR") is { Length: >= 3 } par)
                {
                    double o = ParseDouble(par[0]); int shift = (int)ParseLong(par[1]); int n = (int)ParseLong(par[2]);
                    axis.FixedValues = Enumerable.Range(0, n).Select(i => o + i * Math.Pow(2, shift)).ToList();
                }
                else if (ad.FindArgs("FIX_AXIS_PAR_DIST") is { Length: >= 3 } dist)
                {
                    double o = ParseDouble(dist[0]), d = ParseDouble(dist[1]); int n = (int)ParseLong(dist[2]);
                    axis.FixedValues = Enumerable.Range(0, n).Select(i => o + i * d).ToList();
                }
                else if (ad.Children.FirstOrDefault(c => c.Keyword == "FIX_AXIS_PAR_LIST") is { } list)
                {
                    axis.FixedValues = list.Args.Select(ParseDouble).ToList();
                }
                break;
        }
        return axis;
    }

    private static Layout ParseLayout(Block b)
    {
        var items = new List<(int, string, CellType)>();
        CellType fnc = CellType.UInt16; bool colMajor = false; CellType? ax = null, ay = null;
        foreach (var line in b.Lines)
        {
            if (line.Length < 3) continue;
            string kw = line[0];
            if (kw is "FNC_VALUES" or "AXIS_PTS_X" or "AXIS_PTS_Y" or "NO_AXIS_PTS_X" or "NO_AXIS_PTS_Y")
            {
                var t = ParseDataType(line[2]);
                items.Add(((int)ParseLong(line[1]), kw, t));
                if (kw == "FNC_VALUES") { fnc = t; colMajor = line.Length > 3 && line[3] == "COLUMN_DIR"; }
                else if (kw == "AXIS_PTS_X") ax = t;
                else if (kw == "AXIS_PTS_Y") ay = t;
            }
        }
        return new Layout(fnc, colMajor, ax, ay, items);
    }

    private static Compu ParseCompu(Block b)
    {
        string kind = b.Arg(2), unit = b.Arg(4);
        switch (kind)
        {
            case "IDENTICAL":
                return new Compu(Scaling.Identity, unit, true);
            case "LINEAR":
                if (b.FindArgs("COEFFS_LINEAR") is { Length: >= 2 } l)
                    return new Compu(new Scaling(ParseDouble(l[0]), ParseDouble(l[1])), unit, true);
                break;
            case "RAT_FUNC":
                if (b.FindArgs("COEFFS") is { Length: >= 6 } c)
                {
                    // internal = (a·p² + b·p + c) / (d·p² + e·p + f); linear when a = d = e = 0.
                    double a = ParseDouble(c[0]), bb = ParseDouble(c[1]), cc = ParseDouble(c[2]);
                    double d = ParseDouble(c[3]), e = ParseDouble(c[4]), f = ParseDouble(c[5]);
                    if (a == 0 && d == 0 && e == 0 && bb != 0)
                        return new Compu(new Scaling(f / bb, -cc / bb), unit, true);
                }
                break;
        }
        return new Compu(Scaling.Identity, unit, false);
    }

    private static CellType ParseDataType(string t) => t switch
    {
        "UBYTE" => CellType.UInt8,
        "SBYTE" => CellType.Int8,
        "UWORD" => CellType.UInt16,
        "SWORD" => CellType.Int16,
        "ULONG" => CellType.UInt32,
        "SLONG" => CellType.Int32,
        "FLOAT32_IEEE" => CellType.Float32,
        _ => throw new FormatException($"data type {t} not supported"),
    };

    private static Endianness ParseByteOrder(string v, Endianness fallback) => v switch
    {
        "MSB_FIRST" or "BIG_ENDIAN" => Endianness.Big,
        "MSB_LAST" or "LITTLE_ENDIAN" => Endianness.Little,
        _ => fallback,
    };

    /// <summary>ECU addresses (e.g. 0x80000000) are rebased so the lowest one falls inside the image.</summary>
    private static long DetectOffset(IEnumerable<long> addresses, int imageLength)
    {
        var list = addresses.ToList();
        if (list.Count == 0 || imageLength <= 0 || list.Max() < imageLength) return 0;
        long pow2 = 1;
        while (pow2 < imageLength) pow2 <<= 1;
        return list.Min() & ~(pow2 - 1);
    }

    private static long ParseLong(string s) => s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        ? long.Parse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
        : (long)double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static double ParseDouble(string s) => s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        ? ParseLong(s)
        : double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static double? ParseDoubleOrNull(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;

    // ---------- tokenizer / block parser ----------

    internal static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        int i = 0, n = text.Length;
        while (i < n)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < n && text[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? n : end + 2;
                continue;
            }
            if (c == '/' && i + 1 < n && text[i + 1] == '/')
            {
                while (i < n && text[i] != '\n') i++;
                continue;
            }
            if (c == '"')
            {
                var sb = new StringBuilder();
                i++;
                while (i < n)
                {
                    if (text[i] == '\\' && i + 1 < n) { sb.Append(text[i + 1]); i += 2; continue; }
                    if (text[i] == '"')
                    {
                        if (i + 1 < n && text[i + 1] == '"') { sb.Append('"'); i += 2; continue; }
                        break;
                    }
                    sb.Append(text[i++]);
                }
                i++;
                tokens.Add("\u0001" + sb); // mark as string literal so it is never taken for a keyword
                continue;
            }
            int s = i;
            while (i < n && !char.IsWhiteSpace(text[i]) && text[i] != '"') i++;
            tokens.Add(text[s..i]);
        }
        return tokens;
    }

    private sealed class Block
    {
        public string Keyword = "";
        public List<string> Args = [];          // tokens before the first nested keyword line
        public List<string[]> Lines = [];       // all keyword-led lines (rough split by known keyword starts)
        public List<Block> Children = [];
        private List<string> _raw = [];

        public string Arg(int i) => i < Args.Count ? Clean(Args[i]) : "";

        private static string Clean(string t) => t.Length > 0 && t[0] == '\u0001' ? t[1..] : t;

        public IEnumerable<Block> Descendants()
        {
            foreach (var c in Children)
            {
                yield return c;
                foreach (var d in c.Descendants()) yield return d;
            }
        }

        /// <summary>Value following a keyword inside this block's own token stream (not in children).</summary>
        public string? FindValue(string keyword) => FindArgs(keyword) is { Length: > 0 } a ? a[0] : null;

        public string[]? FindArgs(string keyword)
        {
            for (int i = 0; i < _raw.Count; i++)
            {
                if (_raw[i] != keyword) continue;
                // The first parameter is taken unconditionally (it may be an upper-case identifier such as AX_RPM).
                var list = new List<string>();
                for (int j = i + 1; j < _raw.Count && (j == i + 1 || !IsKeyword(_raw[j])); j++) list.Add(Clean(_raw[j]));
                return [.. list];
            }
            return null;
        }

        private static bool IsKeyword(string t) =>
            t.Length > 1 && t[0] != '\u0001' && char.IsUpper(t[0]) && t.All(ch => char.IsUpper(ch) || char.IsDigit(ch) || ch == '_')
            && !t.StartsWith("0X", StringComparison.Ordinal);

        public static Block ParseAll(List<string> tokens)
        {
            var root = new Block { Keyword = "ROOT" };
            var stack = new Stack<Block>();
            stack.Push(root);
            for (int i = 0; i < tokens.Count; i++)
            {
                string t = tokens[i];
                if (t == "/begin" && i + 1 < tokens.Count)
                {
                    var b = new Block { Keyword = tokens[++i] };
                    stack.Peek().Children.Add(b);
                    stack.Push(b);
                }
                else if (t == "/end")
                {
                    i++; // keyword after /end
                    if (stack.Count > 1) stack.Pop().Finish();
                }
                else
                {
                    stack.Peek()._raw.Add(t);
                }
            }
            while (stack.Count > 1) stack.Pop().Finish();
            return root;
        }

        // Number of positional parameters per block keyword (ASAM MCD-2 MC 1.7). Unknown blocks: none.
        private static readonly Dictionary<string, int> PositionalCount = new()
        {
            ["CHARACTERISTIC"] = 9,
            ["AXIS_DESCR"] = 6,
            ["AXIS_PTS"] = 10,
            ["COMPU_METHOD"] = 5,
            ["COMPU_TAB"] = 4,
            ["RECORD_LAYOUT"] = 1,
            ["GROUP"] = 2,
            ["MOD_COMMON"] = 1,
            ["MODULE"] = 2,
            ["PROJECT"] = 2,
            ["MEASUREMENT"] = 8,
            ["FUNCTION"] = 2,
            ["REF_CHARACTERISTIC"] = int.MaxValue,
            ["SUB_GROUP"] = int.MaxValue,
            ["FIX_AXIS_PAR_LIST"] = int.MaxValue,
        };

        private void Finish()
        {
            int k = Math.Min(_raw.Count, PositionalCount.GetValueOrDefault(Keyword, 0));
            Args = _raw.Take(k).ToList();
            List<string>? cur = null;
            for (int i = k; i < _raw.Count; i++)
            {
                if (IsKeyword(_raw[i]) && !IsDataTypeOrOption(_raw[i]))
                {
                    if (cur != null) Lines.Add([.. cur]);
                    cur = [_raw[i]];
                }
                else cur?.Add(Clean(_raw[i]));
            }
            if (cur != null) Lines.Add([.. cur]);
        }

        private static bool IsDataTypeOrOption(string t) => t is "UBYTE" or "SBYTE" or "UWORD" or "SWORD" or "ULONG" or "SLONG"
            or "FLOAT32_IEEE" or "FLOAT64_IEEE" or "A_UINT64" or "A_INT64" or "ROW_DIR" or "COLUMN_DIR" or "DIRECT"
            or "INDEX_INCR" or "INDEX_DECR" or "PBYTE" or "PWORD" or "PLONG" or "MSB_FIRST" or "MSB_LAST"
            or "BIG_ENDIAN" or "LITTLE_ENDIAN" or "ALTERNATE_CURVES" or "ALTERNATE_WITH_X" or "ALTERNATE_WITH_Y"
            or "NO_INPUT_QUANTITY" or "NO_COMPU_METHOD";
    }
}
