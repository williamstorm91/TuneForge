using System.Collections.Concurrent;
using System.Globalization;

namespace TuneForge.Core.Maps;

/// <summary>
/// Arithmetic formulas in one variable, as used by A2L <c>FORM</c> conversions and TunerPro equations,
/// e.g. <c>X1*0.75-40</c>, <c>sqrt(X)*2</c>, <c>2^(X/16)</c>, <c>0x10 * X</c>.
/// Operators: + − * / ^ (or **) and unary minus; functions: sqrt, exp, ln/log, log10, abs, sin, cos, tan,
/// asin, acos, atan, sinh, cosh, tanh, pow(a,b), min(a,b), max(a,b), floor, ceil, round; constant pi.
/// Any other identifier (X, X1, x …) is the input variable.
/// </summary>
public static class Formula
{
    private static readonly ConcurrentDictionary<string, Func<double, double>> Cache = new();

    public static double Evaluate(string expression, double x) => Compile(expression)(x);

    /// <summary>Parses once and returns a fast delegate; results are cached per expression text.</summary>
    public static Func<double, double> Compile(string expression) =>
        Cache.GetOrAdd(expression, e => new Parser(e).Parse());

    /// <summary>True if the text parses; <paramref name="error"/> explains why not.</summary>
    public static bool TryValidate(string expression, out string? error)
    {
        try { _ = new Parser(expression).Parse()(1); error = null; return true; }
        catch (FormatException ex) { error = ex.Message; return false; }
    }

    /// <summary>
    /// Solves f(x) = y for x, assuming f is monotonic around the answer: brackets the root by widening an interval,
    /// then bisects. A bracket that spans a pole (1/x and friends) changes sign without crossing the answer, so a
    /// result is only returned when it reproduces y; otherwise a scan over magnitudes is tried and NaN returned if
    /// nothing does.
    /// </summary>
    public static double Solve(Func<double, double> f, double y)
    {
        double r = Widen(f, y);
        if (IsRoot(f, r, y)) return r;
        // A pole inside the first bracket gives a plausible-looking but wrong answer, so scan for a root that holds.
        double previous = 0, previousValue = f(0);
        foreach (double magnitude in ScanPoints())
        {
            double value = f(magnitude);
            if (!double.IsFinite(value)) { previous = magnitude; previousValue = value; continue; }
            if (value == y) return magnitude;
            if (double.IsFinite(previousValue) && (value - y < 0) != (previousValue - y < 0))
            {
                r = Bisect(f, previous, magnitude, y);
                if (IsRoot(f, r, y)) return r;
            }
            previous = magnitude;
            previousValue = value;
        }
        return double.NaN;
    }

    /// <summary>Sample magnitudes on both sides of zero, dense enough that every monotonic branch is bracketed.</summary>
    private static IEnumerable<double> ScanPoints()
    {
        foreach (double sign in new[] { 1.0, -1.0 })
        {
            for (int k = -9; k <= 12; k++)
            {
                yield return sign * Math.Pow(10, k);
                yield return sign * 3 * Math.Pow(10, k);
            }
        }
        yield return 0;
    }

    private static bool IsRoot(Func<double, double> f, double x, double y)
    {
        double value = f(x);
        return double.IsFinite(value) && Math.Abs(value - y) <= 1e-7 * Math.Max(1, Math.Abs(y));
    }

    private static double Bisect(Func<double, double> f, double lo, double hi, double y)
    {
        double flo = f(lo) - y;
        for (int i = 0; i < 200 && hi - lo > 1e-13 * Math.Max(1, Math.Abs(lo)); i++)
        {
            double mid = (lo + hi) / 2, fm = f(mid) - y;
            if (fm == 0) return mid;
            if ((fm < 0) == (flo < 0)) { lo = mid; flo = fm; } else hi = mid;
        }
        return (lo + hi) / 2;
    }

    private static double Widen(Func<double, double> f, double y)
    {
        double lo = -1, hi = 1;
        double flo = f(lo) - y, fhi = f(hi) - y;
        for (int i = 0; i < 80 && !(flo * fhi <= 0); i++)
        {
            // widen asymmetrically toward the side that moves us closer
            if (Math.Abs(flo) < Math.Abs(fhi)) { lo = lo * 2 - 1; flo = f(lo) - y; }
            else { hi = hi * 2 + 1; fhi = f(hi) - y; }
            if (double.IsNaN(flo)) { lo = 0; flo = f(lo) - y; }
            if (double.IsNaN(fhi)) { hi = 0; fhi = f(hi) - y; }
        }
        if (!(flo * fhi <= 0)) return double.NaN;
        for (int i = 0; i < 200 && hi - lo > 1e-12 * Math.Max(1, Math.Abs(lo)); i++)
        {
            double mid = (lo + hi) / 2, fm = f(mid) - y;
            if (fm == 0) return mid;
            if ((fm < 0) == (flo < 0)) { lo = mid; flo = fm; } else hi = mid;
        }
        return (lo + hi) / 2;
    }

    private sealed class Parser(string text)
    {
        private readonly string _s = text;
        private int _i;

        public Func<double, double> Parse()
        {
            var f = Expr();
            Skip();
            if (_i < _s.Length) throw new FormatException($"Unexpected '{_s[_i]}' at position {_i + 1} in '{_s}'.");
            return f;
        }

