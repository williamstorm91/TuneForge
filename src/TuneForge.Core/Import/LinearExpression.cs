using System.Globalization;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Import;

/// <summary>
/// Evaluates simple arithmetic conversion formulas in one variable (e.g. "X*0.75-40", "(X/2)+1")
/// and turns them into a linear <see cref="Scaling"/> when they are linear.
/// </summary>
public static class LinearExpression
{
    public static double Evaluate(string expr, double x) => Formula.Evaluate(expr, x);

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
}
