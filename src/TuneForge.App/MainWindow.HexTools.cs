using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Input;
using TuneForge.App.Dialogs;

namespace TuneForge.App;

/// <summary>Byte-level tools for the hexdump selection (copy/paste as hex, fill, take from comparison).</summary>
public partial class MainWindow
{
    private void HexKeyDown(KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (ctrl && e.Key == Key.C) { HexCopy_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (ctrl && e.Key == Key.V) { HexPaste_Click(this, new RoutedEventArgs()); e.Handled = true; }
    }

    private bool HexWritable()
    {
        if (_project == null || Current == null) return false;
        if (CurrentIsOriginal) { StatusText.Text = "The original is read only. Select a version to edit."; return false; }
        return true;
    }

    private void HexCopy_Click(object sender, RoutedEventArgs e)
    {
        if (Hex.Image == null) return;
        var (s, end) = Hex.Selection;
        if (end - s > 1 << 20) { StatusText.Text = "Select at most 1 MB to copy."; return; }
        var sb = new StringBuilder();
        var span = Hex.Image.Span;
        for (int i = s; i < end; i++) sb.Append(span[i].ToString("X2")).Append(i + 1 < end ? " " : "");
        Clipboard.SetText(sb.ToString());
        StatusText.Text = $"Copied {end - s:N0} bytes from 0x{s:X} as hex.";
    }

    /// <summary>Overwrites bytes at the cursor with hex text from the clipboard ("A1 B2 C3", "A1B2C3", "0xA1,0xB2" …).</summary>
    private void HexPaste_Click(object sender, RoutedEventArgs e)
    {
        if (!HexWritable() || !Clipboard.ContainsText()) return;
        var bytes = ParseHexBytes(Clipboard.GetText());
        if (bytes == null) { StatusText.Text = "The clipboard does not hold hex bytes."; return; }
        int at = Hex.Cursor_;
        if (at + bytes.Length > Current!.Image.Length) { StatusText.Text = $"{bytes.Length} bytes do not fit at 0x{at:X}."; return; }
        using (History?.Begin($"Paste {bytes.Length} bytes at 0x{at:X}")) Current.Image.WriteBytes(at, bytes);
        OnEdited();
        Hex.GoTo(at, bytes.Length);
        StatusText.Text = $"Pasted {bytes.Length:N0} bytes at 0x{at:X}.";
    }

    private void HexFill_Click(object sender, RoutedEventArgs e)
    {
        if (!HexWritable()) return;
        var (s, end) = Hex.Selection;
        if (end - s < 1) { StatusText.Text = "Select bytes in the hexdump first."; return; }
        var text = InputWindow.Ask(this, "Fill selection", $"Byte pattern for 0x{s:X}–0x{end - 1:X} (e.g. FF or 00 01)", "FF");
        if (text == null) return;
        var pattern = ParseHexBytes(text);
        if (pattern == null || pattern.Length == 0) { StatusText.Text = "Enter hex bytes, e.g. FF."; return; }
        var fill = new byte[end - s];
        for (int i = 0; i < fill.Length; i++) fill[i] = pattern[i % pattern.Length];
        using (History?.Begin($"Fill 0x{s:X}–0x{end - 1:X}")) Current!.Image.WriteBytes(s, fill);
        OnEdited();
        StatusText.Text = $"Filled {fill.Length:N0} bytes.";
    }

    /// <summary>Sets the selected bytes back to the comparison version (usually the original).</summary>
    private void HexFromComparison_Click(object sender, RoutedEventArgs e)
    {
        if (!HexWritable()) return;
        if (Comparison == null || Comparison == Current) { StatusText.Text = "Choose a comparison version (toolbar \"vs\") that differs from the current one."; return; }
        var (s, end) = Hex.Selection;
        if (end - s < 1) { StatusText.Text = "Select bytes in the hexdump first."; return; }
        if (!Comparison.Image.Contains(s, end - s)) { StatusText.Text = "The comparison version is shorter than the selection."; return; }
        using (History?.Begin($"Bytes 0x{s:X}–0x{end - 1:X} from {Comparison.Name}"))
            Current!.Image.WriteBytes(s, Comparison.Image.Span.Slice(s, end - s));
        OnEdited();
        StatusText.Text = $"{end - s:N0} bytes taken from {Comparison.Name}.";
    }

    internal static byte[]? ParseHexBytes(string text)
    {
        var cleaned = new StringBuilder();
        foreach (var token in text.Split([' ', ',', ';', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var t = token.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? token[2..] : token.TrimStart('$');
            if (t.Length % 2 == 1) t = "0" + t;
            cleaned.Append(t);
        }
        var s = cleaned.ToString();
        if (s.Length == 0 || s.Length % 2 != 0) return null;
        var b = new byte[s.Length / 2];
        for (int i = 0; i < b.Length; i++)
            if (!byte.TryParse(s.AsSpan(2 * i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b[i])) return null;
        return b;
    }
}
