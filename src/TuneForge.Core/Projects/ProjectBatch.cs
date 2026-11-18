using TuneForge.Core.Maps;

namespace TuneForge.Core.Projects;

/// <summary>One project of a batch update.</summary>
public sealed record ProjectUpdate(string Path, string Project, List<string> Changes, bool Written, string Note);

/// <summary>What a batch update did, or would do.</summary>
public sealed record BatchUpdateResult(List<ProjectUpdate> Files, List<string> Warnings)
{
    public int Changed => Files.Count(f => f.Changes.Count > 0);
    public int Written => Files.Count(f => f.Written);
}

/// <summary>
/// Applies project properties to every project in a folder: the workshop case where a customer's name, or a corrected ECU
/// number, belongs on the twenty files of one job.
///
/// Two safety rules, both deliberate. Nothing is written unless the caller asks for it, and every file is copied to
/// <c>name.tfp.bak</c> first, because a bulk edit over somebody's project folder is exactly the operation that needs an undo
/// which survives closing the program.
/// </summary>
public static class ProjectBatch
{
    public sealed class Options
    {
        public bool Recursive { get; set; } = true;

        /// <summary>Copy each project to <c>…tfp.bak</c> before writing.</summary>
        public bool Backup { get; set; } = true;

        /// <summary>Only touch projects whose ECU name or software number contains this text (empty = all).</summary>
        public string OnlyMatching { get; set; } = "";
    }

    /// <summary>Writes the given properties into every project in the folder.</summary>
    public static BatchUpdateResult ApplyProperties(string folder, ProjectPropertiesFile properties, bool commit = false,
        Options? options = null)
    {
        options ??= new Options();
        var result = new BatchUpdateResult([], []);
        foreach (var (path, project) in Load(folder, options, result.Warnings))
        {
            var changes = properties.Differences(project.Info);
            if (changes.Count == 0)
            {
                result.Files.Add(new ProjectUpdate(path, project.Name, [], false, "no change"));
                continue;
            }
            if (!commit)
            {
                result.Files.Add(new ProjectUpdate(path, project.Name, changes, false, "would be updated"));
                continue;
            }
            try
            {
                if (options.Backup) File.Copy(path, path + ".bak", overwrite: true);
                properties.ApplyTo(project.Info);
                ProjectFile.Save(project, path);
                result.Files.Add(new ProjectUpdate(path, project.Name, changes, true, "updated"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Warnings.Add($"{Path.GetFileName(path)}: {ex.Message}");
                result.Files.Add(new ProjectUpdate(path, project.Name, changes, false, "could not be written"));
            }
        }
        return result;
    }

    /// <summary>
    /// Renames maps across a folder of projects: the "search and replace" a workshop needs when a naming convention changes
    /// ("KF" to "KF_", or a part number in every name). Only the name is touched, and only when it matches; nothing else in
    /// the file changes. Same safety rules as the property update: a dry run by default, a .bak when it writes.
    /// </summary>
    public static BatchUpdateResult RenameMaps(string folder, string from, string to, bool commit = false,
        Options? options = null)
    {
        options ??= new Options();
        if (from.Length == 0) throw new ArgumentException("A pattern to search for is required.", nameof(from));
        var result = new BatchUpdateResult([], []);

        foreach (var (path, project) in Load(folder, options, result.Warnings))
        {
            var changes = new List<string>();
            var targets = new List<MapDefinition>();
            foreach (var map in project.Maps)
            {
                string renamed = Replace(map.Name, from, to);
                if (renamed == map.Name) continue;
                changes.Add($"{map.Name} → {renamed}");
                targets.Add(map);
            }
            if (changes.Count == 0)
            {
                result.Files.Add(new ProjectUpdate(path, project.Name, [], false, "no change"));
                continue;
            }
            if (!commit)
            {
                result.Files.Add(new ProjectUpdate(path, project.Name, changes, false, "would be renamed"));
                continue;
            }
            try
            {
                if (options.Backup) File.Copy(path, path + ".bak", overwrite: true);
                int i = 0;
                foreach (var map in targets) map.Name = changes[i++].Split(" → ")[1];
                ProjectFile.Save(project, path);
                result.Files.Add(new ProjectUpdate(path, project.Name, changes, true, "renamed"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Warnings.Add($"{Path.GetFileName(path)}: {ex.Message}");
                result.Files.Add(new ProjectUpdate(path, project.Name, changes, false, "could not be written"));
            }
        }
        return result;
    }

    /// <summary>Plain case-insensitive replace, or a wildcard pattern: <c>*</c> keeps the matched text in the result.</summary>
    private static string Replace(string name, string from, string to)
    {
        if (!from.Contains('*')) return name.Replace(from, to, StringComparison.OrdinalIgnoreCase);
        // "KF*" → "KF_*" renames KFMIOP into KF_MIOP: the wildcard captures whatever it matched
        int star = from.IndexOf('*');
        string prefix = from[..star], suffix = from[(star + 1)..];
        if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return name;
        int take = name.Length - prefix.Length - suffix.Length;
        if (take < 0) return name;
        string middle = name.Substring(prefix.Length, take);
        return to.Replace("*", middle, StringComparison.Ordinal);
    }

    /// <summary>Copies the descriptive properties of one project onto every other project in a folder.</summary>
    public static BatchUpdateResult CloneProperties(string sourcePath, string folder, bool commit = false, Options? options = null)
    {
        var source = ProjectFile.Load(sourcePath);
        var properties = ProjectPropertiesFile.From(source.Info, Path.GetFileName(sourcePath));
        var result = ApplyProperties(folder, properties, commit, options);
        // the source itself is never rewritten by its own clone
        result.Files.RemoveAll(f => string.Equals(Path.GetFullPath(f.Path), Path.GetFullPath(sourcePath), StringComparison.OrdinalIgnoreCase));
        return result;
    }

    private static List<(string Path, Project Project)> Load(string folder, Options options, List<string> warnings)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"No such folder: {folder}");
        var search = options.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var loaded = new List<(string, Project)>();
        foreach (string path in Directory.EnumerateFiles(folder, "*" + ProjectFile.Extension, search)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            Project project;
            try
            {
                project = ProjectFile.Load(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException
                                          or System.Text.Json.JsonException or InvalidDataException)
            {
                warnings.Add($"{Path.GetFileName(path)}: {ex.Message}");
                continue;
            }
            if (options.OnlyMatching.Length > 0
                && !project.Info.EcuName.Contains(options.OnlyMatching, StringComparison.OrdinalIgnoreCase)
                && !project.Info.SoftwareNumber.Contains(options.OnlyMatching, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            loaded.Add((path, project));
        }
        return loaded;
    }
}
