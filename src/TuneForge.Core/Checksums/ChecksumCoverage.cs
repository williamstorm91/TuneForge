using TuneForge.Core.Binary;
using TuneForge.Core.Identification;

namespace TuneForge.Core.Checksums;

/// <summary>One file's verdict in a coverage sweep.</summary>
public sealed record CoverageRow(
    string Path,
    long Size,
    string Family,
    string Engine,
    int Structures,
    int InvalidBefore,
    int InvalidAfter,
    string Note)
{
    public bool HadRule => Engine != "none";
    public bool VerifiedFirstTime => HadRule && InvalidBefore == 0;
    public bool WasCorrected => HadRule && InvalidBefore > 0 && InvalidAfter == 0;
    public bool CouldNotCorrect => HadRule && InvalidAfter > 0;
}

/// <summary>
/// Measures checksum coverage over a folder of real reads, and measures the correction at the same time: every file whose
/// checksums do not hold is corrected in memory and asked again. Nothing is written.
///
/// This exists because "it works on all ECUs" is a claim, and a claim needs a denominator. The report says, per file,
/// which engine could read the checksum layout, how many structures were wrong, and whether the fixer put them right -
/// so a family without a reader shows up as a count of files rather than as silence.
/// </summary>
public sealed class CoverageReport(List<CoverageRow> rows)
{
    public IReadOnlyList<CoverageRow> Rows { get; } = rows;

    public int Files => Rows.Count;
    public int WithRule => Rows.Count(r => r.HadRule);
    public int VerifiedFirstTime => Rows.Count(r => r.VerifiedFirstTime);
    public int Corrected => Rows.Count(r => r.WasCorrected);
    public int FailedToCorrect => Rows.Count(r => r.CouldNotCorrect);
    public double PercentWithRule => Files == 0 ? 0 : 100.0 * WithRule / Files;
    public double PercentCorrectedOfBroken => WithRule - VerifiedFirstTime == 0 ? 100 : 100.0 * Corrected / (WithRule - VerifiedFirstTime);

    public string Summary()
    {
        string pct(double v) => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " %";
        return $"{Files:N0} file(s): {WithRule:N0} have a checksum layout this build can read ({pct(PercentWithRule)}), " +
               $"{VerifiedFirstTime:N0} verified as they are, {Corrected:N0} were out of balance and corrected " +
               $"({pct(PercentCorrectedOfBroken)} of the broken ones), {FailedToCorrect:N0} could not be corrected, " +
               $"{Files - WithRule:N0} have no reader yet";
    }

    /// <summary>Per-engine counts, the table a shop wants: which families are covered and which are not.</summary>
    public IEnumerable<(string Engine, int Files, int Verified, int Corrected, int Failed)> ByEngine() =>
        Rows.GroupBy(r => r.Engine)
            .OrderByDescending(g => g.Count())
            .Select(g => (g.Key, g.Count(), g.Count(r => r.VerifiedFirstTime), g.Count(r => r.WasCorrected), g.Count(r => r.CouldNotCorrect)));

    /// <summary>Per-family counts for the files no engine claimed, so the gap has names on it.</summary>
    public IEnumerable<(string Family, int Files)> Gaps() =>
        Rows.Where(r => !r.HadRule)
            .GroupBy(r => r.Family.Length > 0 ? r.Family : "(unidentified)")
            .OrderByDescending(g => g.Count())
            .Select(g => (g.Key, g.Count()));

    public string ToCsv()
    {
        var sb = new System.Text.StringBuilder("path,size,family,engine,structures,invalid_before,invalid_after,note\n");
        foreach (var r in Rows)
            sb.AppendLine($"\"{r.Path.Replace("\"", "'")}\",{r.Size},{r.Family},{r.Engine},{r.Structures}," +
                          $"{r.InvalidBefore},{r.InvalidAfter},\"{r.Note.Replace("\"", "'")}\"");
        return sb.ToString();
    }
}

public static class ChecksumCoverage
{
    public sealed class Options
    {
        public long MinBytes { get; set; } = 0x8000;
        public long MaxBytes { get; set; } = 8L * 1024 * 1024;
        /// <summary>Extensions to read; empty = every extension not in <see cref="Exclude"/>.</summary>
        public string[] Extensions { get; set; } = ["bin", "ori", "mod", "org"];
        /// <summary>Never read as a ROM (only used when <see cref="Extensions"/> is empty): archives, pictures,
        /// documents, programs and map definitions that share folders with reads.</summary>
        public string[] Exclude { get; set; } = NotReads;
        public bool IncludeGenericDetector { get; set; } = true;

        /// <summary>Every extension, minus the ones that are known not to be reads. Shops name reads *.044, *.std, *.mix …</summary>
        public static Options AllExtensions() => new() { Extensions = [] };
    }

    public static readonly string[] NotReads =
    [
        "zip", "rar", "7z", "gz", "tgz", "cab", "arj", "lzh", "jpg", "jpeg", "png", "gif", "bmp", "tif", "tiff", "ico", "psd",
        "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "rtf", "txt", "htm", "html", "mht", "xml", "csv", "ini", "log",
        "nfo", "url", "lnk", "exe", "dll", "com", "bat", "msi", "sys", "ocx", "chm", "hlp", "mp3", "wav", "avi", "wmv", "mpg",
        "mp4", "mov", "swf", "a2l", "kp", "dam", "xdf", "ols", "tfp", "json", "db", "mdb", "dlcnt", "md",
    ];

    public static CoverageReport Sweep(string folder, Options? options = null)
    {
        options ??= new Options();
        var rows = new List<CoverageRow>();
        foreach (string path in System.IO.Directory.EnumerateFiles(folder, "*", System.IO.SearchOption.AllDirectories))
        {
            string ext = System.IO.Path.GetExtension(path).TrimStart('.');
            if (options.Extensions.Length > 0 ? !options.Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase)
                                              : options.Exclude.Contains(ext, StringComparer.OrdinalIgnoreCase))
                continue;
            byte[] data;
            try { data = System.IO.File.ReadAllBytes(path); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { continue; }
            if (data.Length < options.MinBytes || data.Length > options.MaxBytes) continue;
            rows.Add(Check(path, data, options));
        }
        rows.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return new CoverageReport(rows);
    }

    public static CoverageRow Check(string path, byte[] data, Options? options = null)
    {
        options ??= new Options();
        var image = new BinaryImage(data);
        string family;
        try { family = EcuIdentifier.Identify(image).Family; }
        catch (Exception) { family = ""; }

        // the same readers, in the same order, as the app's badge and "Correct checksums now"
        var before = ChecksumAuto.Inspect(image, null, options.IncludeGenericDetector);
        if (!before.HasReader) return new CoverageRow(path, data.Length, family, "none", 0, 0, 0, before.Note);
        int after = before.Invalid == 0 ? 0 : ChecksumAuto.Fix(image, null, options.IncludeGenericDetector).After.Invalid;
        return new CoverageRow(path, data.Length, family, before.Engine, before.Structures, before.Invalid, after, "");
    }
}
