using TuneForge.Core.Compare;

namespace TuneForge.Core.Library;

public sealed record PatchResult(bool Ok, string Reason, int Ranges, int Bytes, byte[]? Data);

/// <summary>
/// Applies a known tune (library ori → mod pair) to another original — same rules as the Tuning-Portal patch engine:
/// the target must have the library original's size, and every region the tuner changed (plus context bytes either side)
/// must be byte-identical in the target. Otherwise the patch is refused.
/// </summary>
public static class PatchEngine
{
    public const int DefaultContext = 16;
    public const double DefaultMaxChangedPercent = 20;
    public const int DefaultMergeGap = 8;

    public static List<DiffRange> Diff(ReadOnlySpan<byte> ori, ReadOnlySpan<byte> mod, int mergeGap = DefaultMergeGap)
    {
        if (ori.Length != mod.Length) throw new ArgumentException("Library ori/mod sizes differ.");
        return BinaryDiff.Ranges(ori, mod, mergeGap);
    }

    /// <param name="ignore">
    /// Byte ranges that are recalculated afterwards (checksum locations verified on the target's own original):
    /// they neither block the patch nor get copied from the library tune.
    /// </param>
    public static PatchResult TryApply(ReadOnlySpan<byte> target, ReadOnlySpan<byte> ori, ReadOnlySpan<byte> mod,
        int context = DefaultContext, double maxChangedPercent = DefaultMaxChangedPercent, IEnumerable<Checksums.ByteRange>? ignore = null)
    {
        if (ignore != null && target.Length == ori.Length && ori.Length == mod.Length)
        {
            int len = target.Length;
            var skip = ignore.Where(r => r.Start >= 0 && r.End <= len && r.Length > 0).ToList();
            if (skip.Count > 0)
            {
                // Make the ignored bytes identical to the target in both library files, then patch normally.
                var o2 = ori.ToArray();
                var m2 = mod.ToArray();
                foreach (var r in skip)
                {
                    target[r.Start..r.End].CopyTo(o2.AsSpan(r.Start));
                    target[r.Start..r.End].CopyTo(m2.AsSpan(r.Start));
                }
                var res = TryApply(target, o2, m2, context, maxChangedPercent);
                return res with { Reason = res.Ok ? res.Reason + $"; {skip.Count} checksum location(s) left for recalculation" : res.Reason };
            }
        }
        if (target.Length != ori.Length)
            return new(false, $"Size differs ({target.Length:N0} vs library {ori.Length:N0} bytes)", 0, 0, null);
        if (ori.Length != mod.Length)
            return new(false, "Library ori and mod have different sizes", 0, 0, null);

        var ranges = Diff(ori, mod);
        int bytes = ranges.Sum(r => r.Length);
        if (ranges.Count == 0) return new(false, "Library pair has no changes", 0, 0, null);
        double pct = bytes * 100.0 / Math.Max(1, target.Length);
        if (pct > maxChangedPercent)
            return new(false, $"Library tune changes {pct:0.0}% of the file (limit {maxChangedPercent}%)", ranges.Count, bytes, null);

        foreach (var r in ranges)
        {
            int a = Math.Max(0, r.Start - context), b = Math.Min(target.Length, r.End + context);
            if (!target[a..b].SequenceEqual(ori[a..b]))
                return new(false, $"Region 0x{r.Start:X} ({r.Length} bytes) does not match the library original", ranges.Count, bytes, null);
        }

        var output = target.ToArray();
        foreach (var r in ranges) mod[r.Start..r.End].CopyTo(output.AsSpan(r.Start));
        return new(true, $"All {ranges.Count} changed region(s) match the library original (±{context} bytes context)", ranges.Count, bytes, output);
    }
}

public static class FileMatcher
{
    public const int Block = 256;

    /// <summary>Percentage of 256-byte blocks that are identical at the same offset (0–100).</summary>
    public static int Similarity(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        int len = Math.Min(a.Length, b.Length);
        if (len == 0) return 0;
        int same = 0, total = 0;
        for (int i = 0; i < len; i += Block)
        {
            int n = Math.Min(Block, len - i);
            total++;
            if (a.Slice(i, n).SequenceEqual(b.Slice(i, n))) same++;
        }
        return (int)Math.Floor(same * 100.0 / total);
    }

    public static string Label(int score) => score switch
    {
        >= 95 => "Exact",
        >= 80 => "Close",
        >= 60 => "Related",
        _ => "Weak",
    };
}
