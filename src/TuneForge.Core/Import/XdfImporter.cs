using System.Globalization;
using System.Xml.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Import;

/// <summary>Imports map definitions from TunerPro XDF files (XDFTABLE and XDFCONSTANT).</summary>
public static class XdfImporter
{
    // EMBEDDEDDATA mmedtypeflags bits
    private const int FlagSigned = 0x01;
    private const int FlagLsbFirst = 0x02;
    private const int FlagColumnMajor = 0x04;
    private const int FlagFloat = 0x10000;

    public static ImportResult Load(string path) => Parse(XDocument.Load(path));

    public static ImportResult Parse(string xml) => Parse(XDocument.Parse(xml));

    public static ImportResult Parse(XDocument doc)
    {
        var result = new ImportResult();
        var root = doc.Root ?? throw new FormatException("Empty XDF.");
        var header = root.Element("XDFHEADER");

        int baseOffset = 0;
        var baseEl = header?.Element("BASEOFFSET");
        if (baseEl != null)
        {
            baseOffset = ParseInt((string?)baseEl.Attribute("offset") ?? "0");
            if ((string?)baseEl.Attribute("subtract") == "1") baseOffset = -baseOffset;
        }

        var categories = header?.Elements("CATEGORY")
            .ToDictionary(c => ParseInt((string?)c.Attribute("index") ?? "0"), c => (string?)c.Attribute("name") ?? "")
            ?? [];

        var tablesById = root.Elements("XDFTABLE")
            .Where(t => t.Attribute("uniqueid") != null)
            .GroupBy(t => ParseInt((string)t.Attribute("uniqueid")!))
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var table in root.Elements("XDFTABLE"))
        {
            string title = Text(table, "title");
            try
            {
                var z = table.Elements("XDFAXIS").FirstOrDefault(a => (string?)a.Attribute("id") == "z")
                        ?? throw new FormatException("missing z axis");
                var data = z.Element("EMBEDDEDDATA") ?? throw new FormatException("z axis has no EMBEDDEDDATA");

                var map = new MapDefinition
                {
                    Name = title,
                    Description = Text(table, "description"),
                    Folder = CategoryOf(table, categories),
                    Unit = Text(z, "units"),
                    Address = ParseInt((string?)data.Attribute("mmedaddress") ?? "0") + baseOffset,
                    Rows = Math.Max(1, ParseInt((string?)data.Attribute("mmedrowcount") ?? "1")),
                    Columns = Math.Max(1, ParseInt((string?)data.Attribute("mmedcolcount") ?? "1")),
                };
                ApplyType(data, out var type, out var endian, out bool colMajor);
                map.CellType = type;
                map.Endianness = endian;
                map.ColumnMajor = colMajor;
                map.Scaling = ScalingOf(z, title, result);
                bool transposed = map.Columns == 1 && map.Rows > 1;
                if (transposed)
                {
                    // TunerPro stores 1-D tables as N rows x 1 column; we keep them as curves along X.
                    (map.Columns, map.Rows) = (map.Rows, 1);
                    map.ColumnMajor = false;
                }

                foreach (var axisEl in table.Elements("XDFAXIS"))
                {
                    string id = (string?)axisEl.Attribute("id") ?? "";
                    if (id is not ("x" or "y")) continue;
                    bool isX = id == "x";
                    if (transposed)
                    {
                        if (isX) continue;   // the single-column x axis carries no information
                        isX = true;          // TunerPro's y axis becomes our x axis
                    }
                    int count = isX ? map.Columns : map.Rows;
                    var axis = ReadAxis(axisEl, count, baseOffset, tablesById, title, result);
                    if (isX) map.XAxis = axis; else map.YAxis = axis;
                }
                result.Maps.Add(map);
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                result.Warnings.Add($"Table '{title}' skipped: {ex.Message}");
            }
        }

