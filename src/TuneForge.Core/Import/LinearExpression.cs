using System.Globalization;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Import;

/// <summary>
/// Evaluates simple arithmetic conversion formulas in one variable (e.g. "X*0.75-40", "(X/2)+1")
/// and turns them into a linear <see cref="Scaling"/> when they are linear.
/// </summary>
public static class LinearExpression
{
    public static double Evaluate(string expr, double x) => new Parser(expr, x).Parse();

    /// <summary>Returns the linear scaling for the formula, or null when it is not linear.</summary>
    public static Scaling? ToScaling(string expr)
    {
        if (string.IsNullOrWhiteSpace(expr)) return Scaling.Identity;
        double y0 = Evaluate(expr, 0), y1 = Evaluate(expr, 1);
        double factor = y1 - y0;
        foreach (double probe in new[] { 2.0, 100.0, -37.0, 65535.0 })
        {
            double expected = factor * probe + y0;
            double actual = Evaluate(expr, probe);
            if (Math.Abs(actual - expected) > 1e-6 * Math.Max(1, Math.Abs(expected))) return null;
        }
        return new Scaling(factor, y0);
    }

    private ref struct Parser(string text, double x)
    {
        private readonly ReadOnlySpan<char> _s = text;
        private int _i;

        public double Parse()
        {
            double v = Expr();
            Skip();
            if (_i < _s.Length) throw new FormatException($"Unexpected '{_s[_i]}' in formula '{_s}'.");
            return v;
        }

        private double Expr()
        {
            double v = Term();
            while (true)
            {
                Skip();
                if (Eat('+')) v += Term();
                else if (Eat('-')) v -= Term();
                else return v;
            }
        }

        private double Term()
        {
            double v = Unary();
            while (true)
            {
                Skip();
                if (Eat('*')) v *= Unary();
                else if (Eat('/')) v /= Unary();
                else return v;
            }
        }

        private double Unary()
        {
            Skip();
            if (Eat('-')) return -Unary();
            if (Eat('+')) return Unary();
            return Primary();
        }

        private double Primary()
        {
            Skip();
            if (Eat('('))
            {
                double v = Expr();
                Skip();
                if (!Eat(')')) throw new FormatException("Missing ')'.");
                return v;
            }
            if (_i < _s.Length && char.IsLetter(_s[_i]))
            {
                int start = _i;
                while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] == '_')) _i++;
                // Any identifier is treated as the input variable (TunerPro uses X, A2L tools use X or x).
                _ = _s[start.._i];
                return x;
            }
            int n = _i;
            while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.' || _s[_i] is 'e' or 'E' ||
                   ((_s[_i] is '+' or '-') && _i > n && _s[_i - 1] is 'e' or 'E'))) _i++;
            if (n == _i) throw new FormatException($"Number expected at position {_i} in '{_s}'.");
            return double.Parse(_s[n.._i], NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private void Skip()
        {
            while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
        }

        private bool Eat(char c)
        {
            if (_i < _s.Length && _s[_i] == c) { _i++; return true; }
            return false;
        }
    }
}
