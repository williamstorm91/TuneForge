using System.Globalization;
using System.Text;
using System.Xml.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Import;

/// <summary>
/// Writes a TunerPro XDF from TuneForge definitions, so a definition set can be shared with people who use TunerPro
/// rather than this tool.
///
/// The writer emits the subset <see cref="XdfImporter"/> reads and nothing else: EMBEDDEDDATA with address, element
/// size, byte order, sign and column-major flags; mmedrowcount/mmedcolcount; a MATH equation from the scaling; and
/// FIXED values for axes that are not stored in the image. That makes the export checkable - a test writes an XDF,
/// reads it back with the importer and compares address, shape, cell type and scaling - which is the only honest way to
/// claim a file format works without a third-party tool to try it in.
/// </summary>
public static class XdfExporter
{
    private const int FlagSigned = 0x01;
    private const int FlagLsbFirst = 0x02;
    private const int FlagColumnMajor = 0x04;
    private const int FlagFloat = 0x10000;

    public sealed class Options
    {
        /// <summary>Written into the XDF header, so the receiving tool knows what binary it belongs to.</summary>
        public string Title { get; set; } = "TuneForge export";

        public string Description { get; set; } = "";
        public string Author { get; set; } = "TuneForge";

        /// <summary>XDF format version string.</summary>
        public string Version { get; set; } = "1.60";
    }

    public static void Save(string path, IEnumerable<MapDefinition> maps, Options? options = null) =>
        File.WriteAllText(path, Format(maps, options));

    public static string Format(IEnumerable<MapDefinition> maps, Options? options = null)
    {
        options ??= new Options();
        var list = maps.ToList();
        var root = new XElement("XDFFORMAT", new XAttribute("version", options.Version));

        var header = new XElement("XDFHEADER",
            new XElement("flags", "0x1"),
            new XElement("description", options.Description.Length > 0 ? options.Description : options.Title),
            new XElement("BASEOFFSET", new XAttribute("offset", "0x0"), new XAttribute("subtract", "0")),
            new XElement("DEFAULTS",
                new XAttribute("datasizeinbits", "16"), new XAttribute("sigdigits", "2"),
                new XAttribute("outputtype", "0"), new XAttribute("signed", "0"),
                new XAttribute("lsbfirst", "0"), new XAttribute("float", "0")),
            new XElement("REGION",
                new XAttribute("type", "0xFFFFFFFF"), new XAttribute("startaddress", "0x0"),
                new XAttribute("size", "0x200000"), new XAttribute("name", options.Title)));
        root.Add(header);

        // Categories come from folders, and each table refers to its category by index.
        var folders = list.Select(m => m.Folder).Where(f => f.Length > 0).Distinct().ToList();
        for (int i = 0; i < folders.Count; i++)
            header.Add(new XElement("CATEGORY", new XAttribute("index", i.ToString(CultureInfo.InvariantCulture)), new XAttribute("name", folders[i])));

        int id = 0x1000;
        foreach (var map in list.OrderBy(m => m.Address))
        {
            int uniqueId = id++;
            var element = map.Columns <= 1 && map.Rows <= 1 ? Constant(map, uniqueId, folders) : Table(map, uniqueId, folders);
            root.Add(element);
        }

        // Written by hand rather than through XDocument.Save(StringWriter): a StringWriter is UTF-16, so the saved
        // declaration would claim utf-16 while the caller writes the string as UTF-8, and the XML reader then refuses
        // the file ("there is no Unicode byte order mark").
        var doc = new XDocument(root);
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + Environment.NewLine + doc.ToString();
    }

    private static XElement Constant(MapDefinition map, int id, List<string> folders)
    {
        var element = new XElement("XDFCONSTANT",
            new XAttribute("uniqueid", $"0x{id:X}"),
            new XElement("title", map.Name),
            new XElement("description", map.Description));
        AddCategory(element, map, folders);
        element.Add(Embedded(map, map.Address, map.Columns, map.Rows));
        element.Add(new XElement("units", map.Unit));
        element.Add(Equation(map.Scaling));
        return element;
    }

    private static XElement Table(MapDefinition map, int id, List<string> folders)
    {
        var element = new XElement("XDFTABLE",
            new XAttribute("uniqueid", $"0x{id:X}"),
            new XElement("title", map.Name),
            new XElement("description", map.Description));
        AddCategory(element, map, folders);
        element.Add(new XElement("XDFAXIS", new XAttribute("id", "x"), AxisOf(map, map.XAxis, map.Columns)));
        element.Add(new XElement("XDFAXIS", new XAttribute("id", "y"), AxisOf(map, map.YAxis, map.Rows)));
        var z = new XElement("XDFAXIS", new XAttribute("id", "z"),
            Embedded(map, map.Address, map.Columns, map.Rows),
            new XElement("units", map.Unit),
            Equation(map.Scaling));
        element.Add(z);
        return element;
    }

