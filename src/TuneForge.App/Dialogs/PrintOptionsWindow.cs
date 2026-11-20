using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using TuneForge.Core.Compare;

namespace TuneForge.App.Dialogs;

/// <summary>
/// Print layout for the map list: paper, orientation, margins and type size. WinOLS calls this "configure printing";
/// here it produces the <c>@page</c> rule the browser uses, so there is no printer driver to fight - the browser prints
/// it, to a printer or to PDF.
/// </summary>
public sealed class PrintOptionsWindow : FormWindow
{
    private readonly ComboBox _paper = new() { ItemsSource = new[] { "A4", "A5", "Letter", "Legal" }, SelectedItem = "A4" };
    private readonly ComboBox _orientation = new() { ItemsSource = new[] { "Portrait", "Landscape" }, SelectedItem = "Portrait" };
    private readonly TextBox _margin;
    private readonly TextBox _font;
    private readonly TextBlock _hint;

    public PrintOptionsWindow(int mapCount) : base("Print the map list", 460)
    {
        Section($"{mapCount:N0} map(s)");
        Add("Paper", _paper);
        Add("Orientation", _orientation);
        _margin = Field("Margins (mm)", "14");
        _font = Field("Type size (pt)", "11");
        _hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Hint(14, 11) };
        Add("Preview", _hint);
        foreach (var box in new[] { _margin, _font })
            box.TextChanged += (_, _) => _hint.Text = Hint(Parsed(_margin.Text, 14), Parsed(_font.Text, 11));
    }

    private static string Hint(double margin, double font)
    {
        double textWidth = 210 - 2 * margin;                       // A4 portrait, the usual starting point
        int columns = Math.Max(2, (int)(textWidth / Math.Max(24, font * 3.2)));
        return $"{textWidth:0.#} mm of text across the page; the table will use about {columns} columns before it wraps. " +
               "Landscape fits roughly a third more.";
    }

    private static double Parsed(string text, double fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 0 ? v : fallback;

    public MapListPage.Options Options { get; private set; } = new();

    protected override string? Validate()
    {
        if (!double.TryParse(_margin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double margin) || margin < 0 || margin > 60)
            return "Margins must be a number of millimetres between 0 and 60.";
        if (!double.TryParse(_font.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double font) || font < 6 || font > 20)
            return "Type size must be between 6 and 20 points.";

        Options = new MapListPage.Options
        {
            Paper = (string)_paper.SelectedItem,
            Landscape = (string)_orientation.SelectedItem == "Landscape",
            MarginMm = margin,
            FontPt = font,
        };
        return null;
    }
}
