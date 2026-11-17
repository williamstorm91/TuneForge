namespace TuneForge.Core.Maps;

/// <summary>
/// Conversion between raw and physical values. Normally linear (physical = raw * Factor + Offset);
/// optionally a rational function (<see cref="Rational"/>) or a lookup table (<see cref="TableRaw"/>/<see cref="TablePhysical"/>),
/// as found in A2L COMPU_METHOD RAT_FUNC / TAB_INTP / TAB_NOINTP, or a free formula (<see cref="Formula"/>, A2L FORM and
/// non-linear TunerPro equations). Factor/Offset are ignored when one of those is set.
/// <see cref="Labels"/> (A2L COMPU_VTAB) names individual raw values, e.g. 0 = "off"; it does not change the numbers.
/// </summary>
public sealed record Scaling(double Factor = 1, double Offset = 0)
{
    public static readonly Scaling Identity = new();

    /// <summary>A2L RAT_FUNC coefficients a…f: raw = (a·p² + b·p + c) / (d·p² + e·p + f), p = physical.</summary>
    public double[]? Rational { get; init; }

    /// <summary>Lookup table raw values (ascending), paired with <see cref="TablePhysical"/>.</summary>
    public double[]? TableRaw { get; init; }

    public double[]? TablePhysical { get; init; }

    /// <summary>Interpolate between table points (TAB_INTP); otherwise the nearest lower point is used (TAB_NOINTP).</summary>
    public bool TableInterpolate { get; init; } = true;

    /// <summary>physical = f(X), e.g. "X1*0.5 + sqrt(X1)". See <see cref="Maps.Formula"/>.</summary>
    public string? Formula { get; init; }

    /// <summary>Optional raw = g(physical); when missing the formula is inverted numerically.</summary>
    public string? FormulaInverse { get; init; }

    /// <summary>Text for particular raw values (verbal conversion tables).</summary>
    public List<ValueLabel>? Labels { get; init; }

    public bool IsLinear => Rational == null && TableRaw == null && Formula == null;

    /// <summary>The label for a raw value, if there is one.</summary>
    public string? LabelFor(double raw) => Labels?.FirstOrDefault(l => l.Raw == raw)?.Text;

    /// <summary>Short human description, e.g. "×0.1 +5", "rational", "table (12 points)".</summary>
    public string Describe() =>
        Formula != null ? $"formula {Formula}"
        : TableRaw != null ? $"table ({TableRaw.Length} points{(TableInterpolate ? "" : ", no interpolation")})"
        : Rational != null ? "rational function"
        : Factor == 1 && Offset == 0 ? "raw"
        : $"×{Factor:G6}{(Offset != 0 ? (Offset > 0 ? " +" : " ") + Offset.ToString("G6") : "")}";

    /// <summary>Physical change for a one-unit raw step near <paramref name="raw"/> (used for +/− keys).</summary>
    public double StepAt(double raw) => IsLinear ? Factor : ToPhysical(raw + 1) - ToPhysical(raw);

    public double ToPhysical(double raw)
    {
        if (TableRaw is { Length: > 0 } tr && TablePhysical is { } tp && tp.Length == tr.Length)
            return Lookup(tr, tp, raw, TableInterpolate);
        if (Rational is { Length: 6 } k) return RationalInverse(k, raw);
        if (Formula != null) return Maps.Formula.Compile(Formula)(raw);
        return raw * Factor + Offset;
    }

    public double ToRaw(double physical)
    {
        if (TableRaw is { Length: > 0 } tr && TablePhysical is { } tp && tp.Length == tr.Length)
        {
            if (IsMonotonic(tp))
            {
                // invert by swapping the columns (sorted by physical value)
                var order = Enumerable.Range(0, tp.Length).OrderBy(i => tp[i]).ToArray();
                double r = Lookup([.. order.Select(i => tp[i])], [.. order.Select(i => tr[i])], physical, true);
                return TableInterpolate ? r : NearestPoint(tr, r);
            }
            int best = 0;
            for (int i = 1; i < tp.Length; i++)
                if (Math.Abs(tp[i] - physical) < Math.Abs(tp[best] - physical)) best = i;
            return tr[best];
        }
        if (Formula != null)
        {
            if (FormulaInverse != null) return Maps.Formula.Compile(FormulaInverse)(physical);
            double r = Maps.Formula.Solve(Maps.Formula.Compile(Formula), physical);
            return double.IsNaN(r) ? throw new InvalidOperationException($"No raw value gives {physical} with {Formula}.") : r;
        }
        if (Rational is { Length: 6 } k)
        {
            double den = k[3] * physical * physical + k[4] * physical + k[5];
            if (den == 0) throw new InvalidOperationException("Rational scaling has no value here.");
            return (k[0] * physical * physical + k[1] * physical + k[2]) / den;
        }
        return Factor == 0 ? throw new InvalidOperationException("Scaling factor is zero.") : (physical - Offset) / Factor;
    }

    /// <summary>Solves raw = (a p² + b p + c)/(d p² + e p + f) for p.</summary>
    private static double RationalInverse(double[] k, double raw)
    {
        double a = k[0] - k[3] * raw, b = k[1] - k[4] * raw, c = k[2] - k[5] * raw;
        if (Math.Abs(a) < 1e-15)
            return b == 0 ? double.NaN : -c / b;
        double disc = b * b - 4 * a * c;
        if (disc < 0) return double.NaN;
        double sq = Math.Sqrt(disc);
        double p1 = (-b + sq) / (2 * a), p2 = (-b - sq) / (2 * a);
        // prefer the non-negative root (physical quantities such as rpm, load, temperature in K)
        return p1 >= 0 && (p2 < 0 || p1 <= p2) ? p1 : p2 >= 0 ? p2 : p1;
    }

    private static double Lookup(double[] xs, double[] ys, double x, bool interpolate)
    {
        if (x <= xs[0]) return ys[0];
        if (x >= xs[^1]) return ys[^1];
        int i = Array.BinarySearch(xs, x);
        if (i >= 0) return ys[i];
        i = ~i; // xs[i-1] < x < xs[i]
        if (!interpolate) return ys[i - 1];
        double t = (x - xs[i - 1]) / (xs[i] - xs[i - 1]);
        return ys[i - 1] + t * (ys[i] - ys[i - 1]);
    }

    private static double NearestPoint(double[] xs, double x)
    {
        double best = xs[0];
        foreach (var v in xs) if (Math.Abs(v - x) < Math.Abs(best - x)) best = v;
        return best;
    }

    private static bool IsMonotonic(double[] v)
    {
        bool up = true, down = true;
        for (int i = 1; i < v.Length; i++) { up &= v[i] > v[i - 1]; down &= v[i] < v[i - 1]; }
        return up || down;
    }

    public bool Equals(Scaling? other) =>
        other is not null && Factor == other.Factor && Offset == other.Offset && TableInterpolate == other.TableInterpolate
        && SeqEq(Rational, other.Rational) && SeqEq(TableRaw, other.TableRaw) && SeqEq(TablePhysical, other.TablePhysical)
        && Formula == other.Formula && FormulaInverse == other.FormulaInverse
        && (Labels ?? []).SequenceEqual(other.Labels ?? []);

    public override int GetHashCode() => HashCode.Combine(Factor, Offset, Rational?.Length, TableRaw?.Length);

    private static bool SeqEq(double[]? a, double[]? b) => a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);
}

/// <summary>Text shown for one raw value (A2L COMPU_VTAB).</summary>
public sealed record ValueLabel(double Raw, string Text);
