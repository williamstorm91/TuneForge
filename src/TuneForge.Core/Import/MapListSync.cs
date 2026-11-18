using TuneForge.Core.Maps;

namespace TuneForge.Core.Import;

/// <summary>What updating a project's definitions from a list did.</summary>
public sealed record SyncReport(
    List<string> Updated,
    List<string> Added,
    List<string> Unchanged,
    List<string> Missing)
{
    public int Changed => Updated.Count + Added.Count;
    public string Summary => $"{Updated.Count} updated, {Added.Count} added, {Unchanged.Count} unchanged, {Missing.Count} not in the file";
}

/// <summary>
/// Applies a definition list (WinOLS map list, JSON map list, A2L, DAMOS or map pack) to a project that already has maps,
/// matching them **by name**: the file is treated as a correction of what is there, not as a new set.
///
/// This is the "update map list on the basis of a CSV/JSON file" job: a tuner fixes an address or a scaling in a
/// definition set, and the project that was built from the old one has to follow. Matching by name is deliberate - an
/// address is what may have changed, so it cannot also be the key.
/// </summary>
public static class MapListSync
{
    public sealed class Options
    {
        /// <summary>Add definitions that the project does not have yet. Off leaves the project's set alone.</summary>
        public bool AddMissing { get; set; } = true;

        /// <summary>Overwrite the project's scaling when the file has one. Off keeps the project's conversions.</summary>
        public bool UpdateScaling { get; set; } = true;
    }

    /// <summary>
    /// Updates <paramref name="project"/> in place and returns what changed. Names are compared ignoring case; a project
    /// map that the file does not mention is reported rather than deleted, because a definition list may be partial.
    /// </summary>
    public static SyncReport Apply(Projects.Project project, IEnumerable<MapDefinition> definitions, Options? options = null)
    {
        options ??= new Options();
        var report = new SyncReport([], [], [], []);
        var byName = new Dictionary<string, MapDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var map in project.Maps) byName.TryAdd(map.Name, map);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var incoming in definitions)
        {
            if (incoming.Name.Length == 0) continue;
            if (!seen.Add(incoming.Name)) continue;                 // a name repeated in the file: first wins, as elsewhere
            if (!byName.TryGetValue(incoming.Name, out var existing))
            {
                if (options.AddMissing)
                {
                    project.Maps.Add(incoming.Clone());
                    report.Added.Add(incoming.Name);
                }
                else report.Missing.Add(incoming.Name);
                continue;
            }

            var changes = new List<string>();
            if (existing.Address != incoming.Address) { existing.Address = incoming.Address; changes.Add("address"); }
            if (existing.Columns != incoming.Columns || existing.Rows != incoming.Rows)
            {
                existing.Columns = incoming.Columns;
                existing.Rows = incoming.Rows;
                changes.Add("shape");
            }
            if (existing.CellType != incoming.CellType) { existing.CellType = incoming.CellType; changes.Add("cell type"); }
            if (existing.Endianness != incoming.Endianness) { existing.Endianness = incoming.Endianness; changes.Add("byte order"); }
            if (existing.ColumnMajor != incoming.ColumnMajor) { existing.ColumnMajor = incoming.ColumnMajor; changes.Add("data order"); }
            if (options.UpdateScaling && existing.Scaling != incoming.Scaling) { existing.Scaling = incoming.Scaling; changes.Add("scaling"); }
            if (incoming.Unit.Length > 0 && existing.Unit != incoming.Unit) { existing.Unit = incoming.Unit; changes.Add("unit"); }
            if (incoming.Folder.Length > 0 && existing.Folder != incoming.Folder) { existing.Folder = incoming.Folder; changes.Add("folder"); }
            if (incoming.Description.Length > 0 && existing.Description != incoming.Description)
            {
                existing.Description = incoming.Description;
                changes.Add("description");
            }
            // axes are taken from the file when it knows them, because that is usually why the file was corrected
            if (incoming.XAxis.Source != AxisSource.Index) { existing.XAxis = incoming.XAxis.Clone(); changes.Add("X axis"); }
            if (incoming.YAxis.Source != AxisSource.Index) { existing.YAxis = incoming.YAxis.Clone(); changes.Add("Y axis"); }

            if (changes.Count == 0) report.Unchanged.Add(existing.Name);
            else report.Updated.Add($"{existing.Name} ({string.Join(", ", changes.Distinct())})");
        }

        foreach (var map in project.Maps)
            if (!seen.Contains(map.Name)) report.Missing.Add(map.Name);
        return report;
    }

    /// <summary>Reads any definition file the engine understands, chosen by extension.</summary>
    public static List<MapDefinition> Load(string path, int imageLength = 0) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".kp" => [.. KpReader.Load(path, new KpReader.Options { ImageLength = imageLength }).Maps],
        ".a2l" => [.. A2lImporter.Load(path, new A2lImporter.Options { ImageLength = imageLength }).Maps],
        ".dam" => [.. DamosReader.Load(path, new DamosReader.Options { ImageLength = imageLength }).Maps],
        ".csv" => [.. WinOlsCsv.Load(path, new WinOlsCsv.Options { ImageLength = imageLength }).Maps],
        ".json" => [.. MapListJson.Load(path).Maps],
        var other => throw new FormatException($"cannot read definitions from '{other}' (use .kp, .a2l, .dam, .csv or .json)"),
    };
}
