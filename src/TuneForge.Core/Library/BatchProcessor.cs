using System.Globalization;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Library;

public enum BatchAction
{
    /// <summary>Report size, hash, best library match, detected checksums and potential maps — changes nothing.</summary>
    Identify,

    /// <summary>For each original: apply the best matching library tune, correct checksums, write the result.</summary>
    ApplyLibraryTune,

    /// <summary>For each (modified) file: correct checksums with a preset and write the result.</summary>
    CorrectChecksums,
}

public enum BatchStatus
{
    Ok,
    Skipped,
    Failed,
}

public sealed class BatchOptions
{
    public BatchAction Action { get; set; } = BatchAction.Identify;
    public string OutputFolder { get; set; } = "";
    public string Suffix { get; set; } = "_tuned";
    public TuneLibrary? Library { get; set; }

    /// <summary>Only use library entries that contain all these options (e.g. "Stage 1"). Empty = any.</summary>
    public List<string> RequiredOptions { get; set; } = [];

    public int MinScore { get; set; } = 60;

    /// <summary>Checksum setup for the output: a preset, or auto-detection on each original (ApplyLibraryTune only).</summary>
    public ChecksumPreset? Preset { get; set; }

    public bool AutoDetectChecksums { get; set; } = true;
    public bool Overwrite { get; set; }
}

public sealed record BatchResult(
    string File, BatchStatus Status, string Detail, string? Output,
    int Size, string Sha256, string Match = "", int? Score = null, int Checksums = 0, int PotentialMaps = 0);

/// <summary>Runs one action over many files; each file is independent and failures never stop the batch.</summary>
public static class BatchProcessor
{
    public static IEnumerable<BatchResult> Run(IEnumerable<string> files, BatchOptions o, CancellationToken ct = default)
    {
        if (o.Action != BatchAction.Identify && string.IsNullOrWhiteSpace(o.OutputFolder))
            throw new ArgumentException("Choose an output folder.");
        if (o.Action == BatchAction.ApplyLibraryTune && o.Library == null)
            throw new ArgumentException("Applying tunes needs a library.");
        if (o.Action == BatchAction.CorrectChecksums && o.Preset == null)
            throw new ArgumentException("Correcting checksums of modified files needs a preset (auto-detection only works on unmodified originals).");
        if (o.OutputFolder.Length > 0) Directory.CreateDirectory(o.OutputFolder);

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            BatchResult result;
            try
            {
                var data = File.ReadAllBytes(file);
                result = o.Action switch
                {
                    BatchAction.Identify => Identify(file, data, o),
                    BatchAction.ApplyLibraryTune => Apply(file, data, o),
                    _ => Correct(file, data, o),
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                result = new BatchResult(file, BatchStatus.Failed, ex.Message, null, 0, "");
            }
            yield return result;
        }
    }

    private static BatchResult Identify(string file, byte[] data, BatchOptions o)
    {
        var img = new BinaryImage(data);
        var match = o.Library?.FindMatches(data, minScore: o.MinScore, limit: 1).FirstOrDefault();
        int checksums = ChecksumDetector.Detect(img, new ChecksumDetector.Options { IncludeMediumConfidence = false }).Count;
        int maps = MapFinder.Find(img).Count;
        string detail = match == null ? "No library match" : $"{match.Label} match: {match.Entry.Title}";
        return new BatchResult(file, BatchStatus.Ok, detail, null, data.Length, TuneLibrary.Hash(data),
            match?.Entry.Title ?? "", match?.Score, checksums, maps);
    }

    private static BatchResult Apply(string file, byte[] data, BatchOptions o)
    {
        string hash = TuneLibrary.Hash(data);
        var matches = o.Library!.FindMatches(data, minScore: o.MinScore, limit: 50)
            .Where(m => o.RequiredOptions.All(req => m.Entry.Options.Any(x => x.Equals(req, StringComparison.OrdinalIgnoreCase))))
            .ToList();
        if (matches.Count == 0)
            return new BatchResult(file, BatchStatus.Skipped, "No suitable library match — tune by hand", null, data.Length, hash);

        var original = new BinaryImage(data);
        var (setup, source) = ChecksumSetup(original, o);
        var ignore = setup?.SelectMany(StoreRanges).ToList();
        var reasons = new List<string>();
        foreach (var m in matches)
        {
            var r = o.Library.TryApply(m.Entry, data, ignore);
            if (!r.Ok) { reasons.Add($"{m.Entry.Title}: {r.Reason}"); continue; }

            var output = new BinaryImage(r.Data!);
            string csInfo = CorrectOutput(output, setup, source, out _, out int blocks);
            string outPath = OutputPath(file, o);
            File.WriteAllBytes(outPath, output.ToArray());
            o.Library.MarkUsed(m.Entry);
            return new BatchResult(file, BatchStatus.Ok,
                $"Applied '{m.Entry.Title}' ({m.Label} {m.Score} %), {r.Ranges} region(s), {r.Bytes} bytes. {csInfo}",
                outPath, data.Length, hash, m.Entry.Title, m.Score, blocks);
        }
        return new BatchResult(file, BatchStatus.Skipped, "No library tune applies safely: " + string.Join("; ", reasons.Take(3)), null, data.Length, hash);
    }

