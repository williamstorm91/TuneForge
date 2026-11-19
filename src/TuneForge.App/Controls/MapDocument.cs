using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using TuneForge.Core.Maps;

namespace TuneForge.App.Controls;

/// <summary>
/// One open map window: header with display mode, the views, and a WinOLS-style view strip at the bottom
/// (Text, 2D, 3D, Text + 2D, Text + 3D).
/// </summary>
public sealed class MapDocument : DockPanel
{
    private readonly RowDefinition _tableRow = new() { Height = new GridLength(1, GridUnitType.Star) };
    private readonly RowDefinition _splitRow = new() { Height = new GridLength(5) };
    private readonly RowDefinition _chartRow = new() { Height = new GridLength(1, GridUnitType.Star) };
    private readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _sub = new() { Foreground = Theme.InkMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly ComboBox _display = new() { Width = 150, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly List<ToggleButton> _viewButtons = [];

    public static readonly string[] ViewNames = ["Text", "2D", "3D", "Text + 2D", "Text + 3D"];

    public MapTableView Table { get; } = new();
    public MapChartView Chart { get; } = new();
    public MapDefinition Map { get; }
    public int View { get; private set; } = 4;

    /// <summary>When set, the comparison is this other map (same size) in the current version instead of the same map in the comparison version.</summary>
    public MapDefinition? CompareWith { get; set; }

    public MapDocument(MapDefinition map)
    {
        Map = map;
        Background = Theme.Paper;

        // header
        var header = new DockPanel { Margin = new Thickness(10, 6, 8, 6), LastChildFill = false };
        _display.ItemsSource = new[] { "Values", "Difference", "Difference %", "Comparison values" };
        _display.SelectedIndex = 0;
        _display.ToolTip = "Show values, the difference to the comparison version, or the comparison's values";
        _display.SelectionChanged += (_, _) =>
        {
            Table.Display = (TableDisplay)_display.SelectedIndex;
            SyncChart();
        };
        Table.SelectionChanged += rect =>
        {
            Chart.Highlight = rect;
            if (View != 0) Chart.Refresh();
        };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(new TextBlock { Text = "Show", VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.InkMuted, Margin = new Thickness(0, 0, 6, 0) });
        right.Children.Add(_display);
        DockPanel.SetDock(right, Dock.Right);
        header.Children.Add(right);
        header.Children.Add(_title);
        header.Children.Add(_sub);
        DockPanel.SetDock(header, Dock.Top);
        Children.Add(header);
        var line = new Border { Height = 1 };
        line.SetResourceReference(Border.BackgroundProperty, "Line");
        DockPanel.SetDock(line, Dock.Top);
        Children.Add(line);

        // bottom view strip
        var strip = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(6, 2, 6, 2) };
        strip.SetResourceReference(Border.BackgroundProperty, "Canvas");
        strip.SetResourceReference(Border.BorderBrushProperty, "Line");
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < ViewNames.Length; i++)
        {
            int idx = i;
            var b = new ToggleButton { Style = (Style)Application.Current.Resources["ToggleTool"], Content = ViewNames[i], Padding = new Thickness(10, 2, 10, 2), ToolTip = $"View: {ViewNames[i]} (F{6 + i})" };
            b.Click += (_, _) => SetView(idx);
            _viewButtons.Add(b);
            sp.Children.Add(b);
        }
        strip.Child = sp;
        DockPanel.SetDock(strip, Dock.Bottom);
        Children.Add(strip);

        // body
        var body = new Grid();
        body.RowDefinitions.Add(_tableRow);
        body.RowDefinitions.Add(_splitRow);
        body.RowDefinitions.Add(_chartRow);
        Grid.SetRow(Table, 0);
        var splitter = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch };
        splitter.SetResourceReference(Control.BackgroundProperty, "Line");
        Grid.SetRow(splitter, 1);
        Grid.SetRow(Chart, 2);
        body.Children.Add(Table);
        body.Children.Add(splitter);
        body.Children.Add(Chart);
        Children.Add(body);

        SetView(map.Kind == MapKind.Value ? 0 : 4);
        UpdateHeader(false);
    }

    public void SetView(int mode)
    {
        View = mode;
        for (int i = 0; i < _viewButtons.Count; i++) _viewButtons[i].IsChecked = i == mode;
        bool table = mode is 0 or 3 or 4, chart = mode != 0;
        Chart.Lines2D = mode is 1 or 3;
        SyncChart();
        _tableRow.Height = table ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        _chartRow.Height = chart ? new GridLength(mode is 1 or 2 ? 1 : 0.9, GridUnitType.Star) : new GridLength(0);
        _splitRow.Height = table && chart ? new GridLength(5) : new GridLength(0);
        Chart.Refresh();
    }

    public void SetDisplay(TableDisplay d) => _display.SelectedIndex = (int)d;

    /// <summary>Re-reads theme colours after a light/dark switch.</summary>
    public void ApplyTheme()
    {
        Background = Theme.Paper;
        _sub.Foreground = Theme.InkMuted;
        foreach (var v in this.FindVisualChildren()) v.InvalidateVisual();
    }

    public void UpdateHeader(bool readOnly)
    {
        _title.Text = Map.Name;
        _sub.Text = $"{Map.Columns}×{Map.Rows}  ·  {Map.CellType} {(Map.Endianness == Core.Binary.Endianness.Big ? "HiLo" : "LoHi")}  ·  0x{Map.Address:X}" +
                    (!Map.Scaling.IsLinear ? $"  ·  {Map.Scaling.Describe()}"
                     : Map.Scaling.Factor != 1 || Map.Scaling.Offset != 0 ? $"  ·  ×{Text.Number(Map.Scaling.Factor)}{(Map.Scaling.Offset != 0 ? (Map.Scaling.Offset > 0 ? " +" : " ") + Text.Number(Map.Scaling.Offset) : "")}" : "") +
                    (Map.Unit.Length > 0 ? $"  ·  {Map.Unit}" : "") +
                    (readOnly ? "  ·  original (read only)" : "") +
                    (CompareWith != null ? $"  ·  compared with {CompareWith.Name}" : "");
    }

    public void Load(MapAccessor acc, MapAccessor? original, bool readOnly)
    {
        Table.Load(acc, original);
        Table.Focusable = !readOnly;
        Chart.Load(acc, original);
        UpdateHeader(readOnly);
    }

    public void Refresh()
    {
        Table.Refresh();
        SyncChart();
        Chart.Refresh();
        UpdateHeader(!Table.Focusable);
    }

    /// <summary>Keeps the chart showing what the table shows: the selected cells, and the same values or differences.</summary>
    private void SyncChart()
    {
        Chart.Highlight = Table.SelectionRect;
        Chart.Diff = Table.Display switch
        {
            TableDisplay.DifferenceAbsolute => ChartDiff.Absolute,
            TableDisplay.DifferencePercent => ChartDiff.Percent,
            _ => ChartDiff.Values,
        };
    }
}
