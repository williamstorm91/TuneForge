using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;

namespace TuneForge.App.Dialogs;

/// <summary>Lists the project's checksum blocks with live status; add, edit, remove, verify and fix.</summary>
public sealed class ChecksumWindow : Window
{
    private readonly List<ChecksumBlock> _blocks;
    private readonly BinaryImage _image;
    private readonly ObservableCollection<Row> _rows = [];
    private readonly ListView _list = new();

    public bool Changed { get; private set; }

    public sealed record Row(ChecksumBlock Block, string Name, string Algorithm, string Ranges, string Store, string Stored, string Calculated, string Status, Brush StatusBrush);

    private readonly BinaryImage? _original;
    private readonly ChecksumPresetStore? _presets;

    public ChecksumWindow(List<ChecksumBlock> blocks, BinaryImage image, BinaryImage? original = null, ChecksumPresetStore? presets = null)
    {
        _blocks = blocks;
        _image = image;
        _original = original;
        _presets = presets;
        Title = "Checksums";
        Width = 940;
        Height = 560;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Canvas");

        var view = new GridView();
        foreach (var (h, p, w) in new[] { ("Name", "Name", 140), ("Algorithm", "Algorithm", 110), ("Ranges", "Ranges", 220), ("Stored at", "Store", 90), ("Stored", "Stored", 90), ("Calculated", "Calculated", 90) })
            view.Columns.Add(new GridViewColumn { Header = h, Width = w, DisplayMemberBinding = new System.Windows.Data.Binding(p) });
        var statusFactory = new FrameworkElementFactory(typeof(TextBlock));
        statusFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Status"));
        statusFactory.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("StatusBrush"));
        statusFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        view.Columns.Add(new GridViewColumn { Header = "Status", Width = 80, CellTemplate = new DataTemplate { VisualTree = statusFactory } });
        _list.View = view;
        _list.ItemsSource = _rows;
        _list.MouseDoubleClick += (_, _) => Edit();

        // ---- 1. what the file's own reader says: the answer most reads need ----
        var banner = Card(new Thickness(16, 16, 16, 0));
        var bannerDock = new DockPanel();
        var check = new Button { Style = (Style)Application.Current.Resources["PrimaryButton"], Padding = new Thickness(16, 7, 16, 7), VerticalAlignment = VerticalAlignment.Center,
            Content = IconText("", "Check && correct this file…"),
            ToolTip = "Read whatever checksum layout this file declares - EDC16, EDC15P, MED17/EDC17, ME7 or a generic table - and correct it" };
        check.Click += (_, _) => CheckFile();
        DockPanel.SetDock(check, Dock.Right);
        bannerDock.Children.Add(check);
        _bannerPill.Child = _bannerPillText;
        _bannerPill.CornerRadius = new CornerRadius(10);
        _bannerPill.Padding = new Thickness(10, 2, 10, 2);
        _bannerPill.HorizontalAlignment = HorizontalAlignment.Left;
        _bannerPill.Margin = new Thickness(0, 0, 0, 6);
        _bannerPillText.FontWeight = FontWeights.SemiBold;
        _bannerPillText.FontSize = 12;
        _bannerTitle.FontSize = 17;
        _bannerTitle.FontWeight = FontWeights.SemiBold;
        _bannerTitle.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        _bannerSub.TextWrapping = TextWrapping.Wrap;
        _bannerSub.Margin = new Thickness(0, 4, 16, 0);
        _bannerSub.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var bannerText = new StackPanel();
        bannerText.Children.Add(_bannerPill);
        bannerText.Children.Add(_bannerTitle);
        bannerText.Children.Add(_bannerSub);
        bannerDock.Children.Add(bannerText);
        banner.Child = bannerDock;

