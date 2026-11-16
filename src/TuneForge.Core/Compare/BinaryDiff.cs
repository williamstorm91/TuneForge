using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Compare;

/// <summary>A run of consecutive differing bytes. End is exclusive.</summary>
public readonly record struct DiffRange(int Start, int End)
{
    public int Length => End - Start;
}

public sealed record MapChange(MapDefinition Map, int ChangedCells, double MaxAbsDelta);

public static class BinaryDiff
{
    /// <summary>
    /// Returns differing byte ranges. Ranges separated by fewer than <paramref name="mergeGap"/> equal bytes are merged.
    /// Bytes beyond the shorter image count as different.
    /// </summary>
    public static List<DiffRange> Ranges(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int mergeGap = 0)
    {
        var result = new List<DiffRange>();
        int n = Math.Min(a.Length, b.Length);
        int i = 0;
        while (i < n)
        {
            int rel = a[i..n].CommonPrefixLength(b[i..n]);
            i += rel;
            if (i >= n) break;
            int start = i;
            while (i < n && a[i] != b[i]) i++;
            if (result.Count > 0 && start - result[^1].End <= mergeGap)
                result[^1] = result[^1] with { End = i };
            else
                result.Add(new DiffRange(start, i));
        }
        if (a.Length != b.Length)
            result.Add(new DiffRange(n, Math.Max(a.Length, b.Length)));
        return result;
    }

    public static int CountDifferentBytes(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b) =>
        Ranges(a, b).Sum(r => r.Length);

    /// <summary>Lists the maps whose cells differ between two images, with how many cells changed.</summary>
    public static List<MapChange> ChangedMaps(BinaryImage original, BinaryImage modified, IEnumerable<MapDefinition> maps)
    {
        var ranges = Ranges(original.Span, modified.Span);
        var changes = new List<MapChange>();
        foreach (var map in maps)
        {
            if (!ranges.Any(r => map.Overlaps(r.Start, r.End))) continue;
            var a = new MapAccessor(original, map);
            var b = new MapAccessor(modified, map);
            if (!a.IsInImage || !b.IsInImage) continue;
            int cells = 0;
            double max = 0;
            for (int r = 0; r < map.Rows; r++)
                for (int c = 0; c < map.Columns; c++)
                {
                    double d = b.Get(r, c) - a.Get(r, c);
                    if (d == 0) continue;
                    cells++;
                    max = Math.Max(max, Math.Abs(d));
                }
            if (cells > 0) changes.Add(new MapChange(map, cells, max));
        }
        return changes;
    }

    /// <summary>Byte ranges that differ but are not covered by any map definition (e.g. checksums or undefined edits).</summary>
    public static List<DiffRange> UnmappedChanges(BinaryImage original, BinaryImage modified, IEnumerable<MapDefinition> maps)
    {
        var defs = maps.ToList();
        var result = new List<DiffRange>();
        foreach (var r in Ranges(original.Span, modified.Span))
        {
            int pos = r.Start;
            while (pos < r.End)
            {
                var hit = defs.FirstOrDefault(m => m.Address <= pos && pos < m.EndAddress);
                if (hit != null) { pos = Math.Min(hit.EndAddress, r.End); continue; }
                int start = pos;
                while (pos < r.End && !defs.Any(m => m.Address <= pos && pos < m.EndAddress)) pos++;
                result.Add(new DiffRange(start, pos));
            }
        }
        return result;
    }
}