    /// <summary>Checksum setup for one original: a preset that is valid on it, otherwise auto-detection on it.</summary>
    private static (List<ChecksumBlock>? Setup, string Source) ChecksumSetup(BinaryImage original, BatchOptions o)
    {
        if (o.Preset != null && (o.Preset.FileSize == 0 || o.Preset.FileSize == original.Length)
            && o.Preset.Blocks.All(b => SafeValid(original, b)))
            return (o.Preset.Blocks, $"preset '{o.Preset.Name}'");
        if (o.AutoDetectChecksums)
        {
            var found = ChecksumDetector.Detect(original, new ChecksumDetector.Options { IncludeMediumConfidence = false }).Select(d => d.Block).ToList();
            return (found.Count > 0 ? found : null, "auto-detected");
        }
        return (null, "");
    }

    public static IEnumerable<ByteRange> StoreRanges(ChecksumBlock b)
    {
        yield return new ByteRange(b.StoreAddress, b.StoreAddress + b.ResultSize);
        if (b.ComplementAddress is { } ca) yield return new ByteRange(ca, ca + b.ResultSize);
    }

    private static string CorrectOutput(BinaryImage output, List<ChecksumBlock>? setup, string source, out int fixedCount, out int blocks)
    {
        fixedCount = 0;
        blocks = 0;
        if (setup == null || setup.Count == 0) return "Checksums: none found — taken unchanged from the library tune.";
        blocks = setup.Count;
        fixedCount = ChecksumEngine.FixAll(output, setup);
        return $"Checksums ({source}, {setup.Count}): {fixedCount} corrected.";
    }

    private static bool SafeValid(BinaryImage img, ChecksumBlock b)
    {
        try { return ChecksumEngine.Verify(img, b).IsValid; }
        catch (InvalidOperationException) { return false; }
    }

    private static BatchResult Correct(string file, byte[] data, BatchOptions o)
    {
        var p = o.Preset!;
        string hash = TuneLibrary.Hash(data);
        if (p.FileSize != 0 && p.FileSize != data.Length)
            return new BatchResult(file, BatchStatus.Skipped, $"Preset is for {p.FileSize:N0}-byte files, this one has {data.Length:N0}", null, data.Length, hash);
        var img = new BinaryImage(data);
        int n = ChecksumEngine.FixAll(img, p.Blocks);
        string outPath = OutputPath(file, o);
        File.WriteAllBytes(outPath, img.ToArray());
        return new BatchResult(file, BatchStatus.Ok, n == 0 ? "All checksums were already correct" : $"{n} of {p.Blocks.Count} checksum(s) corrected",
            outPath, data.Length, hash, Checksums: p.Blocks.Count);
    }

    private static string OutputPath(string file, BatchOptions o)
    {
        string name = Path.GetFileNameWithoutExtension(file) + o.Suffix + Path.GetExtension(file);
        string path = Path.Combine(o.OutputFolder, name);
        if (!o.Overwrite && File.Exists(path))
        {
            for (int i = 2; ; i++)
            {
                string alt = Path.Combine(o.OutputFolder, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
                if (!File.Exists(alt)) return alt;
            }
        }
        return path;
    }

    public static string ToCsv(IEnumerable<BatchResult> results)
    {
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("File;Status;Detail;Output;Size;SHA256;Library match;Score;Checksums;Potential maps\r\n");
        foreach (var r in results)
            sb.Append(string.Join(';', Q(r.File), r.Status, Q(r.Detail), Q(r.Output ?? ""), r.Size.ToString(CultureInfo.InvariantCulture),
                r.Sha256, Q(r.Match), r.Score?.ToString(CultureInfo.InvariantCulture) ?? "", r.Checksums, r.PotentialMaps)).Append("\r\n");
        return sb.ToString();
    }
}
