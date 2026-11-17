using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace TuneForge.App.Controls;

internal static class Heat
{
    private static readonly Color[] Stops =
    [
        Color.FromRgb(0x2B, 0x59, 0xC3), // low: blue
        Color.FromRgb(0x2A, 0xB0, 0x7F), // green
        Color.FromRgb(0xF2, 0xC1, 0x2E), // yellow
        Color.FromRgb(0xE8, 0x5D, 0x2A), // orange
        Color.FromRgb(0xC6, 0x28, 0x28), // high: red
    ];

    private static readonly Dictionary<int, SolidColorBrush> Cache = [];

    /// <summary>Colour for t in [0,1], blended toward the background so text stays readable.</summary>
    public static SolidColorBrush Brush(double t, double strength = 0.55)
    {
        if (double.IsNaN(t)) t = 0;
        t = Math.Clamp(t, 0, 1);
        int key = (int)(t * 255) | ((int)(strength * 100) << 8);
        if (Cache.TryGetValue(key, out var b)) return b;
        double pos = t * (Stops.Length - 1);
        int i = Math.Min((int)pos, Stops.Length - 2);
        double f = pos - i;
        Color a = Stops[i], c = Stops[i + 1];
        Color mix = Color.FromRgb(Lerp(a.R, c.R, f), Lerp(a.G, c.G, f), Lerp(a.B, c.B, f));
        Color bg = Theme.HeatBase;
        var result = new SolidColorBrush(Color.FromRgb(Lerp(bg.R, mix.R, strength), Lerp(bg.G, mix.G, strength), Lerp(bg.B, mix.B, strength)));
        result.Freeze();
        Cache[key] = result;
        return result;
    }

    public static Color Solid(double t) => Brush(t, 1).Color;

    /// <summary>Called when the theme changes (the blend base differs).</summary>
    public static void ClearCache() => Cache.Clear();

    private static byte Lerp(byte a, byte b, double f) => (byte)Math.Round(a + (b - a) * f);
}

internal static class Text
{
    public static readonly Typeface Mono = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    public static readonly Typeface MonoBold = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    public static readonly Typeface Ui = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public static FormattedText Format(string s, Typeface face, double size, Brush brush, double dpi) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush, dpi);

    public static string Number(double v)
    {
        if (double.IsNaN(v)) return "";
        double a = Math.Abs(v);
        string fmt = a >= 1000 || v == Math.Floor(v) ? "0.##" : a >= 10 ? "0.###" : "0.####";
        return v.ToString(fmt, CultureInfo.InvariantCulture);
    }
}
