using TuneForge.Core.Binary;

namespace TuneForge.Core.Maps;

/// <summary>A map suggested by <see cref="MapFinder"/>, with a 0–100 confidence.</summary>
public sealed record FoundMap(MapDefinition Map, int Confidence);

/// <summary>
/// Finds likely calibration tables in an undefined binary by recognising the common inline layout
/// <c>[count X][count Y] [X axis, rising] [Y axis, rising] [X·Y values, smooth]</c> (and the curve variant
/// <c>[count] [axis] [values]</c>) in 8-bit and both 16-bit byte orders.
/// </summary>
public static class MapFinder
{
    public sealed class Options
    {
        public int MinDimension { get; set; } = 4;
        public int MaxDimension { get; set; } = 32;
        public int MinCurveLength { get; set; } = 6;

        /// <summary>Highest roughness accepted (0 = perfectly smooth, random data ≈ 1). See <c>Roughness</c>.</summary>
        public double MaxRoughness { get; set; } = 0.45;

        public bool FindCurves { get; set; } = true;
    }

    private readonly record struct Layout(CellType Type, Endianness Endian);

    private static readonly Layout[] Layouts =
    [
        new(CellType.UInt16, Endianness.Big),
        new(CellType.UInt16, Endianness.Little),
        new(CellType.UInt8, Endianness.Big),
    ];

    public static List<FoundMap> Find(BinaryImage image, Options? options = null, IEnumerable<MapDefinition>? known = null)
    {
        options ??= new Options();
        var knownRanges = (known ?? []).Select(m => (m.Address, m.EndAddress)).ToList();
        var found = new List<FoundMap>();
        foreach (var layout in Layouts)
        {
            int size = layout.Type.Size();
            int o = 0;
            while (o + size * 2 < image.Length)
            {
                var hit = TryMap(image, o, layout, options) ?? (options.FindCurves ? TryCurve(image, o, layout, options) : null);
                if (hit != null && !Overlaps(hit.Map, found, knownRanges))
                {
                    found.Add(hit);
                    o = hit.Map.EndAddress;
                    continue;
                }
                o += size;
            }
        }
        int n = 1;
        foreach (var f in found.OrderBy(f => f.Map.Address))
            f.Map.Name = $"Potential {(f.Map.Kind == MapKind.Curve ? "curve" : "map")} {n++} ({f.Map.Columns}x{f.Map.Rows})";
        return found.OrderBy(f => f.Map.Address).ToList();
    }

    private static bool Overlaps(MapDefinition m, List<FoundMap> found, List<(int Start, int End)> known)
    {
        int start = Math.Min(m.Address, m.XAxis.Address) - 4, end = m.EndAddress;
        return found.Any(f => f.Map.Address < end && start < f.Map.EndAddress) || known.Any(k => k.Start < end && start < k.End);
    }

    private static FoundMap? TryMap(BinaryImage img, int o, Layout l, Options opt)
    {
        int s = l.Type.Size();
        if (!img.Contains(o, 2 * s)) return null;
        int nx = (int)img.ReadRaw(o, l.Type, l.Endian), ny = (int)img.ReadRaw(o + s, l.Type, l.Endian);
        if (nx < opt.MinDimension || ny < opt.MinDimension || nx > opt.MaxDimension || ny > opt.MaxDimension) return null;
        int xAddr = o + 2 * s, yAddr = xAddr + nx * s, dAddr = yAddr + ny * s;
        if (!img.Contains(dAddr, nx * ny * s)) return null;
        if (!Rising(img, xAddr, nx, l) || !Rising(img, yAddr, ny, l)) return null;
        double rough = Roughness(img, dAddr, ny, nx, l, out bool flat);
        if (flat || rough > opt.MaxRoughness) return null;
        var map = Build(dAddr, nx, ny, l, xAddr, yAddr);
        return new FoundMap(map, Confidence(rough, opt));
    }

    private static FoundMap? TryCurve(BinaryImage img, int o, Layout l, Options opt)
    {
        int s = l.Type.Size();
        if (!img.Contains(o, s)) return null;
        int n = (int)img.ReadRaw(o, l.Type, l.Endian);
        if (n < opt.MinCurveLength || n > opt.MaxDimension) return null;
        int xAddr = o + s, dAddr = xAddr + n * s;
        if (!img.Contains(dAddr, n * s) || !Rising(img, xAddr, n, l)) return null;
        double rough = Roughness(img, dAddr, 1, n, l, out bool flat);
        if (flat || rough > opt.MaxRoughness) return null;
        var map = Build(dAddr, n, 1, l, xAddr, -1);
        return new FoundMap(map, Confidence(rough, opt) - 10);
    }

    private static MapDefinition Build(int dAddr, int cols, int rows, Layout l, int xAddr, int yAddr) => new()
    {
        Address = dAddr,
        Columns = cols,
        Rows = rows,
        CellType = l.Type,
        Endianness = l.Endian,
        Folder = "Potential maps",
        Description = $"Found automatically ({l.Type} {(l.Endian == Endianness.Big ? "HiLo" : "LoHi")}). Check scaling and axes.",
        XAxis = new AxisDefinition { Source = AxisSource.Image, Address = xAddr, CellType = l.Type, Endianness = l.Endian },
        YAxis = yAddr < 0 ? new AxisDefinition() : new AxisDefinition { Source = AxisSource.Image, Address = yAddr, CellType = l.Type, Endianness = l.Endian },
    };

    private static int Confidence(double rough, Options opt) => (int)Math.Clamp(100 - rough / opt.MaxRoughness * 50, 40, 100);

    /// <summary>Strictly rising axis that isn't just 0,1,2,… filler.</summary>
    private static bool Rising(BinaryImage img, int addr, int n, Layout l)
    {
        int s = l.Type.Size();
        double prev = img.ReadRaw(addr, l.Type, l.Endian), first = prev;
        bool allUnitSteps = true;
        for (int i = 1; i < n; i++)
        {
            double v = img.ReadRaw(addr + i * s, l.Type, l.Endian);
            if (v <= prev) return false;
            if (v - prev != 1) allUnitSteps = false;
            prev = v;
        }
        return !(allUnitSteps && first <= 1);
    }

    /// <summary>
    /// Size-independent roughness: the total variation along every row and column (relative to the value range),
    /// divided by what uniformly random values would give ((n−1)/3 per line). Smooth tables score well below 0.5,
    /// random data around 1.
    /// </summary>
    private static double Roughness(BinaryImage img, int addr, int rows, int cols, Layout l, out bool flat)
    {
        int s = l.Type.Size();
        var v = new double[rows, cols];
        double min = double.MaxValue, max = double.MinValue;
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                double x = img.ReadRaw(addr + (r * cols + c) * s, l.Type, l.Endian);
                v[r, c] = x;
                min = Math.Min(min, x);
                max = Math.Max(max, x);
            }
        flat = max == min || min == l.Type.MaxRaw() || max - min < 3;
        if (flat) return double.MaxValue;
        double range = max - min, actual = 0, expected = 0;
        if (cols > 1)
            for (int r = 0; r < rows; r++)
            {
                for (int c = 1; c < cols; c++) actual += Math.Abs(v[r, c] - v[r, c - 1]) / range;
                expected += (cols - 1) / 3.0;
            }
        if (rows > 1)
            for (int c = 0; c < cols; c++)
            {
                for (int r = 1; r < rows; r++) actual += Math.Abs(v[r, c] - v[r - 1, c]) / range;
                expected += (rows - 1) / 3.0;
            }
        return actual / expected;
    }
}