        foreach (var c in root.Elements("XDFCONSTANT"))
        {
            string title = Text(c, "title");
            var data = c.Element("EMBEDDEDDATA");
            if (data == null) { result.Warnings.Add($"Constant '{title}' skipped: no EMBEDDEDDATA"); continue; }
            ApplyType(data, out var type, out var endian, out _);
            result.Maps.Add(new MapDefinition
            {
                Name = title,
                Description = Text(c, "description"),
                Folder = CategoryOf(c, categories),
                Unit = Text(c, "units"),
                Address = ParseInt((string?)data.Attribute("mmedaddress") ?? "0") + baseOffset,
                CellType = type,
                Endianness = endian,
                Scaling = ScalingOf(c, title, result),
            });
        }
        return result;
    }

    private static AxisDefinition ReadAxis(XElement axisEl, int count, int baseOffset,
        Dictionary<int, XElement> tablesById, string table, ImportResult result)
    {
        var axis = new AxisDefinition { Unit = Text(axisEl, "units") };
        var embed = axisEl.Element("embedinfo");
        var data = axisEl.Element("EMBEDDEDDATA");

        // Linked axis: values come from another table's z data.
        if (embed != null && (string?)embed.Attribute("type") == "3" && embed.Attribute("linkobjid") is { } link
            && tablesById.TryGetValue(ParseInt(link.Value), out var linked))
        {
            var lz = linked.Elements("XDFAXIS").FirstOrDefault(a => (string?)a.Attribute("id") == "z");
            if (lz?.Element("EMBEDDEDDATA") is { } ld)
            {
                data = ld;
                axisEl = lz;
                axis.Name = Text(linked, "title");
            }
        }

        if (data?.Attribute("mmedaddress") is { } addr && ParseInt(addr.Value) != 0)
        {
            ApplyType(data, out var type, out var endian, out _);
            axis.Source = AxisSource.Image;
            axis.Address = ParseInt(addr.Value) + baseOffset;
            axis.CellType = type;
            axis.Endianness = endian;
            axis.Scaling = ScalingOf(axisEl, table, result);
            return axis;
        }

        var labels = axisEl.Elements("LABEL")
            .OrderBy(l => ParseInt((string?)l.Attribute("index") ?? "0"))
            .Select(l => double.TryParse((string?)l.Attribute("value"), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN)
            .ToList();
        if (labels.Count > 0 && labels.All(double.IsFinite))
        {
            axis.Source = AxisSource.Fixed;
            axis.FixedValues = labels.Take(count).ToList();
        }
        return axis;
    }

    private static void ApplyType(XElement data, out CellType type, out Endianness endian, out bool columnMajor)
    {
        int flags = ParseInt((string?)data.Attribute("mmedtypeflags") ?? "0");
        int bits = ParseInt((string?)data.Attribute("mmedelementsizebits") ?? "8");
        bool signed = (flags & FlagSigned) != 0;
        endian = (flags & FlagLsbFirst) != 0 ? Endianness.Little : Endianness.Big;
        columnMajor = (flags & FlagColumnMajor) != 0;
        type = (bits, signed, (flags & FlagFloat) != 0) switch
        {
            (32, _, true) => CellType.Float32,
            (8, false, _) => CellType.UInt8,
            (8, true, _) => CellType.Int8,
            (16, false, _) => CellType.UInt16,
            (16, true, _) => CellType.Int16,
            (32, false, _) => CellType.UInt32,
            (32, true, _) => CellType.Int32,
            _ => throw new FormatException($"unsupported element size {bits} bits"),
        };
    }

    private static Scaling ScalingOf(XElement owner, string name, ImportResult result)
    {
        string eq = (string?)owner.Element("MATH")?.Attribute("equation") ?? "X";
        try
        {
            var s = LinearExpression.ToScaling(eq);
            if (s != null) return s;
            result.Warnings.Add($"'{name}': non-linear formula '{eq}' imported as raw values.");
        }
        catch (FormatException)
        {
            result.Warnings.Add($"'{name}': formula '{eq}' not understood, imported as raw values.");
        }
        return Scaling.Identity;
    }

    private static string CategoryOf(XElement el, Dictionary<int, string> categories)
    {
        var mem = el.Element("CATEGORYMEM");
        if (mem == null) return "";
        // CATEGORYMEM category is 1-based; header CATEGORY index is 0-based.
        int cat = ParseInt((string?)mem.Attribute("category") ?? "0") - 1;
        return categories.TryGetValue(cat, out var n) ? n : "";
    }

    private static string Text(XElement el, string child) => ((string?)el.Element(child) ?? "").Trim();

    internal static int ParseInt(string s)
    {
        s = s.Trim();
        return s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? (int)long.Parse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : (int)long.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }
}
