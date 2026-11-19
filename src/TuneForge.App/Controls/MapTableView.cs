using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TuneForge.Core.Maps;

namespace TuneForge.App.Controls;

/// <summary>
/// Spreadsheet-style editor for one map: axis headers, heat colouring, changed-cell marking,
/// rectangular selection and keyboard editing (type a value + Enter, +/- step, Ctrl+C copy).
/// </summary>
public enum TableDisplay
{
    Values,
    DifferenceAbsolute,
    DifferencePercent,
    Comparison,
}

public sealed class MapTableView : FrameworkElement
{
    private const double FontSize = 12.5;
    private MapAccessor? _acc;
    private MapAccessor? _orig;
    private double[,] _values = new double[0, 0];
    private double[,]? _origValues;
    private double[] _x = [], _y = [];
    private double _min, _max;
    private double _cellW = 56, _cellH = 22, _headerW = 64, _headerH = 24;
    private (int R, int C) _anchor = (0, 0), _cursor = (0, 0);
    private CellRect? _lastSelection;
    private string _typed = "";
    private readonly ScrollViewerHelper _offset = new();

    public MapTableView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
    }

    public event Action? Edited;
    public event Action<string>? Status;

    public MapAccessor? Accessor => _acc;
    public MapAccessor? Comparison => _orig;

    /// <summary>What the cells show: values, difference to the comparison (absolute or %), or the comparison itself.</summary>
    public TableDisplay Display
    {
        get => _display;
        set { _display = value; Refresh(); }
    }

    private TableDisplay _display = TableDisplay.Values;

    public CellRect SelectionRect
    {
        get { var (r0, r1, c0, c1) = SelRect(); return new CellRect(r0, c0, r1, c1); }
    }

    public double? CursorValue => _values.Length == 0 ? null : _values[_cursor.R, _cursor.C];

    private double Shown(int r, int c)
    {
        double v = _values[r, c];
        if (_display == TableDisplay.Values || _origValues == null) return v;
        double o = _origValues[r, c];
        return _display switch
        {
            TableDisplay.DifferenceAbsolute => v - o,
            TableDisplay.DifferencePercent => o == 0 ? 0 : (v - o) / Math.Abs(o) * 100,
            TableDisplay.Comparison => o,
            _ => v,
        };
    }

    private bool IsDiffMode => _origValues != null && _display is TableDisplay.DifferenceAbsolute or TableDisplay.DifferencePercent;

    public void Load(MapAccessor? acc, MapAccessor? original)
    {
        _acc = acc;
        _orig = original != null && original.IsInImage ? original : null;
        _anchor = _cursor = (0, 0);
        _typed = "";
        _offset.Reset();
        Refresh();
    }

    public void Refresh()
    {
        if (_acc == null || !_acc.IsInImage)
        {
            _values = new double[0, 0];
            InvalidateVisual();
            return;
        }
        _values = _acc.ReadAll();
        _origValues = _orig?.ReadAll();
        _x = _acc.XAxisValues();
        _y = _acc.YAxisValues();
        var all = _values.Cast<double>().ToList();
        // Colour by the data's own range so differences are visible even when limits are wide.
        _min = all.Min();
        _max = all.Max();
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double widest = all.Concat(_x).Select(v => Text.Format(Text.Number(v), Text.Mono, FontSize, Brushes.Black, dpi).Width).DefaultIfEmpty(30).Max();
        if (_acc.Map.Scaling.Labels is { Count: > 0 } labels)
            widest = Math.Max(widest, labels.Select(l => Text.Format(l.Text, Text.Mono, FontSize, Brushes.Black, dpi).Width).Max());
        _cellW = Math.Max(44, Math.Ceiling(widest + 14));
        _headerW = Math.Max(52, Math.Ceiling(_y.Select(v => Text.Format(Text.Number(v), Text.Mono, FontSize, Brushes.Black, dpi).Width).DefaultIfEmpty(30).Max() + 16));
        InvalidateMeasure();
        InvalidateVisual();
        ReportSelection();
    }

    public IEnumerable<(int Row, int Col)> SelectedCells()
    {
        var (r0, r1, c0, c1) = SelRect();
        for (int r = r0; r <= r1; r++)
            for (int c = c0; c <= c1; c++)
                yield return (r, c);
    }

    /// <summary>The cells currently on screen, from the scroll offset and the control's size.</summary>
    public CellRect VisibleRect
    {
        get
        {
            if (_acc == null) return new CellRect(0, 0, 0, 0);
            int firstCol = Math.Max(0, (int)Math.Ceiling(_offset.X / _cellW));
            int lastCol = Math.Min(_acc.Map.Columns - 1, (int)Math.Floor((ActualWidth - _headerW + _offset.X) / _cellW) - 1);
            int firstRow = Math.Max(0, (int)Math.Ceiling(_offset.Y / _cellH));
            int lastRow = Math.Min(_acc.Map.Rows - 1, (int)Math.Floor((ActualHeight - _headerH + _offset.Y) / _cellH) - 1);
            return new CellRect(firstRow, firstCol, Math.Max(firstRow, lastRow), Math.Max(firstCol, lastCol));
        }
    }

    /// <summary>Selects what is on screen.</summary>
    public void SelectVisible()
    {
        var rect = VisibleRect;
        if (rect.Row1 >= rect.Row0 && rect.Col1 >= rect.Col0) SelectRect(rect);
    }

    /// <summary>Selects a whole row, the way clicking its header does.</summary>
    public void SelectRow(int row)
    {
        if (_acc == null) return;
        SelectRect(new CellRect(Math.Clamp(row, 0, _acc.Map.Rows - 1), 0,
            Math.Clamp(row, 0, _acc.Map.Rows - 1), _acc.Map.Columns - 1));
    }

    /// <summary>Selects a whole column.</summary>
    public void SelectColumn(int col)
    {
        if (_acc == null) return;
        SelectRect(new CellRect(0, Math.Clamp(col, 0, _acc.Map.Columns - 1),
            _acc.Map.Rows - 1, Math.Clamp(col, 0, _acc.Map.Columns - 1)));
    }

    /// <summary>Selects everything that is *not* selected now - the screen selection is the usual starting point.</summary>
    public void InvertSelection()
    {
        if (_acc == null) return;
        var inside = SelectedCells().ToHashSet();
        var first = Enumerable.Range(0, _acc.Map.Rows)
            .SelectMany(r => Enumerable.Range(0, _acc.Map.Columns).Select(c => (r, c)))
            .FirstOrDefault(x => !inside.Contains(x));
        if (!inside.Contains(first)) { _anchor = first; _cursor = first; }
        // a rectangle cannot represent an arbitrary set, so the inverse of a rectangle is expressed as everything
        // outside its rows or outside its columns, which is what a tuner means by "the rest of the map"
        var rect = SelectionRect;
        if (rect.Row0 > 0) SelectRect(new CellRect(0, 0, rect.Row0 - 1, _acc.Map.Columns - 1));
        else if (rect.Col0 > 0) SelectRect(new CellRect(0, 0, _acc.Map.Rows - 1, rect.Col0 - 1));
        else SelectRect(new CellRect(0, 0, _acc.Map.Rows - 1, _acc.Map.Columns - 1));
    }

    /// <summary>Restores the selection made before the last one, which is what a misplaced click costs otherwise.</summary>
    public bool RestoreLastSelection()
    {
        if (_lastSelection is not { } rect) return false;
        SelectRect(rect);
        return true;
    }

    /// <summary>Selects a cell rectangle, the way a saved selection is restored.</summary>
    public void SelectRect(CellRect rect)
    {
        if (_acc == null) return;
        _lastSelection = SelectionRect;
        _anchor = (Math.Clamp(rect.Row0, 0, _acc.Map.Rows - 1), Math.Clamp(rect.Col0, 0, _acc.Map.Columns - 1));
        _cursor = (Math.Clamp(rect.Row1, 0, _acc.Map.Rows - 1), Math.Clamp(rect.Col1, 0, _acc.Map.Columns - 1));
        InvalidateVisual();
        ReportSelection();
    }

    public void SelectAll()
    {
        if (_acc == null) return;
        _anchor = (0, 0);
        _cursor = (_acc.Map.Rows - 1, _acc.Map.Columns - 1);
        InvalidateVisual();
        ReportSelection();
    }

    public void ApplyOperation(CellOperation op, double operand)
    {
        if (_acc == null) return;
        _acc.Apply(SelectedCells(), op, operand);
        AfterEdit();
    }

    /// <summary>Blue for negative, red for positive differences; t in [-1, 1].</summary>
    private static Brush Diverging(double t)
    {
        t = Math.Clamp(t, -1, 1);
        var target = t > 0 ? Color.FromRgb(0xE0, 0x3B, 0x3B) : Color.FromRgb(0x2F, 0x6B, 0xE0);
        double f = 0.15 + 0.55 * Math.Abs(t);
        var bg = Theme.HeatBase;
        byte L(byte c, byte b0) => (byte)(b0 + (c - b0) * f);
        var b = new SolidColorBrush(Color.FromRgb(L(target.R, bg.R), L(target.G, bg.G), L(target.B, bg.B)));
        b.Freeze();
        return b;
    }

    private (int r0, int r1, int c0, int c1) SelRect() =>
        (Math.Min(_anchor.R, _cursor.R), Math.Max(_anchor.R, _cursor.R), Math.Min(_anchor.C, _cursor.C), Math.Max(_anchor.C, _cursor.C));

    protected override Size MeasureOverride(Size available)
    {
        int rows = _values.GetLength(0), cols = _values.GetLength(1);
        return new Size(Math.Min(_headerW + cols * _cellW + 2, double.IsInfinity(available.Width) ? 4000 : available.Width),
                        Math.Min(_headerH + rows * _cellH + 2, double.IsInfinity(available.Height) ? 4000 : available.Height));
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Theme.Paper, null, new Rect(RenderSize));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_acc == null) return;
        if (_values.Length == 0)
        {
            dc.DrawText(Text.Format("Map lies outside the binary.", Text.Ui, 13, Theme.InkMuted, dpi), new Point(10, 10));
            return;
        }
        int rows = _values.GetLength(0), cols = _values.GetLength(1);
        var grid = new Pen(Theme.GridLine, 1);
        var headerBg = Theme.HeaderBg;
        var selPen = new Pen(Theme.AccentBrush, 2);
        var changedPen = new Pen(Theme.Ink, 1) { DashStyle = DashStyles.Solid };
        double span = _max - _min;
        var (r0, r1, c0, c1) = SelRect();
        double ox = -_offset.X, oy = -_offset.Y;
        double maxAbs = 0;
        if (IsDiffMode)
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++) maxAbs = Math.Max(maxAbs, Math.Abs(Shown(r, c)));
        if (_display == TableDisplay.Comparison && _origValues != null)
        {
            var o = _origValues.Cast<double>().ToList();
            _min = o.Min(); span = o.Max() - _min;
        }

        // cells
        for (int r = 0; r < rows; r++)
        {
            double y = _headerH + r * _cellH + oy;
            if (y + _cellH < _headerH || y > ActualHeight) continue;
            for (int c = 0; c < cols; c++)
            {
                double x = _headerW + c * _cellW + ox;
                if (x + _cellW < _headerW || x > ActualWidth) continue;
                double v = _values[r, c];
                double shown = Shown(r, c);
                var rect = new Rect(x, y, _cellW, _cellH);
                Brush fill = IsDiffMode
                    ? (shown == 0 ? Theme.Paper : Diverging(maxAbs == 0 ? 0 : shown / maxAbs))
                    : Heat.Brush(span == 0 ? 0.5 : (shown - _min) / span);
                dc.DrawRectangle(fill, grid, rect);
                bool changed = _origValues != null && _origValues[r, c] != v;
                if (r >= r0 && r <= r1 && c >= c0 && c <= c1)
                    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(70, 0x1D, 0x4E, 0xD8)), null, rect);
                string? label = _display == TableDisplay.Values ? _acc.Map.Scaling.LabelFor(_acc.GetRaw(r, c)) : null;
                string s = (r, c) == _cursor && _typed.Length > 0 ? _typed
                    : label != null ? label
                    : IsDiffMode && shown == 0 ? "·"
                    : (IsDiffMode && shown > 0 ? "+" : "") + Text.Number(_display == TableDisplay.DifferencePercent && _origValues != null ? Math.Round(shown, 1) : shown);
                var ft = Text.Format(s, changed ? Text.MonoBold : Text.Mono, FontSize, Theme.Ink, dpi);
                dc.DrawText(ft, new Point(x + _cellW - ft.Width - 6, y + (_cellH - ft.Height) / 2));
                if (changed)
                {
                    // small triangle marker in the corner, like a spreadsheet comment flag
                    var g = new StreamGeometry();
                    using (var ctx = g.Open())
                    {
                        ctx.BeginFigure(new Point(x + 1, y + 1), true, true);
                        ctx.LineTo(new Point(x + 8, y + 1), false, false);
                        ctx.LineTo(new Point(x + 1, y + 8), false, false);
                    }
                    dc.DrawGeometry(Theme.Status(BadgeKind.Bad), null, g);
                }
            }
        }
        // cursor
        var cur = new Rect(_headerW + _cursor.C * _cellW + ox, _headerH + _cursor.R * _cellH + oy, _cellW, _cellH);
        if (IsKeyboardFocused) dc.DrawRectangle(null, selPen, cur);

        // headers (drawn last so they stay on top while scrolling)
        dc.DrawRectangle(headerBg, null, new Rect(0, 0, ActualWidth, _headerH));
        dc.DrawRectangle(headerBg, null, new Rect(0, 0, _headerW, ActualHeight));
        for (int c = 0; c < cols; c++)
        {
            double x = _headerW + c * _cellW + ox;
            if (x + _cellW < _headerW) continue;
            var ft = Text.Format(Text.Number(_x[c]), c >= c0 && c <= c1 ? Text.MonoBold : Text.Mono, FontSize, Theme.InkSoft, dpi);
            dc.DrawText(ft, new Point(x + _cellW - ft.Width - 6, (_headerH - ft.Height) / 2));
        }
        for (int r = 0; r < rows; r++)
        {
            double y = _headerH + r * _cellH + oy;
            if (y + _cellH < _headerH) continue;
            var ft = Text.Format(Text.Number(_y[r]), r >= r0 && r <= r1 ? Text.MonoBold : Text.Mono, FontSize, Theme.InkSoft, dpi);
            dc.DrawText(ft, new Point(_headerW - ft.Width - 8, y + (_cellH - ft.Height) / 2));
        }
        dc.DrawRectangle(headerBg, null, new Rect(0, 0, _headerW, _headerH));
        string corner = _acc.Map.Unit.Length > 0 ? _acc.Map.Unit : "";
        dc.DrawText(Text.Format(corner, Text.Ui, 11, Theme.InkMuted, dpi), new Point(4, 4));
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && HitHeader(e.GetPosition(this)) is { } h)
        {
            EditAxisPoint(h.X, h.Index);
            e.Handled = true;
            return;
        }
        Focus();
        if (Hit(e.GetPosition(this)) is { } cell)
        {
            CommitTyped();
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) _anchor = cell;
            _cursor = cell;
            CaptureMouse();
            InvalidateVisual();
            ReportSelection();
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured && Hit(e.GetPosition(this)) is { } cell && cell != _cursor)
        {
            _cursor = cell;
            InvalidateVisual();
            ReportSelection();
        }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) _offset.ScrollX(-e.Delta / 2.0, MaxX);
        else _offset.ScrollY(-e.Delta / 2.0, MaxY);
        InvalidateVisual();
        e.Handled = true;
    }

    private double MaxX => Math.Max(0, _headerW + _values.GetLength(1) * _cellW - ActualWidth + 4);
    private double MaxY => Math.Max(0, _headerH + _values.GetLength(0) * _cellH - ActualHeight + 4);

    /// <summary>Axis header under the point: X header row (column index) or Y header column (row index).</summary>
    private (bool X, int Index)? HitHeader(Point p)
    {
        if (_values.Length == 0) return null;
        if (p.Y < _headerH && p.X >= _headerW)
        {
            int c = (int)((p.X - _headerW + _offset.X) / _cellW);
            return c >= 0 && c < _values.GetLength(1) ? (true, c) : null;
        }
        if (p.X < _headerW && p.Y >= _headerH)
        {
            int r = (int)((p.Y - _headerH + _offset.Y) / _cellH);
            return r >= 0 && r < _values.GetLength(0) ? (false, r) : null;
        }
        return null;
    }

    /// <summary>Double-click on an axis header: change that axis point in the binary.</summary>
    private void EditAxisPoint(bool x, int index)
    {
        if (_acc == null) return;
        var axis = x ? _acc.Map.XAxis : _acc.Map.YAxis;
        string name = x ? "X" : "Y";
        if (!Focusable) { Status?.Invoke("The original is read only."); return; }
        if (axis.Source != Core.Maps.AxisSource.Image)
        {
            Status?.Invoke($"The {name} axis is {(axis.Source == Core.Maps.AxisSource.Fixed ? "fixed in the map definition (edit it in Map properties)" : "not defined")}; only axes stored in the binary can be edited here.");
            return;
        }
        double current = x ? _x[index] : _y[index];
        var owner = Window.GetWindow(this);
        string? text = owner == null ? null : Dialogs.InputWindow.Ask(owner, $"{name} axis", $"{name} axis point {index + 1}{(axis.Unit.Length > 0 ? $" ({axis.Unit})" : "")}", Text.Number(current));
        if (text == null) return;
        if (!Dialogs.FormWindow.TryParseDouble(text, out double v)) { Status?.Invoke($"'{text}' is not a number."); return; }
        double? stored = _acc.SetAxisValue(x, index, v);
        AfterEdit();
        var values = x ? _x : _y;
        bool rising = values.Zip(values.Skip(1)).All(p => p.Second > p.First);
        Status?.Invoke($"{name} axis point {index + 1} set to {Text.Number(stored ?? v)}." + (rising ? "" : " Warning: the axis is no longer rising."));
    }

    private (int, int)? Hit(Point p)
    {
        if (_values.Length == 0 || p.X < _headerW || p.Y < _headerH) return null;
        int c = (int)((p.X - _headerW + _offset.X) / _cellW), r = (int)((p.Y - _headerH + _offset.Y) / _cellH);
        if (r < 0 || c < 0 || r >= _values.GetLength(0) || c >= _values.GetLength(1)) return null;
        return (r, c);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        CommitTyped();
        InvalidateVisual();
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        if (_acc == null || _values.Length == 0) return;
        foreach (char ch in e.Text)
        {
            // '-' is the step-down key, so negative values are entered through the "=" operation box.
            if (char.IsDigit(ch) || ch == '.' || ch == ',')
                _typed += ch == ',' ? '.' : ch;
        }
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_acc == null || _values.Length == 0) return;
        int rows = _values.GetLength(0), cols = _values.GetLength(1);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        (int dr, int dc) = e.Key switch
        {
            Key.Up => (-1, 0),
            Key.Down => (1, 0),
            Key.Left => (0, -1),
            Key.Right => (0, 1),
            Key.Tab => (0, shift ? -1 : 1),
            _ => (0, 0),
        };
        if (dr != 0 || dc != 0)
        {
            CommitTyped();
            _cursor = (Math.Clamp(_cursor.R + dr, 0, rows - 1), Math.Clamp(_cursor.C + dc, 0, cols - 1));
            if (!shift || e.Key == Key.Tab) _anchor = _cursor;
            EnsureVisible();
            InvalidateVisual();
            ReportSelection();
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.Enter:
                if (_typed.Length > 0 && double.TryParse(_typed, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                {
                    _typed = "";
                    _acc.Apply(SelectedCells(), CellOperation.Set, v);
                    AfterEdit();
                }
                e.Handled = true;
                break;
            case Key.Escape:
                _typed = "";
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Back:
                if (_typed.Length > 0) _typed = _typed[..^1];
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract when _typed.Length == 0:
                // one raw step up/down
                bool up = e.Key is Key.OemPlus or Key.Add;
                // raw steps go in the direction of the physical value, whatever the sign of the scaling
                int dir = (up ? 1 : -1) * (_acc.Map.Scaling.StepAt(_acc.GetRaw(_cursor.R, _cursor.C)) < 0 ? -1 : 1);
                _acc.StepRaw(SelectedCells(), dir * (shift ? 10 : 1));
                AfterEdit();
                e.Handled = true;
                break;
            case Key.A when ctrl:
                SelectAll();
                e.Handled = true;
                break;
            case Key.C when ctrl:
                Clipboard.SetText(CopyText());
                Status?.Invoke("Copied selection as text.");
                e.Handled = true;
                break;
            case Key.V when ctrl:
                Paste(Clipboard.GetText());
                e.Handled = true;
                break;
        }
    }

    private string CopyText()
    {
        var (r0, r1, c0, c1) = SelRect();
        var lines = new List<string>();
        for (int r = r0; r <= r1; r++)
            lines.Add(string.Join('\t', Enumerable.Range(c0, c1 - c0 + 1).Select(c => _values[r, c].ToString(CultureInfo.InvariantCulture))));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Pastes tab/space separated rows starting at the cursor (accepts text copied from WinOLS or Excel).</summary>
    private void Paste(string text)
    {
        if (_acc == null || string.IsNullOrWhiteSpace(text)) return;
        var rowsText = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        int rows = _values.GetLength(0), cols = _values.GetLength(1);
        var numbers = rowsText.Select(l => l.Split(['\t', ' ', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : double.NaN).ToArray()).ToList();
        // A single line holding exactly rows*cols numbers (WinOLS copies a whole map as one line) is reflowed.
        if (numbers.Count == 1 && numbers[0].Length == rows * cols && rows > 1)
            numbers = Enumerable.Range(0, rows).Select(r => numbers[0].Skip(r * cols).Take(cols).ToArray()).ToList();
        int written = 0;
        using var step = _acc.Image.History?.Begin($"Paste into {_acc.Map.Name}");
        for (int i = 0; i < numbers.Count && _cursor.R + i < rows; i++)
            for (int j = 0; j < numbers[i].Length && _cursor.C + j < cols; j++)
                if (!double.IsNaN(numbers[i][j])) { _acc.Set(_cursor.R + i, _cursor.C + j, numbers[i][j]); written++; }
        if (written > 0) AfterEdit();
        Status?.Invoke($"Pasted {written} values.");
    }

    private void CommitTyped()
    {
        if (_typed.Length == 0 || _acc == null) return;
        if (double.TryParse(_typed, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
        {
            _typed = "";
            _acc.Apply(SelectedCells(), CellOperation.Set, v);
            AfterEdit();
        }
        _typed = "";
    }

    private void AfterEdit()
    {
        Refresh();
        Edited?.Invoke();
    }

    private void EnsureVisible()
    {
        double x = _headerW + _cursor.C * _cellW - _offset.X, y = _headerH + _cursor.R * _cellH - _offset.Y;
        if (x < _headerW) _offset.ScrollX(x - _headerW, MaxX);
        if (x + _cellW > ActualWidth) _offset.ScrollX(x + _cellW - ActualWidth, MaxX);
        if (y < _headerH) _offset.ScrollY(y - _headerH, MaxY);
        if (y + _cellH > ActualHeight) _offset.ScrollY(y + _cellH - ActualHeight, MaxY);
    }

    /// <summary>Raised whenever the selected rectangle changes, so a chart beside the table can mark it.</summary>
    public event Action<CellRect>? SelectionChanged;

    private void ReportSelection()
    {
        if (_acc == null || _values.Length == 0) return;
        SelectionChanged?.Invoke(SelectionRect);
        var cells = SelectedCells().ToList();
        var vals = cells.Select(c => _values[c.Row, c.Col]).ToList();
        string orig = _origValues != null ? $"   original {Text.Number(_origValues[_cursor.R, _cursor.C])}" : "";
        string sel = cells.Count > 1 ? $"   {cells.Count} cells  min {Text.Number(vals.Min())}  max {Text.Number(vals.Max())}  avg {Text.Number(vals.Average())}" : "";
        Status?.Invoke($"[{_cursor.R},{_cursor.C}]  x={Text.Number(_x[_cursor.C])}  y={Text.Number(_y[_cursor.R])}  value {Text.Number(_values[_cursor.R, _cursor.C])}  raw {_acc.GetRaw(_cursor.R, _cursor.C)}  @0x{_acc.Map.CellOffset(_cursor.R, _cursor.C):X}{orig}{sel}");
    }

    private sealed class ScrollViewerHelper
    {
        public double X { get; private set; }
        public double Y { get; private set; }
        public void Reset() => X = Y = 0;
        public void ScrollX(double d, double max) => X = Math.Clamp(X + d, 0, max);
        public void ScrollY(double d, double max) => Y = Math.Clamp(Y + d, 0, max);
    }
}
