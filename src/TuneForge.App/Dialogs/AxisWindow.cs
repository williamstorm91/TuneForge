using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.App.Dialogs;

/// <summary>
/// The numbers along a map's edges: read them, edit them, straighten them, reverse them, and - when the axis has no
/// numbers of its own - keep a set of values in the map definition instead. WinOLS calls this editing the axis.
///
/// An axis stored in the binary is edited in the binary, so the change is a change to the file (and one undo step). An
/// axis that is only 0, 1, 2 … has nowhere to write, so the dialog offers to keep the values in the definition; that is
/// the only way to give such a map real axis numbers without inventing a table in the image.
/// </summary>
public sealed class AxisWindow : Window
{
    private sealed class Line
    {
        public required int Point { get; init; }
        public string Value { get; set; } = "";
    }

    private readonly MapDefinition _map;
    private readonly BinaryImage _image;
    private readonly ObservableCollection<Line> _xLines = [], _yLines = [];
    private readonly DataGrid _xGrid, _yGrid;
    private readonly CheckBox _xFixed, _yFixed;
    private readonly TextBlock _xNote, _yNote;
    private readonly AxisEditor.Values _xBefore, _yBefore;

    public bool Changed { get; private set; }

    public AxisWindow(MapDefinition map, BinaryImage image)
    {
        _map = map;
        _image = image;
        _xBefore = AxisEditor.Read(map.XAxis, map.Columns, image);
        _yBefore = AxisEditor.Read(map.YAxis, map.Rows, image);

        Title = $"Axis values — {map.Name}";
        Width = 780;
        Height = Math.Min(760, 260 + Math.Max(map.Rows, map.Columns) * 22);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Theme.Paper;

        for (int i = 0; i < _xBefore.Items.Length; i++) _xLines.Add(new Line { Point = i + 1, Value = Num(_xBefore.Items[i]) });
        for (int i = 0; i < _yBefore.Items.Length; i++) _yLines.Add(new Line { Point = i + 1, Value = Num(_yBefore.Items[i]) });

        _xGrid = MakeGrid(_xLines, "Column (X axis)");
        _yGrid = MakeGrid(_yLines, "Row (Y axis)");

        _xNote = Note(_xBefore);
        _yNote = Note(_yBefore);
        _xFixed = FixedBox(_xBefore, map.XAxis);
        _yFixed = FixedBox(_yBefore, map.YAxis);

        var root = new Grid { Margin = new Thickness(12) };
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddColumn(root, 0, "Column (X axis)", map.XAxis, _xGrid, _xNote, _xFixed, _xLines, isX: true);
        AddColumn(root, 1, "Row (Y axis)", map.YAxis, _yGrid, _yNote, _yFixed, _yLines, isX: false);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var ok = new Button { Content = "OK", Width = 84, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => { if (Apply()) { Changed = true; DialogResult = true; } };
        var cancel = new Button { Content = "Cancel", Width = 84, IsCancel = true };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        Grid.SetRow(buttons, 2);
        Grid.SetColumnSpan(buttons, 2);
        root.Children.Add(buttons);
        Content = root;
    }

    private static string Num(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    private void AddColumn(Grid root, int col, string title, AxisDefinition axis, DataGrid grid, TextBlock note,
        CheckBox fixedBox, ObservableCollection<Line> lines, bool isX)
    {
        var panel = new StackPanel { Margin = new Thickness(col == 0 ? 0 : 8, 0, col == 0 ? 8 : 0, 0) };
        panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(new TextBlock
        {
            Text = $"{axis.Name}{(axis.Unit.Length > 0 ? $" ({axis.Unit})" : "")} — source {axis.Source}",
            Foreground = Theme.InkMuted, FontSize = 11, Margin = new Thickness(0, 0, 0, 6),
        });
        panel.Children.Add(grid);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        tools.Children.Add(Tool("Straighten", "Spread the values evenly between the first and the last point",
            () => Straighten(lines)));
        tools.Children.Add(Tool("Reverse", "Write the same values back to front",
            () => Reverse(lines)));
        tools.Children.Add(Tool("Copy the other axis", "Take its values as they are now",
            () => CopyFromOther(lines, isX)));
        panel.Children.Add(tools);

        panel.Children.Add(note);
        panel.Children.Add(fixedBox);

        Grid.SetRow(panel, col == 0 ? 1 : 1);
        Grid.SetColumn(panel, col);
        root.Children.Add(panel);
    }

    private static Button Tool(string text, string tip, Action click)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 2, 8, 2), ToolTip = tip };
        b.Click += (_, _) => click();
        return b;
    }

    private DataGrid MakeGrid(ObservableCollection<Line> lines, string name)
    {
        var grid = new DataGrid
        {
            ItemsSource = lines,
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserReorderColumns = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            RowHeight = 22,
            MaxHeight = 420,
            Name = name,
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "#", Binding = new System.Windows.Data.Binding(nameof(Line.Point)), IsReadOnly = true, Width = 42 });
        grid.Columns.Add(new DataGridTextColumn { Header = "Value", Binding = new System.Windows.Data.Binding(nameof(Line.Value)) { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.LostFocus }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        return grid;
    }

    private static TextBlock Note(AxisEditor.Values v) => new()
    {
        Text = v.Why,
        Foreground = Theme.InkMuted,
        FontSize = 11,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 6, 0, 0),
    };

    private static CheckBox FixedBox(AxisEditor.Values v, AxisDefinition axis) => new()
    {
        Content = v.Editable && axis.Source == AxisSource.Image
            ? "Also keep these values in the map definition"
            : "Keep the values in the map definition (the binary is left alone)",
        IsChecked = !v.Editable,
        Margin = new Thickness(0, 6, 0, 0),
        FontSize = 11,
        ToolTip = "A fixed axis is part of the map, not of the file: it survives a binary that has no axis table",
    };

    // ---------------------------------------------------------------- edits that do not need the table

    private void Straighten(ObservableCollection<Line> lines) => Spread(lines, linear: true);
    private void Reverse(ObservableCollection<Line> lines)
    {
        var values = lines.Select(l => l.Value).Reverse().ToList();
        for (int i = 0; i < lines.Count; i++) lines[i].Value = values[i];
        Commit(lines);
    }

    private void CopyFromOther(ObservableCollection<Line> lines, bool isX)
    {
        var source = isX ? _yLines : _xLines;
        for (int i = 0; i < lines.Count; i++) lines[i].Value = i < source.Count ? source[i].Value : lines[i].Value;
        Commit(lines);
    }

    private void Spread(ObservableCollection<Line> lines, bool linear)
    {
        if (lines.Count < 2) return;
        if (!double.TryParse(lines[0].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double first) ||
            !double.TryParse(lines[^1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double last))
        {
            MessageBox.Show(this, "The first and last points must be numbers before the axis can be straightened.",
                "Axis values", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        double step = (last - first) / (lines.Count - 1);
        for (int i = 0; i < lines.Count; i++) lines[i].Value = Num(Math.Round(first + step * i, 6));
        Commit(lines);
        _ = linear;
    }

    /// <summary>Forces a rebuild of the grid's text after the list changed without a cell being left.</summary>
    private void Commit(ObservableCollection<Line> lines)
    {
        if (ReferenceEquals(lines, _xLines)) _xGrid.Items.Refresh(); else _yGrid.Items.Refresh();
    }

    // ---------------------------------------------------------------- apply

    private bool Apply()
    {
        if (!TryRead(_xLines, out var xs, "column") || !TryRead(_yLines, out var ys, "row")) return false;

        // one undo step for every point written to the binary, and a definition change for the fixed ones
        using (var step = _image.History?.Begin($"Edit the axes of {_map.Name}"))
        {
            if (!Write(_map.XAxis, _map.Columns, xs, _xFixed.IsChecked == true, _xBefore, "column")) return false;
            if (!Write(_map.YAxis, _map.Rows, ys, _yFixed.IsChecked == true, _yBefore, "row")) return false;
        }
        return true;
    }

    private bool TryRead(ObservableCollection<Line> lines, out double[] values, string what)
    {
        values = new double[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            if (!double.TryParse(lines[i].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
            {
                MessageBox.Show(this, $"{what} {i + 1} is not a number: '{lines[i].Value}'.", "Axis values",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }
        return true;
    }

    private bool Write(AxisDefinition axis, int count, double[] wanted, bool keepInDefinition,
        AxisEditor.Values before, string what)
    {
        if (keepInDefinition || !before.Editable)
        {
            AxisEditor.MakeFixed(axis, count, _image);
            for (int i = 0; i < Math.Min(count, axis.FixedValues.Count); i++) axis.FixedValues[i] = wanted[i];
            while (axis.FixedValues.Count < count) axis.FixedValues.Add(wanted[axis.FixedValues.Count]);
            return true;
        }

        for (int i = 0; i < count; i++)
        {
            if (Math.Abs(before.Items[i] - wanted[i]) < 1e-9) continue;
            if (!AxisEditor.SetValue(axis, count, i, wanted[i], _image))
            {
                MessageBox.Show(this,
                    $"Could not write {what} {i + 1}: it lies outside the image. Use " +
                    "\u201cKeep the values in the map definition\u201d instead.", "Axis values", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }
        return true;
    }
}
