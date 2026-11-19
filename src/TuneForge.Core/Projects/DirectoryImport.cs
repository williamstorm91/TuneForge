using System.Security.Cryptography;
using TuneForge.Core.Binary;
using TuneForge.Core.Identification;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Projects;

public enum ImportStatus
{
    /// <summary>The file would become a project; nothing has been written.</summary>
    Planned,
    Created,
    /// <summary>A project in the target folder already holds this exact read.</summary>
    AlreadyImported,
    /// <summary>Not a usable read (too big, empty, not a firmware file), or outside the run.</summary>
    Skipped,
    Failed,
}

/// <summary>One file of an import run: what it is, where its project went, and why nothing happened when nothing did.</summary>
public sealed record ImportOutcome(
    string SourcePath,
    string Sha256,
    EcuIdentity Identity,
    string? ProjectPath,
    ImportStatus Status,
    string Note)
{
    public string Name => Path.GetFileName(SourcePath);
    public bool Written => Status == ImportStatus.Created;
}

public sealed class ImportDirectoryOptions
{
    /// <summary>Where the projects go. Empty means the source folder, which keeps a workshop's folder self-contained.</summary>
    public string OutputFolder { get; set; } = "";

    public bool Recursive { get; set; } = true;

    /// <summary>Files above this are skipped: a full flash read is not an engine calibration.</summary>
    public long MaxBytes { get; set; } = 16 * 1024 * 1024;

    /// <summary>Skip files whose exact bytes are already a version in some project in the output folder.</summary>
    public bool SkipKnown { get; set; } = true;

    /// <summary>Only these extensions; empty means the usual read extensions (.bin, .ori, .mod, .bak, .hex, .s19).</summary>
    public string[] Extensions { get; set; } = [];
}

/// <summary>
/// Turns a folder of ECU reads into projects - WinOLS calls it "Import directory". Every file is identified and becomes a
/// project with an Original and a first working version, so what a shop already has on disk can be searched, compared and
/// worked on without opening each file by hand.
///
/// It does not write anything unless asked to, and it never overwrites: a project whose bytes are already in the folder is
/// reported rather than imported twice, and a name that is taken gets a number. Definitions are passed in as a function of
/// the image, because map files are read against the file they describe (an .a2l or .kp names addresses, not a file name).
/// </summary>
public static class ImportDirectory
{
    public static IReadOnlyList<ImportOutcome> Run(
        string folder,
        ImportDirectoryOptions? options = null,
        Func<BinaryImage, IEnumerable<MapDefinition>>? definitions = null,
        bool commit = false)
    {
        options ??= new ImportDirectoryOptions();
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"No such folder: {folder}");

        string output = string.IsNullOrWhiteSpace(options.OutputFolder) ? folder : options.OutputFolder;
        var known = options.SkipKnown ? KnownReads(output) : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<ImportOutcome>();

        var scan = FolderScan.Run(folder, null, new FolderScan.Options
        {
            Recursive = options.Recursive,
            MaxBytes = options.MaxBytes,
            Extensions = options.Extensions,
        });

        foreach (var file in scan)
        {
            if (file.Note.Length > 0)
            {
                results.Add(new ImportOutcome(file.Path, file.Sha256, file.Identity, null, ImportStatus.Skipped, file.Note));
                continue;
            }
            try
            {
                var fw = FirmwareFile.Load(file.Path);
                if (fw.Data.Length == 0) throw new InvalidDataException("the file is empty");
                // the full hash, not the scanner's short one: an import must not mistake one read for another
                string sha256 = Convert.ToHexString(SHA256.HashData(fw.Data));
                if (known.TryGetValue(sha256, out var holder))
                {
                    results.Add(new ImportOutcome(file.Path, sha256, file.Identity, holder, ImportStatus.AlreadyImported,
                        $"{Path.GetFileName(holder)} already holds this read"));
                    continue;
                }

                var project = Project.FromBinary(fw.Data, Path.GetFileNameWithoutExtension(file.Path), Path.GetFileName(file.Path));
                project.BaseAddress = fw.BaseAddress;
                project.SourceFormat = fw.Format;
                project.Info.EcuManufacturer = file.Identity.Manufacturer;
                project.Info.EcuName = file.Identity.Family;
                project.Info.HardwareNumber = file.Identity.PartNumbers.FirstOrDefault() ?? "";
                project.Info.SoftwareNumber = file.Identity.Software.FirstOrDefault() ?? "";
                project.Info.Notes = file.Identity.Summary == "(unknown type)" ? "" : $"Identified as {file.Identity.Summary} ({file.Identity.Confidence}% confidence).";
                if (definitions != null) project.Maps.AddRange(definitions(project.Original.Image).Select(m => m.Clone()));

                string target = TargetPath(output, project.Name, taken);
                taken.Add(target);
                if (!commit)
                {
                    results.Add(new ImportOutcome(file.Path, sha256, file.Identity, null, ImportStatus.Planned,
                        $"{project.Maps.Count} map(s); would be written to {Path.GetFileName(target)}"));
                    continue;
                }

                ProjectFile.Save(project, target);
                known[sha256] = target;
                results.Add(new ImportOutcome(file.Path, sha256, file.Identity, target, ImportStatus.Created,
                    $"{project.Maps.Count} map(s)"));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                           or FormatException or System.Text.Json.JsonException)
            {
                results.Add(new ImportOutcome(file.Path, file.Sha256, file.Identity, null, ImportStatus.Failed, ex.Message));
            }
        }
        return results;
    }

    /// <summary>
    /// Every read the projects in a folder already hold: hash to project path. A project that cannot be read is reported
    /// by its own run, so it is passed over here rather than stopping an import.
    /// </summary>
    public static Dictionary<string, string> KnownReads(string folder)
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(folder)) return known;
        foreach (string path in Directory.EnumerateFiles(folder, "*.tfp", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var project = ProjectFile.Load(path);
                foreach (var version in project.Versions) known[version.Image.Sha256()] = path;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                           or FormatException or System.Text.Json.JsonException)
            {
                // unreadable project: not this run's business, and importing must not stop because of it
            }
        }
        return known;
    }

    /// <summary>A free file name for a project: the read's own name, then "(2)", "(3)" … when that one is taken.</summary>
    public static string TargetPath(string folder, string name, ISet<string>? taken = null)
    {
        string safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        if (safe.Length == 0) safe = "project";
        string candidate = Path.Combine(folder, safe + ProjectFile.Extension);
        for (int n = 2; File.Exists(candidate) || (taken?.Contains(candidate) ?? false); n++)
            candidate = Path.Combine(folder, $"{safe} ({n}){ProjectFile.Extension}");
        return candidate;
    }

    /// <summary>One line per file for a console: what it was, what happened, and why.</summary>
    public static string ToLines(IEnumerable<ImportOutcome> outcomes)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var o in outcomes)
        {
            string what = o.Status switch
            {
                ImportStatus.Created => $"created {Path.GetFileName(o.ProjectPath!)}",
                ImportStatus.Planned => "would import",
                ImportStatus.AlreadyImported => "already imported",
                ImportStatus.Skipped => "skipped",
                _ => "failed",
            };
            sb.AppendLine($"  {o.Name,-32} {o.Identity.Summary,-22} {what}{(o.Note.Length > 0 ? $": {o.Note}" : "")}");
        }
        return sb.ToString();
    }
}
