using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.App.Controls;

/// <summary>
/// "2D" view of the whole binary: every element plotted as a value over its address. Smooth staircases and
/// ramps are maps/axes, noise is code. The comparison version is drawn in red where it differs.
/// Wheel scrolls, Ctrl+wheel zooms, drag selects a range (shared with the hex view), double-click jumps to hex.
/// </summary>
public sealed class BinaryGraphView : Control
{
    private readonly ScrollBar _scroll = new() { Orientation = Orientation.Horizontal };
    private readonly VisualCollection _children;
    private BinaryImage? _image;
    private double _bytesPerPixel = 2;
    private int? _dragStart;

    public BinaryGraphView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Background = Brushes.White;
        _children = new VisualCollection(this) { _scroll };
        _scroll.ValueChanged += (_, _) => InvalidateVisual();
    }

    public BinaryImage? Image
    {
        get => _image;
        set
        {
            if (_image != null) _image.Changed -= OnChanged;
            _image = value;
            if (_image != null) _image.Changed += OnChanged;
            UpdateScroll();
            InvalidateVisual();
        }
    }

    public BinaryImage? Original { get; set; }
    public IReadOnlyList<MapDefinition> Maps { get; set; } = [];
    public int ElementSize { get; set; } = 2;
    public Endianness Endianness { get; set; } = Endianness.Big;
    public bool Signed { get; set; }
    public (int Start, int End) Selection { get; set; } = (0, 0);

    /// <summary>Scale the value axis to the visible data (true) or to the full range of the data type (false).</summary>
    public bool AutoScale { get; set; } = true;
    public int CursorOffset { get; set; }

    /// <summary>Raised when the user selects a range or clicks; arguments are start and end (exclusive).</summary>
    public event Action<int, int>? RangeSelected;

    /// <summary>Raised on double-click with the offset under the mouse.</summary>
    public event Action<int>? Activated;

    private CellType Type => (ElementSize, Signed) switch
    {
        (1, false) => CellType.UInt8,
        (1, true) => CellType.Int8,
        (4, false) => CellType.UInt32,
        (4, true) => CellType.Int32,
        (_, true) => CellType.Int16,
        _ => CellType.UInt16,
    };

    private void OnChanged(int o, int n) => Dispatcher.BeginInvoke(InvalidateVisual);

    private double PlotWidth => Math.Max(10, ActualWidth - 60);

    private void UpdateScroll()
    {
        int len = _image?.Length ?? 0;
        double visible = PlotWidth * _bytesPerPixel;
        _scroll.Minimum = 0;
        _scroll.Maximum = Math.Max(0, len - visible);
        _scroll.ViewportSize = visible;
        _scroll.LargeChange = visible * 0.9;
        _scroll.SmallChange = visible / 20;
    }

    public void ScrollTo(int offset)
    {
        double visible = PlotWidth * _bytesPerPixel;
        if (offset < _scroll.Value || offset > _scroll.Value + visible)
            _scroll.Value = Math.Clamp(offset - visible / 3, 0, _scroll.Maximum);
        InvalidateVisual();
    }

    protected override int VisualChildrenCount => _children.Count;
    protected override Visual GetVisualChild(int index) => _children[index];

    protected override Size MeasureOverride(Size c)
    {
        _scroll.Measure(c);
        return new Size(double.IsInfinity(c.Width) ? 800 : c.Width, double.IsInfinity(c.Height) ? 300 : c.Height);
    }

    protected override Size ArrangeOverride(Size s)
    {
        _scroll.Arrange(new Rect(0, s.Height - 17, s.Width, 17));
        UpdateScroll();
        return s;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Background, null, new Rect(RenderSize));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_image == null || ActualHeight < 60) return;
        var plot = new Rect(55, 22, PlotWidth, ActualHeight - 22 - 40);
        var type = Type;
        int es = ElementSize;
        double vmin = type.MinRaw() < -1e12 ? -1 : type.MinRaw(), vmax = Math.Min(type.MaxRaw(), 1e12);
        if (type == CellType.UInt32 || type == CellType.Int32) { vmin = type.MinRaw(); vmax = type.MaxRaw(); }
        double start = _scroll.Value;

        // map regions
        foreach (var m in Maps)
        {
            double x0 = plot.Left + (m.Address - start) / _bytesPerPixel, x1 = plot.Left + (m.EndAddress - start) / _bytesPerPixel;
            if (x1 < plot.Left || x0 > plot.Right) continue;
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(40, 0x1D, 0x4E, 0xD8)), null,
                new Rect(Math.Max(plot.Left, x0), plot.Top, Math.Max(1, Math.Min(plot.Right, x1) - Math.Max(plot.Left, x0)), plot.Height));
        }
        // selection
        var (s0, s1) = Selection;
        if (s1 > s0)
        {
            double x0 = plot.Left + (s0 - start) / _bytesPerPixel, x1 = plot.Left + (s1 - start) / _bytesPerPixel;
            if (x1 >= plot.Left && x0 <= plot.Right)
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(70, 0xF5, 0x9E, 0x0B)), null,
                    new Rect(Math.Max(plot.Left, x0), plot.Top, Math.Max(1.5, Math.Min(plot.Right, x1) - Math.Max(plot.Left, x0)), plot.Height));
        }

        // sample the visible range: per pixel column the min/max of current and (where different) comparison values
        var span = _image.Span;
        var orig = Original != null && Original.Length == _image.Length ? Original : null;
        int cols = (int)plot.Width;
        var lo = new double[cols]; var hi = new double[cols]; var olo = new double[cols]; var ohi = new double[cols];
        var changedCol = new bool[cols];
        int used = 0;
        for (int px = 0; px < cols; px++)
        {
            int a = (int)(start + px * _bytesPerPixel), b = (int)(start + (px + 1) * _bytesPerPixel);
            a -= a % es;
            if (a + es > span.Length) break;
            b = Math.Max(b, a + es);
            lo[px] = olo[px] = double.MaxValue; hi[px] = ohi[px] = double.MinValue;
            for (int o = a; o < b && o + es <= span.Length; o += es)
            {
                double v = _image.ReadRaw(o, type, Endianness);
                lo[px] = Math.Min(lo[px], v); hi[px] = Math.Max(hi[px], v);
                if (orig != null && !span.Slice(o, es).SequenceEqual(orig.Span.Slice(o, es)))
                {
                    changedCol[px] = true;
                    double ov = orig.ReadRaw(o, type, Endianness);
                    olo[px] = Math.Min(olo[px], ov); ohi[px] = Math.Max(ohi[px], ov);
                }
            }
            used = px + 1;
        }
        if (AutoScale && used > 0)
        {
            double dmin = double.MaxValue, dmax = double.MinValue;
            for (int px = 0; px < used; px++)
            {
                dmin = Math.Min(dmin, lo[px]); dmax = Math.Max(dmax, hi[px]);
                if (changedCol[px]) { dmin = Math.Min(dmin, olo[px]); dmax = Math.Max(dmax, ohi[px]); }
            }
            double pad = Math.Max(1, (dmax - dmin) * 0.05);
            vmin = dmin - pad;
            vmax = dmax + pad;
        }

        // grid + labels
        var gridPen = new Pen(new SolidColorBrush(Color.FromRgb(0xEE, 0xF0, 0xF3)), 1);
        for (int k = 0; k <= 4; k++)
        {
            double y = plot.Bottom - plot.Height * k / 4;
            dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var ft = Text.Format(Text.Number(Math.Round(vmin + (vmax - vmin) * k / 4)), Text.Mono, 10, Brushes.Gray, dpi);
            dc.DrawText(ft, new Point(plot.Left - ft.Width - 4, y - ft.Height / 2));
        }
        int labels = Math.Max(2, (int)(plot.Width / 110));
        for (int k = 0; k <= labels; k++)
        {
            double x = plot.Left + plot.Width * k / labels;
            int addr = (int)(start + (x - plot.Left) * _bytesPerPixel);
            if (addr > _image.Length) break;
            dc.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            var ft = Text.Format(addr.ToString("X6"), Text.Mono, 10, Brushes.Gray, dpi);
            dc.DrawText(ft, new Point(x - ft.Width / 2, plot.Bottom + 3));
        }

        // values: per pixel column draw the min..max envelope
        var line = new StreamGeometry();
        var diffs = new StreamGeometry();
        double Y(double v) => plot.Bottom - (v - vmin) / (vmax - vmin) * plot.Height;
        using (var ctx = line.Open())
        using (var dctx = diffs.Open())
        {
            for (int px = 0; px < used; px++)
            {
                double x = plot.Left + px + 0.5;
                double y1 = Y(hi[px]), y2 = Y(lo[px]);
                if (y2 - y1 < 1) { y1 -= 0.5; y2 += 0.5; }
                ctx.BeginFigure(new Point(x, y1), false, false);
                ctx.LineTo(new Point(x, y2), true, false);
                if (changedCol[px])
                {
                    double oy1 = Y(ohi[px]), oy2 = Y(olo[px]);
                    if (oy2 - oy1 < 1) { oy1 -= 0.5; oy2 += 0.5; }
                    dctx.BeginFigure(new Point(x, oy1), false, false);
                    dctx.LineTo(new Point(x, oy2), true, false);
                }
            }
        }
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(150, 220, 38, 38)), 1), diffs);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0xD8)), 1), line);

        // cursor
        double cx = plot.Left + (CursorOffset - start) / _bytesPerPixel;
        if (cx >= plot.Left && cx <= plot.Right) dc.DrawLine(new Pen(Brushes.Black, 1) { DashStyle = DashStyles.Dot }, new Point(cx, plot.Top), new Point(cx, plot.Bottom));

        string info = $"{type} {(Endianness == Endianness.Big ? "HiLo" : "LoHi")}   {Text.Number(_bytesPerPixel)} bytes/pixel   0x{(int)start:X6} – 0x{(int)Math.Min(_image.Length, start + plot.Width * _bytesPerPixel):X6}   {(AutoScale ? "autoscale" : "full range")} (A)   (Ctrl+wheel zoom, drag to select, K = map from selection)";
        dc.DrawText(Text.Format(info, Text.Ui, 11, Brushes.Gray, dpi), new Point(plot.Left, 3));
    }

    private int OffsetAt(Point p)
    {
        if (_image == null) return 0;
        int o = (int)(_scroll.Value + (p.X - 55) * _bytesPerPixel);
        o = Math.Clamp(o, 0, Math.Max(0, _image.Length - ElementSize));
        return o - o % ElementSize;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            var p = e.GetPosition(this);
            int anchor = OffsetAt(p);
            _bytesPerPixel = Math.Clamp(_bytesPerPixel * (e.Delta > 0 ? 0.6 : 1.6), 0.05, Math.Max(1, (_image?.Length ?? 1) / PlotWidth));
            UpdateScroll();
            _scroll.Value = Math.Clamp(anchor - (p.X - 55) * _bytesPerPixel, 0, _scroll.Maximum);
        }
        else _scroll.Value = Math.Clamp(_scroll.Value - Math.Sign(e.Delta) * _scroll.SmallChange * 2, 0, _scroll.Maximum);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.None)
        {
            AutoScale = !AutoScale;
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        if (_image == null || e.GetPosition(this).Y > ActualHeight - 17) return;
        int o = OffsetAt(e.GetPosition(this));
        if (e.ClickCount == 2) { Activated?.Invoke(o); return; }
        _dragStart = o;
        CursorOffset = o;
        Selection = (o, o + ElementSize);
        CaptureMouse();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragStart is not { } s || !IsMouseCaptured) return;
        int o = OffsetAt(e.GetPosition(this));
        Selection = (Math.Min(s, o), Math.Max(s, o) + ElementSize);
        CursorOffset = o;
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (_dragStart == null) return;
        _dragStart = null;
        ReleaseMouseCapture();
        RangeSelected?.Invoke(Selection.Start, Selection.End);
    }
}

