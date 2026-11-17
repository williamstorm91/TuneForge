using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TuneForge.Core.Maps;

namespace TuneForge.App.Controls;

/// <summary>
/// Visualises a map: curves (1 row) as a line chart, 2-D maps as a rotatable 3-D surface.
/// Drag to rotate the surface; the original is drawn as a grey ghost when available.
/// </summary>
public sealed class MapChartView : FrameworkElement
{
    private MapAccessor? _acc, _orig;
    private double _yaw = -0.75, _pitch = 0.55;
    private Point? _drag;

    public MapChartView() => ClipToBounds = true;

    public void Load(MapAccessor? acc, MapAccessor? original)
    {
        _acc = acc;
        _orig = original != null && original.IsInImage ? original : null;
        InvalidateVisual();
    }

    public void Refresh() => InvalidateVisual();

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
        if (_acc.Map.Rows == 1 || _acc.Map.Columns == 1) DrawCurve(dc, v, o, dpi);
        else if (Lines2D) DrawRows(dc, v, o, dpi);
        else DrawSurface(dc, v, o, dpi);
    }

    /// <summary>Draw maps as one line per row (WinOLS "2d") instead of a 3-D surface.</summary>
    public bool Lines2D { get; set; }

    private void DrawRows(DrawingContext dc, double[,] v, double[,]? o, double dpi)
    {
        int rows = v.GetLength(0), cols = v.GetLength(1);
        double[] xs = _acc!.XAxisValues();
        double[] ys = _acc.YAxisValues();
        var all = v.Cast<double>().Concat(o?.Cast<double>() ?? []).ToList();
        double yMin = all.Min(), yMax = all.Max();
        if (yMax == yMin) { yMax += 1; yMin -= 1; }
        double xMin = xs.Min(), xMax = xs.Max();
        if (xMax == xMin) xMax = xMin + 1;
        var plot = new Rect(60, 20, Math.Max(10, ActualWidth - 170), ActualHeight - 60);
        Point P(double x, double y) => new(plot.Left + (x - xMin) / (xMax - xMin) * plot.Width, plot.Bottom - (y - yMin) / (yMax - yMin) * plot.Height);
        var grid = new Pen(Theme.GridLine, 1);
        for (int k = 0; k <= 4; k++)
        {
            double yy = yMin + (yMax - yMin) * k / 4;
            var p = P(xMin, yy);
            dc.DrawLine(grid, p, new Point(plot.Right, p.Y));
            var ft = Text.Format(Text.Number(yy), Text.Mono, 11, Theme.InkMuted, dpi);
            dc.DrawText(ft, new Point(plot.Left - ft.Width - 6, p.Y - ft.Height / 2));
        }
        for (int c = 0; c < cols; c++)
        {
            if (cols > 20 && c % (cols / 12 + 1) != 0) continue;
            var p = P(xs[c], yMin);
            var ft = Text.Format(Text.Number(xs[c]), Text.Mono, 11, Theme.InkMuted, dpi);
            dc.DrawText(ft, new Point(p.X - ft.Width / 2, plot.Bottom + 4));
        }
        for (int r = 0; r < rows; r++)
        {
            var color = Heat.Solid(rows == 1 ? 0.5 : (double)r / (rows - 1));
            if (o != null && Enumerable.Range(0, cols).Any(c => o[r, c] != v[r, c]))
                DrawPolyline(dc, Enumerable.Range(0, cols).Select(c => P(xs[c], o[r, c])), new Pen(new SolidColorBrush(Color.FromArgb(120, color.R, color.G, color.B)), 1) { DashStyle = DashStyles.Dash });
            DrawPolyline(dc, Enumerable.Range(0, cols).Select(c => P(xs[c], v[r, c])), new Pen(new SolidColorBrush(color), 1.8));
            var end = P(xs[cols - 1], v[r, cols - 1]);
            dc.DrawText(Text.Format(Text.Number(ys[r]), Text.Mono, 10, new SolidColorBrush(color), dpi), new Point(plot.Right + 6, end.Y - 6));
        }
        dc.DrawText(Text.Format($"one line per row (Y axis values on the right){(o != null ? ", dashed = comparison" : "")}", Text.Ui, 11, Theme.InkMuted, dpi), new Point(plot.Left, 2));
    }

    private void DrawCurve(DrawingContext dc, double[,] v, double[,]? o, double dpi)
    {
        bool horizontal = _acc!.Map.Rows == 1;
        int n = horizontal ? v.GetLength(1) : v.GetLength(0);
        double[] xs = horizontal ? _acc.XAxisValues() : _acc.YAxisValues();
        double[] ys = Enumerable.Range(0, n).Select(i => horizontal ? v[0, i] : v[i, 0]).ToArray();
        double[]? os = o == null ? null : Enumerable.Range(0, n).Select(i => horizontal ? o[0, i] : o[i, 0]).ToArray();
        var all = ys.Concat(os ?? []).ToList();
        double yMin = all.Min(), yMax = all.Max();
        if (yMax == yMin) { yMax += 1; yMin -= 1; }
        double xMin = xs.Min(), xMax = xs.Max();
        if (xMax == xMin) xMax = xMin + 1;
        var plot = new Rect(60, 20, ActualWidth - 80, ActualHeight - 60);
        Point P(double x, double y) => new(plot.Left + (x - xMin) / (xMax - xMin) * plot.Width, plot.Bottom - (y - yMin) / (yMax - yMin) * plot.Height);

        var axisPen = new Pen(Theme.GridLine, 1);
        for (int k = 0; k <= 4; k++)
        {
            double yy = yMin + (yMax - yMin) * k / 4;
            var p = P(xMin, yy);
            dc.DrawLine(axisPen, p, new Point(plot.Right, p.Y));
            var ft = Text.Format(Text.Number(yy), Text.Mono, 11, Theme.InkMuted, dpi);
            dc.DrawText(ft, new Point(plot.Left - ft.Width - 6, p.Y - ft.Height / 2));
        }
        for (int i = 0; i < n; i++)
        {
            var p = P(xs[i], yMin);
            var ft = Text.Format(Text.Number(xs[i]), Text.Mono, 11, Theme.InkMuted, dpi);
            if (n <= 24 || i % (n / 12 + 1) == 0) dc.DrawText(ft, new Point(p.X - ft.Width / 2, plot.Bottom + 4));
        }
        if (os != null) DrawPolyline(dc, Enumerable.Range(0, n).Select(i => P(xs[i], os[i])), new Pen(Theme.InkMuted, 2) { DashStyle = DashStyles.Dash });
        DrawPolyline(dc, Enumerable.Range(0, n).Select(i => P(xs[i], ys[i])), new Pen(Theme.AccentBrush, 2.5));
        foreach (int i in Enumerable.Range(0, n)) dc.DrawEllipse(Theme.Paper, new Pen(Theme.AccentBrush, 2), P(xs[i], ys[i]), 3, 3);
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

    private void DrawSurface(DrawingContext dc, double[,] v, double[,]? o, double dpi)
    {
        int rows = v.GetLength(0), cols = v.GetLength(1);
        var all = v.Cast<double>().Concat(o?.Cast<double>() ?? []).ToList();
        double zMin = all.Min(), zMax = all.Max();
        if (zMax == zMin) zMax = zMin + 1;

        double cy = Math.Cos(_yaw), sy = Math.Sin(_yaw), cp = Math.Cos(_pitch), sp = Math.Sin(_pitch);
        double scale = Math.Min(ActualWidth, ActualHeight) * 0.42;
        var center = new Point(ActualWidth / 2, ActualHeight / 2 + scale * 0.15);

        // normalised coordinates in [-1,1] (x, y) and [0,1] (z), then rotate about the vertical axis and tilt
        (Point P, double Depth) Project(double c, double r, double z)
        {
            double x = cols == 1 ? 0 : c / (cols - 1) * 2 - 1;
            double y = rows == 1 ? 0 : r / (rows - 1) * 2 - 1;
            double zz = (z - zMin) / (zMax - zMin) * 1.1;
            double rx = x * cy - y * sy, ry = x * sy + y * cy;
            double px = rx, py = ry * sp - zz * cp;
            return (new Point(center.X + px * scale, center.Y + py * scale * 0.9), ry * cp + zz * sp);
        }

        // floor grid
        var floorPen = new Pen(Theme.GridLine, 1);
        for (int c = 0; c < cols; c++) dc.DrawLine(floorPen, Project(c, 0, zMin).P, Project(c, rows - 1, zMin).P);
        for (int r = 0; r < rows; r++) dc.DrawLine(floorPen, Project(0, r, zMin).P, Project(cols - 1, r, zMin).P);

        // quads sorted back-to-front (painter's algorithm)
        var quads = new List<(double Depth, Point[] Pts, double T)>();
        for (int r = 0; r < rows - 1; r++)
            for (int c = 0; c < cols - 1; c++)
            {
                var a = Project(c, r, v[r, c]); var b = Project(c + 1, r, v[r, c + 1]);
                var d = Project(c + 1, r + 1, v[r + 1, c + 1]); var e = Project(c, r + 1, v[r + 1, c]);
                double avg = (v[r, c] + v[r, c + 1] + v[r + 1, c + 1] + v[r + 1, c]) / 4;
                quads.Add(((a.Depth + b.Depth + d.Depth + e.Depth) / 4, [a.P, b.P, d.P, e.P], (avg - zMin) / (zMax - zMin)));
            }
        var edge = new Pen(Theme.IsDark ? new SolidColorBrush(Color.FromArgb(120, 10, 10, 10)) : new SolidColorBrush(Color.FromArgb(120, 40, 40, 40)), 0.6);
        foreach (var q in quads.OrderBy(q => q.Depth))
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(q.Pts[0], true, true);
                ctx.PolyLineTo(q.Pts.Skip(1).ToList(), true, true);
            }
            dc.DrawGeometry(new SolidColorBrush(Heat.Solid(q.T)), edge, g);
        }

        // ghost of the original as a wire mesh
        if (o != null)
        {
            var ghost = new Pen(Theme.IsDark ? new SolidColorBrush(Color.FromArgb(170, 200, 200, 200)) : new SolidColorBrush(Color.FromArgb(150, 90, 90, 90)), 0.8) { DashStyle = DashStyles.Dot };
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols - 1; c++)
                    if (o[r, c] != v[r, c] || o[r, c + 1] != v[r, c + 1])
                        dc.DrawLine(ghost, Project(c, r, o[r, c]).P, Project(c + 1, r, o[r, c + 1]).P);
        }

        string unit = _acc!.Map.Unit;
        dc.DrawText(Text.Format($"{Text.Number(zMin)} … {Text.Number(zMax)} {unit}    (drag to rotate)", Text.Ui, 12, Theme.InkMuted, dpi), new Point(10, 8));
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        _drag = e.GetPosition(this);
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag is not { } start || !IsMouseCaptured) return;
        var p = e.GetPosition(this);
        _yaw += (p.X - start.X) * 0.01;
        _pitch = Math.Clamp(_pitch + (p.Y - start.Y) * 0.01, 0.05, 1.5);
        _drag = p;
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        _drag = null;
        ReleaseMouseCapture();
    }
}
