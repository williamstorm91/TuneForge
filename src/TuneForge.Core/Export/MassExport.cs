using System.Globalization;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using TuneForge.Core.Compare;
using TuneForge.Core.Projects;

namespace TuneForge.Core.Export;

/// <summary>What happened to one version of a mass export.</summary>
public sealed record ExportedVersion(
    string Version,
    string Path,
    long Bytes,
    int ChecksumBlocksCorrected,
    int ChangedCells,
    string Note);

/// <summary>The result of a mass export.</summary>
public sealed record MassExportResult(List<ExportedVersion> Versions, string IndexPath, List<string> Warnings)
{
    public int Written => Versions.Count(v => v.Note.Length == 0);
}

/// <summary>
/// Exports every version of a project at once, in one run, with the checksums corrected and an index of what changed.
/// A workshop's hand-over is "here are the stage files"; doing it one version at a time invites exporting the wrong file
/// with stale checksums.
///
/// The original is optional: exporting it is useful (it proves which file the rest came from) but it is not a tune, so it
/// is a switch. Every version is written in the source's own format - BIN, Intel HEX or S-record - because the tool that
/// flashes it decides that, not this one.
/// </summary>
public static class MassExport
{
    public sealed class Options
    {
        public bool IncludeOriginal { get; set; } = true;

        /// <summary>Correct checksums before writing. Versions whose checksums cannot be corrected are still written, and say so.</summary>
        public bool CorrectChecksums { get; set; } = true;

        /// <summary>Write the index as HTML as well as CSV.</summary>
        public bool WriteIndex { get; set; } = true;

        /// <summary>Prefix for every file, so a folder of hand-overs stays readable.</summary>
        public string Prefix { get; set; } = "";

        /// <summary>Skip a version whose file already exists.</summary>
        public bool SkipExisting { get; set; }
    }

    public static MassExportResult Run(Project project, string outputFolder, Options? options = null)
    {
        options ??= new Options();
        Directory.CreateDirectory(outputFolder);
        var warnings = new List<string>();
        var exported = new List<ExportedVersion>();

        foreach (var version in project.Versions)
        {
            bool isOriginal = ReferenceEquals(version, project.Original);
            if (isOriginal && !options.IncludeOriginal) continue;

            string name = SafeName((options.Prefix.Length > 0 ? options.Prefix + "_" : "") + project.Name + "_" + version.Name);
            string path = Path.Combine(outputFolder, name + Extension(project.SourceFormat));
            if (options.SkipExisting && File.Exists(path))
            {
                exported.Add(new ExportedVersion(version.Name, path, 0, 0, 0, "skipped: the file exists"));
                continue;
            }

            // work on a copy: correcting checksums must not change the project's own version
            var image = version.Image.Clone();
            int corrected = 0, changedCells = 0;
            string note = "";
            if (!isOriginal && options.CorrectChecksums)
            {
                if (project.Checksums.Count == 0)
                    note = "no checksums defined: written uncorrected";
                else
                {
                    corrected = ChecksumEngine.FixAll(image, project.Checksums);
                    var after = ChecksumEngine.VerifyAll(image, project.Checksums);
                    int bad = after.Count(r => !r.IsValid);
                    if (bad > 0) note = $"{bad} checksum(s) still wrong after correcting";
                }
            }

            if (!isOriginal)
                changedCells = BinaryDiff.ChangedMaps(project.Original.Image, image, project.Maps).Sum(c => c.ChangedCells);

            try
            {
                FirmwareFile.Save(path, image.Span, project.BaseAddress, project.SourceFormat);
                exported.Add(new ExportedVersion(version.Name, path, image.Length, corrected, changedCells, note));
                if (note.Length > 0) warnings.Add($"{version.Name}: {note}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                exported.Add(new ExportedVersion(version.Name, path, 0, 0, 0, "could not be written: " + ex.Message));
                warnings.Add($"{version.Name}: {ex.Message}");
            }
        }

        string indexPath = "";
        if (options.WriteIndex && exported.Count > 0)
        {
            indexPath = Path.Combine(outputFolder, SafeName(project.Name) + "-index.csv");
            File.WriteAllText(indexPath, IndexCsv(project, exported));
            string html = Path.Combine(outputFolder, SafeName(project.Name) + "-index.html");
            File.WriteAllText(html, IndexHtml(project, exported));
        }
        return new MassExportResult(exported, indexPath, warnings);
    }

    /// <summary>One line per exported file, for a spreadsheet or a customer email.</summary>
    public static string IndexCsv(Project project, IEnumerable<ExportedVersion> versions)
    {
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.AppendLine("file,version,bytes,checksums corrected,cells changed,note");
        foreach (var v in versions)
            sb.AppendLine(string.Join(",", Q(Path.GetFileName(v.Path)), Q(v.Version),
                v.Bytes.ToString(CultureInfo.InvariantCulture), v.ChecksumBlocksCorrected.ToString(CultureInfo.InvariantCulture),
                v.ChangedCells.ToString(CultureInfo.InvariantCulture), Q(v.Note)));
        return sb.ToString();
    }

    /// <summary>The index as a page that can be attached to the hand-over.</summary>
    public static string IndexHtml(Project project, IEnumerable<ExportedVersion> versions)
    {
        static string E(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        var sb = new StringBuilder();
        sb.Append("<!doctype html><meta charset=\"utf-8\"><title>").Append(E(project.Name)).Append(" — files</title>");
        sb.Append("<style>body{font:14px system-ui;margin:32px;color:#111}h1{font-size:20px}").Append("table{border-collapse:collapse;margin-top:16px}").Append("th,td{padding:6px 12px;border-bottom:1px solid #ddd;text-align:left}").Append("th{color:#666;font-size:12px;text-transform:uppercase}.warn{color:#a00}</style>");
        sb.Append("<h1>").Append(E(project.Name)).Append("</h1>");
        sb.Append("<div>").Append(versions.Count()).Append(" file(s) · ").Append(E(project.Info.EcuName)).Append(' ')
          .Append(E(project.Info.SoftwareNumber)).Append(' ').Append(E(project.Info.Customer)).Append("</div>");
        sb.Append("<table><tr><th>File</th><th>Version</th><th>Size</th><th>Checksums</th><th>Cells changed</th><th>Note</th></tr>");
        foreach (var v in versions)
        {
            sb.Append("<tr><td>").Append(E(Path.GetFileName(v.Path))).Append("</td><td>").Append(E(v.Version))
              .Append("</td><td>").Append(v.Bytes.ToString("N0", CultureInfo.InvariantCulture))
              .Append("</td><td>").Append(v.ChecksumBlocksCorrected > 0 ? v.ChecksumBlocksCorrected + " corrected" : "—")
              .Append("</td><td>").Append(v.ChangedCells.ToString("N0", CultureInfo.InvariantCulture))
              .Append("</td><td class=\"warn\">").Append(E(v.Note)).Append("</td></tr>");
        }
        sb.Append("</table>");
        return sb.ToString();
    }

    private static string Extension(FirmwareFormat format) => format switch
    {
        FirmwareFormat.IntelHex => ".hex",
        FirmwareFormat.SRecord => ".s19",
        _ => ".bin",
    };

    internal static string SafeName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 || c is ' ' ? '_' : c);
        string result = sb.ToString().Trim('_', '.');
        return result.Length == 0 ? "export" : result;
    }
}
