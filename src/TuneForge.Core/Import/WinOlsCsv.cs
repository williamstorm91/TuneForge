using System.Globalization;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Import;

/// <summary>
/// Reads and writes the WinOLS map list CSV, the format WinOLS exports and imports one row per map, with semicolons
/// between fields and the property names WinOLS shows in its own map list ("Fieldvalues.Factor", "AxisX.DataAddr" …).
/// <para>
/// Addresses appear twice: the CPU address in the ECU window (<c>$801000</c>) and the offset into the file
/// (<c>$1000</c>). The offset is what a definition needs, so it is what is read and written; the CPU column is
/// filled from <see cref="Options.BaseAddress"/>.
/// </para>
/// </summary>
public static class WinOlsCsv
{
    /// <summary>The columns WinOLS 2.24 writes, in its order. Exported files use exactly these, so WinOLS reads them back.</summary>
    private static readonly string[] Columns =
    [
        "Name", "IdName", "FolderName", "Type", "ViewMode", "RWin", "DataOrg", "bReciprocal", "bSigned", "bDelta",
        "bPercent", "bOriginal", "bOriginalValues", "Columns", "Rows", "Radix", "Comment", "Precision", "SkipBytes",
        "LineSkipBytes", "ValueRangeMin", "ValueRangeMax", "ValueRangeLock", "Marker",
        "Fieldvalues.Name", "Fieldvalues.Unit", "Fieldvalues.Factor", "Fieldvalues.Offset",
        "Fieldvalues.StartAddr.Cpu", "Fieldvalues.StartAddr",
        "AxisX.Name", "AxisX.IdName", "AxisX.Unit", "AxisX.Factor", "AxisX.Offset", "AxisX.Radix", "AxisX.bBackwards",
        "AxisX.bReciprocal", "AxisX.bSigned", "AxisX.Precision", "AxisX.DataSrc", "AxisX.DataHeader",
        "AxisX.DataAddr.Cpu", "AxisX.DataAddr", "AxisX.DataOrg", "AxisX.SignatureByte", "AxisX.SkipBytes",
        "AxisY.Name", "AxisY.IdName", "AxisY.Unit", "AxisY.Factor", "AxisY.Offset", "AxisY.Radix", "AxisY.bBackwards",
        "AxisY.bReciprocal", "AxisY.bSigned", "AxisY.Precision", "AxisY.DataSrc", "AxisY.DataHeader",
        "AxisY.DataAddr.Cpu", "AxisY.DataAddr", "AxisY.DataOrg", "AxisY.SignatureByte", "AxisY.SkipBytes",
    ];

    public sealed class Options
    {
        /// <summary>ECU address of the first file byte, used for the CPU-address columns (Motronic flash is at 0x800000).</summary>
        public int BaseAddress { get; set; } = 0x00800000;

        /// <summary>Image length; rows whose values fall outside it are reported and skipped.</summary>
        public int ImageLength { get; set; }
    }

    public static ImportResult Load(string path, Options? options = null) =>
        Parse(File.ReadAllText(path, Encoding.Latin1), options);

    public static ImportResult Parse(string text, Options? options = null)
    {
        options ??= new Options();
        var result = new ImportResult();
        var rows = Split(text);
        if (rows.Count < 2) throw new FormatException("The file has no map rows.");
        var header = rows[0].Select(h => h.Trim()).ToList();
        if (!header.Contains("IdName") && !header.Contains("Fieldvalues.StartAddr"))
            throw new FormatException("Not a WinOLS map list: the columns 'IdName' and 'Fieldvalues.StartAddr' are missing.");

        for (int line = 1; line < rows.Count; line++)
        {
            var row = rows[line];
            if (row.Count == 0 || row.All(string.IsNullOrWhiteSpace)) continue;
            var map = ReadRow(header, row, options, result.Warnings, line + 1);
            if (map != null) result.Maps.Add(map);
        }
        return result;
    }

