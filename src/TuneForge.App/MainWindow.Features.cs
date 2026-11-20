using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using TuneForge.App.Controls;
using TuneForge.App.Dialogs;
using TuneForge.App.Licensing;
using TuneForge.Core.Binary;
using TuneForge.Core.Licensing;
using TuneForge.Core.Maps;

namespace TuneForge.App;

/// <summary>WinOLS-style view, selection, navigation, window and licence commands.</summary>
public partial class MainWindow
{
    // ---------------- keyboard ----------------

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && PaletteOverlay.Visibility == Visibility.Visible) { ClosePalette(); e.Handled = true; return; }
        if (e.Key == Key.Escape && FindBar.Visibility == Visibility.Visible && FindText.IsKeyboardFocusWithin) { CloseFind_Click(this, e); e.Handled = true; return; }
        if (Keyboard.FocusedElement is TextBox) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers == ModifierKeys.None && key is >= Key.F6 and <= Key.F10)
        {
            ActiveDoc?.SetView(key - Key.F6);
            SyncContextStrip();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.None && key == Key.F2 && SelectedMap is { } m) { EditMap(m); e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.None && key == Key.F3) { SelAgain_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
        if (key == Key.F4 && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift && _project != null)
        {
            JumpBookmark(Keyboard.Modifiers == ModifierKeys.None);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && ActiveDoc != null)
        {
            switch (key)
            {
                case Key.I: SelInterpolate_Click(this, e); e.Handled = true; break;
                case Key.M: SelSmooth_Click(this, e); e.Handled = true; break;
                case Key.R: SelCopyCmp_Click(this, e); e.Handled = true; break;
            }
        }
    }

    // ---------------- status bar ----------------

    /// <summary>WinOLS-style cursor line: address => value (comparison) -> difference (percent).</summary>
    private void UpdateCursorText()
    {
        if (_project == null || Hex.Image == null) { CursorText.Text = ""; return; }
        int o = Hex.Cursor_;
        var type = Hex.DisplayType;
        if (!Hex.Image.Contains(o, type.Size())) { CursorText.Text = ""; return; }
        double v = Hex.Image.ReadRaw(o, type, Hex.Endianness);
        string text = $"Cursor: {o:X}{(_project.BaseAddress != 0 ? $" (ECU {(uint)(_project.BaseAddress + o):X8})" : "")} => {v}";
        if (Hex.Original is { } orig && orig.Contains(o, type.Size()))
        {
            double ov = orig.ReadRaw(o, type, Hex.Endianness);
            double d = v - ov;
            text += $" ({ov}) -> {(d >= 0 ? "" : "")}{d} ({(ov == 0 ? 0 : d / Math.Abs(ov) * 100):0.00}%)";
        }
        var (s, end) = Hex.Selection;
        CursorText.ToolTip = null;
        if (end - s > type.Size())
        {
            text += $"   Sel: {end - s} bytes";
            if (Core.Binary.SelectionStats.Compute(Hex.Image, s, end, type, Hex.Endianness) is { } st)
            {
                text += $"  min {st.Min}  max {st.Max}  avg {st.Average:0.##}";
                CursorText.ToolTip = $"Selection 0x{s:X}–0x{end - 1:X}: {st.Bytes:N0} bytes, {st.Elements:N0} × {type}\n" +
                                     $"min {st.Min}  max {st.Max}  average {st.Average:0.###}\n" +
                                     $"Sum8 (32-bit) 0x{st.Sum8:X8}\n" +
                                     $"Sum16 (32-bit, {(Hex.Endianness == Core.Binary.Endianness.Big ? "HiLo" : "LoHi")}) 0x{st.Sum16:X8}\n" +
                                     $"CRC-32 0x{st.Crc32:X8}";
            }
        }
        text += $"   Width: {Hex.BytesPerRow}";
        if (MapAt(o) is { Length: > 0 } m) text += $"   {m}";
        CursorText.Text = text;
    }

    // ---------------- display options (second toolbar) ----------------

    private void DisplayOptions_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || Hex == null) return;
        int size = ElemBox.SelectedIndex switch { 1 => 2, 2 => 4, _ => 1 };
        var endian = EndianBox.SelectedIndex == 1 ? Endianness.Little : Endianness.Big;
        Hex.ElementSize = size;
        Hex.Endianness = endian;
        Hex.Decimal = RadixBox.SelectedIndex == 1;
        Hex.Signed = SignedBox.IsChecked == true;
        Hex.BytesPerRow = WidthBox.SelectedIndex switch { 0 => 8, 2 => 24, 3 => 32, _ => 16 };
        Graph.ElementSize = size == 1 ? 1 : size;
        Graph.Endianness = endian;
        Graph.Signed = Hex.Signed;
        Graph.InvalidateVisual();
        UpdateCursorText();
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Hex.ZoomFontSize += 1;
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Hex.ZoomFontSize -= 1;

    // ---------------- views ----------------

    private void ViewMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string t } && int.TryParse(t, out int mode))
        {
            if (ActiveDoc is { } d) d.SetView(mode);
            else StatusText.Text = "Open a map first.";
        }
    }

    private void DisplayMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string t } || !int.TryParse(t, out int mode)) return;
        if (ActiveDoc is not { } d) { StatusText.Text = "Open a map first."; return; }
        if (mode != 0 && d.Table.Comparison == null) { StatusText.Text = "Select a comparison version (toolbar \"vs\") that differs from the current version."; return; }
        d.SetDisplay((TableDisplay)mode);
    }

    private void SetHexLayout(int mode)
    {
        Docs.SelectedItem = HexTab;
        HexTextBtn.IsChecked = mode == 0;
        HexGraphBtn.IsChecked = mode == 1;
        HexSplitBtn.IsChecked = mode == 2;
        HexTextRow.Height = mode == 1 ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        HexSplitRow.Height = mode == 2 ? new GridLength(5) : new GridLength(0);
        HexGraphRow.Height = mode == 0 ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        if (mode != 0) { Graph.ScrollTo(Hex.Cursor_); Graph.Focus(); }
        else Hex.Focus();
    }

    private void ShowHex_Click(object sender, RoutedEventArgs e) => SetHexLayout(0);
    private void ShowGraph_Click(object sender, RoutedEventArgs e) => SetHexLayout(1);
    private void ShowSplit_Click(object sender, RoutedEventArgs e) => SetHexLayout(2);
    private void ShowInfo_Click(object sender, RoutedEventArgs e) { if (_project != null) Docs.SelectedItem = InfoTab; }

    private GridLength _sidebarWidth = new(340), _changesHeight = new(170);

    private void TogglePanels_Click(object sender, RoutedEventArgs e)
    {
        if (SidebarItem.IsChecked) { if (SidebarCol.Width.Value == 0) SidebarCol.Width = _sidebarWidth; }
        else { if (SidebarCol.Width.Value > 0) _sidebarWidth = SidebarCol.Width; SidebarCol.Width = new GridLength(0); }
        if (ChangesItem.IsChecked) { if (ChangesRow.Height.Value == 0) ChangesRow.Height = _changesHeight; }
        else { if (ChangesRow.Height.Value > 0) _changesHeight = ChangesRow.Height; ChangesRow.Height = new GridLength(0); }
    }

    // ---------------- selection menu ----------------

    private MapDocument? EditableDoc()
    {
        if (ActiveDoc is not { } d) { StatusText.Text = "Open a map and select cells first."; return null; }
        if (CurrentIsOriginal) { StatusText.Text = "The original is read only. Select or create another version."; return null; }
        return d;
    }

    private CellOperation? _lastOp;
    private double _lastOpValue;

    private void AskAndApply(CellOperation op, string title, string label, string def)
    {
        if (EditableDoc() is not { } d) return;
        var s = InputWindow.Ask(this, title, label, def);
        if (s == null) return;
        if (!FormWindow.TryParseDouble(s, out double v)) { StatusText.Text = $"'{s}' is not a number."; return; }
        d.Table.ApplyOperation(op, v);
        _lastOp = op;
        _lastOpValue = v;
        d.Table.Focus();
        StatusText.Text = $"{op} {Controls.Text.Number(v)} applied. F3 repeats it.";
    }

    /// <summary>Repeats the last cell operation on the current selection "as many times as you can press F3".</summary>
    private void SelAgain_Click(object sender, RoutedEventArgs e)
    {
        if (_lastOp is not { } op) { StatusText.Text = "Nothing to repeat yet: set, add, change by percent or multiply first."; return; }
        if (EditableDoc() is not { } d) return;
        d.Table.ApplyOperation(op, _lastOpValue);
        d.Table.Focus();
        StatusText.Text = $"Repeated {op} {Controls.Text.Number(_lastOpValue)}.";
    }

    private void SelSet_Click(object sender, RoutedEventArgs e) =>
        AskAndApply(CellOperation.Set, "Set value", "New value", ActiveDoc?.Table.CursorValue is { } v ? Controls.Text.Number(v) : "0");
    private void SelAdd_Click(object sender, RoutedEventArgs e) => AskAndApply(CellOperation.Add, "Add value", "Add (negative to subtract)", "1");
    private void SelPercent_Click(object sender, RoutedEventArgs e) => AskAndApply(CellOperation.Percent, "Change by percent", "Percent (e.g. 5 or -3)", "5");
    private void SelMultiply_Click(object sender, RoutedEventArgs e) => AskAndApply(CellOperation.Multiply, "Multiply", "Factor", "1.05");

    private void SelInterpolate_Click(object sender, RoutedEventArgs e)
    {
        if (EditableDoc() is not { } d || d.Table.Accessor is not { } acc) return;
        var r = d.Table.SelectionRect;
        if (r.Row0 == r.Row1 && r.Col0 == r.Col1) { StatusText.Text = "Select at least two cells to interpolate between."; return; }
        MapTools.Interpolate(acc, r);
        OnEdited();
        StatusText.Text = $"Interpolated {(r.Row1 - r.Row0 + 1) * (r.Col1 - r.Col0 + 1)} cells.";
    }

    private void SelSmooth_Click(object sender, RoutedEventArgs e)
    {
        if (EditableDoc() is not { } d || d.Table.Accessor is not { } acc) return;
        MapTools.Smooth(acc, d.Table.SelectedCells().ToList());
        OnEdited();
        StatusText.Text = "Smoothed selection.";
    }

    private void SelFill_Click(object sender, RoutedEventArgs e)
    {
        if (EditableDoc() is not { } d || d.Table.CursorValue is not { } v) return;
        d.Table.ApplyOperation(CellOperation.Set, v);
    }

    private void SelCopyCmp_Click(object sender, RoutedEventArgs e)
    {
        if (EditableDoc() is not { } d || d.Table.Accessor is not { } acc) return;
        if (d.Table.Comparison is not { } cmp) { StatusText.Text = "Select a comparison version that differs from the current one."; return; }
        MapTools.CopyFrom(acc, cmp, d.Table.SelectedCells().ToList());
        OnEdited();
        StatusText.Text = $"Copied selection from {Comparison?.Name}.";
    }

    private void SelAll_Click(object sender, RoutedEventArgs e) => ActiveDoc?.Table.SelectAll();

    // ---------------- CSV ----------------

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDoc?.Table.Accessor is not { } acc) { StatusText.Text = "Open a map first."; return; }
        if (!Require(Feature.Export)) return;
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = string.Concat(acc.Map.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".csv" };
        if (dlg.ShowDialog(this) != true) return;
        File.WriteAllText(dlg.FileName, MapTools.ToCsv(acc));
        StatusText.Text = $"Exported {acc.Map.Name} to {Path.GetFileName(dlg.FileName)}.";
    }

    private void ImportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (EditableDoc() is not { } d || d.Table.Accessor is not { } acc) return;
        var dlg = new OpenFileDialog { Filter = "CSV (*.csv;*.txt)|*.csv;*.txt|All files (*.*)|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            int n = MapTools.FromCsv(acc, File.ReadAllText(dlg.FileName));
            OnEdited();
            StatusText.Text = $"Imported {n} values into {acc.Map.Name}.";
        }
        catch (Exception ex) when (ex is FormatException or IOException)
        {
            MessageBox.Show(this, ex.Message, "Import CSV", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------- navigation ----------------

    private void StepMap(int dir)
    {
        if (_project == null || _project.Maps.Count == 0) return;
        var ordered = _project.Maps.OrderBy(m => m.Address).ToList();
        int i = SelectedMap is { } cur ? ordered.IndexOf(cur) : -1;
        int next = i < 0 ? 0 : (i + dir + ordered.Count) % ordered.Count;
        OpenMap(ordered[next]);
    }

    private void PrevMap_Click(object sender, RoutedEventArgs e) => StepMap(-1);
    private void NextMap_Click(object sender, RoutedEventArgs e) => StepMap(1);

    private void NextChange_Click(object sender, RoutedEventArgs e)
    {
        if (ChangesList.ItemsSource is not IList<ChangeRow> rows || rows.Count == 0) { StatusText.Text = "No changes against the comparison version."; return; }
        int i = ChangesList.SelectedIndex;
        ChangesList.SelectedIndex = (i + 1) % rows.Count;
        ChangesList.ScrollIntoView(ChangesList.SelectedItem);
        var row = rows[ChangesList.SelectedIndex];
        if (row.Map != null) OpenMap(row.Map);
        else { SetHexLayout(0); Hex.GoTo(row.Offset, row.Length); }
    }

    // ---------------- window menu ----------------

    private void WindowMenu_Opened(object sender, RoutedEventArgs e)
    {
        WindowMenu.Items.Clear();
        void Add(string header, Action a, string gesture = "", bool check = false)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture, IsChecked = check };
            mi.Click += (_, _) => a();
            WindowMenu.Items.Add(mi);
        }
        Add("_Close map window", () => CloseTab_Click(this, new()), "Ctrl+W");
        Add("Close _all map windows", () => CloseAllTabs_Click(this, new()));
        WindowMenu.Items.Add(new Separator());
        if (_project != null)
        {
            Add("Hexdump", () => SetHexLayout(0), "", Docs.SelectedItem == HexTab);
            Add("Project details", () => Docs.SelectedItem = InfoTab, "", Docs.SelectedItem == InfoTab);
        }
        int n = 1;
        foreach (var tab in _openMaps.Values)
        {
            var t = tab;
            Add($"_{n++} {((MapDefinition)t.Tag).Name}", () => Docs.SelectedItem = t, "", Docs.SelectedItem == t);
        }
    }

    private void CloseAllTabs_Click(object sender, RoutedEventArgs e)
    {
        foreach (var tab in _openMaps.Values.ToList()) CloseMapTab(tab);
    }

    private void CloseProject_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || !ConfirmDiscard()) return;
        CloseAllTabs_Click(sender, e);
        _project = null;
        _path = null;
        _dirty = false;
        _histories.Clear();
        _defs = null;
        _mapRows.Clear();
        VersionBox.ItemsSource = CompareBox.ItemsSource = null;
        Hex.Image = null;
        Graph.Image = null;
        ChangesList.ItemsSource = null;
        VersionList.ItemsSource = null;
        LibMatches.ItemsSource = null;
        RefreshBookmarks();
        DeleteAutosave();
        UpdateUi();
        UpdateChecksumBadge();
        CursorText.Text = "";
        StatusText.Text = "Project closed.";
    }

    // ---------------- licence ----------------

    /// <summary>Checks the licence for a feature; explains and offers the licence dialog when it is not allowed.</summary>
    private bool Require(Feature f)
    {
        if (_license.Allows(f)) return true;
        string why = _license.State == LicenseState.TrialExpired
            ? "The trial has ended, so TuneForge now works as a viewer."
            : $"This needs the Pro edition (your licence: {_license.License?.Edition}).";
        string what = f switch
        {
            Feature.Save => "Saving projects",
            Feature.Export => "Exporting files",
            Feature.Library => "The tuning library",
            Feature.MapFinder => "The automatic map finder",
            _ => f.ToString(),
        };
        if (MessageBox.Show(this, $"{what} is not available. {why}\n\nOpen the licence window?", "Licence", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            License_Click(this, new RoutedEventArgs());
        return _license.Allows(f);
    }

    private void License_Click(object sender, RoutedEventArgs e)
    {
        new LicenseWindow(_license) { Owner = this }.ShowDialog();
        UpdateTitle();
    }

    private void LicenseText_Click(object sender, MouseButtonEventArgs e) => License_Click(sender, e);
}
