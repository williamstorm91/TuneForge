using System.Globalization;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Import;

/// <summary>
/// Imports CHARACTERISTIC definitions (VALUE, CURVE, MAP, VAL_BLK) from ASAM MCD-2 MC (A2L) files.
/// Supported: RECORD_LAYOUT FNC_VALUES / AXIS_PTS_X|Y / NO_AXIS_PTS_X|Y (counts read from the image when one is given),
/// STATIC_RECORD_LAYOUT, COMPU_METHOD IDENTICAL / LINEAR / RAT_FUNC / TAB_INTP / TAB_NOINTP (COMPU_TAB) / TAB_VERB (raw),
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

        /// <summary>
        /// The binary the A2L describes. When given, axis point counts stored in the image (NO_AXIS_PTS_X/Y) are read,
        /// so maps get their actual size and the elements behind a short axis land at the right address.
        /// </summary>
        public BinaryImage? Image { get; set; }

        /// <summary>
        /// Which AXIS_DESCR of a MAP is the X (column) axis. ASAM says the first one, and that is what
        /// <see cref="AxisOrder.XFirst"/> does. Bosch's ME7 files list the row axis first, so <see cref="AxisOrder.Auto"/>
        /// measures the file's own data (with <see cref="Image"/>) and follows whichever reading puts the fast-varying
        /// cells inside a row. Without an image there is nothing to measure and the standard order is used.
        /// </summary>
        public AxisOrder AxisOrder { get; set; } = AxisOrder.Auto;
    }

    public enum AxisOrder
    {
        /// <summary>Decide from the data when an image is available, otherwise X first.</summary>
        Auto,
        /// <summary>First AXIS_DESCR is the X axis — the order the ASAM standard specifies.</summary>
        XFirst,
        /// <summary>First AXIS_DESCR is the Y (row) axis — the order Bosch's ME7 A2Ls are written in.</summary>
        YFirst,
    }

    private sealed record Layout(CellType FncType, bool ColumnMajor, CellType? AxisXType, CellType? AxisYType,
        List<(int Pos, string Kind, CellType Type)> Items, bool Static, string FncTypeName = "", bool FncTypeSupported = true);

    /// <summary>Supported = the conversion is represented exactly (otherwise raw values are shown).</summary>
    private sealed record Compu(Scaling Scaling, string Unit, bool Supported, string Kind = "");

    private sealed record AxisPts(long Address, string Layout, string Conversion, int MaxPoints);

    public static ImportResult Load(string path, Options? options = null) =>
        Parse(File.ReadAllText(path, Encoding.Latin1), options);

    public static ImportResult Parse(string text, Options? options = null)
    {
        options ??= new Options();
        var container = new TurnCounter();
        var result = ParseCore(text, options, options.AxisOrder == AxisOrder.YFirst ? AxisOrder.YFirst : AxisOrder.XFirst, container);
        if (options.AxisOrder == AxisOrder.Auto && container.Turned > 0)
            result.Warnings.Insert(0,
                $"{container.Turned} of {container.Turned + container.Kept} two-dimensional characteristics are stored " +
                "column-major (COLUMN_DIR); they are shown with the fast-varying axis horizontal, as the DAMOS and map " +
                "pack readers present the same maps.");
        return result;
    }

    private static ImportResult ParseCore(string text, Options options, AxisOrder order, TurnCounter container)
    {
        var result = new ImportResult();
        var root = Block.ParseAll(Tokenize(text));

        var all = root.Descendants().ToList();
        Endianness defaultEndian = Endianness.Big;
        foreach (var mc in all.Where(b => b.Keyword == "MOD_COMMON"))
            if (mc.FindValue("BYTE_ORDER") is { } bo) defaultEndian = ParseByteOrder(bo, Endianness.Big);

        var layouts = all.Where(b => b.Keyword == "RECORD_LAYOUT").GroupBy(b => b.Arg(0)).ToDictionary(g => g.Key, g => ParseLayout(g.First()));
        var tabs = all.Where(b => b.Keyword is "COMPU_TAB" or "COMPU_VTAB").GroupBy(b => b.Arg(0)).ToDictionary(g => g.Key, g => g.First());
        var compus = all.Where(b => b.Keyword == "COMPU_METHOD").GroupBy(b => b.Arg(0)).ToDictionary(g => g.Key, g => ParseCompu(g.First(), tabs));
        var axisPts = all.Where(b => b.Keyword == "AXIS_PTS").GroupBy(b => b.Arg(0)).ToDictionary(g => g.Key, g => new AxisPts(
            ParseLong(g.First().Arg(2)), g.First().Arg(4), g.First().Arg(6), (int)ParseLong(g.First().Arg(7))));
        var groups = new Dictionary<string, string>();
        // Folders come from GROUP (ASAM's own grouping) and from FUNCTION, which is what Bosch's generator writes:
        // an EDC17 file has 928 FUNCTION blocks and no GROUP at all, so trusting GROUP alone left every one of its
        // 26,000 characteristics unfolded. DEF_CHARACTERISTIC and REF_CHARACTERISTIC both list characteristic names;
        // the first block that mentions a characteristic names its folder.
        foreach (var grp in all.Where(b => b.Keyword is "GROUP" or "FUNCTION"))
            foreach (var refs in grp.Children.Where(c => c.Keyword is "REF_CHARACTERISTIC" or "DEF_CHARACTERISTIC"))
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
                if (!layout.FncTypeSupported)
                    throw new FormatException($"value type {layout.FncTypeName} (RECORD_LAYOUT {layoutName}) has no cell type in this engine");
                var compu = compus.GetValueOrDefault(conv) ?? new Compu(Scaling.Identity, "", true);
                if (!compu.Supported) result.Warnings.Add($"'{name}': COMPU_METHOD {conv} ({compu.Kind}) is not supported; raw values are shown.");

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

                // Which AXIS_DESCR holds the X axis. The standard says the first one; a file that lists its row axis
                // first (Bosch's ME7 A2Ls do, following DAMOS) can be told so explicitly.
                var axes = ch.Children.Where(c => c.Keyword == "AXIS_DESCR").ToList();
                bool rowAxisFirst = type == "MAP" && order == AxisOrder.YFirst;
                int xDesc = rowAxisFirst ? 1 : 0, yDesc = rowAxisFirst ? 0 : 1;

                int axX = 1, axY = 1;                       // points along the A2L's X and Y axis
                switch (type)
                {
                    case "VALUE":
                        break;
                    case "VAL_BLK":
                        var dims = (ch.FindArgs("MATRIX_DIM") ?? ch.FindArgs("NUMBER") ?? ["1"]).Select(a => (int)ParseLong(a)).Where(d => d > 0).ToList();
                        axX = dims.Count > 0 ? dims[0] : 1;
                        axY = dims.Count > 1 ? dims[1] : 1;
                        break;
                    case "CURVE":
                        if (axes.Count < 1) throw new FormatException("CURVE without an AXIS_DESCR");
                        axX = (int)ParseLong(axes[0].Arg(3));
                        break;
                    case "MAP":
                        if (axes.Count < 2) throw new FormatException("MAP without two AXIS_DESCR");
                        axX = (int)ParseLong(axes[xDesc].Arg(3));
                        axY = (int)ParseLong(axes[yDesc].Arg(3));
                        break;
                    default:
                        result.Warnings.Add($"'{name}': type {type} not supported, skipped.");
                        continue;
                }

                int baseAddr = checked((int)(address - offset));
                int maxX = axX, maxY = axY;

                // Actual axis sizes stored in the image (NO_AXIS_PTS_X/Y). Their own offsets never depend on the sizes
                // as long as the counts come first, which is how ECUs lay them out; iterate once to be safe.
                if (options.Image is { } img && type is "CURVE" or "MAP")
                {
                    for (int pass = 0; pass < 2; pass++)
                    {
                        var o = RecordOffsets(layout, layout.Static ? maxX : axX, layout.Static ? maxY : axY);
                        if (ReadCount(img, layout, "NO_AXIS_PTS_X", baseAddr + o.GetValueOrDefault("NO_AXIS_PTS_X"), map.Endianness, maxX) is int nx)
                            axX = nx;
                        if (type == "MAP" && ReadCount(img, layout, "NO_AXIS_PTS_Y", baseAddr + o.GetValueOrDefault("NO_AXIS_PTS_Y"), map.Endianness, maxY) is int ny)
                            axY = ny;
                    }
                    if (layout.Static && axY > 1 && axX > 1 && (axX != maxX || axY != maxY))
                        result.Warnings.Add($"'{name}': static record layout with {axX}x{axY} of {maxX}x{maxY} used; values beyond the first row may be misplaced.");
                }

                // Element offsets inside the record (counts, inline axis points, values) in RECORD_LAYOUT position order.
                var offsets = RecordOffsets(layout, layout.Static ? maxX : axX, layout.Static ? maxY : axY);
                map.Address = baseAddr + offsets.GetValueOrDefault("FNC_VALUES");
                var axisX = axes.Count > 0
                    ? ReadAxis(axes[xDesc], layout.AxisXType, baseAddr + offsets.GetValueOrDefault("AXIS_PTS_X"),
                        map.Endianness, compus, axisPts, layouts, offset, result, name)
                    : null;
                var axisY = type == "MAP" && axes.Count > 1
                    ? ReadAxis(axes[yDesc], layout.AxisYType, baseAddr + offsets.GetValueOrDefault("AXIS_PTS_Y"),
                        map.Endianness, compus, axisPts, layouts, offset, result, name)
                    : null;

                // Present every map the same way round: rows are the slow axis, columns the fast one. A column-major
                // record has its Y index varying fastest, so it is shown turned - which is how the DAMOS and map pack
                // readers already present the identical map, and what makes two sources of one ECU line up.
                bool turn = options.AxisOrder == AxisOrder.Auto && layout.ColumnMajor && axX > 1 && axY > 1;
                if (turn)
                {
                    map.Columns = axY;
                    map.Rows = axX;
                    map.ColumnMajor = false;
                    map.XAxis = axisY ?? new AxisDefinition();
                    if (axisX != null) map.YAxis = axisX;
                    container.Turned++;
                }
                else
                {
                    map.Columns = axX;
                    map.Rows = axY;
                    if (axisX != null) map.XAxis = axisX;
                    if (axisY != null) map.YAxis = axisY;
                    if (axX > 1 && axY > 1) container.Kept++;
                }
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

    /// <summary>Counts how many two-dimensional maps were turned, for the one warning that explains it.</summary>
    private sealed class TurnCounter
    {
        public int Turned;
        public int Kept;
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

    /// <summary>Reads an axis point count stored in the image; null if the layout has none or the value is implausible.</summary>
    private static int? ReadCount(BinaryImage img, Layout layout, string kind, int address, Endianness endian, int max)
    {
        var item = layout.Items.FirstOrDefault(i => i.Kind == kind);
        if (item.Kind == null || address < 0 || address + item.Type.Size() > img.Length) return null;
        double n = img.ReadRaw(address, item.Type, endian);
        return n >= 1 && n <= max && n == Math.Floor(n) ? (int)n : null;
    }

    private static AxisDefinition ReadAxis(Block ad, CellType? layoutAxisType, int inlineAddress, Endianness endian,
        Dictionary<string, Compu> compus, Dictionary<string, AxisPts> axisPts, Dictionary<string, Layout> layouts, long offset,
        ImportResult result, string owner)
    {
        string attr = ad.Arg(0);
        var compu = compus.GetValueOrDefault(ad.Arg(2)) ?? new Compu(Scaling.Identity, "", true);
        if (!compu.Supported) result.Warnings.Add($"'{owner}': axis COMPU_METHOD {ad.Arg(2)} ({compu.Kind}) is not supported; raw values are shown.");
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
        CellType fnc = CellType.UInt16; bool colMajor = false; CellType? ax = null, ay = null; bool isStatic = false;
        string fncName = ""; bool fncSupported = true;
        foreach (var line in b.Lines)
        {
            if (line[0] == "STATIC_RECORD_LAYOUT") isStatic = true;
            if (line.Length < 3) continue;
            string kw = line[0];
            if (kw is "FNC_VALUES" or "AXIS_PTS_X" or "AXIS_PTS_Y" or "NO_AXIS_PTS_X" or "NO_AXIS_PTS_Y")
            {
                CellType? parsed = ParseDataType(line[2]);
                CellType t = parsed ?? fnc;
                items.Add(((int)ParseLong(line[1]), kw, t));
                if (kw == "FNC_VALUES")
                {
                    colMajor = line.Length > 3 && line[3] == "COLUMN_DIR";
                    fncName = line[2];
                    if (parsed is { } supported) fnc = supported;
                    else fncSupported = false;
                }
                else if (kw == "AXIS_PTS_X") ax = parsed;
                else if (kw == "AXIS_PTS_Y") ay = parsed;
            }
        }
        return new Layout(fnc, colMajor, ax, ay, items, isStatic, fncName, fncSupported);
    }

    private static Compu ParseCompu(Block b, Dictionary<string, Block> tabs)
    {
        string kind = b.Arg(2), unit = b.Arg(4);
        switch (kind)
        {
            case "IDENTICAL":
                return new Compu(Scaling.Identity, unit, true, kind);
            case "LINEAR":
                if (b.FindArgs("COEFFS_LINEAR") is { Length: >= 2 } l)
                    return new Compu(new Scaling(ParseDouble(l[0]), ParseDouble(l[1])), unit, true, kind);
                break;
            case "RAT_FUNC":
                if (b.FindArgs("COEFFS") is { Length: >= 6 } c)
                {
                    // internal = (a·p² + b·p + c) / (d·p² + e·p + f); linear when a = d = e = 0 and f != 0.
                    double a = ParseDouble(c[0]), bb = ParseDouble(c[1]), cc = ParseDouble(c[2]);
                    double d = ParseDouble(c[3]), e = ParseDouble(c[4]), f = ParseDouble(c[5]);
                    if (a == 0 && d == 0 && e == 0 && bb != 0 && f != 0)
                        return new Compu(new Scaling(f / bb, -cc / bb), unit, true, kind);
                    if (a != 0 || bb != 0 || d != 0 || e != 0)
                        return new Compu(Scaling.Identity with { Rational = [a, bb, cc, d, e, f] }, unit, true, kind);
                }
                break;
            case "TAB_INTP":
            case "TAB_NOINTP":
                if (b.FindValue("COMPU_TAB_REF") is { } tabName && tabs.TryGetValue(tabName, out var tab) && ParsePairs(tab) is { Count: > 0 } pairs)
                {
                    pairs.Sort((x, y) => x.In.CompareTo(y.In));
                    return new Compu(Scaling.Identity with
                    {
                        TableRaw = [.. pairs.Select(p => p.In)],
                        TablePhysical = [.. pairs.Select(p => p.Out)],
                        TableInterpolate = kind == "TAB_INTP",
                    }, unit, true, kind);
                }
                break;
            case "TAB_VERB":
                // Verbal tables (e.g. 0 = "off", 1 = "on"): the numbers stay raw, the texts are shown next to them.
                if (b.FindValue("COMPU_TAB_REF") is { } vName && tabs.TryGetValue(vName, out var vtab))
                    return new Compu(Scaling.Identity with { Labels = ParseLabels(vtab) }, unit, true, kind);
                return new Compu(Scaling.Identity, unit, true, kind);
            case "FORM":
                if (b.Children.FirstOrDefault(c => c.Keyword == "FORMULA") is { } form && form.Arg(0) is { Length: > 0 } fx
                    && Formula.TryValidate(fx, out _))
                {
                    string? inv = form.FindValue("FORMULA_INV");
                    if (inv != null && !Formula.TryValidate(inv, out _)) inv = null;
                    return new Compu(Scaling.Identity with { Formula = fx, FormulaInverse = inv }, unit, true, kind);
                }
                break;
        }
        return new Compu(Scaling.Identity, unit, false, kind);
    }

    /// <summary>(value, "text") pairs of a COMPU_VTAB.</summary>
    private static List<ValueLabel> ParseLabels(Block tab)
    {
        var list = new List<ValueLabel>();
        var t = tab.Tail.ToList();
        for (int i = 0; i + 1 < t.Count; i += 2)
        {
            if (!double.TryParse(t[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) break;
            list.Add(new ValueLabel(v, t[i + 1]));
        }
        return list;
    }

    /// <summary>Numeric (in, out) pairs of a COMPU_TAB, which follow its four positional parameters.</summary>
    private static List<(double In, double Out)> ParsePairs(Block tab)
    {
        var list = new List<(double, double)>();
        var nums = tab.Tail.TakeWhile(t => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _) || t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)).ToList();
        for (int i = 0; i + 1 < nums.Count; i += 2) list.Add((ParseDouble(nums[i]), ParseDouble(nums[i + 1])));
        return list;
    }

    /// <summary>
    /// Cell type of an A2L data type. Null when the type has no cell type in this engine: 64-bit values
    /// (FLOAT64_IEEE, A_UINT64, A_INT64) and anything unknown. A characteristic with such a value type is skipped with a
    /// warning - it used to abort the whole file, which lost the other twenty thousand definitions in it.
    /// </summary>
    private static CellType? ParseDataType(string t) => t switch
    {
        "UBYTE" => CellType.UInt8,
        "SBYTE" => CellType.Int8,
        "UWORD" => CellType.UInt16,
        "SWORD" => CellType.Int16,
        "ULONG" => CellType.UInt32,
        "SLONG" => CellType.Int32,
        "FLOAT32_IEEE" => CellType.Float32,
        _ => null,
    };

    private static Endianness ParseByteOrder(string v, Endianness fallback) => v switch
    {
        "MSB_FIRST" or "BIG_ENDIAN" => Endianness.Big,
        "MSB_LAST" or "LITTLE_ENDIAN" => Endianness.Little,
        _ => fallback,
    };

    /// <summary>
    /// ECU addresses are rebased to offsets. With an image the base is the power-of-two block the lowest address falls
    /// in, so the addresses land inside the file; without one the lowest address becomes zero, because a definition set
    /// converted with no ROM is addressed relative to its own start. Either way the arithmetic is 64-bit: a TriCore A2L
    /// addresses 0x80000000 and up, which does not fit in an int.
    /// </summary>
    private static long DetectOffset(IEnumerable<long> addresses, int imageLength)
    {
        var list = addresses.ToList();
        if (list.Count == 0) return 0;
        if (imageLength <= 0) return list.Min() & ~0xFFFFL;
        if (list.Max() < imageLength) return 0;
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

        /// <summary>Tokens after the positional parameters (string literals unmarked).</summary>
        public IEnumerable<string> Tail => _raw.Skip(Args.Count).Select(Clean);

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
        // A name list has no upper bound: DEF_CHARACTERISTIC was missing from this table, so the 5,000 characteristic
        // names a Bosch ME7.5 file lists under its functions were read as keyword-led lines and thrown away, which is
        // why folders only ever covered 3% of an A2L instead of all of it.
        private static readonly Dictionary<string, int> PositionalCount = new()
        {
            ["CHARACTERISTIC"] = 9,
            ["AXIS_DESCR"] = 6,
            ["AXIS_PTS"] = 10,
            ["COMPU_METHOD"] = 5,
            ["COMPU_TAB"] = 4,
            ["COMPU_VTAB"] = 4,
            ["FORMULA"] = 1,
            ["RECORD_LAYOUT"] = 1,
            ["GROUP"] = 2,
            ["MOD_COMMON"] = 1,
            ["MODULE"] = 2,
            ["PROJECT"] = 2,
            ["MEASUREMENT"] = 8,
            ["FUNCTION"] = 2,
            ["REF_CHARACTERISTIC"] = int.MaxValue,
            ["DEF_CHARACTERISTIC"] = int.MaxValue,
            ["REF_MEASUREMENT"] = int.MaxValue,
            ["DEF_MEASUREMENT"] = int.MaxValue,
            ["IN_MEASUREMENT"] = int.MaxValue,
            ["OUT_MEASUREMENT"] = int.MaxValue,
            ["LOC_MEASUREMENT"] = int.MaxValue,
            ["SUB_FUNCTION"] = int.MaxValue,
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