        // ---- 2. the project's own blocks, for an ECU no reader knows ----
        var blocksCard = Card(new Thickness(16, 12, 16, 0));
        blocksCard.Padding = new Thickness(0);
        var blocksDock = new DockPanel();
        var head = new DockPanel { Margin = new Thickness(16, 10, 10, 8) };
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(tools, Dock.Right);
        Button T(string glyph, string text, string tip, Action a)
        {
            var b = new Button { Style = (Style)Application.Current.Resources["ToolButton"], Content = IconText(glyph, text), ToolTip = tip };
            b.Click += (_, _) => a();
            tools.Children.Add(b);
            return b;
        }
        T("", "Add", "Add a checksum block", Add);
        T("", "Edit", "Edit the selected block (or double-click it)", Edit);
        T("", "Remove", "Remove the selected block", Remove);
        tools.Children.Add(new System.Windows.Shapes.Rectangle { Width = 1, Margin = new Thickness(6, 4, 6, 4), Fill = (Brush)Application.Current.Resources["Line"] });
        T("", "Correct all", "Correct every block in list order", Fix);
        var more = new Button { Style = (Style)Application.Current.Resources["ToolButton"], Content = IconText("", "Layouts & presets"), ToolTip = "Read, import, save and reuse checksum layouts" };
        var menu = new ContextMenu();
        void M(string text, string tip, Action a)
        {
            var mi = new MenuItem { Header = text, ToolTip = tip };
            mi.Click += (_, _) => a();
            menu.Items.Add(mi);
        }
        M("Read from ROM (Bosch ME7)…", "Build the layout from the checksum tables inside a Bosch ME7 ROM", ReadFromRom);
        M("Import layout (.tfchk, ME7Sum .ini)…", "Load a TuneForge layout or an ME7Sum .ini for this ECU", ImportLayout);
        M("Save layout…", "Write these blocks as a reusable .tfchk layout", SaveLayout);
        menu.Items.Add(new Separator());
        M("Apply preset…", "Use a checksum preset saved earlier", ApplyPreset);
        M("Save as preset…", "Keep these blocks as a preset for other projects", SavePreset);
        more.Click += (_, _) => { menu.PlacementTarget = more; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true; };
        tools.Children.Add(more);
        head.Children.Add(tools);
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock { Text = "PROJECT CHECKSUM BLOCKS", Style = (Style)Application.Current.Resources["PanelHeader"], Margin = new Thickness(0) });
        _blocksSummary.Margin = new Thickness(0, 2, 0, 0);
        _blocksSummary.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        title.Children.Add(_blocksSummary);
        head.Children.Add(title);
        DockPanel.SetDock(head, Dock.Top);
        blocksDock.Children.Add(head);
        var line = new Border { Height = 1 };
        line.SetResourceReference(Border.BackgroundProperty, "Line");
        DockPanel.SetDock(line, Dock.Top);
        blocksDock.Children.Add(line);
        var listHost = new Grid();
        _empty.Text = "No blocks of its own. Most reads do not need any: \"Check & correct this file\" uses the reader for its ECU. " +
                      "Add blocks only for an ECU no reader knows, or load a layout from Layouts & presets.";
        _empty.Style = (Style)Application.Current.Resources["EmptyState"];
        _empty.MaxWidth = 460;
        Panel.SetZIndex(_empty, 1);
        listHost.Children.Add(_list);
        listHost.Children.Add(_empty);
        blocksDock.Children.Add(listHost);
        blocksCard.Child = blocksDock;

        // ---- 3. footer ----
        var footer = new DockPanel { Margin = new Thickness(16, 10, 16, 14) };
        var close = new Button { Content = "Close", Padding = new Thickness(18, 5, 18, 5), IsCancel = true };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        var note = new TextBlock
        {
            Text = "Blocks are corrected in list order, so a checksum covering another checksum's stored value must come after it.",
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 16, 0),
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
        footer.Children.Add(note);

        var dock = new DockPanel();
        DockPanel.SetDock(banner, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(banner);
        dock.Children.Add(footer);
        dock.Children.Add(blocksCard);
        Content = dock;
        Reload();
    }

    private readonly Border _bannerPill = new();
    private readonly TextBlock _bannerPillText = new();
    private readonly TextBlock _bannerTitle = new();
    private readonly TextBlock _bannerSub = new();
    private readonly TextBlock _blocksSummary = new();
    private readonly TextBlock _empty = new();

    private static Border Card(Thickness margin)
    {
        var b = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(18, 14, 18, 14), Margin = margin };
        b.SetResourceReference(Border.BackgroundProperty, "Chrome");
        b.SetResourceReference(Border.BorderBrushProperty, "Line");
        return b;
    }

    private static StackPanel IconText(string glyph, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.Resources["Icons"], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
        sp.Children.Add(new TextBlock { Text = text.Replace("&&", "&"), VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    /// <summary>The banner: what the reader that recognises this version says, read fresh after every change.</summary>
    private void UpdateBanner()
    {
        var v = ChecksumAuto.Inspect(_image, _original);
        BadgeKind kind;
        if (!v.HasReader)
        {
            kind = BadgeKind.Warning;
            _bannerPillText.Text = "no reader";
            _bannerTitle.Text = "No checksum reader recognises this file";
            _bannerSub.Text = _blocks.Count > 0
                ? "The project's own blocks below are what save and export correct."
                : "Tried EDC16, MED17/EDC17, EDC15P, ME7 and the generic detector. Define blocks below, or load a layout, for this ECU.";
        }
        else if (v.Invalid == 0)
        {
            kind = BadgeKind.Good;
            _bannerPillText.Text = "verified";
            _bannerTitle.Text = $"{v.Name} · {v.Structures} {v.Unit}, all hold";
            _bannerSub.Text = "Nothing to correct. Save and export keep it that way when the file changes.";
        }
        else
        {
            kind = BadgeKind.Bad;
            _bannerPillText.Text = $"{v.Invalid} wrong";
            _bannerTitle.Text = $"{v.Name} · {v.Invalid} of {v.Structures} {v.Unit} do not hold";
            _bannerSub.Text = "Check & correct writes the right values (one undo step in the main window).";
        }
        (_bannerPill.Background, _bannerPillText.Foreground) = Theme.Badge(kind);
    }

    private void ReplaceOrAdd(List<ChecksumBlock> blocks, string what)
    {
        if (_blocks.Count > 0)
        {
            var r = MessageBox.Show(this, $"{what}\n\nReplace the existing {_blocks.Count} block(s)?  (No = add to them)", Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return;
            if (r == MessageBoxResult.Yes) _blocks.Clear();
        }
        else if (MessageBox.Show(this, what + "\n\nUse them for this project?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _blocks.AddRange(blocks);
        Changed = true;
        Reload();
    }

    private void Detect()
    {
        if (_original == null) return;
        List<DetectedChecksum> found;
        System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        try { found = ChecksumDetector.Detect(_original); }
        finally { System.Windows.Input.Mouse.OverrideCursor = null; }
        if (found.Count == 0)
        {
            // Before saying "nothing found", check whether the file carries ME7 tables whose values no longer match: that
            // is not an unknown algorithm, it is an edited file, and the user can do something about it.
            try
            {
                var scanned = ChecksumLayout.FromMe7Rom(_original.Span, 0x00800000, "ME7");
                var results = scanned.Verify(_original);
                int stale = results.Count(r => !r.IsValid);
                MessageBox.Show(this,
                    $"This original carries {results.Count} ME7 checksum block(s) in its own tables, but {stale} of them " +
                    "do not reproduce the file, so its data has been edited since they were written.\n\n" +
                    "Use \"Read from ROM…\" to load them anyway - \"Correct all\" then repairs the file.",
                    Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            catch (Exception ex) when (ex is FormatException or System.IO.InvalidDataException)
            {
                // no tables either: fall through to the generic message
            }
            MessageBox.Show(this, "No checksums of a known layout were found in the original.\n\nThe ECU may use an algorithm the detector doesn't know (or a signature). Define blocks by hand, or apply a preset.", Title);
            return;
        }
        string list = string.Join("\n", found.Take(20).Select(f =>
            $"• {f.Block.AlgorithmName} over {string.Join(", ", f.Block.Ranges.Select(r => $"{r.Start:X}-{r.End - 1:X}"))} → stored at 0x{f.Block.StoreAddress:X}" +
            (f.Block.ComplementAddress is { } c ? $" (+inverse at 0x{c:X})" : "") + (f.Confidence == DetectionConfidence.Medium ? "   [16-bit — verify]" : "")));
        ReplaceOrAdd(found.Select(f => f.Block).ToList(), $"Found {found.Count} checksum(s), each verified against the original:\n\n{list}");
    }

    /// <summary>
    /// Builds the layout from the checksum tables inside a Bosch ME7 ROM: the multipoint descriptor table and the main
    /// checksum's range table. No .ini is needed, and because the tables are found by structure rather than by their
    /// stored values this also works on a ROM whose map data has already been edited.
    /// </summary>
    private void ReadFromRom()
    {
        var rom = _original ?? _image;
        ChecksumLayout layout;
        try
        {
            uint baseAddress = 0x00800000;
            layout = ChecksumLayout.FromMe7Rom(rom.Span, baseAddress, "ME7 (read from the ROM)", out var found);

            if (found.MultipointBlocks == 0 && found.MainStore < 0)
            {
                MessageBox.Show(this, "No ME7 checksum tables were found in this original.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
        }
        catch (Exception ex) when (ex is FormatException or System.IO.InvalidDataException)
        {
            MessageBox.Show(this, $"Could not read a checksum layout from this original:\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var results = layout.Verify(rom);
        int ok = results.Count(r => r.IsValid), bad = results.Count - ok;
        var details = string.Join("\n", results.Take(12).Select(r =>
            $"{(r.IsValid ? "OK  " : "FAIL")} {r.Block.Name}  stored 0x{r.Stored:X} computed 0x{r.Calculated:X}"));
        ReplaceOrAdd(layout.Blocks,
            $"From the ROM's own tables: {results.Count} block(s), {ok} correct on this original" +
            (bad > 0 ? $", {bad} wrong — this ROM's checksums are out of date (\"Correct all\" repairs them)" : "") + ":\n" + details);
    }

    /// <summary>
    /// Loads a checksum layout: a TuneForge .tfchk file, or an ME7Sum .ini whose ranges are read from the original.
    /// Only blocks that reproduce the original are offered, so a layout for another software version is caught here.
    /// </summary>
    private void ImportLayout()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Checksum layout (*.tfchk;*.ini)|*.tfchk;*.ini|TuneForge layout (*.tfchk)|*.tfchk|ME7Sum configuration (*.ini)|*.ini",
        };
        if (dlg.ShowDialog(this) != true) return;
        var rom = _original ?? _image;
        ChecksumLayout layout;
        try
        {
            layout = dlg.FileName.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)
                ? ChecksumLayout.FromMe7SumIni(dlg.FileName, rom.Span, System.IO.Path.GetFileNameWithoutExtension(dlg.FileName))
                : ChecksumLayout.Load(dlg.FileName);
        }
        catch (Exception ex) when (ex is System.IO.IOException or FormatException or System.IO.InvalidDataException)
        {
            MessageBox.Show(this, $"Could not read {System.IO.Path.GetFileName(dlg.FileName)}\n{ex.Message}",
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (!layout.Fits(_image))
        {
            MessageBox.Show(this, $"'{layout.Name}' is for {layout.ImageSize:N0}-byte files; this one is {_image.Length:N0} bytes:\n\nThe blocks are probably for another ECU.",
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var results = layout.Verify(rom);
        int ok = results.Count(r => r.IsValid), bad = results.Count - ok;
        var details = string.Join("\n", results.Take(12).Select(r =>
            $"{(r.IsValid ? "OK  " : "FAIL")} {r.Block.Name}  {r.Block.AlgorithmName}  stored 0x{r.Stored:X} computed 0x{r.Calculated:X}"));
        foreach (var w in layout.Warnings) details += "\n" + w;
        ReplaceOrAdd(layout.Blocks,
            $"'{layout.Name}' ({layout.Family}): {results.Count} block(s), {ok} correct on this original" +
            (bad > 0 ? $", {bad} wrong — it may be for another software version" : "") + ":\n" + details);
    }

    private void SaveLayout()
    {
        if (_blocks.Count == 0) { MessageBox.Show(this, "Define, detect or import checksum blocks first.", Title); return; }
        var name = InputWindow.Ask(this, "Save checksum layout", "Name (ECU and software version)", "My ECU");
        if (string.IsNullOrWhiteSpace(name)) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "TuneForge layout (*.tfchk)|*.tfchk",
            FileName = name.Replace(' ', '-') + ".tfchk",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            new ChecksumLayout
            {
                Name = name,
                Source = "TuneForge project",
                ImageSize = _image.Length,
                Blocks = [.. _blocks.Select(b => b.Clone())],
            }.Save(dlg.FileName);
            MessageBox.Show(this, $"Saved {_blocks.Count} block(s) to {dlg.FileName}.", Title);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not write the layout\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ApplyPreset()
    {
        if (_presets == null || _original == null) return;
        var fits = _presets.FindFits(_original);
        if (fits.Count == 0) { MessageBox.Show(this, "There are no presets for files of this size yet. Set up the checksums once, then use \"Save as preset\".", Title); return; }
        var pick = new PresetPickerWindow(fits) { Owner = this };
        if (pick.ShowDialog() != true || pick.Selected is not { } fit) return;
        if (!fit.AllValid && MessageBox.Show(this, $"Only {fit.ValidBlocks} of {fit.TotalBlocks} blocks of '{fit.Preset.Name}' are correct on this original, so the preset probably belongs to a different software version.\n\nUse it anyway?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        ReplaceOrAdd(fit.Preset.Blocks.Select(b => b.Clone()).ToList(), $"Preset '{fit.Preset.Name}': {fit.TotalBlocks} block(s), {fit.ValidBlocks} correct on the original.");
    }

    private void SavePreset()
    {
        if (_presets == null || _blocks.Count == 0) { MessageBox.Show(this, "Define or detect checksum blocks first.", Title); return; }
        var name = InputWindow.Ask(this, "Save checksum preset", "Preset name (e.g. ECU + software)", "");
        if (string.IsNullOrWhiteSpace(name)) return;
        _presets.Add(name, _blocks, _image.Length);
        MessageBox.Show(this, $"Saved preset '{name}' ({_blocks.Count} block(s), for {_image.Length:N0}-byte files).", Title);
    }

    private void Reload()
    {
        _rows.Clear();
        foreach (var b in _blocks)
        {
            string ranges = string.Join(", ", b.Ranges.Select(r => $"{r.Start:X}-{r.End - 1:X}"));
            string fmt = "X" + b.ResultSize * 2;
            try
            {
                var res = ChecksumEngine.Verify(_image, b);
                _rows.Add(new Row(b, b.Name, b.AlgorithmName, ranges, $"0x{b.StoreAddress:X}", res.Stored.ToString(fmt), res.Calculated.ToString(fmt),
                    res.IsValid ? "OK" : "Wrong", res.IsValid ? Theme.Status(BadgeKind.Good) : Theme.Status(BadgeKind.Bad)));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or IndexOutOfRangeException)
            {
                _rows.Add(new Row(b, b.Name, b.AlgorithmName, ranges, $"0x{b.StoreAddress:X}", "", "", "Error", Theme.Status(BadgeKind.Error)));
                _list.ToolTip = ex.Message;
            }
        }
        _empty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        int wrong = _rows.Count(r => r.Status != "OK");
        _blocksSummary.Text = _rows.Count == 0 ? "None defined" : wrong == 0 ? $"{_rows.Count} block(s), all hold" : $"{_rows.Count} block(s), {wrong} wrong";
        UpdateBanner();
    }

    private void Add()
    {
        var b = new ChecksumBlock { Name = $"Checksum {_blocks.Count + 1}", Ranges = [new ByteRange(0, _image.Length)], StoreAddress = Math.Max(0, _image.Length - 4) };
        if (new ChecksumBlockWindow(b, _image.Length) { Owner = this }.ShowDialog() != true) return;
        _blocks.Add(b);
        Changed = true;
        Reload();
    }

    private void Edit()
    {
        if (_list.SelectedItem is not Row row) return;
        if (new ChecksumBlockWindow(row.Block, _image.Length) { Owner = this }.ShowDialog() != true) return;
        Changed = true;
        Reload();
    }

    private void Remove()
    {
        if (_list.SelectedItem is not Row row) return;
        _blocks.Remove(row.Block);
        Changed = true;
        Reload();
    }

    /// <summary>
    /// MED17/EDC17 checksums, which do not fit the block list above: their stored field is an adjust word inside the
    /// covered range and their CRC target is a constant the block declares, so they are read, checked and corrected by
    /// the MEDC17 scanner and fixer instead of by a <see cref="ChecksumBlock"/>.
    /// </summary>
    /// <summary>
    /// EDC16 checksums: every protected region the file declares sums to a constant (see <see cref="Edc16Scanner"/>), so a
    /// file is checked against its own tables and corrected by absorbing the difference into each region's checksum dword.
    /// </summary>
    /// <summary>
    /// EDC15P (VAG TDI v4.1): fixed regions whose last four bytes carry a 16-bit rolling sum. The layout is only adopted
    /// when at least half its regions reproduce, which is what keeps the "2002" walk - same marker, different arithmetic -
    /// from being "corrected" with the wrong sums.
    /// </summary>
    private void Edc15()
    {
        var scan = Edc15Scanner.Scan(_image.Span);
        if (scan.Regions.Count == 0)
        {
            MessageBox.Show(this,
                "No EDC15P (v4.1) checksum regions in this version." + Environment.NewLine + Environment.NewLine +
                string.Join(Environment.NewLine, scan.Notes),
                "EDC15P", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var report = new System.Text.StringBuilder();
        report.AppendLine(scan.Variant);
        foreach (var region in scan.Regions)
            report.AppendLine($"0x{region.Start:X6}-0x{region.End - 1:X6}  " +
                              (region.Empty ? "padding, skipped" : region.Valid ? "OK" : $"stored 0x{region.Stored:X8}, would be 0x{region.Calculated:X8}"));

        if (scan.AllValid)
        {
            MessageBox.Show(this, "Every EDC15P region reproduces." + Environment.NewLine + Environment.NewLine + report,
                "EDC15P", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MessageBox.Show(this,
                $"{scan.CheckableCount - scan.VerifiedCount} of {scan.CheckableCount} EDC15P region(s) do not reproduce." +
                Environment.NewLine + Environment.NewLine + report + Environment.NewLine +
                "Correct them? Each region's own checksum dword is rewritten from the region's contents.",
                "EDC15P", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        int corrected = Edc15Scanner.Fix(_image, scan.Regions);
        if (corrected > 0) Changed = true;
        Reload();
        var after = Edc15Scanner.Scan(_image.Span);
        MessageBox.Show(this, $"{corrected} region(s) corrected. " +
                              (after.AllValid ? "Every region now reproduces." : "Some still do not."),
            "EDC15P", MessageBoxButton.OK, after.AllValid ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void Edc16()
    {
        var scan = Edc16Scanner.Scan(_image.Span);
        if (scan.Regions.Count == 0)
        {
            MessageBox.Show(this,
                "No EDC16 checksum regions in this version." + Environment.NewLine + Environment.NewLine +
                "EDC16U1/U31/U34 and the calibration area of C39 announce each protected region with a signature at " +
                "region + 0x3C. Files of another EDC16 variant, and ME7/MED17 files, do not.",
                "EDC16", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var report = new System.Text.StringBuilder();
        foreach (var region in scan.Regions)
            report.AppendLine($"0x{region.Start:X6}-0x{region.End:X6}  {region.Length / 1024,6:N0} KB  " +
                              (region.Valid ? "OK" : $"sum 0x{region.Sum:X8}, would be 0x{region.Expected:X8}"));

        if (scan.AllValid)
        {
            MessageBox.Show(this, $"Every EDC16 checksum region in this version meets the invariant." +
                                  Environment.NewLine + Environment.NewLine + report,
                "EDC16", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MessageBox.Show(this,
                $"{scan.Regions.Count - scan.VerifiedCount} of {scan.Regions.Count} EDC16 region(s) are out of balance." +
                Environment.NewLine + Environment.NewLine + report + Environment.NewLine +
                "Correct them? The difference is absorbed by each region's own checksum dword, and nothing else is written.",
                "EDC16", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        int corrected = Edc16Scanner.Fix(_image, scan.Regions);
        if (corrected > 0) Changed = true;
        Reload();
        var after = Edc16Scanner.Scan(_image.Span);
        MessageBox.Show(this,
            $"{corrected} region(s) corrected. " + (after.AllValid ? "Every region now meets the invariant." : "Some still do not."),
            "EDC16", MessageBoxButton.OK, after.AllValid ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    /// <summary>
    /// One entry point instead of one button per ECU family. The engines are tried in the order that costs least and
    /// knows most, and the first one that recognises the file is the one that is reported - EDC16 regions, EDC15P v4.1
    /// regions, MED17/EDC17 block tables, an ME7 layout read out of the ROM, and finally the generic detector. A file that
    /// none of them recognises gets that answer, with the reason, rather than a family guessed from its name.
    /// </summary>
    private void CheckFile()
    {
        var report = new System.Text.StringBuilder();
        int corrected = 0;
        string engine = "";

        var edc16 = Edc16Scanner.Scan(_image.Span);
        if (edc16.Regions.Count > 0)
        {
            engine = "EDC16";
            int broken = edc16.Regions.Count(r => !r.Valid);
            report.AppendLine($"EDC16: {edc16.Regions.Count} protected region(s), {edc16.Regions.Count - broken} meet the 0x{Edc16Scanner.TargetSum:X8} invariant");
            foreach (var r in edc16.Regions)
                report.AppendLine($"   0x{r.Start:X6}-0x{r.End:X6} {(r.Valid ? "OK" : $"stored 0x{r.Stored:X8}, would be 0x{r.Expected:X8}")}");
            if (broken > 0) corrected = Edc16Scanner.Fix(_image, edc16.Regions);
        }
        else if (Edc15Scanner.Scan(_image.Span) is { Regions.Count: > 0 } edc15)
        {
            engine = "EDC15P";
            int broken = edc15.Regions.Count(r => !r.Empty && !r.Valid);
            report.AppendLine($"{edc15.Variant}: {edc15.CheckableCount} region(s), {edc15.VerifiedCount} reproduce");
            foreach (var r in edc15.Regions.Where(r => !r.Empty))
                report.AppendLine($"   0x{r.Start:X6}-0x{r.End - 1:X6} {(r.Valid ? "OK" : $"stored 0x{r.Stored:X8}, would be 0x{r.Calculated:X8}")}");
            if (broken > 0) corrected = Edc15Scanner.Fix(_image, edc15.Regions);
        }
        else if (Medc17Scanner.Scan(_image.Span) is { Blocks.Count: > 0 } medc17)
        {
            engine = "MED17/EDC17";
            int broken = medc17.CheckableCount - medc17.VerifiedCount;
            report.AppendLine($"MED17/EDC17: {medc17.Blocks.Count} block(s), {medc17.VerifiedCount}/{medc17.CheckableCount} structures hold" +
                              (medc17.ReservedCount > 0 ? $", {medc17.ReservedCount} reserved" : ""));
            foreach (var b in medc17.Blocks)
                report.AppendLine($"   0x{b.Offset:X6} {b.BlockName}{(b.Unprogrammed ? " (reserved)" : $"  {b.VerifiedCount}/{b.Structures.Count}")}");
            if (broken > 0) corrected = Medc17Fixer.Fix(_image, medc17.Blocks).StillInvalid == 0 ? broken : 0;
        }
        else if (TryMe7(out var me7Results))
        {
            engine = "ME7";
            int broken = me7Results.Count(r => !r.IsValid);
            report.AppendLine($"ME7: {me7Results.Count} block(s), {me7Results.Count - broken} verify");
            if (broken > 0)
            {
                var layout = ChecksumLayout.FromMe7Rom(_image.Span, 0x00800000, "from the ROM");
                corrected = ChecksumEngine.FixAll(_image, layout.Blocks);
            }
        }
        else
        {
            var detected = ChecksumDetector.Detect(_original ?? _image);
            if (detected.Count > 0)
            {
                engine = "generic";
                var blocks = detected.Select(d => d.Block).ToList();
                int broken = blocks.Count(b => !ChecksumEngine.Verify(_image, b).IsValid);
                report.AppendLine($"Generic: {blocks.Count} checksum block(s) found by structure, {blocks.Count - broken} hold");
                if (broken > 0) corrected = ChecksumEngine.FixAll(_image, blocks);
            }
        }

        if (engine.Length == 0)
        {
            MessageBox.Show(this,
                "No checksum layout this build can read was found in this version." + Environment.NewLine + Environment.NewLine +
                "Tried: EDC16 regions, EDC15P v4.1 regions, MED17/EDC17 block tables, an ME7 layout read from the ROM, and the " +
                "generic detector. A file whose family is not in that list is reported here instead of being guessed at.",
                "Checksums", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (corrected > 0) Changed = true;
        Reload();
        int stillBad = engine switch
        {
            "EDC16" => Edc16Scanner.Scan(_image.Span).Regions.Count(r => !r.Valid),
            "EDC15P" => Edc15Scanner.Scan(_image.Span).Regions.Count(r => !r.Empty && !r.Valid),
            "MED17/EDC17" => Medc17Scanner.Scan(_image.Span).CheckableCount - Medc17Scanner.Scan(_image.Span).VerifiedCount,
            _ => 0,
        };
        MessageBox.Show(this,
            report.ToString() + Environment.NewLine +
            (corrected > 0
                ? $"{corrected} checksum(s) corrected" + (stillBad == 0 ? "; everything this file declares now holds." : $"; {stillBad} still do not.")
                : "Everything this file declares already holds."),
            $"Checksums — {engine}", MessageBoxButton.OK, stillBad == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private bool TryMe7(out List<LayoutBlockResult> results)
    {
        try
        {
            var layout = ChecksumLayout.FromMe7Rom(_image.Span, 0x00800000, "from the ROM");
            results = layout.Verify(_image);
            return results.Count > 0;
        }
        catch (FormatException) { results = []; return false; }
    }

    private void Medc17()
    {
        var scan = Medc17Scanner.Scan(_image.Span);
        if (scan.Blocks.Count == 0)
        {
            MessageBox.Show(this,
                "No MED17/EDC17 block tables in this version." + Environment.NewLine + Environment.NewLine +
                "These are recognised by the FADECAFE/CAFEAFFE pair that every MEDC17 block carries. ME7, EDC16 and " +
                "MED9 files do not have it and use their own layouts.",
                "MED17 / EDC17", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var report = new System.Text.StringBuilder();
        foreach (var block in scan.Blocks)
        {
            report.AppendLine(block.Unprogrammed
                ? $"0x{block.Offset:X6}  {block.BlockName,-26} reserved / unprogrammed ({block.Structures.Count} structure(s))"
                : $"0x{block.Offset:X6}  {block.BlockName,-26} {block.VerifiedCount}/{block.Structures.Count} verified");
            if (!block.Unprogrammed)
                foreach (var s in block.Structures.Where(s => !s.Verified))
                    report.AppendLine($"          ! {s.Range} {s.AlgorithmName} stored 0x{s.Expected:X8} calculated 0x{s.Calculated:X8}");
        }

        int stale = scan.CheckableCount - scan.VerifiedCount;
        if (stale == 0)
        {
            MessageBox.Show(this, "Every MED17/EDC17 checksum in this version holds." + Environment.NewLine + Environment.NewLine + report,
                "MED17 / EDC17", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MessageBox.Show(this,
                $"{stale} of {scan.CheckableCount} MED17/EDC17 checksum(s) do not hold." + Environment.NewLine + Environment.NewLine +
                report + Environment.NewLine +
                "Correct them? Additive checksums are corrected first, then each block's CRC32 adjust word is solved." + Environment.NewLine +
                "The 128-byte signature some blocks carry is left alone: forging it is protection work, not a checksum.",
                "MED17 / EDC17", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        var result = Medc17Fixer.Fix(_image, scan.Blocks);
        if (result.AddCorrected + result.CrcCorrected > 0) Changed = true;
        Reload();
        MessageBox.Show(this,
            $"{result.AddCorrected} additive and {result.CrcCorrected} CRC32 checksum(s) corrected." + Environment.NewLine +
            (result.AllValid ? "Every checksum now holds." : $"{result.StillInvalid} still do not: " + Environment.NewLine + string.Join(Environment.NewLine, result.Notes)),
            "MED17 / EDC17", MessageBoxButton.OK, result.AllValid ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void Fix()
    {
        try
        {
            int n = ChecksumEngine.FixAll(_image, _blocks);
            if (n > 0) Changed = true;
            Reload();
            MessageBox.Show(this, n == 0 ? "All checksums were already correct." : $"{n} checksum(s) corrected.", Title);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}

public sealed class ChecksumBlockWindow : FormWindow
{
    private readonly ChecksumBlock _b;
    private readonly int _len;
    private readonly TextBox _name, _ranges, _store, _init;
    private readonly ComboBox _alg, _endian, _compl;

    public ChecksumBlockWindow(ChecksumBlock b, int imageLength) : base("Checksum block", 460)
    {
        _b = b;
        _len = imageLength;
        _name = Field("Name", b.Name);
        _alg = Add("Algorithm", new ComboBox { ItemsSource = AlgItems(), DisplayMemberPath = nameof(AlgItem.Label) });
        _alg.SelectedItem = ((List<AlgItem>)_alg.ItemsSource).FirstOrDefault(i => i.Alg == b.Algorithm && (b.Algorithm != ChecksumAlgorithm.Module || i.Module == b.Module))
            ?? ((List<AlgItem>)_alg.ItemsSource)[0];
        _ranges = Field("Ranges (start-end; …)", string.Join("; ", b.Ranges.Select(r => $"0x{r.Start:X}-0x{r.End - 1:X}")));
        _store = Field("Stored at", Hex(b.StoreAddress));
        _endian = Choice("Byte order", b.Endianness);
        _compl = Choice("Complement", b.Complement);
        _init = Field("Initial value", Hex((int)b.InitialValue));
        _size = Add("Stored size", new ComboBox { ItemsSource = new[] { "Natural for algorithm", "1 byte", "2 bytes", "4 bytes" }, SelectedIndex = b.StoreSize switch { 1 => 1, 2 => 2, 4 => 3, _ => 0 } });
        _comp = Field("Inverse copy at (optional)", b.ComplementAddress is { } c ? Hex(c) : "");
    }

    private readonly ComboBox _size;
    private readonly TextBox _comp;

    protected override string? Validate()
    {
        var ranges = new List<ByteRange>();
        foreach (var part in _ranges.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var ends = part.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length != 2 || !TryParseInt(ends[0], out int s) || !TryParseInt(ends[1], out int e) || e < s || e >= _len)
                return $"Range '{part}' is invalid. Use inclusive start-end inside the binary, e.g. 0x0-0x7FFFF.";
            ranges.Add(new ByteRange(s, e + 1));
        }
        if (ranges.Count == 0) return "Enter at least one range.";
        int storeSize = _size.SelectedIndex switch { 1 => 1, 2 => 2, 3 => 4, _ => 0 };
        var alg = (AlgItem)_alg.SelectedItem;
        int effSize = storeSize > 0 ? storeSize : new ChecksumBlock { Algorithm = alg.Alg, Module = alg.Module }.ResultSize;
        if (!TryParseInt(_store.Text, out int store) || store < 0 || store + effSize > _len) return "Stored address is outside the binary.";
        if (!TryParseInt(_init.Text, out int init)) return "Initial value is not a number.";
        int? compAddr = null;
        if (_comp.Text.Trim().Length > 0)
        {
            if (!TryParseInt(_comp.Text, out int ca) || ca < 0 || ca + effSize > _len) return "Inverse copy address is outside the binary.";
            compAddr = ca;
        }
        _b.StoreSize = storeSize;
        _b.ComplementAddress = compAddr;
        _b.Name = _name.Text.Trim();
        _b.Algorithm = alg.Alg;
        _b.Module = alg.Module;
        _b.Ranges = ranges;
        _b.StoreAddress = store;
        _b.Endianness = (Endianness)_endian.SelectedItem;
        _b.Complement = (ChecksumComplement)_compl.SelectedItem;
        _b.InitialValue = (uint)init;
        return null;
    }

    public sealed record AlgItem(string Label, ChecksumAlgorithm Alg, string? Module);

    /// <summary>Built-in algorithms followed by every installed checksum module.</summary>
    private static List<AlgItem> AlgItems() =>
        [
            .. Enum.GetValues<ChecksumAlgorithm>().Where(a => a != ChecksumAlgorithm.Module).Select(a => new AlgItem(a.ToString(), a, null)),
            .. ChecksumModules.All.Select(e => new AlgItem($"Module: {e.Module.Name}", ChecksumAlgorithm.Module, e.Module.Name)),
        ];
}
