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
        var weakCurves = new List<FoundMap>();
        // Set TUNEFORGE_PROFILE=1 to see where the time goes; the finder runs over every byte of a 1-4 MB image, so
        // this is the only practical way to tell which pass is worth attention.
        bool profile = Environment.GetEnvironmentVariable("TUNEFORGE_PROFILE") is "1" or "true";
        var watch = new System.Diagnostics.Stopwatch();
        // One pass over the bytes per layout, then every candidate check reads its cells from the array: the finder used
        // to call ReadRaw for each cell of each candidate it considered, which dominated the time on a 1-4 MB image.
        var elements = Layouts.Select(l => Elements(image, l)).ToArray();
        int[] byteView = elements[2];   // the 8-bit reading of the same bytes, for LooksLikeBytePairs

        foreach (var (layout, layoutIndex) in Layouts.Select((l, i) => (l, i)))
        {
            int size = layout.Type.Size();
            int o = 0;
            watch.Restart();
            var cells = elements[layoutIndex];
            while (o + size * 2 < image.Length)
            {
                var hit = TryMap(cells, o / size, layout, options) ?? (options.FindCurves ? TryCurve(cells, o / size, layout, options, weakCurves) : null);
                if (hit != null && !Overlaps(hit.Map, found, knownRanges))
                {
                    found.Add(hit);
                    o = hit.Map.EndAddress;
                    continue;
                }
                o += size;
            }
            if (profile) Console.Error.WriteLine($"  profile: counted {layout.Type} {layout.Endian} {watch.ElapsedMilliseconds} ms");
        }

        if (profile) { watch.Stop(); Console.Error.WriteLine($"  profile: counted passes {watch.ElapsedMilliseconds} ms, {found.Count} hits"); }

        if (options.FindWithoutCounts)
        {
            var values = Layouts.Select(l => Elements(image, l)).ToArray();
            for (int li = 0; li < Layouts.Length; li++)
            {
                watch.Restart();
                foreach (var hit in DataOnly(image, values[li], byteView, Layouts[li], options))
                    if (!Overlaps(hit.Map, found, knownRanges)) found.Add(hit);
                if (profile) Console.Error.WriteLine($"  profile: data-only {Layouts[li].Type} {watch.ElapsedMilliseconds} ms");
            }
            for (int li = 0; li < Layouts.Length; li++)
            {
                watch.Restart();
                foreach (var hit in AxesWithoutCounts(image, values[li], byteView, Layouts[li], options))
                    if (!Overlaps(hit.Map, found, knownRanges)) found.Add(hit);
                if (profile) Console.Error.WriteLine($"  profile: axes-only {Layouts[li].Type} {watch.ElapsedMilliseconds} ms");
            }
        }
        // Weakest evidence last, and only where nothing stronger has claimed the bytes. Both lists are in address order
        // and a weak curve has no inline axis, so one sweep with a moving pointer replaces the pairwise overlap test -
        // which cost 950 ms of a 600 ms scan when it was written the obvious way.
        if (weakCurves.Count > 0)
        {
            weakCurves.Sort((a, b) => a.Map.Address.CompareTo(b.Map.Address));
            var occupied = found.Select(f => (Start: f.Map.Address, End: f.Map.EndAddress))
                .Concat(knownRanges.Select(k => (Start: k.Address, End: k.EndAddress)))
                .Where(r => r.End > r.Start)
                .OrderBy(r => r.Start)
                .ToList();
            int cursor = 0;
            foreach (var weak in weakCurves)
            {
                int start = weak.Map.Address, end = weak.Map.EndAddress;
                while (cursor < occupied.Count && occupied[cursor].End <= start) cursor++;
                if (cursor < occupied.Count && occupied[cursor].Start < end) continue;
                found.Add(weak);
                occupied.Insert(cursor, (start, end));
            }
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

    private static FoundMap? TryMap(int[] v, int i, Layout l, Options opt)
    {
        int s = l.Type.Size();
        if (i + 1 >= v.Length) return null;
        int nx = v[i], ny = v[i + 1];
        if (nx < opt.MinDimension || ny < opt.MinDimension || nx > opt.MaxDimension || ny > opt.MaxDimension) return null;
        int xi = i + 2, yi = xi + nx, di = yi + ny;
        if (di + nx * ny > v.Length) return null;
        if (!Rising(v, xi, nx) || !Rising(v, yi, ny)) return null;
        // "counts" that are really the start of an evenly rising run (10, 20 | 30, 40 …) are not counts
        int x0 = v[xi], x1 = v[xi + 1];
        if (ny - nx == x0 - ny && x1 - x0 == x0 - ny) return null;
        if (ContinuesRun(v, yi, ny, di)) return null;
        if (RowEndRatio(v, di, ny, nx) < 1.5) return null;
        double rough = Roughness(v, di, ny, nx, l, out bool flat);
        if (flat || rough > opt.MaxRoughness) return null;
        var map = Build(di * s, nx, ny, l, xi * s, yi * s);
        return new FoundMap(map, Confidence(rough, opt));
    }

    private static FoundMap? TryCurve(int[] v, int i, Layout l, Options opt, List<FoundMap> deferred)
    {
        int s = l.Type.Size();
        if (i >= v.Length) return null;
        int n = v[i];
        if (n < opt.MinCurveLength || n > opt.MaxDimension) return null;
        int xi = i + 1, di = xi + n;
        if (di > v.Length) return null;

        // (a) count, axis, values - the inline layout, exactly as before: an axis that rises, then smooth data
        if (di + n <= v.Length && Rising(v, xi, n))
        {
            int x0 = v[xi], x1 = v[xi + 1];
            // the "count" must not just start an evenly rising run
            if (x0 - n != x1 - x0 && !ContinuesRun(v, xi, n, di))
            {
                double roughAxis = Roughness(v, di, 1, n, l, out bool flatAxis);
                if (!flatAxis && roughAxis <= opt.MaxRoughness)
                {
                    var withAxis = Build(di * s, n, 1, l, xi * s, -1);
                    return new FoundMap(withAxis, Confidence(roughAxis, opt) - 10);
                }
            }
        }

        // (b) count, values - the axis is stored elsewhere, as in the Siemens MS43 e-fan curve at 0x74712 of the
        // reference data (count byte 6, six rising values, axis in a separate table). Accepted on curvature, not on
        // Roughness: a short monotone curve is the smoothest thing there is, yet Roughness scores it at 0.6 because it
        // expects steps of about a third of the range. Only reached when (a) fails, so inline curves are unchanged.
        // 0.12, not the 0.35 that was tried first: the MS43 fan curve measures 0.023, and a looser limit put thousands of
        // hits on structured data and a handful of them on four megabytes of random bytes.
        double curvature = Curvature(v, xi, n);
        if (curvature > 0.12) return null;
        if (!Monotone(v, xi, n)) return null;                        // a table is ordered; code and text are not
        if (xi + n < v.Length && ContinuesSmoothly(v, xi, n)) return null;   // the counted block has to end here
        // Deferred: a table with an inline axis or a two-dimensional shape is better evidence for the same bytes, so this
        // candidate is only kept if nothing stronger claimed them. Measured on the reference pack, letting it claim bytes
        // first cost 20 of the 90 two-dimensional maps the finder otherwise locates.
        var axisless = Build(xi * s, n, 1, l, -1, -1);
        axisless.Description = $"Curve whose axis is stored elsewhere ({l.Type} {(l.Endian == Endianness.Big ? "HiLo" : "LoHi")}); check the axis before editing.";
        deferred.Add(new FoundMap(axisless, Math.Max(10, 60 - (int)(curvature * 60))));
        return null;
    }

    /// <summary>True if the run rises or falls all the way: a calibration curve is ordered, arbitrary bytes are not.</summary>
    private static bool Monotone(int[] v, int start, int n)
    {
        bool up = true, down = true;
        for (int k = 1; k < n && (up || down); k++)
        {
            if (v[start + k] < v[start + k - 1]) up = false;
            if (v[start + k] > v[start + k - 1]) down = false;
        }
        return up || down;
    }

    /// <summary>
    /// True if the element after the block carries on its last step, i.e. the "table" is really the middle of a longer
    /// run - an axis or a constantly rising stretch of code rather than a counted table that ends where its count says.
    /// </summary>
    private static bool ContinuesSmoothly(int[] v, int start, int n)
    {
        double step = (v[start + n - 1] - v[start]) / Math.Max(1, n - 1);
        double next = v[start + n] - v[start + n - 1];
        return Math.Abs(next - step) <= Math.Max(1, Math.Abs(step) / 2);
    }

    /// <summary>
    /// Smoothness of a one-dimensional sequence: mean |second difference| divided by its range. A curve that rises in
    /// equal steps scores zero however few points it has, which <see cref="Roughness"/> cannot do: that metric expects
    /// steps of about a third of the range and so scores a straight 6-point ramp at 0.6, rejecting every short monotone
    /// curve - including the Siemens MS43 e-fan curve at 0x74712 in the reference data. Random data scores well above 1.
    /// </summary>
    private static double Curvature(int[] v, int start, int n)
    {
        if (n < 3) return double.MaxValue;
        int min = int.MaxValue, max = int.MinValue;
        for (int k = 0; k < n; k++) { if (v[start + k] < min) min = v[start + k]; if (v[start + k] > max) max = v[start + k]; }
        double range = max - min;
        if (range < 4) return double.MaxValue;                  // flat: nothing to edit
        double sum = 0;
        for (int k = 1; k + 1 < n; k++) sum += Math.Abs(v[start + k + 1] - 2 * v[start + k] + v[start + k - 1]);
        return sum / range / (n - 2);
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
    private static bool ContinuesRun(int[] v, int axisIndex, int n, int dataIndex)
    {
        double a = v[axisIndex + n - 2], b = v[axisIndex + n - 1];
        double d0 = v[dataIndex], d1 = v[dataIndex + 1];
        return b - a == d0 - b && d1 - d0 == b - a;
    }

    /// <summary>Strictly rising run of <paramref name="n"/> elements, read from the element array.</summary>
    private static bool Rising(int[] v, int start, int n)
    {
        if (start + n > v.Length) return false;
        for (int k = 1; k < n; k++) if (v[start + k] <= v[start + k - 1]) return false;
        return true;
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
    private static List<FoundMap> AxesWithoutCounts(BinaryImage img, int[] v, int[] byteView, Layout l, Options opt)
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
                    if (!Rising(v, a, na)) continue;
                    for (int nb = opt.MinDimension; nb <= longest; nb++)
                    {
                        int d = j + nb;
                        if (d + na * nb + 1 > v.Length || !Rising(v, j, nb) || ContinuesRun(v, j, nb, d)) continue;
                        // which axis runs along the rows? try both and keep the smoother reading
                        foreach (var (cols, rows, xIndex, yIndex) in new[] { (na, nb, a, j), (nb, na, j, a) })
                        {
                            if (RowEndRatio(v, d, rows, cols) < 2.5) continue;
                            double rough = Roughness(v, d, rows, cols, l, out bool flat);
                            if (flat || rough > opt.MaxRoughness || rough >= bestRough || LooksLikeBytePairs(byteView, d * (l.Type.Size() == 2 ? 2 : 1), rows, cols, l)) continue;
                            bestRough = rough;
                            best = new FoundMap(Build(d * s, cols, rows, l, xIndex * s, yIndex * s), Confidence(rough, opt) - 5);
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
    private static List<FoundMap> DataOnly(BinaryImage img, int[] v, int[] byteView, Layout l, Options opt)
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
                    double rough = Roughness(v, st, rows, cols, l, out bool flat);
                    if (!flat && rough <= opt.MaxRoughness && !LooksLikeBytePairs(byteView, st * (l.Type.Size() == 2 ? 2 : 1), rows, cols, l)) local.Add((st, cols, rows, rough));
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
    /// <param name="bytes8">The same bytes read as 8-bit values; a 16-bit element index maps to twice that byte index.</param>
    private static bool LooksLikeBytePairs(int[] bytes8, int startByte, int rows, int cols, Layout l)
    {
        if (l.Type != CellType.UInt16) return false;
        double rough = Roughness(bytes8, startByte, rows, cols * 2, new Layout(CellType.UInt8, Endianness.Big), out bool flat);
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
    private static double Roughness(int[] cells, int start, int rows, int cols, Layout l, out bool flat)
    {
        double min = double.MaxValue, max = double.MinValue;
        int count = rows * cols;
        for (int k = 0; k < count; k++)
        {
            int x = cells[start + k];
            if (x < min) min = x;
            if (x > max) max = x;
        }
        flat = max == min || min == l.Type.MaxRaw() || max - min < 3;
        if (flat) return double.MaxValue;
        double range = max - min, actual = 0, expected = 0;
        if (cols > 1)
            for (int r = 0; r < rows; r++)
            {
                int b = start + r * cols;
                for (int c = 1; c < cols; c++) actual += Math.Abs(cells[b + c] - cells[b + c - 1]) / range;
                expected += (cols - 1) / 3.0;
            }
        if (rows > 1)
            for (int c = 0; c < cols; c++)
            {
                for (int r = 1; r < rows; r++) actual += Math.Abs(cells[start + r * cols + c] - cells[start + (r - 1) * cols + c]) / range;
                expected += (rows - 1) / 3.0;
            }
        return actual / expected;
    }
}
