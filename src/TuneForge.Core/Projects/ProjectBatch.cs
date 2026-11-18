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