        private Func<double, double> Expr()
        {
            var v = Term();
            while (true)
            {
                Skip();
                if (Eat('+')) { var a = v; var b = Term(); v = x => a(x) + b(x); }
                else if (Peek('-')) { _i++; var a = v; var b = Term(); v = x => a(x) - b(x); }
                else return v;
            }
        }

        private Func<double, double> Term()
        {
            var v = Unary();
            while (true)
            {
                Skip();
                if (_i + 1 < _s.Length && _s[_i] == '*' && _s[_i + 1] == '*') return v; // power, handled below
                if (Eat('*')) { var a = v; var b = Unary(); v = x => a(x) * b(x); }
                else if (Eat('/')) { var a = v; var b = Unary(); v = x => a(x) / b(x); }
                else return v;
            }
        }

        private Func<double, double> Unary()
        {
            Skip();
            if (Eat('-')) { var a = Unary(); return x => -a(x); }
            if (Eat('+')) return Unary();
            return Power();
        }

        private Func<double, double> Power()
        {
            var b = Primary();
            Skip();
            bool pow = Eat('^');
            if (!pow && _i + 1 < _s.Length && _s[_i] == '*' && _s[_i + 1] == '*') { _i += 2; pow = true; }
            if (!pow) return b;
            var e = Unary(); // right-associative, allows 2^-x
            return x => Math.Pow(b(x), e(x));
        }

        private Func<double, double> Primary()
        {
            Skip();
            if (_i >= _s.Length) throw new FormatException($"Formula '{_s}' ends unexpectedly.");
            if (Eat('('))
            {
                var v = Expr();
                Skip();
                if (!Eat(')')) throw new FormatException($"Missing ')' in '{_s}'.");
                return v;
            }
            if (char.IsLetter(_s[_i]) || _s[_i] == '_')
            {
                int start = _i;
                while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] == '_')) _i++;
                string id = _s[start.._i].ToLowerInvariant();
                Skip();
                if (Peek('('))
                {
                    _i++;
                    var args = new List<Func<double, double>> { Expr() };
                    Skip();
                    while (Eat(',')) { args.Add(Expr()); Skip(); }
                    if (!Eat(')')) throw new FormatException($"Missing ')' after {id}( in '{_s}'.");
                    return Function(id, args);
                }
                if (id == "pi") return _ => Math.PI;
                return x => x; // the input variable
            }
            if (_s[_i] == '0' && _i + 1 < _s.Length && _s[_i + 1] is 'x' or 'X')
            {
                int h = _i += 2;
                while (_i < _s.Length && Uri.IsHexDigit(_s[_i])) _i++;
                if (h == _i) throw new FormatException($"Hex digits expected in '{_s}'.");
                double hv = long.Parse(_s[h.._i], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                return _ => hv;
            }
            int n = _i;
            while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.' ||
                   (_s[_i] is 'e' or 'E' && _i > n && _i + 1 < _s.Length && (char.IsDigit(_s[_i + 1]) || _s[_i + 1] is '+' or '-')) ||
                   (_s[_i] is '+' or '-' && _i > n && _s[_i - 1] is 'e' or 'E'))) _i++;
            if (n == _i) throw new FormatException($"Number expected at position {_i + 1} in '{_s}'.");
            double c = double.Parse(_s.AsSpan(n, _i - n), NumberStyles.Float, CultureInfo.InvariantCulture);
            return _ => c;
        }

        private Func<double, double> Function(string id, List<Func<double, double>> a)
        {
            void Need(int k) { if (a.Count != k) throw new FormatException($"{id} takes {k} argument(s)."); }
            switch (id)
            {
                case "pow": Need(2); { var p = a[0]; var q = a[1]; return x => Math.Pow(p(x), q(x)); }
                case "min": Need(2); { var p = a[0]; var q = a[1]; return x => Math.Min(p(x), q(x)); }
                case "max": Need(2); { var p = a[0]; var q = a[1]; return x => Math.Max(p(x), q(x)); }
            }
            Need(1);
            var f = a[0];
            Func<double, double> op = id switch
            {
                "sqrt" => Math.Sqrt,
                "exp" => Math.Exp,
                "ln" or "log" => Math.Log,
                "log10" => Math.Log10,
                "abs" => Math.Abs,
                "sin" => Math.Sin,
                "cos" => Math.Cos,
                "tan" => Math.Tan,
                "asin" or "arcsin" => Math.Asin,
                "acos" or "arccos" => Math.Acos,
                "atan" or "arctan" => Math.Atan,
                "sinh" => Math.Sinh,
                "cosh" => Math.Cosh,
                "tanh" => Math.Tanh,
                "floor" => Math.Floor,
                "ceil" => Math.Ceiling,
                "round" => v => Math.Round(v, MidpointRounding.AwayFromZero),
                _ => throw new FormatException($"Unknown function '{id}' in '{_s}'."),
            };
            return x => op(f(x));
        }

        private void Skip()
        {
            while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
        }

        private bool Peek(char c) => _i < _s.Length && _s[_i] == c;

        private bool Eat(char c)
        {
            if (Peek(c)) { _i++; return true; }
            return false;
        }
    }
}
