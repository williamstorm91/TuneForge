using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Identification;

/// <summary>One file in a folder scan.</summary>
public sealed record ScannedFile(
    string Path,
    long Size,
    string Sha256,
    EcuIdentity Identity,
    int MapsNamed,
    string Note);

/// <summary>
/// A workshop's originals live in one folder, and the first question about a new read is always "what is this and do I
/// have definitions for it". This walks a folder, identifies each binary and, when a map database is supplied, says how
/// many of its maps that database names.
/// </summary>
public static class FolderScan
{
    /// <summary>What a folder of ECU reads actually contains.</summary>
    private static readonly string[] BinaryExtensions = [".bin", ".ori", ".mod", ".bak", ".hex", ".s19"];

    /// <summary>Description files, which are not reads but can be identified the same way when asked for.</summary>
    private static readonly string[] DescriptionExtensions = [".a2l", ".dam", ".kp", ".csv"];

    public sealed class Options
    {
        /// <summary>Files bigger than this are skipped: a 40 MB bootloader dump is not an engine calibration.</summary>
        public long MaxBytes { get; set; } = 16 * 1024 * 1024;

        /// <summary>Recurse into subfolders.</summary>
        public bool Recursive { get; set; } = true;

        /// <summary>Only consider these extensions; empty = ECU reads (.bin, .ori, .mod, .bak, .hex, .s19).</summary>
        public string[] Extensions { get; set; } = [];

        /// <summary>Also list description files (.a2l, .dam, .kp, .csv) - they name their ECU in text, not in code.</summary>
        public bool IncludeDescriptions { get; set; }
    }

    public static List<ScannedFile> Run(string folder, MapDatabase? database = null, Options? options = null)
    {
        options ??= new Options();
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"No such folder: {folder}");
        var exts = new HashSet<string>(
            options.Extensions.Length > 0 ? options.Extensions
            : options.IncludeDescriptions ? [.. BinaryExtensions, .. DescriptionExtensions]
            : BinaryExtensions, StringComparer.OrdinalIgnoreCase);
        var search = options.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var results = new List<ScannedFile>();

        foreach (string path in Directory.EnumerateFiles(folder, "*", search).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (!exts.Contains(System.IO.Path.GetExtension(path))) continue;
            long size;
            try { size = new FileInfo(path).Length; }
            catch (IOException) { continue; }
            if (size == 0) continue;
            if (size > options.MaxBytes)
            {
                results.Add(new ScannedFile(path, size, "", new EcuIdentity(), 0, $"skipped: {size:N0} bytes is larger than the {options.MaxBytes:N0}-byte limit"));
                continue;
            }

            try
            {
                byte[] data = File.ReadAllBytes(path);
                var sha = Convert.ToHexString(SHA256.HashData(data))[..16];
                var image = new BinaryImage(data);
                var identity = EcuIdentifier.Identify(image);
                int named = 0;
                string note = "";
                if (database != null)
                {
                    var applied = database.Apply(image);
                    named = applied.Matches.Count;
                    note = applied.Matches.Count == 0
                        ? "no rule applied"
                        : $"{applied.PositionMatches} by position, {applied.ShapeMatches} by shape";
                }
                results.Add(new ScannedFile(path, size, sha, identity, named, note));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException)
            {
                results.Add(new ScannedFile(path, size, "", new EcuIdentity(), 0, "unreadable: " + ex.Message));
            }
        }
        return results;
    }

    /// <summary>The scan as CSV, one line per file, for a spreadsheet.</summary>
    public static string ToCsv(IEnumerable<ScannedFile> files, string rootFolder = "")
    {
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

        var sb = new StringBuilder();
        sb.AppendLine("file,size,sha256,manufacturer,family,confidence,part numbers,software,maps,note");
        foreach (var f in files)
        {
            string name = rootFolder.Length > 0 && f.Path.StartsWith(rootFolder, StringComparison.OrdinalIgnoreCase)
                ? f.Path[rootFolder.Length..].TrimStart('\\', '/')
                : Path.GetFileName(f.Path);
            sb.AppendLine(string.Join(",",
                Q(name), f.Size.ToString(CultureInfo.InvariantCulture), Q(f.Sha256),
                Q(f.Identity.Manufacturer), Q(f.Identity.Family), f.Identity.Confidence.ToString(CultureInfo.InvariantCulture),
                Q(string.Join(" | ", f.Identity.PartNumbers)), Q(string.Join(" | ", f.Identity.Software.Take(2))),
                f.MapsNamed.ToString(CultureInfo.InvariantCulture), Q(f.Note)));
        }
        return sb.ToString();
    }
}