    private static XElement AxisOf(MapDefinition map, AxisDefinition axis, int count)
    {
        var element = new XElement("XDFAXIS", new XAttribute("id", "x"));
        if (axis.Source == AxisSource.Image && axis.Address > 0)
        {
            var embedded = new XElement("EMBEDDEDDATA",
                new XAttribute("mmedtypeflags", Flags(axis.CellType, axis.Endianness, false)),
                new XAttribute("mmedaddress", $"0x{axis.Address:X}"),
                new XAttribute("mmedelementsizebits", (axis.CellType.Size() * 8).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("mmedrowcount", "1"),
                new XAttribute("mmedcolcount", count.ToString(CultureInfo.InvariantCulture)));
            element.Add(embedded);
            element.Add(new XElement("indexcount", count.ToString(CultureInfo.InvariantCulture)));
            element.Add(new XElement("units", axis.Unit));
            element.Add(Equation(axis.Scaling));
        }
        else
        {
            element.Add(new XElement("indexcount", count.ToString(CultureInfo.InvariantCulture)));
            element.Add(new XElement("units", axis.Unit));
            // TunerPro wants a MATH equation on every axis; an index axis is just the raw index.
            element.Add(new XElement("MATH", new XAttribute("equation", "X")));
            if (axis.Source == AxisSource.Fixed && axis.FixedValues.Count > 0)
                for (int i = 0; i < axis.FixedValues.Count && i < count; i++)
                    element.Add(new XElement("LABEL",
                        new XAttribute("index", i.ToString(CultureInfo.InvariantCulture)),
                        new XAttribute("value", Number(axis.FixedValues[i]))));
        }
        return element;
    }

    private static XElement Embedded(MapDefinition map, int address, int columns, int rows) =>
        new("EMBEDDEDDATA",
            new XAttribute("mmedtypeflags", Flags(map.CellType, map.Endianness, map.ColumnMajor)),
            new XAttribute("mmedaddress", $"0x{address:X}"),
            new XAttribute("mmedelementsizebits", (map.CellType.Size() * 8).ToString(CultureInfo.InvariantCulture)),
            new XAttribute("mmedrowcount", Math.Max(1, rows).ToString(CultureInfo.InvariantCulture)),
            new XAttribute("mmedcolcount", Math.Max(1, columns).ToString(CultureInfo.InvariantCulture)));

    private static int Flags(CellType type, Endianness endian, bool columnMajor)
    {
        int flags = 0;
        if (type is CellType.Int8 or CellType.Int16 or CellType.Int32) flags |= FlagSigned;
        if (endian == Endianness.Little) flags |= FlagLsbFirst;
        if (columnMajor) flags |= FlagColumnMajor;
        if (type == CellType.Float32) flags |= FlagFloat;
        return flags;
    }

    /// <summary>
    /// A linear scaling becomes <c>X*factor+offset</c>. Anything else is written as the identity, because an XDF MATH
    /// expression for a table or rational conversion would have to be invented - and a wrong equation is worse than a
    /// raw one, which the receiving tool will show as raw.
    /// </summary>
    private static XElement Equation(Scaling scaling)
    {
        if (!scaling.IsLinear) return new XElement("MATH", new XAttribute("equation", "X"));
        double f = scaling.Factor, o = scaling.Offset;
        string equation = f == 1 && o == 0 ? "X" : o == 0 ? $"X*{Number(f)}" : f == 1 ? $"X{Sign(o)}{Number(Math.Abs(o))}" : $"X*{Number(f)}{Sign(o)}{Number(Math.Abs(o))}";
        return new XElement("MATH", new XAttribute("equation", equation));
    }

    private static string Sign(double v) => v < 0 ? "-" : "+";

    internal static string Number(double v) =>
        v.ToString("0.########", CultureInfo.InvariantCulture);

    private static void AddCategory(XElement element, MapDefinition map, List<string> folders)
    {
        int index = map.Folder.Length == 0 ? -1 : folders.IndexOf(map.Folder);
        if (index >= 0)
            element.Add(new XElement("CATEGORYMEM",
                new XAttribute("index", "0"),
                new XAttribute("category", (index + 1).ToString(CultureInfo.InvariantCulture))));
    }
}
