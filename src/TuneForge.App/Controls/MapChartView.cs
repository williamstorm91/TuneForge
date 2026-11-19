using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TuneForge.Core.Maps;

namespace TuneForge.App.Controls;

public enum ChartDiff
{
    Values,
    Absolute,
    Percent,
}

public enum SurfaceStyle
{
    Surface,
    Wireframe,
    Both,
}

/// <summary>
/// Visualises a map: a curve as a line chart, a table as one line per row (WinOLS "2D") or as a rotatable 3D surface.
///
/// 3D: drag to rotate, wheel to zoom, double-click to put the view back; the surface is shaded, the axes are labelled
/// with their real values, and the original is drawn as a dotted ghost. 2D: wheel zooms, drag pans, and the pointer reads
/// out the nearest point. Both views can show the difference to the comparison instead of the values, highlight the
/// selected cells, and take their value range from the selection ("optimise value range").
/// </summary>
public sealed class MapChartView : FrameworkElement
{
    private MapAccessor? _acc, _orig;
    private double _yaw = -0.75, _pitch = 0.55, _zoom = 1;
    private double _zoom2D = 1, _panX, _panY;
    private Point? _drag, _hover;
    private CellRect? _range;

    public MapChartView() => ClipToBounds = true;

    public event Action<string>? CursorInfo;

    public void Load(MapAccessor? acc, MapAccessor? original)
    {
        _acc = acc;
        _orig = original != null && original.IsInImage ? original : null;
        _zoom2D = 1;
        _panX = _panY = 0;
        InvalidateVisual();
    }

    public void Refresh() => InvalidateVisual();

    /// <summary>Draw maps as one line per row (WinOLS "2d") instead of a 3-D surface.</summary>
    public bool Lines2D { get; set; }

    public SurfaceStyle Surface { get; set; } = SurfaceStyle.Surface;

    public bool ShowGrid { get; set; } = true;

    public bool ShowLegend { get; set; } = true;

    /// <summary>Shade each quad by its slope, so a ridge reads as a ridge.</summary>
    public bool Shade { get; set; } = true;

    /// <summary>Plot the change against the comparison instead of the values - in absolute units or in percent, as the table shows it.</summary>
    public ChartDiff Diff { get; set; }

    private bool Difference => Diff != ChartDiff.Values;

    public CellRect? Highlight { get; set; }

    /// <summary>Puts the view back where it started (rotation, zoom, panning).</summary>
    public void ResetView()
    {
        _yaw = -0.75;
        _pitch = 0.55;
        _zoom = 1;
        _zoom2D = 1;
        _panX = _panY = 0;
        InvalidateVisual();
    }

    /// <summary>
    /// Takes the colour and height range from these cells only, which is what "optimise value range" is for: a 0.5 %
    /// change is invisible next to a big table's full scale. Null goes back to the whole map.
    /// </summary>
    public void FitRangeTo(CellRect? cells)
    {
        _range = cells;
        InvalidateVisual();
    }