    private static MapDefinition? ReadRow(List<string> header, List<string> row, Options options, List<string> warnings, int line)
    {
        string Field(string name)
        {
            int i = header.IndexOf(name);
            return i >= 0 && i < row.Count ? row[i].Trim() : "";
        }

        string id = Field("IdName");
        string name = Field("Name");
        if (id.Length == 0 && name.Length == 0) return null;
        if (!int.TryParse(Field("Fieldvalues.StartAddr"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int address) &&
            !TryHex(Field("Fieldvalues.StartAddr"), out address))
        {
            warnings.Add($"line {line}: '{id}' has no readable address; skipped");
            return null;
        }

        var (cell, endian) = DataOrg(Field("DataOrg"), warnings, id, line);
        if (Field("bSigned") == "1") cell = SignedOf(cell);
        int columns = Number(Field("Columns"), 1), rows = Number(Field("Rows"), 1);
        if (columns < 1 || rows < 1 || columns > 4096 || rows > 4096)
        {
            warnings.Add($"line {line}: '{id}' has an implausible shape {columns}x{rows}; skipped");
            return null;
        }

        var scale = Conversion(Field("Fieldvalues.Factor"), Field("Fieldvalues.Offset"), Field("bReciprocal"));
        var map = new MapDefinition
        {
            Name = id.Length > 0 ? id : name,
            Description = name,
            Folder = Field("FolderName"),
            Unit = Field("Fieldvalues.Unit"),
            Address = address,
            Columns = columns,
            Rows = rows,
            CellType = cell,
            Endianness = endian,
            Scaling = scale,
            ColumnMajor = Field("Type").Equals("eZweidimInv", StringComparison.OrdinalIgnoreCase),
            XAxis = ReadAxis(Field, "AxisX", columns, warnings, id),
            YAxis = ReadAxis(Field, "AxisY", rows, warnings, id),
        };
        if (TryDouble(Field("ValueRangeMin"), out double min) && TryDouble(Field("ValueRangeMax"), out double max) && max != min)
        {
            map.Min = min;
            map.Max = max;
        }
        if (Field("bDelta") == "1") map.Description += "  [shows difference]";
        if (Field("bPercent") == "1") map.Description += "  [shows percent]";
        if (options.ImageLength > 0 && map.EndAddress > options.ImageLength)
        {
            warnings.Add($"line {line}: '{id}' ends at 0x{map.EndAddress:X}, beyond the {options.ImageLength:N0}-byte image; skipped");
            return null;
        }
        return map;
    }

    private static AxisDefinition ReadAxis(Func<string, string> field, string prefix, int count, List<string> warnings, string id)
    {
        string source = field(prefix + ".DataSrc");
        string unit = field(prefix + ".Unit");
        string name = field(prefix + ".IdName");
        if (name.Length == 0) name = field(prefix + ".Name");
        var scale = Conversion(field(prefix + ".Factor"), field(prefix + ".Offset"), field(prefix + ".bReciprocal"));
        var (cell, endian) = DataOrg(field(prefix + ".DataOrg"), warnings, id, 0, quiet: true);
        if (field(prefix + ".bSigned") == "1") cell = SignedOf(cell);

        if (source.Length == 0 || source.Equals("eDataSrcNone", StringComparison.OrdinalIgnoreCase))
            return new AxisDefinition { Name = name.Length > 0 ? name : "Index", Source = AxisSource.Index, Unit = unit, Scaling = scale };

        if (!TryHex(field(prefix + ".DataAddr"), out int address))
            return new AxisDefinition { Name = name.Length > 0 ? name : "Index", Source = AxisSource.Index, Unit = unit, Scaling = scale };

        if (source.Contains("Free", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add($"'{id}': the {prefix} axis is free-editable, but the CSV carries no points, so it is shown as an index");
            return new AxisDefinition { Name = name.Length > 0 ? name : "Index", Source = AxisSource.Index, Unit = unit, Scaling = scale };
        }
        if (source.Contains("Add", StringComparison.OrdinalIgnoreCase) || source.Contains("Sub", StringComparison.OrdinalIgnoreCase))
            warnings.Add($"'{id}': the {prefix} axis is stored as an offset from a base value; its values will read differently");

        return new AxisDefinition
        {
            Name = name.Length > 0 ? name : "X",
            Source = AxisSource.Image,
            Address = address,
            CellType = cell,
            Endianness = endian,
            Unit = unit,
            Scaling = scale,
        };
    }

    private static Scaling Conversion(string factorText, string offsetText, string reciprocalText)
    {
        double factor = TryDouble(factorText, out double f) ? f : 1;
        double offset = TryDouble(offsetText, out double o) ? o : 0;
        if (reciprocalText == "1")
        {
            string fa = factor.ToString("G9", CultureInfo.InvariantCulture);
            string of = offset.ToString("G9", CultureInfo.InvariantCulture);
            return new Scaling { Formula = offset != 0 ? $"{fa}/X + {of}" : $"{fa}/X" };
        }
        return factor == 1 && offset == 0 ? Scaling.Identity : new Scaling(factor, offset);
    }

    /// <summary>WinOLS data organisations; the numbers of the map pack format are accepted too.</summary>
    private static (CellType Cell, Endianness Endian) DataOrg(string text, List<string> warnings, string id, int line, bool quiet = false)
    {
        switch (text.Trim().ToUpperInvariant())
        {
            case "EBYTE" or "1" or "": return (CellType.UInt8, Endianness.Big);
            case "EHILO" or "2": return (CellType.UInt16, Endianness.Big);
            case "ELOHI" or "3": return (CellType.UInt16, Endianness.Little);
            case "EDWORDHILO" or "EDWORD" or "4": return (CellType.UInt32, Endianness.Big);
            case "EDWORDLOHI" or "5": return (CellType.UInt32, Endianness.Little);
            case "EFLOATHILO" or "EFLOAT" or "6": return (CellType.Float32, Endianness.Big);
            case "EFLOATLOHI" or "7": return (CellType.Float32, Endianness.Little);
            default:
                if (!quiet)
                    warnings.Add($"line {line}: '{id}' has an unknown data organisation '{text}'; read as 8-bit");
                return (CellType.UInt8, Endianness.Big);
        }
    }

    /// <summary>WinOLS keeps the sign in its own flag rather than in the data organisation.</summary>
    private static CellType SignedOf(CellType cell) => cell switch
    {
        CellType.UInt8 => CellType.Int8,
        CellType.UInt16 => CellType.Int16,
        CellType.UInt32 => CellType.Int32,
        _ => cell,
    };

    // ---------------------------------------------------------------- writing

    public static void Save(string path, IEnumerable<MapDefinition> maps, Options? options = null) =>
        File.WriteAllText(path, Format(maps, options), Encoding.Latin1);

    public static string Format(IEnumerable<MapDefinition> maps, Options? options = null)
    {
        options ??= new Options();
        var text = new StringBuilder();
        text.AppendLine(string.Join(';', Columns));
        foreach (var m in maps)
        {
            var values = new Dictionary<string, string>
            {
                ["Name"] = m.Description,
                ["IdName"] = m.Name,
                ["FolderName"] = m.Folder,
                ["Type"] = m.Kind switch
                {
                    MapKind.Value => "eEinzel",
                    MapKind.Curve => "eEindim",
                    _ => m.ColumnMajor ? "eZweidimInv" : "eZweidim",
                },
                ["ViewMode"] = m.Kind == MapKind.Map ? "eView2D" : "eViewText",
                ["RWin"] = "eBars",
                ["DataOrg"] = OrgName(m.CellType, m.Endianness),
                ["bReciprocal"] = m.Scaling.Formula != null ? "1" : "0",
                ["bSigned"] = m.CellType is CellType.Int8 or CellType.Int16 or CellType.Int32 ? "1" : "0",
                ["Columns"] = m.Columns.ToString(CultureInfo.InvariantCulture),
                ["Rows"] = m.Rows.ToString(CultureInfo.InvariantCulture),
                ["Radix"] = "10",
                ["Precision"] = "2",
                ["Marker"] = "0",
                ["ValueRangeMin"] = Number(m.Min),
                ["ValueRangeMax"] = Number(m.Max),
                ["Fieldvalues.Name"] = m.Description,
                ["Fieldvalues.Unit"] = m.Unit,
                ["Fieldvalues.Factor"] = F(m.Scaling.IsLinear ? m.Scaling.Factor : 1),
                ["Fieldvalues.Offset"] = F(m.Scaling.IsLinear ? m.Scaling.Offset : 0),
                ["Fieldvalues.StartAddr.Cpu"] = Hex(m.Address + options.BaseAddress),
                ["Fieldvalues.StartAddr"] = Hex(m.Address),
            };
            WriteAxis(values, "AxisX", m.XAxis, options);
            WriteAxis(values, "AxisY", m.YAxis, options);
            text.AppendLine(string.Join(';', Columns.Select(c => Encode(values.GetValueOrDefault(c, "")))));
        }
        return text.ToString();
    }

    private static void WriteAxis(Dictionary<string, string> values, string prefix, AxisDefinition axis, Options options)
    {
        values[prefix + ".Name"] = axis.Name;
        values[prefix + ".IdName"] = axis.Name;
        values[prefix + ".Unit"] = axis.Unit ?? "";
        values[prefix + ".Factor"] = F(axis.Scaling.IsLinear ? axis.Scaling.Factor : 1);
        values[prefix + ".Offset"] = F(axis.Scaling.IsLinear ? axis.Scaling.Offset : 0);
        values[prefix + ".Radix"] = "10";
        values[prefix + ".bBackwards"] = "0";
        values[prefix + ".bReciprocal"] = axis.Scaling.Formula != null ? "1" : "0";
        values[prefix + ".bSigned"] = axis.CellType is CellType.Int8 or CellType.Int16 or CellType.Int32 ? "1" : "0";
        values[prefix + ".Precision"] = "0";
        values[prefix + ".DataSrc"] = axis.Source switch
        {
            AxisSource.Image => "eRom",
            AxisSource.Fixed => "eFree",
            _ => "eDataSrcNone",
        };
        values[prefix + ".DataHeader"] = "0";
        values[prefix + ".DataAddr.Cpu"] = Hex(axis.Source == AxisSource.Image ? axis.Address + options.BaseAddress : 0);
        values[prefix + ".DataAddr"] = Hex(axis.Source == AxisSource.Image ? axis.Address : 0);
        values[prefix + ".DataOrg"] = OrgName(axis.CellType, axis.Endianness);
        values[prefix + ".SignatureByte"] = "-1";
        values[prefix + ".SkipBytes"] = "0";
    }

    private static string OrgName(CellType cell, Endianness endian) => cell switch
    {
        CellType.UInt8 or CellType.Int8 => "eByte",
        CellType.UInt16 or CellType.Int16 => endian == Endianness.Big ? "eHiLo" : "eLoHi",
        CellType.UInt32 or CellType.Int32 => endian == Endianness.Big ? "eDWordHiLo" : "eDWordLoHi",
        _ => endian == Endianness.Big ? "eFloatHiLo" : "eFloatLoHi",
    };

    private static string F(double v) => v.ToString("G9", CultureInfo.InvariantCulture);

    private static string Number(double? v) => v is { } x ? F(x) : "";

    private static string Hex(int v) => "$" + v.ToString("X", CultureInfo.InvariantCulture);

    private static string Encode(string s) =>
        s.Contains(';') || s.Contains('"') || s.Contains('\n') ? '"' + s.Replace("\"", "\"\"") + '"' : s;

    // ---------------------------------------------------------------- lexing

    private static int Number(string s, int fallback) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    private static bool TryDouble(string s, out double v) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    /// <summary>Addresses are written as $1F40 or 0x1F40; plain digits are decimal, as WinOLS writes decimal values.</summary>
    private static bool TryHex(string s, out int value)
    {
        value = 0;
        s = s.Trim().TrimEnd(';');
        if (s.Length == 0) return false;
        if (s.StartsWith('$')) s = s[1..];
        else if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return s.Length > 0 && int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Splits on semicolons and line ends, honouring quoted fields and doubled quotes.</summary>
    private static List<List<string>> Split(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else field.Append(c);
                continue;
            }
            switch (c)
            {
                case '"': quoted = true; break;
                case ';': row.Add(field.ToString()); field.Clear(); break;
                case '\r': break;
                case '\n': row.Add(field.ToString()); field.Clear(); rows.Add(row); row = []; break;
                default: field.Append(c); break;
            }
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }
}
