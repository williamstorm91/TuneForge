using TuneForge.Core.Binary;

namespace TuneForge.Core.Maps;

/// <summary>A map suggested by <see cref="MapFinder"/>, with a 0–100 confidence.</summary>
public sealed record FoundMap(MapDefinition Map, int Confidence);

/// <summary>
/// Finds likely calibration tables in an undefined binary, in 8-bit and both 16-bit byte orders, in three passes:
/// <list type="number">
/// <item>inline with counts: <c>[count X][count Y] [X axis, rising] [Y axis, rising] [X·Y values, smooth]</c>
/// and the curve variant <c>[count] [axis] [values]</c>;</item>
/// <item>data only: a block that is smooth in two dimensions and shows a jump at every row end
/// (rising runs of the right length just before the block are taken as its axes);</item>
/// <item>axes without counts: <c>[axis A, rising] [axis B, rising] [A·B values, smooth]</c>, for tables too uneven for pass 2.</item>
/// </list>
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

        /// <summary>Also look for maps without count fields (passes 2 and 3).</summary>
        public bool FindWithoutCounts { get; set; } = true;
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

        if (options.FindWithoutCounts)
        {
            var values = Layouts.Select(l => Elements(image, l)).ToArray();
            for (int li = 0; li < Layouts.Length; li++)
                foreach (var hit in DataOnly(image, values[li], Layouts[li], options))
                    if (!Overlaps(hit.Map, found, knownRanges)) found.Add(hit);
            for (int li = 0; li < Layouts.Length; li++)
                foreach (var hit in AxesWithoutCounts(image, values[li], Layouts[li], options))
                    if (!Overlaps(hit.Map, found, knownRanges)) found.Add(hit);
        }
        int n = 1;
        foreach (var f in found.OrderBy(f => f.Map.Address))
            f.Map.Name = $"Potential {(f.Map.Kind == MapKind.Curve ? "curve" : "map")} {n++} ({f.Map.Columns}x{f.Map.Rows})";
        return found.OrderBy(f => f.Map.Address).ToList();
    }

    private static bool Overlaps(MapDefinition m, List<FoundMap> found, List<(int Start, int End)> known)
    {
        int start = m.Address, end = m.EndAddress;
        // inline axes directly in front of the data belong to the map too
        if (m.XAxis.Source == AxisSource.Image && m.XAxis.Address < m.Address && m.Address - m.XAxis.Address <= 2 * MaxAxisBytes)
            start = m.XAxis.Address - 4;
        if (m.YAxis.Source == AxisSource.Image && m.YAxis.Address < start && m.Address - m.YAxis.Address <= 2 * MaxAxisBytes)
            start = m.YAxis.Address - 4;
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
        // "counts" that are really the start of an evenly rising run (10, 20 | 30, 40 …) are not counts
        double x0 = img.ReadRaw(xAddr, l.Type, l.Endian), x1 = img.ReadRaw(xAddr + s, l.Type, l.Endian);
        if (ny - nx == x0 - ny && x1 - x0 == x0 - ny) return null;
        if (ContinuesRun(img, yAddr, ny, dAddr, l)) return null;
        if (RowEndRatio(Elements(img, l, dAddr, nx * ny), 0, ny, nx) < 1.5) return null;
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
        double x0 = img.ReadRaw(xAddr, l.Type, l.Endian), x1 = img.ReadRaw(xAddr + s, l.Type, l.Endian);
        if (x0 - n == x1 - x0) return null; // the "count" just starts an evenly rising run
        if (ContinuesRun(img, xAddr, n, dAddr, l)) return null;
        double rough = Roughness(img, dAddr, 1, n, l, out bool flat);
        if (flat || rough > opt.MaxRoughness) return null;
        var map = Build(dAddr, n, 1, l, xAddr, -1);
        return new FoundMap(map, Confidence(rough, opt) - 10);
    }

    private const int MaxAxisBytes = 64 * 2;

    /// <summary>Values of every aligned element (element i is at byte i·size).</summary>
    private static int[] Elements(BinaryImage img, Layout l)
    {
        int s = l.Type.Size(), n = img.Length / s;
        var v = new int[n];
        for (int i = 0; i < n; i++) v[i] = (int)img.ReadRaw(i * s, l.Type, l.Endian);
        return v;
    }

    /// <summary>True if the data simply carries on an axis' even steps (one long ramp cut in two, not axis + data).</summary>
    private static bool ContinuesRun(BinaryImage img, int axisAddr, int n, int dAddr, Layout l)
    {
        int s = l.Type.Size();
        double a = img.ReadRaw(axisAddr + (n - 2) * s, l.Type, l.Endian), b = img.ReadRaw(axisAddr + (n - 1) * s, l.Type, l.Endian);
        double d0 = img.ReadRaw(dAddr, l.Type, l.Endian), d1 = img.ReadRaw(dAddr + s, l.Type, l.Endian);
        return b - a == d0 - b && d1 - d0 == b - a;
    }

    private static int[] Elements(BinaryImage img, Layout l, int addr, int count)
    {
        int s = l.Type.Size();
        var v = new int[count];
        for (int i = 0; i < count; i++) v[i] = (int)img.ReadRaw(addr + i * s, l.Type, l.Endian);
        return v;
    }

    /// <summary>runEnd[i] = end (exclusive) of the strictly rising run that starts at i.</summary>
    private static int[] RunEnds(int[] v)
    {
        var e = new int[v.Length];
        if (v.Length == 0) return e;
        e[^1] = v.Length;
        for (int i = v.Length - 2; i >= 0; i--) e[i] = v[i + 1] > v[i] ? e[i + 1] : i + 1;
        return e;
    }

    /// <summary>
    /// Pass 3: <c>[axis A][axis B][values]</c> with no count fields. Runs are anchored at their end (where the values drop),
    /// because the first axis may be glued to a smaller value in front of it and the second may run straight into rising data.
    /// </summary>
    private static List<FoundMap> AxesWithoutCounts(BinaryImage img, int[] v, Layout l, Options opt)
    {
        var hits = new List<FoundMap>();
        int s = l.Type.Size();
        var runEnd = RunEnds(v);
        int i = 0;
        while (i < v.Length)
        {
            int j = runEnd[i]; // end of the run starting at i: the second axis starts here
            FoundMap? best = null;
            double bestRough = double.MaxValue;
            if (j - i >= opt.MinDimension && j < v.Length)
            {
                int longest = Math.Min(runEnd[j] - j, opt.MaxDimension);
                for (int na = opt.MinDimension; na <= Math.Min(j - i, opt.MaxDimension); na++)
                {
                    int a = j - na;
                    if (!Rising(img, a * s, na, l)) continue;
                    for (int nb = opt.MinDimension; nb <= longest; nb++)
                    {
                        int d = j + nb;
                        if (d + na * nb + 1 > v.Length || !Rising(img, j * s, nb, l) || ContinuesRun(img, j * s, nb, d * s, l)) continue;
                        // which axis runs along the rows? try both and keep the smoother reading
                        foreach (var (cols, rows, xAddr, yAddr) in new[] { (na, nb, a * s, j * s), (nb, na, j * s, a * s) })
                        {
                            if (RowEndRatio(v, d, rows, cols) < 2.5) continue;
                            double rough = Roughness(img, d * s, rows, cols, l, out bool flat);
                            if (flat || rough > opt.MaxRoughness || rough >= bestRough || LooksLikeBytePairs(img, d * s, rows, cols, l)) continue;
                            bestRough = rough;
                            best = new FoundMap(Build(d * s, cols, rows, l, xAddr, yAddr), Confidence(rough, opt) - 5);
                        }
                    }
                }
            }
            if (best != null) { OrientSquare(img, best.Map, l); hits.Add(best); i = best.Map.EndAddress / s; }
            else i = Math.Max(i + 1, j);
        }
        return hits;
    }

    /// <summary>
    /// Pass 2: blocks that are smooth from one row to the next for some width W (values W elements apart are close),
    /// smooth along each row, and show a jump where one row ends and the next starts.
    /// </summary>
    private static List<FoundMap> DataOnly(BinaryImage img, int[] v, Layout l, Options opt)
    {
        int s = l.Type.Size();
        double absTol = Math.Max(2, (l.Type.MaxRaw() - l.Type.MinRaw()) / 256);
        var candidates = new List<(int Start, int Cols, int Rows, double Rough)>();
        var gate = new object();
        Parallel.For(opt.MinDimension, opt.MaxDimension + 1, w =>
        {
            var local = new List<(int, int, int, double)>();
            int minRun = w * (opt.MinDimension - 1);
            int run = 0;
            for (int i = 0; i + w <= v.Length; i++)
            {
                bool ok = i + w < v.Length && Math.Abs(v[i + w] - v[i]) <= Math.Max(absTol, Math.Max(Math.Abs(v[i]), Math.Abs(v[i + w])) / 3.0);
                if (ok) { run++; continue; }
                if (run >= minRun) Candidates(i - run, run + w, w);
                run = 0;
            }

            void Candidates(int start, int length, int cols)
            {
                // The smooth stretch may begin a few elements early by chance: pick the alignment where row ends show best.
                int bestK = -1;
                double bestRatio = 2.5;
                for (int k = 0; k < cols && (length - k) / cols >= opt.MinDimension; k++)
                {
                    double ratio = RowEndRatio(v, start + k, Math.Min(opt.MaxDimension, (length - k) / cols), cols);
                    if (ratio > bestRatio) { bestRatio = ratio; bestK = k; }
                }
                if (bestK < 0) return;
                start += bestK;
                int rowsTotal = (length - bestK) / cols;
                // drop an edge row that doesn't belong (e.g. an axis stored right in front of the data)
                while (rowsTotal > opt.MinDimension && EdgeRowIsForeign(v, start, rowsTotal, cols, top: true)) { start += cols; rowsTotal--; }
                while (rowsTotal > opt.MinDimension && EdgeRowIsForeign(v, start, rowsTotal, cols, top: false)) rowsTotal--;
                // a long smooth stretch can hold several maps of the same width: cut it into blocks of at most MaxDimension rows
                for (int r0 = 0; r0 + opt.MinDimension <= rowsTotal; r0 += opt.MaxDimension)
                {
                    int rows = Math.Min(opt.MaxDimension, rowsTotal - r0);
                    int st = start + r0 * cols;
                    if (RowEndRatio(v, st, rows, cols) < 2.5) continue;
                    double rough = Roughness(img, st * s, rows, cols, l, out bool flat);
                    if (!flat && rough <= opt.MaxRoughness && !LooksLikeBytePairs(img, st * s, rows, cols, l)) local.Add((st, cols, rows, rough));
                }
            }

            lock (gate) candidates.AddRange(local);
        });

        // smoothest first; a block overlapping a better one is dropped
        var hits = new List<FoundMap>();
        var taken = new List<(int Start, int End)>();
        foreach (var c in candidates.OrderBy(c => c.Rough).ThenByDescending(c => c.Cols * c.Rows).ThenBy(c => c.Start))
        {
            int end = c.Start + c.Cols * c.Rows;
            if (taken.Any(t => t.Start < end && c.Start < t.End)) continue;
            taken.Add((c.Start, end));
            var map = Build(c.Start * s, c.Cols, c.Rows, l, -1, -1);
            map.Description = $"Found automatically from its shape ({l.Type} {(l.Endian == Endianness.Big ? "HiLo" : "LoHi")}); axes not identified. Check scaling and axes.";
            AttachNearbyAxes(img, v, map, c.Start, l);
            OrientSquare(img, map, l);
            hits.Add(new FoundMap(map, Confidence(c.Rough, opt) - 15));
        }
        return hits;
    }

    /// <summary>
    /// How much bigger the step from the end of one row to the start of the next is than the steps inside the rows.
    /// Two-dimensional data with the right width scores well above 1; a smooth 1-D sequence (long curve, ramp) scores about 1.
    /// </summary>
    private static double RowEndRatio(int[] v, int start, int rows, int cols)
    {
        if (rows < 2 || cols < 2 || start < 0 || start + rows * cols > v.Length) return 0;
        double inner = 0, wrap = 0;
        int ni = 0;
        for (int r = 0; r < rows; r++)
        {
            int b = start + r * cols;
            for (int c = 1; c < cols; c++) { inner += Math.Abs(v[b + c] - v[b + c - 1]); ni++; }
            if (r + 1 < rows) wrap += Math.Abs(v[b + cols] - v[b + cols - 1]);
        }
        return wrap / (rows - 1) / Math.Max(inner / ni, 1);
    }

    /// <summary>True if the first (or last) row differs from its neighbour far more than the other rows differ from theirs.</summary>
    private static bool EdgeRowIsForeign(int[] v, int start, int rows, int cols, bool top)
    {
        double RowStep(int r) // mean |row r+1 − row r|
        {
            double sum = 0;
            for (int c = 0; c < cols; c++) sum += Math.Abs(v[start + (r + 1) * cols + c] - v[start + r * cols + c]);
            return sum / cols;
        }
        var steps = Enumerable.Range(0, rows - 1).Select(RowStep).ToList();
        double edge = top ? steps[0] : steps[^1];
        var rest = (top ? steps.Skip(1) : steps.Take(steps.Count - 1)).Order().ToList();
        double median = rest[rest.Count / 2];
        return edge > 4 * Math.Max(median, 1);
    }

    /// <summary>
    /// A 16-bit reading of 8-bit data still looks smooth, because the high byte dominates. The giveaway is that the same
    /// bytes read as 8-bit values (twice as many columns) are smooth too; a real 16-bit table read that way alternates
    /// between high and low bytes and is rough.
    /// </summary>
    private static bool LooksLikeBytePairs(BinaryImage img, int addr, int rows, int cols, Layout l)
    {
        if (l.Type != CellType.UInt16) return false;
        double rough = Roughness(img, addr, rows, cols * 2, new Layout(CellType.UInt8, Endianness.Big), out bool flat);
        return !flat && rough < 0.45;
    }

    /// <summary>
    /// Looks just before a data-only block for rising runs that match its column and row counts. Runs are matched at
    /// their end, so an axis glued to a smaller value in front of it (or to rising data behind it) is still found.
    /// For a square map the X/Y choice is settled afterwards by <see cref="OrientSquare"/>.
    /// </summary>
    private static void AttachNearbyAxes(BinaryImage img, int[] v, MapDefinition map, int start, Layout l)
    {
        int s = l.Type.Size();
        int from = Math.Max(0, start - 2 * MaxAxisBytes / s);
        var needed = new List<int> { map.Rows, map.Columns };
        bool haveX = false, haveY = false;
        int e = start; // the run being looked at ends here
        while (e > from && needed.Count > 0)
        {
            int b = e - 1;
            while (b > from && v[b - 1] < v[b]) b--;
            int len = e - b;
            int match = needed.Contains(len) ? len : needed.Where(n => n <= len).DefaultIfEmpty(0).Max();
            if (match < 2 || !Rising(img, (e - match) * s, match, l)) break;
            var axis = new AxisDefinition { Source = AxisSource.Image, Address = (e - match) * s, CellType = l.Type, Endianness = l.Endian };
            // square: the nearer run goes to X first (OrientSquare may swap them later)
            if (match == map.Rows && !haveY && (map.Rows != map.Columns || haveX)) { map.YAxis = axis; haveY = true; }
            else { map.XAxis = axis; haveX = true; }
            needed.Remove(match);
            e -= match;
        }
        if (haveX || haveY)
            map.Description = map.Description.Replace("axes not identified", "axes taken from the rising values just before it");
    }

    /// <summary>
    /// For a square map with two axes found next to it, the sizes can't tell which axis runs along the rows.
    /// The data decides when it can: along a row the steps between values follow the spacing of the X axis, down a
    /// column the spacing of the Y axis (this only shows when an axis is unevenly spaced). Otherwise the axis stored
    /// right in front of the data is taken as X.
    /// </summary>
    private static void OrientSquare(BinaryImage img, MapDefinition map, Layout l)
    {
        if (map.Rows != map.Columns || map.XAxis.Source != AxisSource.Image || map.YAxis.Source != AxisSource.Image) return;
        int n = map.Columns, s = l.Type.Size();
        double[] Axis(int addr) => [.. Enumerable.Range(0, n).Select(i => img.ReadRaw(addr + i * s, l.Type, l.Endian))];
        var a = Axis(map.XAxis.Address);
        var b = Axis(map.YAxis.Address);
        var data = new double[n, n];
        for (int r = 0; r < n; r++)
            for (int c = 0; c < n; c++)
                data[r, c] = img.ReadRaw(map.Address + (r * n + c) * s, l.Type, l.Endian);

        double current = OrientationScore(data, a, b), swapped = OrientationScore(data, b, a);
        bool swap = Math.Abs(swapped - current) > 0.3
            ? swapped > current
            : map.YAxis.Address > map.XAxis.Address; // no signal: the axis nearer the data is X
        if (swap) (map.XAxis, map.YAxis) = (map.YAxis, map.XAxis);
    }

    /// <summary>How well row steps follow the X spacing and column steps the Y spacing (−2 … 2).</summary>
    private static double OrientationScore(double[,] data, double[] x, double[] y)
    {
        int n = x.Length;
        var dx = Diff(x); var dy = Diff(y);
        double rows = 0, cols = 0;
        for (int r = 0; r < n; r++) rows += Correlation(Diff(Enumerable.Range(0, n).Select(c => data[r, c]).ToArray()), dx);
        for (int c = 0; c < n; c++) cols += Correlation(Diff(Enumerable.Range(0, n).Select(r => data[r, c]).ToArray()), dy);
        return rows / n + cols / n;

        static double[] Diff(double[] v) => [.. Enumerable.Range(1, v.Length - 1).Select(i => v[i] - v[i - 1])];
    }

    private static double Correlation(double[] p, double[] q)
    {
        double mp = p.Average(), mq = q.Average(), sp = 0, sq = 0, spq = 0;
        for (int i = 0; i < p.Length; i++)
        {
            sp += (p[i] - mp) * (p[i] - mp);
            sq += (q[i] - mq) * (q[i] - mq);
            spq += (p[i] - mp) * (q[i] - mq);
        }
        // an evenly spaced axis (or a flat line) carries no information
        if (sq <= 1e-9 * Math.Max(1, mq * mq) * q.Length || sp <= 1e-12) return 0;
        return spq / Math.Sqrt(sp * sq);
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
        XAxis = xAddr < 0 ? new AxisDefinition() : new AxisDefinition { Source = AxisSource.Image, Address = xAddr, CellType = l.Type, Endianness = l.Endian },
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
