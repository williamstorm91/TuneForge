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
        var sb = new System.Text.StringBuilder("file,size,family,engine,structures,invalid_before,invalid_after,note\n");
        foreach (var r in Rows)
            sb.AppendLine($"{System.IO.Path.GetFileName(r.Path)},{r.Size},{r.Family},{r.Engine},{r.Structures}," +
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
        public string[] Extensions { get; set; } = ["bin", "ori", "mod", "org"];
        public bool IncludeGenericDetector { get; set; } = true;
    }

    public static CoverageReport Sweep(string folder, Options? options = null)
    {
        options ??= new Options();
        var rows = new List<CoverageRow>();
        foreach (string path in System.IO.Directory.EnumerateFiles(folder, "*", System.IO.SearchOption.AllDirectories))
        {
            if (options.Extensions.Length > 0 &&
                !options.Extensions.Contains(System.IO.Path.GetExtension(path).TrimStart('.'), StringComparer.OrdinalIgnoreCase))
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

        try
        {
            var edc16 = Edc16Scanner.Scan(image.Span);
            if (edc16.Regions.Count > 0)
            {
                int before = edc16.Regions.Count - edc16.VerifiedCount;
                if (before > 0) Edc16Scanner.Fix(image, edc16.Regions);
                int after = Edc16Scanner.Scan(image.Span).Regions.Count(r => !r.Valid);
                return new CoverageRow(path, data.Length, family, "edc16", edc16.Regions.Count, before, after, "");
            }

            var medc17 = Medc17Scanner.Scan(image.Span);
            if (medc17.Blocks.Count > 0)
            {
                int before = medc17.CheckableCount - medc17.VerifiedCount;
                int after = before;
                if (before > 0) after = Medc17Fixer.Fix(image, medc17.Blocks).StillInvalid;
                return new CoverageRow(path, data.Length, family, "medc17", medc17.CheckableCount, before, after, "");
            }

            var edc15 = Edc15Scanner.Scan(image.Span);
            if (edc15.Regions.Count > 0)
            {
                int before = edc15.Regions.Count(r => !r.Empty && !r.Valid);
                if (before > 0) Edc15Scanner.Fix(image, edc15.Regions);
                int after = Edc15Scanner.Scan(image.Span).Regions.Count(r => !r.Empty && !r.Valid);
                return new CoverageRow(path, data.Length, family, "edc15", edc15.CheckableCount, before, after, "");
            }

            try
            {
                var layout = ChecksumLayout.FromMe7Rom(image.Span, 0x00800000, System.IO.Path.GetFileName(path));
                var results = layout.Verify(image);
                int before = results.Count(r => !r.IsValid);
                if (before > 0) ChecksumEngine.FixAll(image, layout.Blocks);
                int after = layout.Verify(image).Count(r => !r.IsValid);
                return new CoverageRow(path, data.Length, family, "me7", results.Count, before, after, "");
            }
            catch (FormatException) { /* not an ME7 layout - fall through */ }

            if (options.IncludeGenericDetector)
            {
                var detected = ChecksumDetector.Detect(image);
                if (detected.Count > 0)
                {
                    var blocks = detected.Select(d => d.Block).ToList();
                    int before = blocks.Count(b => !ChecksumEngine.Verify(image, b).IsValid);
                    if (before > 0) ChecksumEngine.FixAll(image, blocks);
                    int after = blocks.Count(b => !ChecksumEngine.Verify(image, b).IsValid);
                    return new CoverageRow(path, data.Length, family, "generic", blocks.Count, before, after, "");
                }
            }
            return new CoverageRow(path, data.Length, family, "none", 0, 0, 0, "");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
        {
            return new CoverageRow(path, data.Length, family, "none", 0, 0, 0, ex.GetType().Name + ": " + ex.Message);
        }
    }
}
