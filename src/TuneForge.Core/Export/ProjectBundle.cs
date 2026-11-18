using System.IO.Compression;
using System.Text;
using TuneForge.Core.Compare;
using TuneForge.Core.Import;
using TuneForge.Core.Projects;

namespace TuneForge.Core.Export;

/// <summary>
/// A project as one file to send to somebody: the binary, the definitions, the properties and a change report, zipped.
///
/// There is no such thing as attaching a file to a `mailto:` link, so "send as mail" is really "make one thing that is
/// obviously safe to attach, then open the mail program". The bundle holds no licence key and no customer credentials -
/// only what the recipient needs to look at the file.
/// </summary>
public static class ProjectBundle
{
    /// <summary>Writes the bundle and returns the entries it contains.</summary>
    public static List<string> Create(Project project, ProjectVersion version, string zipPath)
    {
        var entries = new List<string>();
        string? folder = Path.GetDirectoryName(zipPath);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        if (File.Exists(zipPath)) File.Delete(zipPath);

        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        string stem = SafeStem(project.Name + "_" + version.Name);

        void Add(string name, byte[] bytes)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var stream = entry.Open();
            stream.Write(bytes);
            entries.Add(name);
        }

        Add(stem + ".bin", version.Image.ToArray());
        Add("properties.json", Encoding.UTF8.GetBytes(ProjectPropertiesFile.From(project.Info, stem).ToJson()));

        if (project.Maps.Count > 0)
        {
            string csv = Path.Combine(Path.GetTempPath(), "tf_bundle_" + Guid.NewGuid().ToString("N") + ".csv");
            try
            {
                WinOlsCsv.Save(csv, project.Maps, new WinOlsCsv.Options());
                Add("maps.csv", File.ReadAllBytes(csv));
            }
            finally { try { File.Delete(csv); } catch (IOException) { } }
        }

        // the change report is what the recipient reads first, so it is generated even when nothing changed
        var report = CompareReport.Build(project, project.Original, version);
        Add("change-report.html", Encoding.UTF8.GetBytes(report.ToHtml()));
        return entries;
    }

    /// <summary>A subject line a customer can read, and a body that says what is inside.</summary>
    public static (string Subject, string Body) MailText(Project project, ProjectVersion version, string bundlePath)
    {
        var info = project.Info;
        string subject = $"TuneForge: {project.Name} — {version.Name}";
        var body = new StringBuilder();
        body.AppendLine("Hello,");
        body.AppendLine();
        body.AppendLine("attached is the TuneForge bundle:");
        body.AppendLine();
        body.AppendLine($"  project   {project.Name}");
        if (info.VehicleType.Length > 0) body.AppendLine($"  vehicle   {info.VehicleType}");
        if (info.EcuName.Length > 0) body.AppendLine($"  ECU       {info.EcuName} {info.SoftwareNumber}".TrimEnd());
        body.AppendLine($"  version   {version.Name}");
        body.AppendLine($"  file      {Path.GetFileName(bundlePath)}");
        body.AppendLine();
        body.AppendLine("Inside the zip: the binary, the map definitions as a WinOLS map list, the project properties,");
        body.AppendLine("and change-report.html, which lists every map that differs from the original.");
        body.AppendLine();
        body.AppendLine("Best regards");
        return (subject, body.ToString());
    }

    private static string SafeStem(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c);
        string stem = sb.ToString().Trim('_', '.');
        return stem.Length == 0 ? "tuneforge" : stem;
    }
}
