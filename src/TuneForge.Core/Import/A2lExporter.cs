using System.Globalization;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Import;

/// <summary>
/// Writes ASAM MCD-2 MC (A2L) for TuneForge definitions. A2L is the format every calibration tool reads, so an export
/// makes a definition set usable outside TuneForge even where nobody has a map pack.
///
/// The writer emits the subset <see cref="A2lImporter"/> reads: RECORD_LAYOUT with FNC_VALUES (and AXIS_PTS_X/Y for axes
/// stored in the image), COMPU_METHOD IDENTICAL or LINEAR with COEFFS_LINEAR, COMPU_VTAB for labelled values,
/// CHARACTERISTIC of type VALUE / CURVE / MAP, and AXIS_PTS for axes that live in the binary. A test writes an A2L, reads
/// it back with the importer and compares every definition, which is the only check available without a third-party tool.
/// </summary>
public static class A2lExporter
{
    public sealed class Options
    {
        public string Project { get; set; } = "TuneForge";
        public string Module { get; set; } = "ECU";
        public string Ecu { get; set; } = "";
        public string Description { get; set; } = "Exported by TuneForge";
        public string Header { get; set; } = "1.61";
    }

    public static void Save(string path, IEnumerable<MapDefinition> maps, Options? options = null) =>
        File.WriteAllText(path, Format(maps, options), Encoding.Latin1);