    // ---------------------------------------------------------------- render

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Theme.Paper, null, new Rect(RenderSize));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_acc == null || !_acc.IsInImage || ActualWidth < 50 || ActualHeight < 50)
        {
            dc.DrawText(Text.Format(_acc == null ? "Select a map." : "Map lies outside the binary.", Text.Ui, 13, Theme.InkMuted, dpi), new Point(10, 10));
            return;
        }

        var v = _acc.ReadAll();
        var o = _orig?.ReadAll();
        if (Difference) o ??= new double[v.GetLength(0), v.GetLength(1)];
        if (_acc.Map.Rows == 1 || _acc.Map.Columns == 1) DrawCurve(dc, v, o, dpi);
        else if (Lines2D) DrawRows(dc, v, o, dpi);
        else DrawSurface(dc, v, o, dpi);
    }

    private double[] Xs() => _acc!.XAxisValues();
    private double[] Ys() => _acc!.YAxisValues();

    /// <summary>The values the height scale is built from, after "optimise value range" and the difference switch.</summary>
    private (double Min, double Max) Scale(double[,] v, double[,]? o)
    {
        var values = new List<double>();
        int r0 = 0, r1 = v.GetLength(0) - 1, c0 = 0, c1 = v.GetLength(1) - 1;
        if (_range is { } h)
        {
            r0 = Math.Clamp(h.Row0, 0, r1); r1 = Math.Clamp(h.Row1, 0, r1);
            c0 = Math.Clamp(h.Col0, 0, c1); c1 = Math.Clamp(h.Col1, 0, c1);
        }
        for (int r = r0; r <= r1; r++)
            for (int c = c0; c <= c1; c++) values.Add(Difference && o != null ? v[r, c] - o[r, c] : v[r, c]);
        if (Difference) { double m = values.DefaultIfEmpty(0).Max(Math.Abs); return (-Math.Max(m, 1e-9), Math.Max(m, 1e-9)); }
        double min = values.DefaultIfEmpty(0).Min(), max = values.DefaultIfEmpty(0).Max();
        if (max - min < 1e-12) { max += Math.Abs(max) > 1 ? Math.Abs(max) * 0.05 : 1; min -= Math.Abs(min) > 1 ? Math.Abs(min) * 0.05 : 1; }
        return (min, max);
    }

    private static double Norm(double value, double min, double max) => max > min ? Math.Clamp((value - min) / (max - min), 0, 1) : 0.5;

    /// <summary>Heat for a value; in difference mode a change of zero is the middle of the scale.</summary>
    private static Brush Fill(double t, double value, double min, double max, bool difference)
    {
        if (difference)
        {
            double half = Math.Max(Math.Abs(min), Math.Abs(max));
            double d = half > 0 ? Math.Clamp(value / half, -1, 1) : 0;      // -1 .. 1
            var c = d >= 0
                ? Color.FromRgb(0xFA, 0xF6, 0xF2) : Color.FromRgb(0xF2, 0xF7, 0xFA);
            var edge = d >= 0 ? Color.FromRgb(0xC6, 0x28, 0x28) : Color.FromRgb(0x2B, 0x59, 0xC3);
            double k = Math.Abs(d);
            var brush = new SolidColorBrush(Mix(c, edge, k));
            brush.Freeze();
            return brush;
        }
        return Heat.Brush(t);
    }

    private static Color Mix(Color a, Color b, double f) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * f), (byte)Math.Round(a.G + (b.G - a.G) * f), (byte)Math.Round(a.B + (b.B - a.B) * f));

    private double Value(double[,] v, double[,]? o, int r, int c)
    {
        if (o == null || Diff == ChartDiff.Values) return v[r, c];
        double change = v[r, c] - o[r, c];
        return Diff == ChartDiff.Absolute ? change : o[r, c] == 0 ? 0 : change / Math.Abs(o[r, c]) * 100;
    }

    // ---------------------------------------------------------------- 2-D: one line per row

    private void DrawRows(DrawingContext dc, double[,] v, double[,]? o, double dpi)
    {
        int rows = v.GetLength(0), cols = v.GetLength(1);
        double[] xs = Xs(), ys = Ys();
        var (yMin, yMax) = Scale(v, o);
        double xMin = xs.Min(), xMax = xs.Max();
        if (xMax <= xMin) xMax = xMin + 1;

        var plot = new Rect(70, 24, Math.Max(20, ActualWidth - 200), Math.Max(20, ActualHeight - 62));
        Point P(double x, double y) => new(
            plot.Left + (0.5 + ((x - xMin) / (xMax - xMin) - 0.5) * _zoom2D) * plot.Width + _panX,
            plot.Bottom - (y - yMin) / (yMax - yMin) * plot.Height + _panY);

        // horizontal scale lines with real values
        var grid = new Pen(Theme.GridLine, 1);
        for (int k = 0; k <= 4; k++)
        {
            double yy = yMin + (yMax - yMin) * k / 4;
            var p = P(xMin, yy);
            dc.DrawLine(grid, new Point(plot.Left, p.Y), new Point(plot.Right, p.Y));
            var ft = Text.Format(Text.Number(yy), Text.Mono, 11, Theme.InkMuted, dpi);
            dc.DrawText(ft, new Point(plot.Left - ft.Width - 6, p.Y - ft.Height / 2));
        }
        // zero line in difference mode
        if (Difference && yMin < 0 && yMax > 0)
            dc.DrawLine(new Pen(Theme.InkMuted, 1) { DashStyle = DashStyles.Dash }, new Point(plot.Left, P(xMin, 0).Y), new Point(plot.Right, P(xMin, 0).Y));

        var labels = new Labels();
        int step = Math.Max(1, cols / 12);
        for (int c = 0; c < cols; c += step)
        {
            var p = P(xs[c], yMin);
            var ft = Text.Format(Text.Number(xs[c]), Text.Mono, 11, Theme.InkMuted, dpi);
            labels.Draw(dc, ft, new Point(p.X - ft.Width / 2, plot.Bottom + 4));
        }

        // the selected rows, as a band behind the lines
        if (Highlight is { } h && h.Row1 > h.Row0)
        {
            var top = P(xs[0], ys[h.Row1]).Y - 4;
            var bottom = P(xs[0], ys[h.Row0]).Y + 4;
            var band = new SolidColorBrush(Color.FromArgb(64, 0xE8, 0x5D, 0x2A));
            band.Freeze();
            dc.DrawRectangle(band, null, new Rect(plot.Left, Math.Min(top, bottom), plot.Width, Math.Abs(bottom - top)));
        }

        for (int r = 0; r < rows; r++)
        {
            var color = Heat.Solid(rows == 1 ? 0.5 : (double)r / (rows - 1));
            double[] line = Enumerable.Range(0, cols).Select(c => Value(v, o, r, c)).ToArray();
            if (o != null && !Difference && Enumerable.Range(0, cols).Any(c => o[r, c] != v[r, c]))
                DrawPolyline(dc, Enumerable.Range(0, cols).Select(c => P(xs[c], o[r, c])),
                    new Pen(new SolidColorBrush(Color.FromArgb(110, color.R, color.G, color.B)), 1) { DashStyle = DashStyles.Dash });
            bool highlighted = Highlight is { } sel && r >= Math.Min(sel.Row0, sel.Row1) && r <= Math.Max(sel.Row0, sel.Row1);
            DrawPolyline(dc, Enumerable.Range(0, cols).Select(c => P(xs[c], line[c])),
                new Pen(new SolidColorBrush(color), highlighted ? 3 : 1.8));
            var end = P(xs[cols - 1], line[cols - 1]);
            labels.Draw(dc, Text.Format(Text.Number(ys[r]), Text.Mono, 10, new SolidColorBrush(color), dpi), new Point(plot.Right + 6, end.Y - 6));
        }

        string caption = Diff switch
        {
            ChartDiff.Absolute => "difference to the comparison, one line per row",
            ChartDiff.Percent => "difference in percent, one line per row",
            _ => $"one line per row, Y axis on the right{(o != null ? ", dashed = comparison" : "")}",
        };
        dc.DrawText(Text.Format(caption, Text.Ui, 11, Theme.InkMuted, dpi), new Point(plot.Left, 4));
        DrawCursor(dc, plot, xs, ys, v, o, (x, y) => P(x, y), dpi);
    }

    // ---------------------------------------------------------------- 2-D: a curve

    private void DrawCurve(DrawingContext dc, double[,] v, double[,]? o, double dpi)
    {
        bool horizontal = _acc!.Map.Rows == 1;
        int n = horizontal ? v.GetLength(1) : v.GetLength(0);
        double[] xs = horizontal ? Xs() : Ys();
        double[] ys = Enumerable.Range(0, n).Select(i => Value(v, o, horizontal ? 0 : i, horizontal ? i : 0)).ToArray();
        double[]? os = o == null || Difference ? null : Enumerable.Range(0, n).Select(i => horizontal ? o[0, i] : o[i, 0]).ToArray();

        var (yMin, yMax) = Scale(v, o);
        double xMin = xs.Min(), xMax = xs.Max();
        if (xMax <= xMin) xMax = xMin + 1;

        var plot = new Rect(70, 24, Math.Max(20, ActualWidth - 150), Math.Max(20, ActualHeight - 62));
        Point P(double x, double y) => new(
            plot.Left + (0.5 + ((x - xMin) / (xMax - xMin) - 0.5) * _zoom2D) * plot.Width + _panX,
            plot.Bottom - (y - yMin) / (yMax - yMin) * plot.Height + _panY);

        var axisPen = new Pen(Theme.GridLine, 1);
        for (int k = 0; k <= 4; k++)
        {
            double yy = yMin + (yMax - yMin) * k / 4;
            var p = P(xMin, yy);
            dc.DrawLine(axisPen, new Point(plot.Left, p.Y), new Point(plot.Right, p.Y));
            var ft = Text.Format(Text.Number(yy), Text.Mono, 11, Theme.InkMuted, dpi);
            dc.DrawText(ft, new Point(plot.Left - ft.Width - 6, p.Y - ft.Height / 2));
        }
        var labels = new Labels();
        for (int i = 0; i < n; i++)
        {
            if (n > 24 && i % (n / 12 + 1) != 0) continue;
            var p = P(xs[i], yMin);
            var ft = Text.Format(Text.Number(xs[i]), Text.Mono, 11, Theme.InkMuted, dpi);
            labels.Draw(dc, ft, new Point(p.X - ft.Width / 2, plot.Bottom + 4));
        }
        if (os != null)
            DrawPolyline(dc, Enumerable.Range(0, n).Select(i => P(xs[i], os[i])), new Pen(Theme.InkMuted, 2) { DashStyle = DashStyles.Dash });
        DrawPolyline(dc, Enumerable.Range(0, n).Select(i => P(xs[i], ys[i])), new Pen(Theme.AccentBrush, 2.5));
        for (int i = 0; i < n; i++) dc.DrawEllipse(Theme.Paper, new Pen(Theme.AccentBrush, 2), P(xs[i], ys[i]), 3, 3);

        string xlabel = (horizontal ? _acc.Map.XAxis : _acc.Map.YAxis) is { } ax && ax.Name.Length > 0 ? ax.Name : "axis";
        string unit = horizontal ? _acc.Map.XAxis.Unit : _acc.Map.YAxis.Unit;
        dc.DrawText(Text.Format($"{xlabel}{(unit.Length > 0 ? $" ({unit})" : "")}{(Diff == ChartDiff.Absolute ? " — change against the comparison" : Diff == ChartDiff.Percent ? " — change in percent" : "")}",
            Text.Ui, 11, Theme.InkMuted, dpi), new Point(plot.Left, 4));
        DrawCursor(dc, plot, xs, ys, null, null, (x, y) => P(x, y), dpi, curve: ys);
    }

    /// <summary>The pointer readout: nearest point, its value, and a crosshair. Silent while the pointer is elsewhere.</summary>
    private void DrawCursor(DrawingContext dc, Rect plot, double[] xs, double[] ys, double[,]? v, double[,]? o,
        Func<double, double, Point> project, double dpi, double[]? curve = null)
    {
        if (_hover is not { } p || !plot.Contains(p)) return;

        int col;
        Point at;
        string text;
        if (curve != null)
        {
            int best = 0;
            double bestD = double.MaxValue;
            for (int i = 0; i < xs.Length; i++)
            {
                var q = project(xs[i], curve[i]);
                double d = Math.Abs(q.X - p.X);
                if (d < bestD) { bestD = d; best = i; }
            }
            col = best;
            at = project(xs[best], curve[best]);
            text = $"X {Text.Number(xs[best])} → {Text.Number(curve[best])}";
        }
        else
        {
            if (v == null || ys.Length == 0) return;
            int row = 0;
            double bestD = double.MaxValue;
            for (int r = 0; r < ys.Length; r++)
            {
                double d = Math.Abs(project(xs[0], ys[r]).Y - p.Y);
                if (d < bestD) { bestD = d; row = r; }
            }
            int x0 = Math.Max(0, Array.FindIndex(xs, x => project(x, ys[row]).X >= p.X) - 1);
            int column = Math.Clamp(x0, 0, xs.Length - 1);
            double nearest = double.MaxValue;
            for (int c = 0; c < xs.Length; c++)
            {
                double d = Math.Abs(project(xs[c], ys[row]).X - p.X);
                if (d < nearest) { nearest = d; column = c; }
            }
            col = column;
            at = project(xs[column], Value(v, o, row, column));
            text = $"row {Text.Number(ys[row])} · col {Text.Number(xs[column])} → {Text.Number(Value(v, o, row, column))}";
        }

        dc.DrawLine(new Pen(Theme.InkMuted, 1) { DashStyle = DashStyles.Dot }, new Point(at.X, plot.Top), new Point(at.X, plot.Bottom));
        dc.DrawEllipse(Theme.AccentBrush, null, at, 4, 4);
        var ft = Text.Format(text + (_acc!.Map.Unit.Length > 0 ? " " + _acc.Map.Unit : ""), Text.Ui, 11, Theme.Ink, dpi);
        var box = new Rect(Math.Min(at.X + 8, plot.Right - ft.Width - 6), Math.Max(plot.Top + 2, at.Y - ft.Height - 6), ft.Width + 8, ft.Height + 4);
        dc.DrawRectangle(Theme.Paper, new Pen(Theme.GridLine, 1), box);
        dc.DrawText(ft, new Point(box.X + 4, box.Y + 2));
        CursorInfo?.Invoke(text);
    }

    // ---------------------------------------------------------------- 3-D surface

    private void DrawSurface(DrawingContext dc, double[,] v, double[,]? o, double dpi)
    {
        int rows = v.GetLength(0), cols = v.GetLength(1);
        var (zMin, zMax) = Scale(v, o);
        double[] xs = Xs(), ys = Ys();

        double cy = Math.Cos(_yaw), sy = Math.Sin(_yaw), cp = Math.Cos(_pitch), sp = Math.Sin(_pitch);
        double scale = Math.Min(ActualWidth, ActualHeight) * 0.42 * _zoom;
        var center = new Point(ActualWidth / 2 + _panX, ActualHeight / 2 + scale * 0.15 + _panY);

        (Point P, double Depth) Project(int c, int r, double z)
        {
            double x = cols == 1 ? 0 : (double)c / (cols - 1) * 2 - 1;
            double y = rows == 1 ? 0 : (double)r / (rows - 1) * 2 - 1;
            double zz = (z - zMin) / (zMax - zMin) * 1.1;
            double rx = x * cy - y * sy, ry = x * sy + y * cy;
            return (new Point(center.X + rx * scale, center.Y + (ry * sp - zz * cp) * scale * 0.9), ry * cp + zz * sp);
        }

        if (ShowGrid)
        {
            var floorPen = new Pen(Theme.GridLine, 1);
            for (int c = 0; c < cols; c++) dc.DrawLine(floorPen, Project(c, 0, zMin).P, Project(c, rows - 1, zMin).P);
            for (int r = 0; r < rows; r++) dc.DrawLine(floorPen, Project(0, r, zMin).P, Project(cols - 1, r, zMin).P);
        }

        // axis ticks along the two near edges, with the axis values rather than the cell numbers
        var labels = new Labels();
        for (int k = 0; k < 4; k++)
        {
            int c = (int)Math.Round(k * (cols - 1) / 3.0);
            var p = Project(c, rows - 1, zMin).P;
            var ft = Text.Format(Text.Number(xs[c]), Text.Mono, 10, Theme.InkMuted, dpi);
            labels.Draw(dc, ft, new Point(p.X - ft.Width / 2, p.Y + 4));
        }
        for (int k = 0; k < 4; k++)
        {
            int r = (int)Math.Round(k * (rows - 1) / 3.0);
            var p = Project(cols - 1, r, zMin).P;
            var ft = Text.Format(Text.Number(ys[r]), Text.Mono, 10, Theme.InkMuted, dpi);
            labels.Draw(dc, ft, new Point(p.X + 6, p.Y - ft.Height / 2));
        }

        bool surface = Surface != SurfaceStyle.Wireframe;
        bool wire = Surface != SurfaceStyle.Surface;
        if (surface)
        {
            var quads = new List<(double Depth, Point[] Pts, double T, double Value)>();
            for (int r = 0; r < rows - 1; r++)
                for (int c = 0; c < cols - 1; c++)
                {
                    var a = Project(c, r, Value(v, o, r, c));
                    var b = Project(c + 1, r, Value(v, o, r, c + 1));
                    var d = Project(c + 1, r + 1, Value(v, o, r + 1, c + 1));
                    var e = Project(c, r + 1, Value(v, o, r + 1, c));
                    double avg = (Value(v, o, r, c) + Value(v, o, r, c + 1) + Value(v, o, r + 1, c + 1) + Value(v, o, r + 1, c)) / 4;
                    quads.Add(((a.Depth + b.Depth + d.Depth + e.Depth) / 4, [a.P, b.P, d.P, e.P], Norm(avg, zMin, zMax), avg));
                }
            foreach (var q in quads.OrderBy(q => q.Depth))
            {
                var brush = Fill(q.T, q.Value, zMin, zMax, Difference);
                if (Shade) brush = new SolidColorBrush(Mix(((SolidColorBrush)brush).Color, ShadeColor(), 0.5 * ShadeAmount(q.Pts)));
                var g = Geometry(q.Pts);
                dc.DrawGeometry(brush, null, g);
            }
        }
        if (wire)
        {
            var pen = new Pen(Theme.IsDark ? new SolidColorBrush(Color.FromArgb(90, 30, 30, 30)) : new SolidColorBrush(Color.FromArgb(110, 20, 20, 20)), 0.7);
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols - 1; c++)
                    dc.DrawLine(pen, Project(c, r, Value(v, o, r, c)).P, Project(c + 1, r, Value(v, o, r, c + 1)).P);
            for (int c = 0; c < cols; c++)
                for (int r = 0; r < rows - 1; r++)
                    dc.DrawLine(pen, Project(c, r, Value(v, o, r, c)).P, Project(c, r + 1, Value(v, o, r + 1, c)).P);
        }

        // the selected cells, as a bright outline on the surface
        if (Highlight is { } sel)
        {
            var pen = new Pen(Theme.AccentBrush, 2.2);
            int r0 = Math.Clamp(Math.Min(sel.Row0, sel.Row1), 0, rows - 1), r1 = Math.Clamp(Math.Max(sel.Row0, sel.Row1), 0, rows - 1);
            int c0 = Math.Clamp(Math.Min(sel.Col0, sel.Col1), 0, cols - 1), c1 = Math.Clamp(Math.Max(sel.Col0, sel.Col1), 0, cols - 1);
            var path = new List<Point> { Project(c0, r0, Value(v, o, r0, c0)).P, Project(c1, r0, Value(v, o, r0, c1)).P,
                                         Project(c1, r1, Value(v, o, r1, c1)).P, Project(c0, r1, Value(v, o, r1, c0)).P };
            DrawPolyline(dc, path.Concat([path[0]]), pen);
        }

        if (o != null && !Difference)
        {
            var ghost = new Pen(Theme.IsDark ? new SolidColorBrush(Color.FromArgb(170, 200, 200, 200)) : new SolidColorBrush(Color.FromArgb(150, 90, 90, 90)), 0.8) { DashStyle = DashStyles.Dot };
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols - 1; c++)
                    if (o[r, c] != v[r, c] || o[r, c + 1] != v[r, c + 1])
                        dc.DrawLine(ghost, Project(c, r, o[r, c]).P, Project(c + 1, r, o[r, c + 1]).P);
        }

        string unit = _acc!.Map.Unit;
        string scaleLabel = Diff == ChartDiff.Absolute ? "change" : Diff == ChartDiff.Percent ? "change %" : unit;
        dc.DrawText(Text.Format($"{Text.Number(zMin)} … {Text.Number(zMax)} {scaleLabel}".Trim(), Text.Ui, 12, Theme.Ink, dpi), new Point(10, 8));
        dc.DrawText(Text.Format("drag: rotate · wheel: zoom · double-click: reset", Text.Ui, 11, Theme.InkMuted, dpi), new Point(10, ActualHeight - 18));
        if (ShowLegend) DrawLegend(dc, zMin, zMax, dpi);
    }

    /// <summary>A colour bar with the ends of the scale, so the colours mean something without hovering anything.</summary>
    private void DrawLegend(DrawingContext dc, double min, double max, double dpi)
    {
        double w = 14, h = Math.Max(40, ActualHeight - 90);
        double x = ActualWidth - 74, y = 30;
        var bar = new Rect(x, y, w, h);
        if (Difference)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(0, 0) };
            g.GradientStops.Add(new GradientStop(Mix(Color.FromRgb(0xFA, 0xF6, 0xF2), Color.FromRgb(0x2B, 0x59, 0xC3), 1), 0));
            g.GradientStops.Add(new GradientStop(Color.FromRgb(0xFA, 0xF6, 0xF2), 0.5));
            g.GradientStops.Add(new GradientStop(Color.FromRgb(0xC6, 0x28, 0x28), 1));
            g.Freeze();
            dc.DrawRectangle(g, new Pen(Theme.GridLine, 1), bar);
        }
        else
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(0, 0) };
            for (int i = 0; i <= 8; i++) g.GradientStops.Add(new GradientStop(Heat.Solid(i / 8.0), i / 8.0));
            g.Freeze();
            dc.DrawRectangle(g, new Pen(Theme.GridLine, 1), bar);
        }
        var top = Text.Format(Text.Number(max), Text.Mono, 10, Theme.InkMuted, dpi);
        var bottom = Text.Format(Text.Number(min), Text.Mono, 10, Theme.InkMuted, dpi);
        var mid = Text.Format(Text.Number((min + max) / 2), Text.Mono, 10, Theme.InkMuted, dpi);
        dc.DrawText(top, new Point(x + w + 4, y - 2));
        dc.DrawText(mid, new Point(x + w + 4, y + h / 2 - mid.Height / 2));
        dc.DrawText(bottom, new Point(x + w + 4, y + h - bottom.Height + 2));
    }

    private Color ShadeColor() => Theme.IsDark ? Colors.Black : Colors.White;

    /// <summary>How much a quad faces the light: the cross product of its two diagonals, normalised.</summary>
    private static double ShadeAmount(Point[] p)
    {
        double d1x = p[2].X - p[0].X, d1y = p[2].Y - p[0].Y;
        double d2x = p[3].X - p[1].X, d2y = p[3].Y - p[1].Y;
        double cross = Math.Abs(d1x * d2y - d1y * d2x);
        double area = Math.Sqrt((d1x * d1x + d1y * d1y) * (d2x * d2x + d2y * d2y));
        return area > 1e-6 ? Math.Clamp(cross / area, 0, 1) : 0;
    }

    private static Geometry Geometry(Point[] pts)
    {
        var g = new StreamGeometry();
        using var ctx = g.Open();
        ctx.BeginFigure(pts[0], true, true);
        ctx.PolyLineTo(pts.Skip(1).ToList(), true, true);
        g.Freeze();
        return g;
    }

    /// <summary>
    /// Draws axis labels and skips the ones that would land on top of a label already drawn. A 16-point axis with a
    /// non-linear scale produces labels 3 pixels apart, and a row label per line turns the right margin into mush.
    /// </summary>
    private sealed class Labels
    {
        private readonly List<Rect> _taken = [];

        public void Draw(DrawingContext dc, FormattedText text, Point at)
        {
            var rect = new Rect(at.X - 2, at.Y - 1, text.Width + 4, text.Height + 2);
            foreach (var t in _taken)
                if (t.IntersectsWith(rect)) return;
            _taken.Add(rect);
            dc.DrawText(text, at);
        }
    }

    private static void DrawPolyline(DrawingContext dc, IEnumerable<Point> pts, Pen pen)
    {
        var list = pts.ToList();
        if (list.Count < 2) return;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(list[0], false, false);
            ctx.PolyLineTo(list.Skip(1).ToList(), true, true);
        }
        dc.DrawGeometry(null, pen, g);
    }

    // ---------------------------------------------------------------- input

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { ResetView(); return; }
        _drag = e.GetPosition(this);
        CaptureMouse();
        Focus();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        _hover = p;
        if (_drag is { } start && IsMouseCaptured)
        {
            if (Lines2D || _acc is { Map.Rows: 1 } || _acc is { Map.Columns: 1 })
            {
                _panX += p.X - start.X;
                _panY += p.Y - start.Y;
            }
            else
            {
                _yaw += (p.X - start.X) * 0.01;
                _pitch = Math.Clamp(_pitch + (p.Y - start.Y) * 0.01, 0.05, 1.5);
            }
            _drag = p;
        }
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        _drag = null;
        ReleaseMouseCapture();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = null;
        InvalidateVisual();
        CursorInfo?.Invoke("");
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        double factor = e.Delta > 0 ? 1.15 : 1 / 1.15;
        if (Lines2D || _acc is { Map.Rows: 1 } or { Map.Columns: 1 }) _zoom2D = Math.Clamp(_zoom2D * factor, 0.2, 20);
        else _zoom = Math.Clamp(_zoom * factor, 0.3, 4);
        InvalidateVisual();
        e.Handled = true;
    }
}
