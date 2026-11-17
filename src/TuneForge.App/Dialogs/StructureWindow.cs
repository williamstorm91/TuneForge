using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.App.Dialogs;

/// <summary>
/// Insert or remove bytes, which shifts every address after them. WinOLS calls this "Insert/Delete window"; here it makes
/// a new version instead of rewriting the current one, so the file you had before is still there if the change was wrong.
/// The dialog says up front how many definitions move, disappear or are cut in half.
/// </summary>
public sealed class StructureWindow : FormWindow
{
    private readonly TextBox _offset, _length, _fill;
    private readonly ComboBox _mode;
    private readonly TextBlock _preview = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly BinaryImage _image;
    private readonly IReadOnlyList<MapDefinition> _maps;

    public StructureWindow(BinaryImage image, IReadOnlyList<MapDefinition> maps) : base("Insert or delete bytes", 520)
    {
        _image = image;
        _maps = maps;

        _mode = Add("Operation", new ComboBox
        {
            ItemsSource = new[] { "Insert bytes", "Delete bytes" },
            SelectedItem = "Insert bytes",
        });
        _offset = Field("Offset", "0x10000");
        _length = Field("Length (bytes)", "16");
        _fill = Field("Fill byte (insert)", "0xFF");

        Add("Preview", _preview);
        foreach (var box in new[] { _offset, _length, _fill }) box.TextChanged += (_, _) => UpdatePreview();
        _mode.SelectionChanged += (_, _) => UpdatePreview();
        UpdatePreview();
    }

    /// <summary>Offset of the change, its signed length (positive inserts, negative deletes) and the fill byte.</summary>
    public int Offset { get; private set; }
    public int SignedLength { get; private set; }
    public byte Fill { get; private set; }

    private bool TryParse(out int offset, out int length, out byte fill)
    {
        offset = length = 0;
        fill = 0xFF;
        try
        {
            offset = (int)ParseNumber(_offset.Text);
            int raw = (int)ParseNumber(_length.Text);
            if (raw <= 0) return false;
            length = _mode.SelectedIndex == 0 ? raw : -raw;
            fill = (byte)ParseNumber(_fill.Text);
            if (offset < 0 || offset > _image.Length) return false;
            if (length < 0 && offset - length > _image.Length) return false;
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            return false;
        }
    }

    private void UpdatePreview()
    {
        if (!TryParse(out int at, out int length, out _))
        {
            _preview.Text = "Enter an offset inside the image and a length of at least 1.";
            return;
        }
        int moved = 0, removed = 0, broken = 0, unchanged = 0;
        foreach (var map in _maps)
        {
            var shift = ImageStructure.Shift(map.Address, map.EndAddress, at, length);
            switch (shift.Outcome)
            {
                case ShiftOutcome.Moved: moved++; break;
                case ShiftOutcome.Removed: removed++; break;
                case ShiftOutcome.Broken: broken++; break;
                default: unchanged++; break;
            }
        }
        string what = length > 0 ? $"Insert {length} byte(s) at 0x{at:X}" : $"Delete {-length} byte(s) at 0x{at:X}";
        _preview.Text = $"{what}: the image becomes {_image.Length + length:N0} bytes." + Environment.NewLine +
                        $"{moved} definition(s) move, {unchanged} stay, {removed} disappear, {broken} would be cut in half." +
                        (broken > 0 ? Environment.NewLine + "Broken definitions are reported, not silently relocated." : "") +
                        Environment.NewLine + "Checksums have to be corrected afterwards.";
    }

    protected override string? Validate()
    {
        if (!TryParse(out int at, out int length, out byte fill))
            return "Enter an offset inside the image, a length of at least 1, and a fill byte of 0…255.";
        Offset = at;
        SignedLength = length;
        Fill = fill;
        return null;
    }

    private static double ParseNumber(string text)
    {
        string s = text.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.Parse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