    public static string Format(IEnumerable<MapDefinition> maps, Options? options = null)
    {
        options ??= new Options();
        var list = maps.OrderBy(m => m.Address).ToList();
        var sb = new StringBuilder();
        void W(string line) => sb.Append(line).Append("\r\n");

        W("ASAP2_VERSION 1 61");
        W("/* ------------------------------------------------------------------ */");
        W("/* " + options.Description);
        W("/* Written by TuneForge. Non-linear scalings are written as raw values. */");
        W("/* ------------------------------------------------------------------ */");
        W("/begin PROJECT " + Token(options.Project) + " \"\"");
        W("  /begin HEADER \"\"");
        W("    VERSION \"" + options.Header + "\"");
        W("    PROJECT_NO " + Token(options.Project));
        W("  /end HEADER");
        W("  /begin MODULE " + Token(options.Module) + " \"\"");
        W("    /begin MOD_COMMON \"\"");
        W("      BYTE_ORDER MSB_FIRST");
        W("    /end MOD_COMMON");
        if (options.Ecu.Length > 0 || options.Description.Length > 0)
        {
            W("    /begin MOD_PAR \"\"");
            if (options.Ecu.Length > 0) W("      ECU \"" + Escape(options.Ecu) + "\"");
            W("      EPK \"" + Escape(options.Description) + "\"");
            W("    /end MOD_PAR");
        }

        // ---- layouts: one per cell type, byte order and data organisation actually used
        var layouts = new Dictionary<(CellType, Endianness, bool), string>();
        foreach (var map in list)
        {
            var key = (map.CellType, map.Endianness, map.ColumnMajor);
            if (layouts.ContainsKey(key)) continue;
            string name = $"RL_{map.CellType}_{(map.Endianness == Endianness.Big ? "HiLo" : "LoHi")}{(map.ColumnMajor ? "_Inv" : "")}";
            layouts[key] = name;
            W("    /begin RECORD_LAYOUT " + name);
            W("      FNC_VALUES 1 " + DataType(map.CellType) + " " + (map.ColumnMajor ? "COLUMN_DIR" : "ROW_DIR") + " DIRECT");
            W("    /end RECORD_LAYOUT");
        }

        // ---- conversions: IDENTICAL, or LINEAR for factor/offset
        var conversions = new Dictionary<(double, double, string), string>();
        string Conversion(Scaling scaling, string unit)
        {
            var key = (scaling.Factor, scaling.Offset, unit);
            if (conversions.TryGetValue(key, out var existing)) return existing;
            string name = conversions.Count == 0 && scaling is { Factor: 1, Offset: 0 }
                ? "CM_IDENT"
                : $"CM_{conversions.Count + 1}";
            conversions[key] = name;
            if (scaling is { Factor: 1, Offset: 0 })
            {
                W("    /begin COMPU_METHOD " + name + " \"\" IDENTICAL \"%8.3\" \"" + Escape(unit) + "\"");
                W("    /end COMPU_METHOD");
            }
            else
            {
                // A2L's LINEAR: physical = a·raw + b, which is exactly factor/offset
                W("    /begin COMPU_METHOD " + name + " \"\" LINEAR \"%8.3\" \"" + Escape(unit) + "\"");
                W($"      COEFFS_LINEAR {Number(scaling.Factor)} {Number(scaling.Offset)}");
                W("    /end COMPU_METHOD");
            }
            return name;
        }

        // ---- axes stored in the image are AXIS_PTS blocks shared by the maps that use them
        var axisPoints = new Dictionary<(int, CellType, Endianness), string>();
        string? AxisPoints(AxisDefinition axis)
        {
            if (axis.Source != AxisSource.Image || axis.Address <= 0) return null;
            var key = (axis.Address, axis.CellType, axis.Endianness);
            if (axisPoints.TryGetValue(key, out var existing)) return existing;
            // The importer names an axis after the AXIS_PTS block it refers to, as Bosch's files do, so the block is
            // named after the axis it holds: a round trip then keeps "nmot" instead of replacing it with a generated id.
            string name = Token(axis.Name.Length > 0 ? axis.Name : $"AXP_{axisPoints.Count + 1}");
            if (axisPoints.ContainsValue(name))
            {
                int suffix = 2;
                while (axisPoints.ContainsValue(name + "_" + suffix)) suffix++;
                name = name + "_" + suffix;
            }
            axisPoints[key] = name;
            // Field order matters: real A2Ls carry an input quantity at position 3 and a second conversion field at 5,
            // which is why the record layout is the fourth argument and the conversion the sixth. Emitting the shorter
            // form put the conversion where the layout belongs and every axis came back as an index.
            W("    /begin AXIS_PTS " + name + " \"axis\" 0x" + axis.Address.ToString("X", CultureInfo.InvariantCulture) +
              " NO_INPUT_QUANTITY " + LayoutName(axis.CellType, axis.Endianness, false) +
              " 1.0 " + Conversion(axis.Scaling, axis.Unit) + " 1 0.0 0.0");
            W("    /end AXIS_PTS");
            return name;
        }

        // Axis points must be declared before the characteristics that reference them, so a first pass collects them.
        var axisRefs = new Dictionary<MapDefinition, (string? X, string? Y)>();
        var axisBlocks = new StringBuilder();
        foreach (var map in list)
        {
            string? x = AxisPoints(map.XAxis), y = map.Rows > 1 ? AxisPoints(map.YAxis) : null;
            axisRefs[map] = (x, y);
        }
        sb.Append(axisBlocks);

        foreach (var map in list)
        {
            string type = map.Columns > 1 && map.Rows > 1 ? "MAP" : map.Columns > 1 || map.Rows > 1 ? "CURVE" : "VALUE";
            string conversion = Conversion(map.Scaling, map.Unit);
            W("    /begin CHARACTERISTIC");
            W("      " + Token(map.Name));
            W("      \"" + Escape(map.Description) + "\"");
            W("      " + type);
            W("      0x" + map.Address.ToString("X", CultureInfo.InvariantCulture));
            W("      " + LayoutName(map.CellType, map.Endianness, map.ColumnMajor));
            W("      0");
            W("      " + conversion);
            W("      " + Number(map.Min ?? 0) + " " + Number(map.Max ?? 0));
            // MOD_COMMON says MSB_FIRST; a little-endian definition has to say so itself
            if (map.Endianness == Endianness.Little) W("      BYTE_ORDER MSB_LAST");
            if (type == "CURVE") WriteAxis("X", map.XAxis, map.Columns, axisRefs[map].X);
            if (type == "MAP")
            {
                WriteAxis("X", map.XAxis, map.Columns, axisRefs[map].X);
                WriteAxis("Y", map.YAxis, map.Rows, axisRefs[map].Y);
            }
            W("    /end CHARACTERISTIC");
        }

        W("  /end MODULE");
        W("/end PROJECT");
        return sb.ToString();

        void WriteAxis(string id, AxisDefinition axis, int count, string? points)
        {
            string attribute = points != null ? "COM_AXIS" : axis.Source == AxisSource.Fixed ? "FIX_AXIS" : "STD_AXIS";
            W("      /begin AXIS_DESCR");
            W("        " + attribute);
            W("        " + Token(axis.Name.Length > 0 ? axis.Name : "AXIS_" + id));
            W("        " + Conversion(axis.Source == AxisSource.Image ? axis.Scaling : Scaling.Identity, axis.Unit));
            W("        " + count.ToString(CultureInfo.InvariantCulture));
            W("        0.0 0.0");
            if (points != null) W("        AXIS_PTS_REF " + points);
            else if (axis.Source == AxisSource.Fixed && axis.FixedValues.Count > 0)
            {
                // a block, not a line: readers look for a child element, and our own importer is no exception
                W("        /begin FIX_AXIS_PAR_LIST");
                W("          " + string.Join(" ", axis.FixedValues.Select(Number)));
                W("        /end FIX_AXIS_PAR_LIST");
            }
            W("      /end AXIS_DESCR");
        }

        string LayoutName(CellType cell, Endianness endian, bool major)
        {
            var key = (cell, endian, major);
            if (layouts.TryGetValue(key, out var name)) return name;
            // a layout used only by an axis: declare it now so the reference resolves
            name = $"RL_{cell}_{(endian == Endianness.Big ? "HiLo" : "LoHi")}{(major ? "_Inv" : "")}";
            layouts[key] = name;
            W("    /begin RECORD_LAYOUT " + name);
            W("      FNC_VALUES 1 " + DataType(cell) + " " + (major ? "COLUMN_DIR" : "ROW_DIR") + " DIRECT");
            W("    /end RECORD_LAYOUT");
            return name;
        }
    }

    private static string DataType(CellType cell) => cell switch
    {
        CellType.UInt8 => "UBYTE",
        CellType.Int8 => "SBYTE",
        CellType.UInt16 => "UWORD",
        CellType.Int16 => "SWORD",
        CellType.UInt32 => "ULONG",
        CellType.Int32 => "SLONG",
        CellType.Float32 => "FLOAT32_IEEE",
        _ => "UWORD",
    };

    /// <summary>A2L identifiers: letters, digits and underscores, not starting with a digit.</summary>
    internal static string Token(string text)
    {
        var sb = new StringBuilder();
        foreach (char c in text)
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        string token = sb.ToString().Trim('_');
        if (token.Length == 0) token = "x";
        if (char.IsDigit(token[0])) token = "_" + token;
        return token.Length > 100 ? token[..100] : token;
    }

    private static string Escape(string text) => text.Replace("\"", "'").Replace("\r", " ").Replace("\n", " ");

    internal static string Number(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
}
