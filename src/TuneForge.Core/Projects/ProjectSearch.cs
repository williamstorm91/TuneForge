using TuneForge.Core.Maps;

namespace TuneForge.Core.Projects;

/// <summary>A map found in a project file somewhere in a folder.</summary>
public sealed record ProjectMapHit(
    string Path,
    string Project,
    string Ecu,
    string Software,
    MapDefinition Map)
{
    public string Where => $"{Map.Columns}x{Map.Rows} at 0x{Map.Address:X}";
}

/// <summary>What a search over project files produced.</summary>
public sealed record ProjectSearchResult(List<ProjectMapHit> Hits, List<string> Warnings, int FilesScanned)
{
    public int FilesWithHits => Hits.Select(h => h.Path).Distinct().Count();
}

/// <summary>
/// Searching map definitions across every project in a folder. A workshop's files live on disk as `.tfp` projects, and the
/// question "which of my originals already defines KFMIOP" is the one that decides whether an hour's work can be reused.
///
/// A file that cannot be read is reported and skipped: one damaged project must not hide the other three hundred.
/// </summary>
public static class ProjectSearch
{
    /// <summary>Matches a map's name, folder, description or unit; empty query returns everything.</summary>
    public static bool Matches(MapDefinition map, string query)
    {
        if (query.Trim().Length == 0) return true;
        return Contains(map.Name, query) || Contains(map.Folder, query) ||
               Contains(map.Description, query) || Contains(map.Unit, query);

        static bool Contains(string text, string query) => text.Contains(query, StringComparison.CurrentCultureIgnoreCase);
    }

    public static ProjectSearchResult InFolder(string folder, string query, bool recursive = true, int limit = 500)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"No such folder: {folder}");
        var files = Directory.EnumerateFiles(folder, "*" + ProjectFile.Extension,
            recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).Order(StringComparer.OrdinalIgnoreCase);
        return InFiles(files, query, limit);
    }

    public static ProjectSearchResult InFiles(IEnumerable<string> projectFiles, string query, int limit = 500)
    {
        var hits = new List<ProjectMapHit>();
        var warnings = new List<string>();
        int scanned = 0;

        foreach (string path in projectFiles)
        {
            if (hits.Count >= limit) break;
            Project project;
            try
            {
                project = ProjectFile.Load(path);
                scanned++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException
                                          or System.Text.Json.JsonException or InvalidDataException)
            {
                warnings.Add($"{Path.GetFileName(path)}: {ex.Message}");
                continue;
            }

            foreach (var map in project.Maps)
            {
                if (!Matches(map, query)) continue;
                hits.Add(new ProjectMapHit(path, project.Name, project.Info.EcuName, project.Info.SoftwareNumber, map));
                if (hits.Count >= limit) break;
            }
        }
        return new ProjectSearchResult(hits, warnings, scanned);
    }

    /// <summary>The result as a table for a console or a CSV.</summary>
    public static string ToTable(ProjectSearchResult result)
    {
        if (result.Hits.Count == 0) return $"No map matched in {result.FilesScanned} project(s).";
        int nameWidth = Math.Min(28, result.Hits.Max(h => h.Map.Name.Length));
        var lines = result.Hits.Select(h =>
            $"{Path.GetFileName(h.Path),-34} {h.Project,-22} {Cut(h.Map.Name, nameWidth),-28} {h.Where,-18} {h.Map.Unit}");
        return string.Join(Environment.NewLine, lines);

        static string Cut(string s, int n) => s.Length <= n ? s : s[..Math.Max(0, n - 1)] + "…";
    }
}
