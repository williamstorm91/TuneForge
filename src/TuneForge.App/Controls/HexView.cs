using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.App.Controls;

/// <summary>
/// Virtualised hex/value editor. Shows the binary as 8-, 16- or 32-bit elements in either byte order, in hex or decimal.
/// Bytes that differ from <see cref="Original"/> are highlighted and map regions tinted.
/// In 8-bit hex mode typing hex digits overwrites nibbles; in other modes type a value and press Enter.
/// </summary>
public sealed class HexView : Control
{
    private readonly ScrollBar _scroll = new() { Orientation = Orientation.Vertical };
    private readonly VisualCollection _children;
    private BinaryImage? _image;
    private double _lineHeight = 18, _charWidth = 7.2, _fontSize = 13;
    private bool _highNibble = true;
    private string _typed = "";

    public HexView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        _children = new VisualCollection(this) { _scroll };
        _scroll.ValueChanged += (_, _) => InvalidateVisual();
        Background = Brushes.White;
        ClipToBounds = true;
        Measure();
    }

    // ---------------- display options ----------------

    private int _elementSize = 1;
    private Endianness _endian = Endianness.Big;
    private bool _decimal, _signed;
    private int _bytesPerRow = 16;

    /// <summary>1, 2 or 4 bytes per displayed element.</summary>
    public int ElementSize { get => _elementSize; set { _elementSize = value is 1 or 2 or 4 ? value : 1; AlignCursor(); Relayout(); } }
    public Endianness Endianness { get => _endian; set { _endian = value; InvalidateVisual(); } }
    public bool Decimal { get => _decimal; set { _decimal = value; Relayout(); } }
    public bool Signed { get => _signed; set { _signed = value; Relayout(); } }
    public int BytesPerRow { get => _bytesPerRow; set { _bytesPerRow = Math.Clamp(value, 4, 64) / 4 * 4; UpdateScroll(); Relayout(); } }

    public double ZoomFontSize
    {
        get => _fontSize;
        set
        {
            _fontSize = Math.Clamp(value, 8, 24);
            Measure();
            UpdateScroll();
            InvalidateVisual();
        }
    }

    public CellType DisplayType => (_elementSize, _signed) switch
    {
        (2, false) => CellType.UInt16,
        (2, true) => CellType.Int16,
        (4, false) => CellType.UInt32,
        (4, true) => CellType.Int32,
        (_, true) => CellType.Int8,
        _ => CellType.UInt8,
    };

    private void Measure()
    {
        var probe = Text.Format("0", Text.Mono, _fontSize, Brushes.Black, 1);
        _charWidth = probe.WidthIncludingTrailingWhitespace;
        _lineHeight = Math.Ceiling(probe.Height + 3);
    }

    private void Relayout() => InvalidateVisual();

    private int CellChars => _decimal
        ? _elementSize switch { 1 => _signed ? 4 : 3, 2 => _signed ? 6 : 5, _ => _signed ? 11 : 10 }
        : _elementSize * 2;

    private int ElementsPerRow => _bytesPerRow / _elementSize;

    // ---------------- data ----------------

    public BinaryImage? Image
    {
        get => _image;
        set
        {
            if (_image != null) _image.Changed -= OnImageChanged;
            _image = value;
            if (_image != null) _image.Changed += OnImageChanged;
            Cursor_ = Math.Min(Cursor_, Math.Max(0, (_image?.Length ?? 1) - _elementSize));
            AlignCursor();
            UpdateScroll();
            InvalidateVisual();
        }
    }

    public BinaryImage? Original { get; set; }
    public IReadOnlyList<MapDefinition> Maps { get; set; } = [];

    /// <summary>Offsets marked with a bookmark (drawn as an orange corner flag).</summary>
    public HashSet<int> BookmarkSet { get; set; } = [];
    public MapDefinition? HighlightedMap { get; set; }
    public bool ReadOnly { get; set; }

    /// <summary>Current cursor offset (aligned to the element size).</summary>
    public int Cursor_ { get; private set; }

    public int SelectionAnchor { get; private set; } = -1;

    public (int Start, int End) Selection =>
        SelectionAnchor < 0 ? (Cursor_, Cursor_ + _elementSize) : (Math.Min(SelectionAnchor, Cursor_), Math.Max(SelectionAnchor, Cursor_) + _elementSize);

    public event Action<int>? CursorMoved;
    public event Action? Edited;
    public event Action? SelectionChanged;

    /// <summary>Raw value under the cursor in the current display type.</summary>
    public double? CursorValue => _image != null && _image.Contains(Cursor_, _elementSize) ? _image.ReadRaw(Cursor_, DisplayType, _endian) : null;

    private void AlignCursor() => Cursor_ -= Cursor_ % _elementSize;

    public void GoTo(int offset, int selectLength = 0)
    {
        if (_image == null) return;
        offset = Math.Clamp(offset, 0, _image.Length - 1);
        offset -= offset % _elementSize;
        SelectionAnchor = selectLength > _elementSize ? offset : -1;
        Cursor_ = selectLength > _elementSize ? Math.Min(offset + selectLength - _elementSize, _image.Length - _elementSize) : offset;
        _highNibble = true;
        _typed = "";
        int row = offset / _bytesPerRow;
        if (row < _scroll.Value || row >= _scroll.Value + VisibleRows - 1)
            _scroll.Value = Math.Max(0, row - 3);
        CursorMoved?.Invoke(Cursor_);
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    /// <summary>Searches for a byte pattern after (or before) the cursor, wrapping around. Returns the offset or -1.</summary>
    public int Find(byte[] pattern, bool forward = true)
    {
        if (_image == null || pattern.Length == 0) return -1;
        var span = _image.Span;
        int hit;
        if (forward)
        {
            int start = Math.Min(Cursor_ + 1, span.Length);
            hit = span[start..].IndexOf(pattern);
            if (hit >= 0) hit += start;
            else hit = span.IndexOf(pattern);
        }
        else
        {
            int end = Math.Max(0, Math.Min(span.Length, Cursor_ + pattern.Length - 1));
            hit = span[..end].LastIndexOf(pattern);
            if (hit < 0) hit = span.LastIndexOf(pattern);
        }
        if (hit >= 0)
        {
            int saved = _elementSize;
            _elementSize = 1;      // select the exact bytes even when the hit is not element-aligned
            GoTo(hit, pattern.Length);
            _elementSize = saved;
        }
        return hit;
    }

    private int VisibleRows => Math.Max(1, (int)((ActualHeight - _lineHeight) / _lineHeight));

    private int TotalRows => _image == null ? 0 : (_image.Length + _bytesPerRow - 1) / _bytesPerRow;

    private void OnImageChanged(int offset, int length) => Dispatcher.BeginInvoke(InvalidateVisual);

    private void UpdateScroll()
    {
        _scroll.Minimum = 0;
        _scroll.Maximum = Math.Max(0, TotalRows - VisibleRows);
        _scroll.ViewportSize = VisibleRows;
        _scroll.LargeChange = VisibleRows;
        _scroll.SmallChange = 1;
    }

    protected override int VisualChildrenCount => _children.Count;
    protected override Visual GetVisualChild(int index) => _children[index];

    protected override Size ArrangeOverride(Size finalSize)
    {
        _scroll.Arrange(new Rect(finalSize.Width - 17, 0, 17, finalSize.Height));
        UpdateScroll();
        return finalSize;
    }

    protected override Size MeasureOverride(Size constraint)
    {
        _scroll.Measure(constraint);
        return new Size(double.IsInfinity(constraint.Width) ? 800 : constraint.Width, double.IsInfinity(constraint.Height) ? 400 : constraint.Height);
    }

    private double AddrX => 6;
    private double HexX => AddrX + _charWidth * 10;
    private double CellPitch => (CellChars + 1) * _charWidth;
    private double AsciiX => HexX + CellPitch * ElementsPerRow + _charWidth;

    private string FormatElement(int o)
    {
        double v = _image!.ReadRaw(o, DisplayType, _endian);
        if (_decimal) return v.ToString("0", CultureInfo.InvariantCulture).PadLeft(CellChars);
        ulong u = (ulong)(long)v & (_elementSize switch { 1 => 0xFFUL, 2 => 0xFFFFUL, _ => 0xFFFFFFFFUL });
        return u.ToString("X" + CellChars);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Background, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (_image == null) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var gray = Brushes.Gray;
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF3, 0xF4, 0xF6)), null, new Rect(0, 0, ActualWidth, _lineHeight));
        dc.DrawText(Text.Format("Offset", Text.Mono, _fontSize, gray, dpi), new Point(AddrX, 2));
        for (int i = 0; i < ElementsPerRow; i++)
        {
            var h = Text.Format((i * _elementSize).ToString("X2"), Text.Mono, _fontSize, gray, dpi);
            dc.DrawText(h, new Point(HexX + i * CellPitch + (CellChars * _charWidth - h.Width), 2));
        }

        int first = (int)_scroll.Value;
        var (selStart, selEnd) = Selection;
        var span = _image.Span;
        var origSpan = Original != null ? Original.Span : ReadOnlySpan<byte>.Empty;
        var diffBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xD5, 0xD5));
        var mapBrush = new SolidColorBrush(Color.FromRgb(0xE8, 0xF0, 0xFF));
        var hiMapBrush = new SolidColorBrush(Color.FromRgb(0xC7, 0xDB, 0xFF));
        var selBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xC3, 0xFF));
        var cursorPen = new Pen(Brushes.Black, 1);

        for (int line = 0; line <= VisibleRows && first + line < TotalRows; line++)
        {
            int rowOffset = (first + line) * _bytesPerRow;
            double y = _lineHeight * (line + 1);
            dc.DrawText(Text.Format(rowOffset.ToString("X8"), Text.Mono, _fontSize, gray, dpi), new Point(AddrX, y + 1));
            var ascii = new char[_bytesPerRow];
            for (int i = 0; i < ElementsPerRow; i++)
            {
                int o = rowOffset + i * _elementSize;
                if (o + _elementSize > span.Length) break;
                var cell = new Rect(HexX + i * CellPitch - 2, y, CellChars * _charWidth + 4, _lineHeight);
                Brush? bg = null;
                if (HighlightedMap != null && o >= HighlightedMap.Address && o < HighlightedMap.EndAddress) bg = hiMapBrush;
                else if (InAnyMap(o)) bg = mapBrush;
                bool changed = false;
                if (!origSpan.IsEmpty)
                    for (int k = 0; k < _elementSize; k++)
                        if (o + k < origSpan.Length && origSpan[o + k] != span[o + k]) { changed = true; break; }
                if (changed) bg = diffBrush;
                if (o >= selStart && o < selEnd) bg = selBrush;
                if (bg != null) dc.DrawRectangle(bg, null, cell);
                if (BookmarkSet.Overlaps(Enumerable.Range(o, _elementSize)))
                {
                    var g = new StreamGeometry();
                    using (var ctx = g.Open())
                    {
                        ctx.BeginFigure(new Point(cell.Right, cell.Top), true, true);
                        ctx.LineTo(new Point(cell.Right - 7, cell.Top), false, false);
                        ctx.LineTo(new Point(cell.Right, cell.Top + 7), false, false);
                    }
                    dc.DrawGeometry(Brushes.DarkOrange, null, g);
                }
                bool isCursor = o == Cursor_;
                if (isCursor && IsKeyboardFocused) dc.DrawRectangle(null, cursorPen, cell);
                string text = isCursor && _typed.Length > 0 ? _typed.PadLeft(CellChars) : FormatElement(o);
                dc.DrawText(Text.Format(text, changed ? Text.MonoBold : Text.Mono, _fontSize, changed ? Brushes.DarkRed : Brushes.Black, dpi),
                    new Point(HexX + i * CellPitch, y + 1));
            }
            for (int i = 0; i < _bytesPerRow; i++)
            {
                int o = rowOffset + i;
                ascii[i] = o < span.Length && span[o] is >= 32 and < 127 ? (char)span[o] : (o < span.Length ? '.' : ' ');
            }
            dc.DrawText(Text.Format(new string(ascii), Text.Mono, _fontSize, Brushes.DimGray, dpi), new Point(AsciiX, y + 1));
        }
    }

    private bool InAnyMap(int o)
    {
        foreach (var m in Maps)
            if (o >= m.Address && o < m.EndAddress) return true;
        return false;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ZoomFontSize += Math.Sign(e.Delta);
        else _scroll.Value = Math.Clamp(_scroll.Value - Math.Sign(e.Delta) * 3, _scroll.Minimum, _scroll.Maximum);
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        if (HitTest(e.GetPosition(this)) is { } o)
        {
            CommitTyped();
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { if (SelectionAnchor < 0) SelectionAnchor = Cursor_; }
            else SelectionAnchor = o;
            Cursor_ = o;
            _highNibble = true;
            CaptureMouse();
            CursorMoved?.Invoke(o);
            InvalidateVisual();
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured || HitTest(e.GetPosition(this)) is not { } o) return;
        Cursor_ = o;
        CursorMoved?.Invoke(o);
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        if (SelectionAnchor == Cursor_) SelectionAnchor = -1;
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    private int? HitTest(Point p)
    {
        if (_image == null || p.Y < _lineHeight) return null;
        int line = (int)((p.Y - _lineHeight) / _lineHeight);
        int col;
        if (p.X >= AsciiX) col = (int)((p.X - AsciiX) / _charWidth) / _elementSize;
        else col = (int)((p.X - HexX + _charWidth / 2) / CellPitch);
        col = Math.Clamp(col, 0, ElementsPerRow - 1);
        int o = ((int)_scroll.Value + line) * _bytesPerRow + col * _elementSize;
        return o + _elementSize <= _image.Length ? o : null;
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        CommitTyped();
        InvalidateVisual();
    }

    private bool NibbleMode => _elementSize == 1 && !_decimal;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_image == null) return;
        int delta = e.Key switch
        {
            Key.Left => -_elementSize,
            Key.Right => _elementSize,
            Key.Up => -_bytesPerRow,
            Key.Down => _bytesPerRow,
            Key.PageUp => -_bytesPerRow * VisibleRows,
            Key.PageDown => _bytesPerRow * VisibleRows,
            Key.Home when Keyboard.Modifiers.HasFlag(ModifierKeys.Control) => -Cursor_,
            Key.End when Keyboard.Modifiers.HasFlag(ModifierKeys.Control) => _image.Length - _elementSize - Cursor_,
            _ => 0,
        };
        if (delta != 0)
        {
            CommitTyped();
            bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if (shift && SelectionAnchor < 0) SelectionAnchor = Cursor_;
            if (!shift) SelectionAnchor = -1;
            int target = Math.Clamp(Cursor_ + delta, 0, _image.Length - _elementSize);
            if (shift) { Cursor_ = target; CursorMoved?.Invoke(target); SelectionChanged?.Invoke(); InvalidateVisual(); EnsureVisible(target); }
            else GoTo(target);
            e.Handled = true;
            return;
        }
        if (ReadOnly) return;

        if (NibbleMode)
        {
            int nibble = HexDigit(e.Key);
            if (nibble < 0) return;
            byte b = _image[Cursor_];
            b = _highNibble ? (byte)((nibble << 4) | (b & 0x0F)) : (byte)((b & 0xF0) | nibble);
            _image[Cursor_] = b;
            if (_highNibble) _highNibble = false;
            else { _highNibble = true; GoTo(Math.Min(Cursor_ + 1, _image.Length - 1)); }
            Edited?.Invoke();
            e.Handled = true;
            return;
        }

        // value entry for 16/32-bit or decimal display
        switch (e.Key)
        {
            case Key.Enter:
                if (CommitTyped()) GoTo(Math.Min(Cursor_ + _elementSize, _image.Length - _elementSize));
                e.Handled = true;
                return;
            case Key.Escape:
                _typed = "";
                InvalidateVisual();
                e.Handled = true;
                return;
            case Key.Back:
                if (_typed.Length > 0) _typed = _typed[..^1];
                InvalidateVisual();
                e.Handled = true;
                return;
            case Key.OemMinus or Key.Subtract when _decimal && _signed && _typed.Length == 0:
                _typed = "-";
                InvalidateVisual();
                e.Handled = true;
                return;
        }
        int d = _decimal ? DecDigit(e.Key) : HexDigit(e.Key);
        if (d >= 0 && _typed.Length < CellChars)
        {
            _typed += _decimal ? d.ToString(CultureInfo.InvariantCulture) : d.ToString("X");
            InvalidateVisual();
            e.Handled = true;
        }
    }

    private bool CommitTyped()
    {
        if (_typed.Length == 0 || _typed == "-" || _image == null) { _typed = ""; return false; }
        double v = _decimal
            ? double.Parse(_typed, CultureInfo.InvariantCulture)
            : long.Parse(_typed, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (!_decimal && _signed)
        {
            // hex entry of a negative value: interpret as two's complement of the element size
            long full = 1L << (8 * _elementSize);
            if (v >= full / 2) v -= full;
        }
        _typed = "";
        _image.WriteRaw(Cursor_, DisplayType, _endian, v);
        Edited?.Invoke();
        return true;
    }

    private static int HexDigit(Key k) => k switch
    {
        >= Key.D0 and <= Key.D9 when !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) => k - Key.D0,
        >= Key.NumPad0 and <= Key.NumPad9 => k - Key.NumPad0,
        >= Key.A and <= Key.F when Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift => 10 + (k - Key.A),
        _ => -1,
    };

    private static int DecDigit(Key k) => k switch
    {
        >= Key.D0 and <= Key.D9 when !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) => k - Key.D0,
        >= Key.NumPad0 and <= Key.NumPad9 => k - Key.NumPad0,
        _ => -1,
    };

    private void EnsureVisible(int offset)
    {
        int row = offset / _bytesPerRow;
        if (row < _scroll.Value) _scroll.Value = row;
        else if (row >= _scroll.Value + VisibleRows) _scroll.Value = row - VisibleRows + 1;
    }
}
