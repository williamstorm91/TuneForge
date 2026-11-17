using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace TuneForge.App;

public enum ThemeChoice
{
    Light,
    Dark,
    System,
}

/// <summary>
/// Light and dark palettes. Standard controls follow WPF's Fluent dark theme in dark mode (the light mode keeps the
/// classic look); the application brushes in App.xaml (Chrome, Canvas, Line …) are swapped, and the custom-drawn views
/// (hex dump, map table, charts) read their colours from here and redraw on <see cref="Changed"/>.
/// </summary>
public static class Theme
{
    public static bool IsDark { get; private set; }

    /// <summary>Raised after the theme changed; custom-drawn controls redraw.</summary>
    public static event Action? Changed;

    // ----- colours for custom-drawn controls -----
    public static Brush Paper { get; private set; } = Brushes.White;          // view background
    public static Brush Ink { get; private set; } = Brushes.Black;            // main text
    public static Brush InkMuted { get; private set; } = Brushes.Gray;        // labels, axis numbers
    public static Brush InkSoft { get; private set; } = Brushes.DimGray;      // ASCII column, axis headers
    public static Brush HeaderBg { get; private set; } = Freeze(0xF1, 0xF3, 0xF5);
    public static Brush GridLine { get; private set; } = Freeze(0xD9, 0xDC, 0xE1);
    public static Brush GridFaint { get; private set; } = Freeze(0xEE, 0xF0, 0xF3);
    public static Brush DiffBg { get; private set; } = Freeze(0xFF, 0xD5, 0xD5);
    public static Brush MapBg { get; private set; } = Freeze(0xE8, 0xF0, 0xFF);
    public static Brush MapHiBg { get; private set; } = Freeze(0xC7, 0xDB, 0xFF);
    public static Brush SelectionBg { get; private set; } = Freeze(0x9C, 0xC3, 0xFF);
    public static Brush ChangedText { get; private set; } = Brushes.DarkRed;
    public static Color Accent { get; private set; } = Color.FromRgb(0x1D, 0x4E, 0xD8);
    public static Brush AccentBrush { get; private set; } = Freeze(0x1D, 0x4E, 0xD8);

    /// <summary>Background that heat-map colours are blended toward.</summary>
    public static Color HeatBase { get; private set; } = Colors.White;

    public static ThemeChoice Current { get; private set; } = ThemeChoice.Light;

    public static void Apply(ThemeChoice choice)
    {
        Current = choice;
        bool dark = choice == ThemeChoice.Dark || (choice == ThemeChoice.System && SystemUsesDark());
        IsDark = dark;
        var app = Application.Current;

#pragma warning disable WPF0001 // Fluent theme API is marked experimental
        app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.None;
#pragma warning restore WPF0001

        var r = app.Resources;
        if (dark)
        {
            Set(r, "Accent", 0x60, 0x8D, 0xF5);
            Set(r, "AccentSoft", 0x1E, 0x2A, 0x45);
            Set(r, "Chrome", 0x20, 0x22, 0x27);
            Set(r, "Paper", 0x1A, 0x1C, 0x21);
            Set(r, "Canvas", 0x17, 0x18, 0x1C);
            Set(r, "Line", 0x34, 0x37, 0x3E);
            Set(r, "Muted", 0x9C, 0xA3, 0xAF);
            Set(r, "Subtle", 0x1B, 0x1D, 0x22);
            Set(r, "Strong", 0xE5, 0xE7, 0xEB);
            Set(r, "Faint", 0x6B, 0x72, 0x80);
            Set(r, "Ink", 0xE5, 0xE7, 0xEB);
            Set(r, "Hover", 0x2C, 0x30, 0x38);
            Set(r, "Pressed", 0x36, 0x3B, 0x45);

            Paper = Freeze(0x1A, 0x1C, 0x21);
            Ink = Freeze(0xE5, 0xE7, 0xEB);
            InkMuted = Freeze(0x9C, 0xA3, 0xAF);
            InkSoft = Freeze(0x8B, 0x93, 0x9F);
            HeaderBg = Freeze(0x24, 0x27, 0x2E);
            GridLine = Freeze(0x3A, 0x3E, 0x47);
            GridFaint = Freeze(0x2A, 0x2D, 0x34);
            DiffBg = Freeze(0x5A, 0x24, 0x28);
            MapBg = Freeze(0x1F, 0x2B, 0x40);
            MapHiBg = Freeze(0x2A, 0x3D, 0x63);
            SelectionBg = Freeze(0x2F, 0x55, 0x9C);
            ChangedText = Freeze(0xFF, 0x8A, 0x80);
            Accent = Color.FromRgb(0x60, 0x8D, 0xF5);
            HeatBase = Color.FromRgb(0x1A, 0x1C, 0x21);
        }
        else
        {
            Set(r, "Accent", 0x1D, 0x4E, 0xD8);
            Set(r, "AccentSoft", 0xE8, 0xEE, 0xFC);
            Set(r, "Chrome", 0xFF, 0xFF, 0xFF);
            Set(r, "Paper", 0xFF, 0xFF, 0xFF);
            Set(r, "Canvas", 0xF4, 0xF5, 0xF7);
            Set(r, "Line", 0xE2, 0xE5, 0xEA);
            Set(r, "Muted", 0x6B, 0x72, 0x80);
            Set(r, "Subtle", 0xFA, 0xFA, 0xFB);
            Set(r, "Strong", 0x37, 0x41, 0x51);
            Set(r, "Faint", 0x9C, 0xA3, 0xAF);
            Set(r, "Ink", 0x1F, 0x29, 0x37);
            Set(r, "Hover", 0xEE, 0xF1, 0xF5);
            Set(r, "Pressed", 0xE1, 0xE6, 0xEE);

            Paper = Brushes.White;
            Ink = Brushes.Black;
            InkMuted = Brushes.Gray;
            InkSoft = Brushes.DimGray;
            HeaderBg = Freeze(0xF1, 0xF3, 0xF5);
            GridLine = Freeze(0xD9, 0xDC, 0xE1);
            GridFaint = Freeze(0xEE, 0xF0, 0xF3);
            DiffBg = Freeze(0xFF, 0xD5, 0xD5);
            MapBg = Freeze(0xE8, 0xF0, 0xFF);
            MapHiBg = Freeze(0xC7, 0xDB, 0xFF);
            SelectionBg = Freeze(0x9C, 0xC3, 0xFF);
            ChangedText = Brushes.DarkRed;
            Accent = Color.FromRgb(0x1D, 0x4E, 0xD8);
            HeatBase = Colors.White;
        }
        AccentBrush = Freeze(Accent.R, Accent.G, Accent.B);
        Controls.Heat.ClearCache();
        Changed?.Invoke();
    }

