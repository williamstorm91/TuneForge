using System.Text.Json;
using System.Text.Json.Serialization;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Import;

/// <summary>
/// The map list as JSON, the counterpart of the WinOLS CSV map list. Same definitions, but typed and nested instead of
/// 64 columns of strings: a script, a spreadsheet import or another tool can read it without guessing what column 27 means.
///
/// It is also a definition format in its own right - <see cref="Load"/> reads back what <see cref="Save"/> writes, which is
/// how the round trip is tested - so a set of definitions can be kept in a repository and diffed.
/// </summary>
public static class MapListJson
{
    public const string FormatId = "tuneforge-map-list";
    public const int FormatVersion = 1;

    public sealed class File
    {
        public string Format { get; set; } = FormatId;
        public int Version { get; set; } = FormatVersion;
        public string Project { get; set; } = "";
        public string Ecu { get; set; } = "";
        public string Software { get; set; } = "";
        public string BaseAddress { get; set; } = "";
        public DateTimeOffset Saved { get; set; } = DateTimeOffset.UtcNow;
        public List<Entry> Maps { get; set; } = [];
    }

    public sealed class Entry
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Folder { get; set; } = "";
        public string Unit { get; set; } = "";
        public int Address { get; set; }
        public string AddressHex { get; set; } = "";
        public int Columns { get; set; } = 1;
        public int Rows { get; set; } = 1;
        public string CellType { get; set; } = nameof(Binary.CellType.UInt16);
        public string Endianness { get; set; } = nameof(Binary.Endianness.Big);
        public bool ColumnMajor { get; set; }
        public double Factor { get; set; } = 1;
        public double Offset { get; set; }
        public double? Min { get; set; }
        public double? Max { get; set; }
        public AxisEntry? XAxis { get; set; }
        public AxisEntry? YAxis { get; set; }
    }

    public sealed class AxisEntry
    {
        public string Name { get; set; } = "";
        public string Unit { get; set; } = "";
        /// <summary>"Image", "Fixed" or "Index".</summary>
        public string Source { get; set; } = nameof(Maps.AxisSource.Index);
        public int Address { get; set; }
        public string CellType { get; set; } = nameof(Binary.CellType.UInt16);
        public string Endianness { get; set; } = nameof(Binary.Endianness.Big);
        public double Factor { get; set; } = 1;
        public double Offset { get; set; }
        public List<double> Fixed { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void Save(string path, IEnumerable<MapDefinition> maps, string project = "", string ecu = "", string software = "")
    {
        var file = new File
        {
            Project = project, Ecu = ecu, Software = software,
            Maps = [.. maps.OrderBy(m => m.Address).Select(ToEntry)],
        };
        System.IO.File.WriteAllText(path, JsonSerializer.Serialize(file, Json));
    }

    public static ImportResult Load(string path) => Parse(System.IO.File.ReadAllText(path));

    public static ImportResult Parse(string text)
    {
        File? file;
        try { file = JsonSerializer.Deserialize<File>(text, Json); }
        catch (JsonException ex) { throw new FormatException($"Not a map list: {ex.Message}", ex); }
        if (file == null) throw new FormatException("Not a map list.");
        if (!string.Equals(file.Format, FormatId, StringComparison.Ordinal))
            throw new FormatException($"Not a TuneForge map list (format \"{file.Format}\").");
        if (file.Version > FormatVersion)
            throw new FormatException($"Map list version {file.Version} is newer than this build understands ({FormatVersion}).");

        var result = new ImportResult();
        foreach (var entry in file.Maps)
        {
            if (!Enum.TryParse<CellType>(entry.CellType, ignoreCase: true, out var cell))
            {
                result.Warnings.Add($"'{entry.Name}': unknown cell type '{entry.CellType}'; skipped");
                continue;
            }
            if (entry.Columns < 1 || entry.Rows < 1)
            {
                result.Warnings.Add($"'{entry.Name}': implausible shape {entry.Columns}x{entry.Rows}; skipped");
                continue;
            }
            result.Maps.Add(new MapDefinition
            {
                Name = entry.Name,
                Description = entry.Description,
                Folder = entry.Folder,
                Unit = entry.Unit,
                Address = entry.Address,
                Columns = entry.Columns,
                Rows = entry.Rows,
                CellType = cell,
                Endianness = Enum.TryParse<Endianness>(entry.Endianness, ignoreCase: true, out var endian) ? endian : Endianness.Big,
                ColumnMajor = entry.ColumnMajor,
                Scaling = new Scaling(entry.Factor, entry.Offset),
                Min = entry.Min,
                Max = entry.Max,
                XAxis = ToAxis(entry.XAxis),
                YAxis = ToAxis(entry.YAxis),
            });
        }
        return result;
    }

    private static Entry ToEntry(MapDefinition map) => new()
    {
        Name = map.Name,
        Description = map.Description,
        Folder = map.Folder,
        Unit = map.Unit,
        Address = map.Address,
        AddressHex = "0x" + map.Address.ToString("X"),
        Columns = map.Columns,
        Rows = map.Rows,
        CellType = map.CellType.ToString(),
        Endianness = map.Endianness.ToString(),
        ColumnMajor = map.ColumnMajor,
        Factor = map.Scaling.IsLinear ? map.Scaling.Factor : 1,
        Offset = map.Scaling.IsLinear ? map.Scaling.Offset : 0,
        Min = map.Min,
        Max = map.Max,
        XAxis = ToAxis(map.XAxis),
        YAxis = map.Rows > 1 ? ToAxis(map.YAxis) : null,
    };

    private static AxisEntry ToAxis(AxisDefinition axis) => new()
    {
        Name = axis.Name,
        Unit = axis.Unit,
        Source = axis.Source.ToString(),
        Address = axis.Address,
        CellType = axis.CellType.ToString(),
        Endianness = axis.Endianness.ToString(),
        Factor = axis.Scaling.IsLinear ? axis.Scaling.Factor : 1,
        Offset = axis.Scaling.IsLinear ? axis.Scaling.Offset : 0,
        Fixed = [.. axis.FixedValues],
    };

    private static AxisDefinition ToAxis(AxisEntry? entry)
    {
        if (entry == null) return new AxisDefinition { Source = AxisSource.Index };
        return new AxisDefinition
        {
            Name = entry.Name,
            Unit = entry.Unit,
            Source = Enum.TryParse<AxisSource>(entry.Source, ignoreCase: true, out var source) ? source : AxisSource.Index,
            Address = entry.Address,
            CellType = Enum.TryParse<CellType>(entry.CellType, ignoreCase: true, out var cell) ? cell : CellType.UInt16,
            Endianness = Enum.TryParse<Endianness>(entry.Endianness, ignoreCase: true, out var endian) ? endian : Endianness.Big,
            Scaling = new Scaling(entry.Factor, entry.Offset),
            FixedValues = [.. entry.Fixed],
        };
    }
}
