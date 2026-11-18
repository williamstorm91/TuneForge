using TuneForge.Core.Scripting;

namespace TuneForge.Core.Projects;

/// <summary>One project of a scripted batch.</summary>
public sealed record ProjectScriptUpdate(string Path, string Project, string Version, bool Ok, bool Written, int CellsChanged, List<string> Errors)
{
    public string Note => !Ok ? "failed" : Written ? $"written, {CellsChanged} cell(s)" : CellsChanged == 0 ? "no change" : $"would change {CellsChanged} cell(s)";
}

/// <summary>What a scripted batch did, or would do.</summary>
public sealed record ProjectScriptResult(List<ProjectScriptUpdate> Files, List<string> Warnings)
{
    public int Written => Files.Count(f => f.Written);
    public int Changed => Files.Count(f => f.Ok && f.CellsChanged > 0);
}

/// <summary>
/// Runs a script over every project in a folder - the same <c>.tfs</c> language the editor and `tf-inspect script` use, so a
/// workshop's "add 3 % everywhere and fix the checksums" can be applied to twenty files instead of one.
///
/// It applies to each project's **latest version** with that project's own maps and checksums: a script names maps, and names
/// only mean something inside the project they came from. Nothing is written without <c>commit</c>, and each rewritten
/// project gets a <c>.bak</c>, for the same reason as the other batch operations.
/// </summary>
public static class ProjectScript
{
    public static ProjectScriptResult Run(string folder, string script, bool commit = false, ProjectBatch.Options? options = null)
    {
        options ??= new ProjectBatch.Options();
        var result = new ProjectScriptResult([], []);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"No such folder: {folder}");
        var search = options.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;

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
                result.Warnings.Add($"{Path.GetFileName(path)}: {ex.Message}");
                continue;
            }
            if (options.OnlyMatching.Length > 0
                && !project.Info.EcuName.Contains(options.OnlyMatching, StringComparison.OrdinalIgnoreCase)
                && !project.Info.SoftwareNumber.Contains(options.OnlyMatching, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var version = project.Versions.Count > 0 ? project.Versions[^1] : null;
            if (version == null)
            {
                result.Files.Add(new ProjectScriptUpdate(path, project.Name, "", true, false, 0, []));
                continue;
            }

            // a dry run works on a copy: the report has to be computed from real values, and the project must not change
            var target = commit ? version.Image : version.Image.Clone();
            var context = new ScriptContext(target, project.Maps) { DryRun = !commit };
            context.Checksums.AddRange(project.Checksums);
            var outcome = MapScript.Run(script, context);

            if (!outcome.Ok)
            {
                result.Files.Add(new ProjectScriptUpdate(path, project.Name, version.Name, false, false, 0, [.. outcome.Errors]));
                result.Warnings.Add($"{Path.GetFileName(path)}: {outcome.Errors.FirstOrDefault() ?? "failed"}");
                continue;
            }
            if (!commit || outcome.CellsChanged == 0)
            {
                result.Files.Add(new ProjectScriptUpdate(path, project.Name, version.Name, true, false, outcome.CellsChanged, []));
                continue;
            }

            try
            {
                if (options.Backup) File.Copy(path, path + ".bak", overwrite: true);
                ProjectFile.Save(project, path);
                result.Files.Add(new ProjectScriptUpdate(path, project.Name, version.Name, true, true, outcome.CellsChanged, []));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Warnings.Add($"{Path.GetFileName(path)}: {ex.Message}");
                result.Files.Add(new ProjectScriptUpdate(path, project.Name, version.Name, true, false, outcome.CellsChanged, []));
            }
        }
        return result;
    }
}