    /// <summary>Badge colours (background, text) for a status kind, readable in both themes.</summary>
    public static (Brush Back, Brush Fore) Badge(BadgeKind kind) => (kind, IsDark) switch
    {
        (BadgeKind.Neutral, false) => (Freeze(0xF3, 0xF4, 0xF6), Freeze(0x6B, 0x72, 0x80)),
        (BadgeKind.Warning, false) => (Freeze(0xFE, 0xF3, 0xC7), Freeze(0x92, 0x40, 0x0E)),
        (BadgeKind.Good, false) => (Freeze(0xDC, 0xFC, 0xE7), Freeze(0x16, 0x65, 0x34)),
        (BadgeKind.Bad, false) => (Freeze(0xFE, 0xE2, 0xE2), Freeze(0x99, 0x1B, 0x1B)),
        (BadgeKind.Error, false) => (Freeze(0xFF, 0xED, 0xD5), Freeze(0x9A, 0x34, 0x12)),
        (BadgeKind.Neutral, true) => (Freeze(0x2A, 0x2D, 0x34), Freeze(0x9C, 0xA3, 0xAF)),
        (BadgeKind.Warning, true) => (Freeze(0x42, 0x34, 0x10), Freeze(0xFC, 0xD3, 0x4D)),
        (BadgeKind.Good, true) => (Freeze(0x14, 0x3A, 0x24), Freeze(0x86, 0xEF, 0xAC)),
        (BadgeKind.Bad, true) => (Freeze(0x4A, 0x1C, 0x1C), Freeze(0xFC, 0xA5, 0xA5)),
        _ => (Freeze(0x45, 0x2A, 0x12), Freeze(0xFD, 0xBA, 0x74)),
    };

    /// <summary>Text colour for status words (OK / warning / error) in lists, readable in both themes.</summary>
    public static Brush Status(BadgeKind kind) => kind switch
    {
        BadgeKind.Good => IsDark ? Freeze(0x4A, 0xDE, 0x80) : Brushes.ForestGreen,
        BadgeKind.Warning => IsDark ? Freeze(0xFA, 0xCC, 0x15) : Brushes.DarkGoldenrod,
        BadgeKind.Bad => IsDark ? Freeze(0xF8, 0x71, 0x71) : Brushes.Crimson,
        BadgeKind.Error => IsDark ? Freeze(0xFB, 0x92, 0x3C) : Brushes.DarkOrange,
        _ => InkMuted,
    };

    public static bool SystemUsesDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    }

    private static void Set(ResourceDictionary r, string key, byte red, byte green, byte blue) =>
        r[key] = Freeze(red, green, blue);

    private static SolidColorBrush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public enum BadgeKind
{
    Neutral,
    Warning,
    Good,
    Bad,
    Error,
}
