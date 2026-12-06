using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using TuneForge.App.Controls;
using TuneForge.App.Dialogs;
using TuneForge.App.Licensing;
using TuneForge.Core.Licensing;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using TuneForge.Core.Compare;
using TuneForge.Core.Import;
using TuneForge.Core.Library;
using TuneForge.Core.Maps;
using TuneForge.Core.Export;
using TuneForge.Core.Projects;
using TuneForge.Core.Scripting;

namespace TuneForge.App;

public partial class MainWindow : Window
{
    // ---------------- row models ----------------

    public sealed class MapRow(MapDefinition map) : INotifyPropertyChanged
    {
        private Brush _brush = Theme.Ink;
        private string _delta = "";
        public MapDefinition Map { get; } = map;
        public string Name => Map.Name;
        public string Folder => Map.Folder.Length == 0 ? "(no folder)" : Map.Folder;
        public string Address => Map.Address.ToString("X6");
        public string Size => Map.Kind == MapKind.Value ? "1" : $"{Map.Columns}×{Map.Rows}";
        public string Tip => $"{Map.Name}\n{Map.Description}".Trim();
        public Brush Brush { get => _brush; set { _brush = value; Raise(); } }
        public string Delta { get => _delta; set { _delta = value; Raise(); } }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise([CallerMemberName] string? p = null) => PropertyChanged?.Invoke(this, new(p));
        public void RefreshAll() => PropertyChanged?.Invoke(this, new(null));
    }

    public sealed record VersionRow(ProjectVersion Version, string Name, string Created, string Changed, string Comment);
    public sealed record LibRow(LibraryMatch Match, string ScoreText, Brush Brush, string Title, string Options);
    public sealed record ChangeRow(string What, string Address, string Count, string Detail, int Offset, int Length, MapDefinition? Map);
    public sealed record PaletteItem(string Title, string Hint, string Icon, Action Run);

    // ---------------- state ----------------

    private readonly AppSettings _settings = AppSettings.Load();
    private readonly Licensing.LicenseManager _license = Licensing.LicenseManager.Load();
    private Project? _project;
    private string? _path;
    private bool _dirty;
    private bool _loading;
    private readonly Dictionary<ProjectVersion, EditHistory> _histories = [];
    private UndoClock _clock = new();
    private DefinitionHistory? _defs;
    private readonly ObservableCollection<MapRow> _mapRows = [];
    private readonly Dictionary<Guid, TabItem> _openMaps = [];
    private TuneLibrary? _library;
    private List<PaletteItem> _paletteAll = [];

    private const string ProjectFilter = "TuneForge project (*.tfp)|*.tfp";
    private const string BinaryFilter = "ECU files (*.bin;*.ori;*.mod;*.hex;*.s19;*.srec;*.mot;*.slave)|*.bin;*.ori;*.mod;*.hex;*.ihex;*.s19;*.s28;*.s37;*.srec;*.mot;*.slave|All files (*.*)|*.*";
    private const string ExportFilter = "Binary (*.bin)|*.bin|Intel HEX (*.hex)|*.hex|Motorola S-record (*.s19)|*.s19;*.srec;*.mot";

    public MainWindow()
    {
        Core.Extensions.TuneForgeExtensions.LoadFromApplicationFolder(); // add-ons register their checksum readers before anything reads a file
        Theme.Apply(_settings.Theme);
        Core.Checksums.ChecksumModules.Load(Dialogs.ChecksumModulesWindow.Folder);
        InitializeComponent();
        foreach (MenuItem item in ThemeMenu.Items) item.IsChecked = (string)item.Tag == Theme.Current.ToString();
        var view = (ListCollectionView)CollectionViewSource.GetDefaultView(_mapRows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(MapRow.Folder)));
        view.SortDescriptions.Add(new SortDescription(nameof(MapRow.Folder), ListSortDirection.Ascending));
        view.SortDescriptions.Add(new SortDescription(nameof(MapRow.Address), ListSortDirection.Ascending));
        view.Filter = o => MapFilter((MapRow)o);
        MapList.ItemsSource = view;

        Hex.Edited += OnEdited;
        Hex.CursorMoved += _ => UpdateCursorText();
        Hex.SelectionChanged += () =>
        {
            Graph.Selection = Hex.Selection;
            Graph.CursorOffset = Hex.Cursor_;
            Graph.ScrollTo(Hex.Cursor_);
        };
        Hex.KeyDown += (_, e) =>
        {
            if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.None) { NewMap_Click(this, new RoutedEventArgs()); e.Handled = true; }
            else HexKeyDown(e);
        };
        Graph.RangeSelected += (s, end) =>
        {
            Hex.GoTo(s, end - s);
            UpdateCursorText();
        };
        Graph.Activated += o => { ShowHex_Click(this, new RoutedEventArgs()); Hex.GoTo(o); Hex.Focus(); };
        Graph.KeyDown += (_, e) =>
        {
            if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.None) { NewMap_Click(this, new RoutedEventArgs()); e.Handled = true; }
        };
        Drop += OnDrop;
        PreviewKeyDown += OnPreviewKeyDown;
        AutoChecksumItem.IsChecked = _settings.AutoChecksum;
        BuildInfoForm();
        BuildRecent();
        UpdateUi();
        Loaded += (_, _) =>
        {
            if (_license.State == LicenseState.TrialExpired) License_Click(this, new RoutedEventArgs());
            OfferRecovery();
            StartAutosave();
        };

        var args = Environment.GetCommandLineArgs();
        if (args.Length > 1 && File.Exists(args[1])) Loaded += (_, _) => OpenAny(args[1]);
    }

    private ProjectVersion? Current => VersionBox.SelectedItem as ProjectVersion;
    private ProjectVersion? Comparison => CompareBox.SelectedItem as ProjectVersion;
    private bool CurrentIsOriginal => _project != null && Current == _project.Original;
    private EditHistory? History => Current != null && _histories.TryGetValue(Current, out var h) ? h : null;
    private MapDocument? ActiveDoc => (Docs.SelectedItem as TabItem)?.Content as MapDocument;
    private MapDefinition? SelectedMap => ActiveDoc?.Map ?? (MapList.SelectedItem as MapRow)?.Map;

    private string MapAt(int offset)
    {
        var m = _project?.Maps.FirstOrDefault(m => offset >= m.Address && offset < m.EndAddress);
        return m == null ? "" : $"in {m.Name}";
    }

    // ---------------- general refresh ----------------

    private void OnEdited()
    {
        _dirty = true;
        foreach (var tab in _openMaps.Values)
            if (tab.Content is MapDocument d) d.Refresh();
        Hex.InvalidateVisual();
        RefreshChanges();
        UpdateTitle();
        UpdateUndoUi();
        UpdateChecksumBadge(); // undo, redo and edits can all move a checksum in or out of balance
    }

    private void UpdateTitle()
    {
        string lic = _license.State == LicenseState.Licensed ? "" : _license.State == LicenseState.Trial ? $"  [Trial: {_license.TrialDaysLeft} days]" : "  [Viewer — trial expired]";
        Title = (_project == null ? "TuneForge" : $"{_project.Name}{(_dirty ? " •" : "")} — TuneForge") + lic;
        LicenseText.Text = _license.Describe();
    }

    private void UpdateUi()
    {
        UpdateTitle();
        bool has = _project != null;
        foreach (var c in new FrameworkElement[] { VersionBox, CompareBox, OpBox, OpValue, SearchBox, Sidebar })
            c.IsEnabled = has;
        HexTab.Visibility = InfoTab.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        StartTab.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        if (!has) Docs.SelectedItem = StartTab;
        LibFolderText.Text = "Library: " + _settings.LibraryFolder;
        UpdateUndoUi();
    }

    /// <summary>True when the next Undo reverts a map-definition change rather than a binary edit.</summary>
    private bool UndoTargetsDefinitions =>
        _defs?.UndoSeq is long d && (History?.UndoSeq is not long b || d > b);

    private bool RedoTargetsDefinitions =>
        _defs?.RedoSeq is long d && (History?.RedoSeq is not long b || d < b);

    private void UpdateUndoUi()
    {
        var h = History;
        string? u = UndoTargetsDefinitions ? _defs!.UndoName : h?.UndoName;
        string? r = RedoTargetsDefinitions ? _defs!.RedoName : h?.RedoName;
        UndoButton.IsEnabled = UndoMenu.IsEnabled = u != null;
        RedoButton.IsEnabled = RedoMenu.IsEnabled = r != null;
        UndoMenu.Header = u != null ? $"_Undo {u}" : "_Undo";
        RedoMenu.Header = r != null ? $"_Redo {r}" : "_Redo";
        UndoButton.ToolTip = u != null ? $"Undo {u} (Ctrl+Z)" : "Undo (Ctrl+Z)";
        RedoButton.ToolTip = r != null ? $"Redo {r} (Ctrl+Y)" : "Redo (Ctrl+Y)";
    }

    /// <summary>Runs a change to the map definitions as one undoable step.</summary>
    private bool RecordDefinitions(string name, Action change)
    {
        if (_defs == null) { change(); return true; }
        return _defs.Record(name, change);
    }

    /// <summary>Brings the map list, open tabs and views in line with <see cref="Project.Maps"/> after undo/redo.</summary>
    private void OnDefinitionsRestored()
    {
        if (_project == null) return;
        var ids = _project.Maps.Select(m => m.Id).ToHashSet();
        foreach (var (id, tab) in _openMaps.ToList())
            if (!ids.Contains(id)) CloseMapTab(tab);
        RebuildMapRows();
        CollectionViewSource.GetDefaultView(_mapRows).Refresh();
        foreach (var m in _project.Maps)
        {
            RefreshMapTabHeader(m);
            if (_openMaps.TryGetValue(m.Id, out var tab) && tab.Content is MapDocument d) LoadDoc(d);
        }
        _dirty = true;
        Hex.InvalidateVisual();
        Graph.InvalidateVisual();
        RefreshChanges();
        RefreshBookmarks();
        UpdateTitle();
        UpdateUndoUi();
    }

    private bool ConfirmDiscard()
    {
        if (!_dirty || _project == null) return true;
        var r = MessageBox.Show(this, $"Save changes to '{_project.Name}'?", "TuneForge", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) return false;
        return r != MessageBoxResult.Yes || SaveProject(false);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!ConfirmDiscard()) e.Cancel = true;
        base.OnClosing(e);
    }

    // ---------------- project loading ----------------

    private void LoadProject(Project p, string? path)
    {
        foreach (var tab in _openMaps.Values.ToList()) Docs.Items.Remove(tab);
        _openMaps.Clear();
        _histories.Clear();
        _project = p;
        _clock = new UndoClock();
        _clock.StepRecorded += src =>
        {
            // a new step in one history invalidates redo in the other, so Redo never jumps over it
            if (src == _defs) foreach (var h in _histories.Values) h.ClearRedo();
            else _defs?.ClearRedo();
        };
        _defs = new DefinitionHistory(p, _clock);
        _defs.Changed += UpdateUndoUi;
        _path = path;
        _dirty = false;
        _loading = true;
        VersionBox.ItemsSource = null;
        VersionBox.ItemsSource = p.Versions;
        CompareBox.ItemsSource = null;
        CompareBox.ItemsSource = p.Versions;
        VersionBox.SelectedIndex = p.Versions.Count - 1;
        CompareBox.SelectedIndex = 0;
        _loading = false;
        FillInfoForm();
        RebuildMapRows();
        RefreshBookmarks();
        ShowVersion();
        UpdateUi();
        Docs.SelectedItem = HexTab;
        LibMatches.ItemsSource = null;
        LibResult.Text = "";
        StatusText.Text = $"{p.Name}: {p.Original.Image.Length:N0} bytes, {p.Maps.Count} maps, {p.Versions.Count} versions.";
        AdoptChecksumsFromRom();
        if (path != null) { _settings.AddRecent(path); BuildRecent(); }
    }

    /// <summary>
    /// A project that has no checksums yet gets them from the ROM itself, when the ROM carries ME7 checksum tables that
    /// reproduce it exactly. Nothing is guessed: a file whose map data was edited after its checksums were written
    /// fails that test, and is left alone until the user repairs it in the checksum window.
    /// </summary>
    private void AdoptChecksumsFromRom()
    {
        if (_project == null || _project.Checksums.Count > 0 || _project.Original.Image.Length < 0x8000) return;
        uint baseAddress = _project.BaseAddress != 0 ? _project.BaseAddress : 0x00800000;
        if (ChecksumLayout.TryAdoptFromMe7Rom(_project.Original.Image, baseAddress, out var layout, out string reason))
        {
            _project.Checksums.AddRange(layout.Blocks.Select(b => b.Clone()));
            _dirty = true;
            StatusText.Text += $" Checksums: {reason}.";
            UpdateChecksumBadge();
        }
    }

    private void ShowVersion()
    {
        if (_project == null || Current == null) return;
        if (!CurrentIsOriginal && !_histories.ContainsKey(Current))
        {
            var h = new EditHistory(Current.Image, clock: _clock);
            h.Changed += UpdateUndoUi;
            _histories[Current] = h;
        }
        Hex.Image = Current.Image;
        Hex.Original = Comparison != Current ? Comparison?.Image : null;
        Hex.Maps = _project.Maps;
        Hex.ReadOnly = CurrentIsOriginal;
        Graph.Image = Current.Image;
        Graph.Original = Hex.Original;
        Graph.Maps = _project.Maps;
        Graph.InvalidateVisual();
        UpdateCursorText();
        foreach (var tab in _openMaps.Values)
            if (tab.Content is MapDocument d) LoadDoc(d);
        RefreshChanges();
        RefreshVersionList();
        UpdateUndoUi();
    }

    // ---------------- map list ----------------

    private void RebuildMapRows()
    {
        _mapRows.Clear();
        if (_project == null) return;
        foreach (var m in _project.Maps) _mapRows.Add(new MapRow(m));
        UpdateMapRowState();
    }

    private bool MapFilter(MapRow r)
    {
        // "only changed" is a view over the same delta the list already shows, so both agree by construction
        if (ChangedOnly?.IsChecked == true && r.Delta.Length == 0) return false;
        string f = SearchBox?.Text.Trim() ?? "";
        if (f.Length == 0) return true;
        string hex = f.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? f[2..] : f;
        return r.Map.Name.Contains(f, StringComparison.OrdinalIgnoreCase)
            || r.Map.Folder.Contains(f, StringComparison.OrdinalIgnoreCase)
            || r.Map.Description.Contains(f, StringComparison.OrdinalIgnoreCase)
            || r.Address.Contains(hex, StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateMapRowState()
    {
        if (_project == null || Current == null) return;
        var changes = Comparison != null && Comparison != Current
            ? BinaryDiff.ChangedMaps(Comparison.Image, Current.Image, _project.Maps).ToDictionary(c => c.Map.Id)
            : [];
        foreach (var row in _mapRows)
        {
            bool ch = changes.TryGetValue(row.Map.Id, out var c);
            row.Brush = ch ? Theme.Status(BadgeKind.Bad) : row.Map.Folder == "Potential maps" ? Theme.InkMuted : Theme.Ink;
            row.Delta = ch ? c!.ChangedCells.ToString() : "";
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => CollectionViewSource.GetDefaultView(_mapRows).Refresh();

    private void ChangedOnly_Click(object sender, RoutedEventArgs e) =>
        CollectionViewSource.GetDefaultView(_mapRows).Refresh();

    private void MapList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MapList.SelectedItem is MapRow r) { Hex.HighlightedMap = r.Map; Hex.InvalidateVisual(); }
    }

    private void MapList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (MapList.SelectedItem is MapRow r) OpenMap(r.Map);
    }

    private void MapList_KeyDown(object sender, KeyEventArgs e)
    {
        if (MapList.SelectedItem is not MapRow r) return;
        if (e.Key == Key.Enter) { OpenMap(r.Map); e.Handled = true; }
        else if (e.Key == Key.Delete) { DeleteMap(r.Map); e.Handled = true; }
        else if (e.Key == Key.F2) { EditMap(r.Map); e.Handled = true; }
    }

    // ---------------- map documents ----------------

    private void OpenMap(MapDefinition map)
    {
        if (_project == null || Current == null) return;
        if (_openMaps.TryGetValue(map.Id, out var existing)) { Docs.SelectedItem = existing; return; }
        var doc = new MapDocument(map);
        doc.Table.Edited += OnEdited;
        doc.Table.Status += s => StatusText.Text = s;
        LoadDoc(doc);
        var close = new Button { Style = (Style)FindResource("ToolButton"), Padding = new Thickness(3, 0, 3, 0), Margin = new Thickness(6, 0, 0, 0), Content = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 9 } };
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(new TextBlock { Text = map.Name, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis });
        header.Children.Add(close);
        var tab = new TabItem { Header = header, Content = doc, Tag = map };
        close.Click += (_, _) => CloseMapTab(tab);
        header.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseMapTab(tab); };
        _openMaps[map.Id] = tab;
        Docs.Items.Add(tab);
        Docs.SelectedItem = tab;
        // Focus once the tab content is actually in the visual tree, so Ctrl+A / typing go to the table straight away.
        doc.Table.Loaded += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => doc.Table.Focus());
    }

    private void LoadDoc(MapDocument doc)
    {
        if (Current == null) return;
        var acc = new MapAccessor(Current.Image, doc.Map);
        if (doc.CompareWith != null && (_project?.Maps.Contains(doc.CompareWith) != true || doc.CompareWith.Columns != doc.Map.Columns
            || doc.CompareWith.Rows != doc.Map.Rows)) doc.CompareWith = null; // deleted or resized meanwhile
        var orig = doc.CompareWith != null ? new MapAccessor(Current.Image, doc.CompareWith)
            : Comparison != null && Comparison != Current ? new MapAccessor(Comparison.Image, doc.Map) : null;
        doc.Load(acc, orig, CurrentIsOriginal);
    }

    private void CloseMapTab(TabItem tab)
    {
        if (tab.Tag is MapDefinition m) _openMaps.Remove(m.Id);
        Docs.Items.Remove(tab);
    }

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (Docs.SelectedItem is TabItem { Tag: MapDefinition } tab) CloseMapTab(tab);
    }

    private void Docs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != Docs) return;
        if (ActiveDoc is { } d) { Hex.HighlightedMap = d.Map; d.Refresh(); }
    }

    private void RefreshMapTabHeader(MapDefinition map)
    {
        if (_openMaps.TryGetValue(map.Id, out var tab) && tab.Header is StackPanel sp && sp.Children[0] is TextBlock tb) tb.Text = map.Name;
    }

    // ---------------- changes panel ----------------

    private void RefreshChanges()
    {
        var rows = new List<ChangeRow>();
        if (_project != null && Current != null && Comparison != null && Current != Comparison)
        {
            int bytes = BinaryDiff.CountDifferentBytes(Comparison.Image.Span, Current.Image.Span);
            foreach (var c in BinaryDiff.ChangedMaps(Comparison.Image, Current.Image, _project.Maps))
                rows.Add(new ChangeRow(c.Map.Name, $"0x{c.Map.Address:X}", $"{c.ChangedCells} cells", $"max Δ {Controls.Text.Number(c.MaxAbsDelta)} {c.Map.Unit}".Trim(), c.Map.Address, c.Map.ByteLength, c.Map));
            foreach (var r in BinaryDiff.UnmappedChanges(Comparison.Image, Current.Image, _project.Maps).Take(1000))
            {
                var cs = _project.Checksums.FirstOrDefault(b => r.Start < b.StoreAddress + b.ResultSize && b.StoreAddress < r.End);
                rows.Add(new ChangeRow(cs != null ? $"Checksum: {cs.Name}" : "No map", $"0x{r.Start:X}", $"{r.Length} bytes", HexPreview(r), r.Start, r.Length, null));
            }
            ChangesHeader.Text = $"CHANGES  ·  {Current.Name} vs {Comparison.Name}  ·  {bytes:N0} bytes differ";
        }
        else ChangesHeader.Text = "CHANGES";
        ChangesList.ItemsSource = rows;
        UpdateMapRowState();
        UpdateChecksumBadge();
    }

    private string HexPreview(DiffRange r)
    {
        int n = Math.Min(8, r.Length);
        string a = Convert.ToHexString(Comparison!.Image.Span.Slice(r.Start, n));
        string b = Convert.ToHexString(Current!.Image.Span.Slice(r.Start, n));
        return $"{a} → {b}{(r.Length > n ? " …" : "")}";
    }

    private void ChangesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ChangesList.SelectedItem is not ChangeRow row) return;
        if (row.Map != null) OpenMap(row.Map);
        else { Docs.SelectedItem = HexTab; Hex.GoTo(row.Offset, row.Length); Hex.Focus(); }
    }

    private void UpdateChecksumBadge()
    {
        RefreshVerdict();
        if (_project == null || Current == null) { SetBadge("No project", BadgeKind.Neutral); return; }
        if (_project.Checksums.Count == 0) { ShowReaderBadge(); return; }
        try
        {
            var res = ChecksumEngine.VerifyAll(Current.Image, _project.Checksums);
            int bad = res.Count(r => !r.IsValid);
            if (bad == 0) SetBadge($"✓ Checksums OK ({res.Count})", BadgeKind.Good);
            else SetBadge($"✗ {bad}/{res.Count} checksums wrong", BadgeKind.Bad);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            SetBadge("Checksum setup error", BadgeKind.Error);
        }
    }

    private void SetBadge(string text, BadgeKind kind)
    {
        ChecksumBadge.Text = text;
        (ChecksumPill.Background, ChecksumBadge.Foreground) = Theme.Badge(kind);
    }


    // ---------------- toolbar: versions and operations ----------------

    private void VersionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        ShowVersion();
    }

    private void CompareBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        ShowVersion();
    }

    private void OpValue_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ApplyOp_Click(sender, e);
    }

    private void ApplyOp_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDoc is not { } doc || Current == null) { StatusText.Text = "Open a map first (double-click it in the list)."; return; }
        if (CurrentIsOriginal) { StatusText.Text = "The original is read only. Select or create another version."; return; }
        if (!FormWindow.TryParseDouble(OpValue.Text, out double v)) { StatusText.Text = "Enter a number."; return; }
        var op = OpBox.SelectedIndex switch { 0 => CellOperation.Set, 1 => CellOperation.Add, 2 => CellOperation.Percent, _ => CellOperation.Multiply };
        doc.Table.ApplyOperation(op, v);
        doc.Table.Focus();
    }

    // ---------------- undo / redo ----------------

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (UndoTargetsDefinitions)
        {
            string name = _defs!.UndoName!;
            if (_defs.Undo()) { OnDefinitionsRestored(); StatusText.Text = $"Undone: {name}."; }
        }
        else if (History is { } h && h.Undo()) { OnEdited(); StatusText.Text = "Undone."; }
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (RedoTargetsDefinitions)
        {
            string name = _defs!.RedoName!;
            if (_defs.Redo()) { OnDefinitionsRestored(); StatusText.Text = $"Redone: {name}."; }
        }
        else if (History is { } h && h.Redo()) { OnEdited(); StatusText.Text = "Redone."; }
    }

    // ---------------- file menu ----------------

    private void NewFromBinary_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        var dlg = new OpenFileDialog { Filter = BinaryFilter, Title = "Choose the original read" };
        if (dlg.ShowDialog(this) == true) OpenAny(dlg.FileName, forceBinary: true);
    }

    private void OpenAny(string file, bool forceBinary = false)
    {
        try
        {
            if (!forceBinary && file.EndsWith(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))
            {
                LoadProject(ProjectFile.Load(file), file);
                return;
            }
            // an Alientech slave file is a zip with the image inside: open it as a project and keep what the job says
            if (file.EndsWith(".slave", StringComparison.OrdinalIgnoreCase) && SlaveFile.LooksLikeSlave(file))
            {
                var slave = SlaveFile.Read(file);
                if (slave.Image.Length == 0) throw new InvalidDataException("The slave file carries an empty image.");
                if (slave.LooksEncrypted)
                {
                    // The payload is encrypted/compressed (entropy near 8). Loading it as a ROM would be noise, so stop
                    // and say so rather than filling a project with unreadable bytes.
                    MessageBox.Show(this,
                        $"This slave file's image is encrypted (entropy {slave.Entropy:0.00} of 8.0), not a plain ROM.\n\n" +
                        $"ECU {slave.Metadata.EcuName}, model {slave.Metadata.ModelId}; {slave.Image.Length:N0} bytes; " +
                        $"{(slave.HashMatches ? "declared hash matches" : "declared hash does not match")}.\n\n" +
                        "TuneForge cannot find maps in an encrypted image. Decrypt it with Alientech's own tooling first, " +
                        "then open the plaintext read here.",
                        "Encrypted slave file", MessageBoxButton.OK, MessageBoxImage.Information);
                    StatusText.Text = $"Alientech slave: {slave.Metadata.Summary()} — image is encrypted (entropy {slave.Entropy:0.00}); not opened.";
                    return;
                }
                var sp = Project.FromBinary(slave.Image, Path.GetFileNameWithoutExtension(file), Path.GetFileName(file));
                sp.Info.EcuName = slave.Metadata.EcuName;
                sp.Info.HardwareNumber = slave.Metadata.ModelId;
                string hash = slave.Metadata.DeclaredHash.Length == 0 ? "no hash in slave.xml"
                    : slave.HashMatches ? "hash in slave.xml matches" : "hash in slave.xml does NOT match the image";
                string size = slave.Metadata.HasRange ? $"{slave.Image.Length:N0} of {slave.Metadata.DeclaredBytes:N0} declared bytes" : $"{slave.Image.Length:N0} bytes";
                sp.Info.Notes = $"Alientech slave file · {slave.Metadata.Summary()} · model {slave.Metadata.ModelId} · image {slave.ImageName} ({size}) · {hash}";
                LoadProject(sp, null);
                _dirty = true;
                UpdateTitle();
                StatusText.Text = $"Alientech slave: {slave.Metadata.Summary()} — {size}; {hash}. Re-pack with tools/slave_file.py.";
                return;
            }

            var fw = FirmwareFile.Load(file);
            if (fw.Data.Length == 0) throw new InvalidDataException("The file is empty.");
            var project = Project.FromBinary(fw.Data, Path.GetFileNameWithoutExtension(file), Path.GetFileName(file));
            project.BaseAddress = fw.BaseAddress;
            project.SourceFormat = fw.Format;
            LoadProject(project, null);
            _dirty = true;
            UpdateTitle();
            if (fw.Format != FirmwareFormat.Raw)
                StatusText.Text += $"  {(fw.Format == FirmwareFormat.IntelHex ? "Intel HEX" : "S-record")} from 0x{fw.BaseAddress:X}" +
                                   (fw.GapBytes > 0 ? $", {fw.GapBytes:N0} gap bytes filled with FF." : ".");
            StatusText.Text += "  Tip: Maps › Find potential maps, or Library › Find matches.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            MessageBox.Show(this, $"Could not open {Path.GetFileName(file)}:\n{ex.Message}", "TuneForge", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && ConfirmDiscard()) OpenAny(files[0]);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        var dlg = new OpenFileDialog { Filter = ProjectFilter + "|" + BinaryFilter };
        if (dlg.ShowDialog(this) == true) OpenAny(dlg.FileName);
    }

    private void BuildRecent()
    {
        RecentList.Items.Clear();
        RecentMenu.Items.Clear();
        foreach (var path in _settings.RecentFiles.Where(File.Exists))
        {
            var link = new Button { Style = (Style)FindResource("ToolButton"), HorizontalAlignment = HorizontalAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(6, 4, 6, 4) };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = Path.GetFileNameWithoutExtension(path), FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Accent") });
            sp.Children.Add(new TextBlock { Text = path, Foreground = Theme.InkMuted, FontSize = 11 });
            link.Content = sp;
            string p = path;
            link.Click += (_, _) => { if (ConfirmDiscard()) OpenAny(p); };
            RecentList.Items.Add(link);
            var mi = new MenuItem { Header = path.Replace("_", "__") };
            mi.Click += (_, _) => { if (ConfirmDiscard()) OpenAny(p); };
            RecentMenu.Items.Add(mi);
        }
        RecentMenu.IsEnabled = RecentMenu.Items.Count > 0;
        if (RecentList.Items.Count == 0) RecentList.Items.Add(new TextBlock { Text = "No recent projects yet.", Foreground = Theme.InkMuted });
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveProject(false);

    private void SaveAs_Click(object sender, RoutedEventArgs e) => SaveProject(true);

    private bool SaveProject(bool askPath)
    {
        if (_project == null || !Require(Feature.Save)) return false;
        ReadInfoForm();
        string? path = _path;
        if (askPath || path == null)
        {
            var dlg = new SaveFileDialog { Filter = ProjectFilter, FileName = SafeName(_project.Name) + ProjectFile.Extension };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        try
        {
            if (_settings.AutoChecksum && _project.Checksums.Count > 0)
                foreach (var v in _project.Versions.Skip(1))
                {
                    using var step = (_histories.TryGetValue(v, out var h) ? h : null)?.Begin("Correct checksums");
                    ChecksumEngine.FixAll(v.Image, _project.Checksums);
                }
            else if (_settings.AutoChecksum) CorrectAllVersionsWithReaders();
            ProjectFile.Save(_project, path);
            _path = path;
            _dirty = false;
            UpdateTitle();
            RefreshChanges();
            _settings.AddRecent(path);
            BuildRecent();
            DeleteAutosave();
            StatusText.Text = $"Saved {Path.GetFileName(path)}.";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show(this, $"Could not save:\n{ex.Message}", "TuneForge", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private static string SafeName(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private void ExportBin_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null || !Require(Feature.Export)) return;
        if (!CurrentIsOriginal)
        {
            if (_settings.AutoChecksum && _project.Checksums.Count > 0)
            {
                int n;
                using (History?.Begin("Correct checksums")) n = ChecksumEngine.FixAll(Current.Image, _project.Checksums);
                if (n > 0) OnEdited();
            }
            else if (_project.Checksums.Count == 0)
            {
                // the readers (EDC16, MED17/EDC17, EDC15P, ME7, generic) know the file even when the project defines nothing
                int n = _settings.AutoChecksum ? CorrectWithReaders(Current) : ChecksumAuto.Inspect(Current.Image, _project.Original.Image).HasReader ? 0 : -1;
                if (n > 0) { OnEdited(); StatusText.Text = $"{n} checksum(s) corrected before export."; }
                if (n < 0 && MessageBox.Show(this, "No checksum reader recognises this file and the project defines no checksums. The exported file may be rejected by the ECU.\n\nExport anyway?",
                        "Export", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                var still = ChecksumAuto.Inspect(Current.Image, _project.Original.Image);
                if (still.HasReader && still.Invalid > 0 &&
                    MessageBox.Show(this, $"{still.Invalid} of {still.Structures} {still.Name} checksum(s) do not hold in this version" +
                                          (_settings.AutoChecksum ? " even after correction" : " (automatic correction is off)") +
                                          ".\n\nExport anyway?", "Export", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            }
        }
        int filter = _project.SourceFormat switch { FirmwareFormat.IntelHex => 2, FirmwareFormat.SRecord => 3, _ => 1 };
        string ext = filter switch { 2 => ".hex", 3 => ".s19", _ => ".bin" };
        var dlg = new SaveFileDialog { Filter = ExportFilter, FilterIndex = filter, FileName = SafeName($"{_project.Name}_{Current.Name}") + ext };
        if (dlg.ShowDialog(this) != true) return;
        var format = dlg.FilterIndex switch { 2 => FirmwareFormat.IntelHex, 3 => FirmwareFormat.SRecord, _ => FirmwareFile.FormatForExtension(dlg.FileName) };
        try { FirmwareFile.Save(dlg.FileName, Current.Image.Span, _project.BaseAddress, format); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not export: {ex.Message}", "Export", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        StatusText.Text = $"Exported {Path.GetFileName(dlg.FileName)} (SHA-256 {Current.Image.Sha256()[..16]}…).";
    }

    private void ImportVersion_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        var dlg = new OpenFileDialog { Filter = BinaryFilter, Title = "Import a modified file as a new version" };
        if (dlg.ShowDialog(this) != true) return;
        byte[] data;
        try
        {
            if (dlg.FileName.EndsWith(".slave", StringComparison.OrdinalIgnoreCase) && SlaveFile.LooksLikeSlave(dlg.FileName))
            {
                var slave = SlaveFile.Read(dlg.FileName);
                if (slave.LooksEncrypted)
                {
                    MessageBox.Show(this, $"That slave file's image is encrypted (entropy {slave.Entropy:0.00} of 8.0), not a plain ROM, so it cannot be imported as a version.",
                        "Import", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                data = slave.Image;
            }
            else data = FirmwareFile.Load(dlg.FileName).Data;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not read {Path.GetFileName(dlg.FileName)}:\n{ex.Message}", "Import", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (data.Length != _project.Original.Image.Length &&
            MessageBox.Show(this, $"This file is {data.Length:N0} bytes, the original is {_project.Original.Image.Length:N0}. Import anyway?", "Import", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        AddVersion(new ProjectVersion { Name = Path.GetFileNameWithoutExtension(dlg.FileName), Comment = $"Imported from {dlg.FileName}", Image = new BinaryImage(data) });
    }

    /// <summary>
    /// Turns a folder of ECU reads into projects, one per file - WinOLS calls this "Import directory". It plans first and
    /// writes only after the counts are confirmed, because creating a hundred projects by accident is not an undo.
    /// </summary>
    private void ImportFolder_Click(object sender, RoutedEventArgs e)
    {
        var pick = new OpenFolderDialog { Title = "Folder with ECU reads to import" };
        if (pick.ShowDialog(this) != true) return;
        string folder = pick.FolderName;

        IReadOnlyList<ImportOutcome> plan;
        try { plan = ImportDirectory.Run(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            MessageBox.Show(this, $"Could not read {folder}:\n{ex.Message}", "Import a folder", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        int would = plan.Count(o => o.Status == ImportStatus.Planned);
        int known = plan.Count(o => o.Status == ImportStatus.AlreadyImported);
        int skipped = plan.Count(o => o.Status == ImportStatus.Skipped);
        int failed = plan.Count(o => o.Status == ImportStatus.Failed);
        if (would == 0)
        {
            MessageBox.Show(this,
                $"Nothing new to import in {Path.GetFileName(folder)}." + Environment.NewLine +
                $"{known} read(s) are already projects, {skipped} file(s) were skipped, {failed} could not be read.",
                "Import a folder", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MessageBox.Show(this,
                $"Make a project out of each of the {would} read(s) in this folder?" + Environment.NewLine + Environment.NewLine +
                $"Each file becomes its own project beside it ({ProjectFile.Extension}), with the read kept as the original plus a first " +
                "working version and whatever identification the binary gives up." + Environment.NewLine +
                (known > 0 ? $"{known} read(s) are already projects and are left alone." + Environment.NewLine : "") +
                (skipped > 0 ? $"{skipped} file(s) are skipped: too big, empty, or not a read." + Environment.NewLine : "") + Environment.NewLine +
                "Maps are not imported: use Maps › Find potential maps, a map database, or update the definitions from a .kp/.a2l afterwards.",
                "Import a folder", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        IReadOnlyList<ImportOutcome> outcomes;
        try { outcomes = ImportDirectory.Run(folder, null, null, commit: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            MessageBox.Show(this, $"Could not write the projects:\n{ex.Message}", "Import a folder", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        int created = outcomes.Count(o => o.Status == ImportStatus.Created);
        var problems = outcomes.Where(o => o.Status is ImportStatus.Failed).Take(6).ToList();
        StatusText.Text = $"Imported {created} project(s) into {folder}.";
        MessageBox.Show(this,
            $"{created} project(s) created in {Path.GetFileName(folder)}." + Environment.NewLine +
            $"{outcomes.Count(o => o.Status == ImportStatus.AlreadyImported)} already imported, " +
            $"{outcomes.Count(o => o.Status == ImportStatus.Skipped)} skipped, " +
            $"{outcomes.Count(o => o.Status == ImportStatus.Failed)} failed." +
            (problems.Count == 0 ? "" : Environment.NewLine + Environment.NewLine +
                string.Join(Environment.NewLine, problems.Select(p => $"{p.Name}: {p.Note}"))),
            "Import a folder", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    // ---------------- find / go to ----------------

    private void Find_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        Docs.SelectedItem = HexTab;
        FindBar.Visibility = Visibility.Visible;
        FindText.Focus();
        FindText.SelectAll();
    }

    private void CloseFind_Click(object sender, RoutedEventArgs e)
    {
        FindBar.Visibility = Visibility.Collapsed;
        Hex.Focus();
    }

    private void FindText_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) DoFind(!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    private void FindNext_Click(object sender, RoutedEventArgs e) => DoFind(true);
    private void FindPrev_Click(object sender, RoutedEventArgs e) => DoFind(false);

    private void DoFind(bool forward)
    {
        if (_project == null) return;
        if (FindBar.Visibility != Visibility.Visible || FindText.Text.Length == 0) { Find_Click(this, new RoutedEventArgs()); return; }
        byte[]? pattern = ParsePattern(FindText.Text, FindMode.SelectedIndex, out string? error);
        if (pattern == null) { FindResult.Text = error; return; }
        Docs.SelectedItem = HexTab;
        int hit = Hex.Find(pattern, forward);
        FindResult.Text = hit < 0 ? "Not found." : $"Found at 0x{hit:X}{(MapAt(hit) is { Length: > 0 } m ? "  (" + m + ")" : "")}";
    }

    internal static byte[]? ParsePattern(string text, int mode, out string? error)
    {
        error = null;
        try
        {
            switch (mode)
            {
                case 0:
                    string hex = new string(text.Where(Uri.IsHexDigit).ToArray());
                    if (hex.Length == 0 || hex.Length % 2 != 0) { error = "Enter whole bytes in hex, e.g. 03 E8 04 01."; return null; }
                    return Convert.FromHexString(hex);
                case 1:
                    return Encoding.Latin1.GetBytes(text);
                default:
                    bool big = mode is 2 or 4;
                    bool wide = mode >= 4;
                    if (!FormWindow.TryParseInt(text, out int v)) { error = "Enter a number (decimal or 0x…)."; return null; }
                    var b = wide ? BitConverter.GetBytes(v) : BitConverter.GetBytes((ushort)v);
                    if (big == BitConverter.IsLittleEndian) Array.Reverse(b);
                    return b;
            }
        }
        catch (FormatException ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private void GoTo_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null) return;
        var s = InputWindow.Ask(this, "Go to address", "Address (hex: 0x…)", "0x" + Hex.Cursor_.ToString("X"));
        if (s == null) return;
        if (!FormWindow.TryParseInt(s, out int addr) || addr < 0 || addr >= Current.Image.Length) { StatusText.Text = $"'{s}' is not an address inside the binary."; return; }
        Docs.SelectedItem = HexTab;
        Hex.GoTo(addr);
        Hex.Focus();
    }

    // ---------------- maps menu ----------------

    private void NewMap_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null) return;
        var (start, end) = Hex.Selection;
        var map = new MapDefinition { Name = $"Map {_project.Maps.Count + 1}", Address = start, Folder = "My maps" };
        if (end - start > 2) { map.Columns = Math.Min(16, (end - start) / 2); map.Rows = Math.Max(1, (end - start) / 2 / map.Columns); }
        if (new MapPropertiesWindow(map, Current.Image.Length, "New map") { Owner = this }.ShowDialog() != true) return;
        RecordDefinitions($"New map {map.Name}", () => _project.Maps.Add(map));
        _mapRows.Add(new MapRow(map));
        _dirty = true;
        Hex.InvalidateVisual();
        OpenMap(map);
        UpdateTitle();
    }

    private void EditMap_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedMap is { } m) EditMap(m);
    }

    private void EditMap(MapDefinition map)
    {
        if (Current == null) return;
        var before = _defs?.Capture();
        if (new MapPropertiesWindow(map, Current.Image.Length) { Owner = this }.ShowDialog() != true) return;
        if (before != null) _defs!.Commit($"Edit {map.Name}", before);
        _dirty = true;
        _mapRows.FirstOrDefault(r => r.Map == map)?.RefreshAll();
        CollectionViewSource.GetDefaultView(_mapRows).Refresh();
        RefreshMapTabHeader(map);
        if (_openMaps.TryGetValue(map.Id, out var tab) && tab.Content is MapDocument d) LoadDoc(d);
        Hex.InvalidateVisual();
        RefreshChanges();
        UpdateTitle();
    }

    private void DuplicateMap_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedMap is not { } src || _project == null) return;
        var copy = src.Clone();
        copy.Name += " (copy)";
        RecordDefinitions($"Duplicate {src.Name}", () => _project.Maps.Add(copy));
        _mapRows.Add(new MapRow(copy));
        _dirty = true;
        OpenMap(copy);
    }

    private void DeleteMap_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedMap is { } m) DeleteMap(m);
    }

    private void DeleteMap(MapDefinition map)
    {
        if (_project == null) return;
        if (MessageBox.Show(this, $"Delete the definition of '{map.Name}'? The data in the binary is not changed.", "Delete map", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        RecordDefinitions($"Delete {map.Name}", () => _project.Maps.Remove(map));
        if (_mapRows.FirstOrDefault(r => r.Map == map) is { } row) _mapRows.Remove(row);
        if (_openMaps.TryGetValue(map.Id, out var tab)) CloseMapTab(tab);
        _dirty = true;
        Hex.InvalidateVisual();
        RefreshChanges();
        UpdateTitle();
    }

    private void ResetMap_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedMap is not { } map || _project == null || Current == null || CurrentIsOriginal) return;
        using (History?.Begin($"Reset {map.Name}"))
            Current.Image.WriteBytes(map.Address, _project.Original.Image.Span.Slice(map.Address, map.ByteLength));
        OnEdited();
    }

    private void FindMaps_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || !Require(Feature.MapFinder)) return;
        Mouse.OverrideCursor = Cursors.Wait;
        List<FoundMap> found;
        try { found = MapFinder.Find(_project.Original.Image, known: _project.Maps); }
        finally { Mouse.OverrideCursor = null; }
        if (found.Count == 0) { MessageBox.Show(this, "No new potential maps were found.", "Find maps"); return; }
        RecordDefinitions($"Find maps ({found.Count})", () =>
        {
            foreach (var f in found)
            {
                f.Map.Description = $"{f.Map.Description} Confidence {f.Confidence} %.";
                _project.Maps.Add(f.Map);
            }
        });
        foreach (var f in found) _mapRows.Add(new MapRow(f.Map));
        _dirty = true;
        UpdateMapRowState();
        Hex.InvalidateVisual();
        UpdateTitle();
        Sidebar.SelectedIndex = 0;
        SearchBox.Text = "";
        StatusText.Text = $"{found.Count} potential maps added to the folder \"Potential maps\". Check axes and scaling, then rename or move them.";
    }

    private void ImportXdf_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "TunerPro definition (*.xdf)|*.xdf" };
        if (_project == null || dlg.ShowDialog(this) != true) return;
        RunImport(() => XdfImporter.Load(dlg.FileName), Path.GetFileName(dlg.FileName));
    }

    private void ImportA2l_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "ASAP2 description (*.a2l)|*.a2l" };
        if (_project == null || dlg.ShowDialog(this) != true) return;
        int len = _project.Original.Image.Length;
        RunImport(() => A2lImporter.Load(dlg.FileName, new A2lImporter.Options { ImageLength = len, Image = _project.Original.Image, AddressOffset = _project.BaseAddress != 0 ? _project.BaseAddress : null }), Path.GetFileName(dlg.FileName));
    }

    private void ImportDamos_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "DAMOS description (*.dam;*.damos)|*.dam;*.damos" };
        if (_project == null || dlg.ShowDialog(this) != true) return;
        int len = _project.Original.Image.Length;
        RunImport(() => DamosReader.Load(dlg.FileName, new DamosReader.Options
        {
            ImageLength = len,
            EcuBase = _project.BaseAddress != 0 ? (uint)_project.BaseAddress : 0x00800000,
        }), Path.GetFileName(dlg.FileName));
    }

    private void ImportKp_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "WinOLS map pack (*.kp)|*.kp" };
        if (_project == null || dlg.ShowDialog(this) != true) return;
        int len = _project.Original.Image.Length;
        RunImport(() =>
        {
            var pack = KpReader.Load(dlg.FileName, new KpReader.Options { ImageLength = len });
            if (pack.ImageSize != 0 && pack.ImageSize != len)
                pack.Warnings.Add($"the pack was made for a {pack.ImageSize:N0}-byte file; this one is {len:N0} bytes, so some maps may sit at the wrong place.");
            return pack.ToImportResult();
        }, Path.GetFileName(dlg.FileName));
    }

    private void ImportWinOlsCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "WinOLS map list (*.csv)|*.csv" };
        if (_project == null || dlg.ShowDialog(this) != true) return;
        int len = _project.Original.Image.Length;
        RunImport(() => WinOlsCsv.Load(dlg.FileName, new WinOlsCsv.Options
        {
            ImageLength = len,
            BaseAddress = _project.BaseAddress != 0 ? (int)_project.BaseAddress : 0x00800000,
        }), Path.GetFileName(dlg.FileName));
    }

    /// <summary>
    /// Writes the project's definitions as a TunerPro XDF, so they can be shared with people who use that tool. The file
    /// is read back with the importer before the summary, because a round trip is the only check available here.
    /// </summary>
    /// <summary>
    /// Writes the definitions as an A2L, the format every calibration tool reads. Read back with the importer before the
    /// summary, for the same reason as the XDF export: a round trip is the only check available here.
    /// </summary>
    private void ExportA2l_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        if (_project.Maps.Count == 0)
        {
            MessageBox.Show(this, "This project has no map definitions yet.", "Export", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new SaveFileDialog
        {
            Filter = "ASAM MCD-2 MC (*.a2l)|*.a2l",
            FileName = SafeName(_project.Name) + ".a2l",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            A2lExporter.Save(dlg.FileName, _project.Maps, new A2lExporter.Options
            {
                Project = _project.Name,
                Module = "ECU",
                Ecu = _project.Info.EcuName,
                Description = _project.Name + " exported by TuneForge",
            });
            var back = A2lImporter.Load(dlg.FileName, new A2lImporter.Options
            {
                ImageLength = _project.Original.Image.Length, Image = _project.Original.Image,
            });
            var byName = _project.Maps.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First());
            int same = back.Maps.Count(m => byName.TryGetValue(m.Name, out var k) && k.Address == m.Address);
            MessageBox.Show(this,
                $"{_project.Maps.Count} definition(s) written to {Path.GetFileName(dlg.FileName)}." + Environment.NewLine +
                $"Read back: {back.Maps.Count} definition(s), {same} at the same address." +
                (back.Warnings.Count > 0 ? Environment.NewLine + back.Warnings.Count + " warning(s)." : ""),
                "Export A2L", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            MessageBox.Show(this, "Could not write the A2L:" + Environment.NewLine + ex.Message,
                "Export A2L", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Writes the project's descriptive properties - vehicle, ECU numbers, customer, notes - as a small JSON file that
    /// can be filled in once and reused. No ROM, no maps: safe to email and to keep in a customer's folder.
    /// </summary>
    /// <summary>
    /// Writes the bundle a customer needs into one zip and opens the mail program with the text that goes with it. There is
    /// no way to attach a file from a link, so the file is written first and its folder is opened beside the mail window.
    /// </summary>
    private void SendBundle_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null) return;
        var dlg = new SaveFileDialog
        {
            Filter = "Zip bundle (*.zip)|*.zip",
            FileName = SafeName($"{_project.Name}_{Current.Name}") + ".zip",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var entries = ProjectBundle.Create(_project, Current, dlg.FileName);
            var (subject, body) = ProjectBundle.MailText(_project, Current, dlg.FileName);
            string mailto = $"mailto:?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(body)}";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(mailto) { UseShellExecute = true });
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = Path.GetDirectoryName(dlg.FileName) ?? ".",
                UseShellExecute = true,
            });
            StatusText.Text = $"{entries.Count} file(s) in {Path.GetFileName(dlg.FileName)} — attach it to the mail that just opened.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show(this, "Could not create the bundle:" + Environment.NewLine + ex.Message,
                "Send as mail", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Prints the map list by writing a print-ready page and opening it: the browser's own print dialog is better than a
    /// hand-rolled WPF one, and the page can be saved as PDF from there.
    /// </summary>
    private void PrintMapList_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        if (_project.Maps.Count == 0)
        {
            MessageBox.Show(this, "This project has no map definitions to print.", "Print", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var setup = new Dialogs.PrintOptionsWindow(_project.Maps.Count) { Owner = this };
        if (setup.ShowDialog() != true) return;

        string path = Path.Combine(Path.GetTempPath(), SafeName(_project.Name) + "-maps.html");
        try
        {
            File.WriteAllText(path, MapListPage.Build(_project, null, setup.Options), System.Text.Encoding.UTF8);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            StatusText.Text = $"Print-ready map list opened ({_project.Maps.Count} maps, {setup.Options.Summary()}) — use the browser's Print.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show(this, "Could not open the printable page:" + Environment.NewLine + ex.Message,
                "Print", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Writes every version at once, checksums corrected, plus an index the customer can be sent with the files.
    /// </summary>
    private void MassExport_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        var pick = new OpenFolderDialog { Title = "Where to export every version" };
        if (pick.ShowDialog(this) != true) return;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var result = MassExport.Run(_project, pick.FolderName, new MassExport.Options
            {
                IncludeOriginal = MessageBox.Show(this, "Include the original as well?", "Mass export",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes,
            });
            var lines = result.Versions.Take(12)
                .Select(v => $"  {Path.GetFileName(v.Path)}  {(v.ChecksumBlocksCorrected > 0 ? $"{v.ChecksumBlocksCorrected} checksum(s) fixed" : v.Note)}");
            MessageBox.Show(this,
                $"{result.Versions.Count} file(s) written to {pick.FolderName}." +
                (result.IndexPath.Length > 0 ? Environment.NewLine + "Index: " + Path.GetFileName(result.IndexPath) : "") +
                Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, lines) +
                (result.Warnings.Count > 0 ? Environment.NewLine + Environment.NewLine + result.Warnings.Count + " warning(s) - see the index." : ""),
                "Mass export", MessageBoxButton.OK,
                result.Warnings.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not export:" + Environment.NewLine + ex.Message, "Mass export",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { Mouse.OverrideCursor = null; }
    }

    private void ExportProperties_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        var dlg = new SaveFileDialog
        {
            Filter = "TuneForge properties (*.json)|*.json",
            FileName = SafeName(_project.Name) + "-properties.json",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            ProjectPropertiesFile.From(_project.Info, Path.GetFileName(_path ?? _project.Name)).Save(dlg.FileName);
            StatusText.Text = "Project properties exported to " + Path.GetFileName(dlg.FileName) + ".";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not write the file:" + Environment.NewLine + ex.Message,
                "Export properties", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Applies a properties file to this project, after showing what it would change. Empty fields in the file leave the
    /// project's own values alone, so a file of just an ECU name is a valid way to set one field.
    /// </summary>
    private void ImportProperties_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        var dlg = new OpenFileDialog { Filter = "TuneForge properties (*.json)|*.json" };
        if (dlg.ShowDialog(this) != true) return;
        ProjectPropertiesFile file;
        try { file = ProjectPropertiesFile.Load(dlg.FileName); }
        catch (Exception ex) when (ex is IOException or FormatException)
        {
            MessageBox.Show(this, "Could not read the file:" + Environment.NewLine + ex.Message,
                "Import properties", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var differences = file.Differences(_project.Info);
        if (differences.Count == 0)
        {
            MessageBox.Show(this, "Nothing to change: the project already matches this file.", "Import properties",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string list = string.Join(Environment.NewLine, differences.Take(12));
        if (differences.Count > 12) list += Environment.NewLine + $"… and {differences.Count - 12} more";
        if (MessageBox.Show(this, "Apply these properties?" + Environment.NewLine + Environment.NewLine + list,
                "Import properties", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        RecordDefinitions("Import project properties", () => file.ApplyTo(_project.Info));
        FillInfoForm();
        _dirty = true;
        UpdateTitle();
        StatusText.Text = $"{differences.Count} property change(s) applied.";
    }

    /// <summary>Writes the definitions as JSON: typed and nested, so a script or another tool can read it.</summary>
    /// <summary>
    /// Corrects the project's definitions from a definition file, matched by name: the job after a definition set was fixed
    /// elsewhere. The report says what moved, what was added and what the file does not mention, and the whole update is one
    /// undo step.
    /// </summary>
    // The Selection menu's shape commands: they only move the selection, so they need no undo and no dirty flag.
    /// <summary>
    /// Sets the folder of every map selected in the map list, which is how a set of definitions is reorganised after an
    /// import put them all in one place. One undo step for the lot.
    /// </summary>
    private void MoveMaps_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        var selected = MapList.SelectedItems.OfType<MapRow>().ToList();
        if (selected.Count == 0) { StatusText.Text = "Select maps in the map list first."; return; }
        string? folder = InputWindow.Ask(this, "Move maps", $"Folder for {selected.Count} map(s)", selected[0].Map.Folder);
        if (folder == null) return;
        folder = folder.Trim();
        RecordDefinitions("Move maps", () =>
        {
            foreach (var row in selected) row.Map.Folder = folder;
        });
        RebuildMapRows();
        _dirty = true;
        UpdateTitle();
        StatusText.Text = $"{selected.Count} map(s) moved to \"{(folder.Length > 0 ? folder : "(no folder)")}\".";
    }

    private void SelRow_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDoc is not { } doc) { StatusText.Text = "Open a map first."; return; }
        doc.Table.SelectRow(doc.Table.SelectionRect.Row0);
    }

    private void SelColumn_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDoc is not { } doc) { StatusText.Text = "Open a map first."; return; }
        doc.Table.SelectColumn(doc.Table.SelectionRect.Col0);
    }

    private void SelScreen_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDoc is not { } doc) { StatusText.Text = "Open a map first."; return; }
        doc.Table.SelectVisible();
        StatusText.Text = "Selected the cells on screen.";
    }

    private void SelNothing_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDoc is not { } doc) return;
        var r = doc.Table.SelectionRect;
        doc.Table.SelectRect(new CellRect(r.Row0, r.Col0, r.Row0, r.Col0));
        StatusText.Text = "Selection collapsed to the first cell.";
    }

    private void SelInvert_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDoc is not { } doc) { StatusText.Text = "Open a map first."; return; }
        doc.Table.InvertSelection();
        StatusText.Text = "Selection inverted.";
    }

    private void SelRestore_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDoc is not { } doc) { StatusText.Text = "Open a map first."; return; }
        StatusText.Text = doc.Table.RestoreLastSelection() ? "Previous selection restored." : "No earlier selection to restore.";
    }

    /// <summary>Saves the selected cells of the open map with the project, under a name.</summary>
    private void SaveSelection_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || ActiveDoc is not { } doc) { StatusText.Text = "Open a map first."; return; }
        var rect = doc.Table.SelectionRect;
        string? name = InputWindow.Ask(this, "Save selection", "Name (e.g. top row, idle area)", "selection " + (_project.Selections.Count + 1));
        if (string.IsNullOrWhiteSpace(name)) return;
        _project.Selections.Add(new SavedSelection
        {
            Name = name.Trim(), MapId = doc.Map.Id,
            Row0 = rect.Row0, Col0 = rect.Col0, Row1 = rect.Row1, Col1 = rect.Col1,
        });
        _dirty = true;
        UpdateTitle();
        StatusText.Text = $"Selection \"{name.Trim()}\" saved ({rect.Row1 - rect.Row0 + 1}×{rect.Col1 - rect.Col0 + 1}).";
    }

    /// <summary>Restores a saved selection on the map it was made on.</summary>
    private void LoadSelection_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || ActiveDoc is not { } doc) { StatusText.Text = "Open a map first."; return; }
        var mine = _project.Selections.Where(s => s.MapId == doc.Map.Id).ToList();
        if (mine.Count == 0)
        {
            MessageBox.Show(this, $"No saved selection for \"{doc.Map.Name}\"." + Environment.NewLine +
                                  "Save one with Selection › Save this selection.", "Load selection",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var pick = new Dialogs.PickerWindow("Load selection", "Saved selections for this map",
            mine.Select(s => new Dialogs.PickerWindow.Item(s, s.Name, s.Describe(), "")).ToList(),
            ("Name", "Cells", "")) { Owner = this };
        if (pick.ShowDialog() != true || pick.Selected is not SavedSelection chosen) return;
        doc.Table.SelectRect(new CellRect(chosen.Row0, chosen.Col0, chosen.Row1, chosen.Col1));
        StatusText.Text = $"Selection \"{chosen.Name}\" selected.";
    }

    private void SyncDefinitions_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || _project.Maps.Count == 0)
        {
            MessageBox.Show(this, "Open a project with definitions first.", "Update map list", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new OpenFileDialog
        {
            Filter = "Definitions (*.kp;*.a2l;*.dam;*.csv;*.json)|*.kp;*.a2l;*.dam;*.csv;*.json|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var incoming = MapListSync.Load(dlg.FileName, _project.Original.Image.Length);
            SyncReport report = null!;
            using (History?.Begin("Update map list"))
            {
                RecordDefinitions("Update map list from " + Path.GetFileName(dlg.FileName), () => report = MapListSync.Apply(_project, incoming));
                if (report.Changed > 0) OnEdited();
            }
            RebuildMapRows();
            MessageBox.Show(this,
                $"{Path.GetFileName(dlg.FileName)}: {report.Summary}." +
                (report.Updated.Count > 0 ? Environment.NewLine + Environment.NewLine + "Updated:" + Environment.NewLine +
                    string.Join(Environment.NewLine, report.Updated.Take(12)) : "") +
                (report.Missing.Count > 0 ? Environment.NewLine + Environment.NewLine +
                    $"{report.Missing.Count} project map(s) are not in the file and were left alone." : ""),
                "Update map list", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            MessageBox.Show(this, "Could not apply the file:" + Environment.NewLine + ex.Message,
                "Update map list", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportMapListJson_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        if (_project.Maps.Count == 0)
        {
            MessageBox.Show(this, "This project has no map definitions yet.", "Export", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new SaveFileDialog
        {
            Filter = "Map list JSON (*.json)|*.json",
            FileName = SafeName(_project.Name) + "-maps.json",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            MapListJson.Save(dlg.FileName, _project.Maps, _project.Name, _project.Info.EcuName, _project.Info.SoftwareNumber);
            var back = MapListJson.Load(dlg.FileName);
            StatusText.Text = $"{back.Maps.Count} definition(s) exported to {Path.GetFileName(dlg.FileName)} and read back.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            MessageBox.Show(this, "Could not write the file:" + Environment.NewLine + ex.Message,
                "Export JSON", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Renames maps in every project of a folder: the naming convention that changed, applied everywhere. Shows what it would
    /// do first, and leaves a .bak beside each rewritten project.
    /// </summary>
    private void RenameAcrossProjects_Click(object sender, RoutedEventArgs e)
    {
        var pick = new OpenFolderDialog { Title = "Folder with .tfp projects" };
        if (pick.ShowDialog(this) != true) return;
        string? from = InputWindow.Ask(this, "Rename maps in every project", "Search for (a wildcard keeps what it matches)", "KF");
        if (string.IsNullOrEmpty(from)) return;
        string? to = InputWindow.Ask(this, "Rename maps in every project", "Replace with (* is the matched text)", "KF_*");
        if (to == null) return;

        try
        {
            var preview = ProjectBatch.RenameMaps(pick.FolderName, from, to);
            if (preview.Changed == 0)
            {
                MessageBox.Show(this, "No map name matches that pattern.", "Rename", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var lines = preview.Files.Where(f => f.Changes.Count > 0).Take(10)
                .SelectMany(f => new[] { Path.GetFileName(f.Path) }.Concat(f.Changes.Take(4).Select(c => "    " + c)));
            if (MessageBox.Show(this,
                    $"Rename in {preview.Changed} of {preview.Files.Count} project(s)? Each gets a .bak." + Environment.NewLine +
                    Environment.NewLine + string.Join(Environment.NewLine, lines),
                    "Rename maps", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

            var done = ProjectBatch.RenameMaps(pick.FolderName, from, to, commit: true);
            StatusText.Text = $"{done.Written} project(s) renamed, backups written beside them.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException or ArgumentException)
        {
            MessageBox.Show(this, "Could not rename:" + Environment.NewLine + ex.Message, "Rename",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportXdf_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        if (_project.Maps.Count == 0)
        {
            MessageBox.Show(this, "This project has no map definitions yet.", "Export", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new SaveFileDialog
        {
            Filter = "TunerPro definition (*.xdf)|*.xdf",
            FileName = SafeName(_project.Name) + ".xdf",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            XdfExporter.Save(dlg.FileName, _project.Maps, new XdfExporter.Options
            {
                Title = _project.Name,
                Description = _project.Info.EcuName + " " + _project.Info.SoftwareNumber,
            });
            var back = XdfImporter.Load(dlg.FileName);
            var byName = _project.Maps.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First());
            int same = back.Maps.Count(m => byName.TryGetValue(m.Name, out var k) && k.Address == m.Address);
            MessageBox.Show(this,
                $"{_project.Maps.Count} definition(s) written to {Path.GetFileName(dlg.FileName)}." + Environment.NewLine +
                $"Read back: {back.Maps.Count} definition(s), {same} at the same address." +
                (back.Warnings.Count > 0 ? Environment.NewLine + back.Warnings.Count + " warning(s)." : ""),
                "Export XDF", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            MessageBox.Show(this, "Could not write the XDF:" + Environment.NewLine + ex.Message,
                "Export XDF", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportWinOlsCsv_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        if (_project.Maps.Count == 0)
        {
            MessageBox.Show(this, "This project has no map definitions yet.", "Export", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new SaveFileDialog { Filter = "WinOLS map list (*.csv)|*.csv", FileName = SafeName(_project.Name) + "-maps.csv" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            WinOlsCsv.Save(dlg.FileName, _project.Maps, new WinOlsCsv.Options
            {
                BaseAddress = _project.BaseAddress != 0 ? (int)_project.BaseAddress : 0x00800000,
            });
            StatusText.Text = _project.Maps.Count + " map definitions exported to " + Path.GetFileName(dlg.FileName) + " (WinOLS map list).";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not write the file:\n" + ex.Message, "Export", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Saves this project's definitions as a map database: one rule per map, with its position recorded relative to a
    /// text anchor found in the original so the database also fits the same software at another base address.
    /// </summary>
    /// <summary>
    /// Runs a TuneForge script over this version: selects maps, edits them, fixes checksums. The whole run is one undo
    /// step, and the report lists every command, so a script that does the wrong thing can be undone and read.
    /// </summary>
    /// <summary>
    /// The drop folder: identifies what arrived since last time and lets it be added as a version (same size) or opened as
    /// its own project. The state file lives in the folder, so a scheduled <c>tf-inspect autoimport --commit</c> and this
    /// window agree on what has been handled.
    /// </summary>
    private void AutoImport_Click(object sender, RoutedEventArgs e)
    {
        var pick = new OpenFolderDialog { Title = "Drop folder with ECU reads" };
        if (pick.ShowDialog(this) != true) return;

        MapDatabase? database = null;
        if (MessageBox.Show(this, "Check the files against a map database as well?", "Drop folder",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            var dlg = new OpenFileDialog { Filter = "TuneForge map database (*.mapdb)|*.mapdb" };
            if (dlg.ShowDialog(this) == true)
            {
                try { database = MapDatabase.Load(dlg.FileName); }
                catch (Exception ex) when (ex is IOException or FormatException)
                {
                    MessageBox.Show(this, "Could not read the database:" + Environment.NewLine + ex.Message,
                        "Drop folder", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        var window = new Dialogs.AutoImportWindow(pick.FolderName, database,
            currentImageLength: () => _project?.Original.Image.Length ?? 0,
            openFile: path => OpenAny(path),
            addVersion: (data, name) =>
            {
                if (_project == null) return;
                AddVersion(new ProjectVersion
                {
                    Name = $"From drop folder: {System.IO.Path.GetFileNameWithoutExtension(name)}",
                    Image = new BinaryImage(data),
                    Comment = "Imported from the drop folder",
                });
                StatusText.Text = $"Version added from {name}.";
            })
        { Owner = this };
        window.ShowDialog();
        if (window.HandledCount > 0) _dirty = true;
    }

    /// <summary>
    /// Identifies every binary in a folder. A map database is optional, and is used only when the user picks one, so the
    /// scan answers "what are these files" without needing a database first.
    /// </summary>
    private void ScanFolder_Click(object sender, RoutedEventArgs e)
    {
        var pick = new OpenFolderDialog { Title = "Scan a folder of ECU binaries" };
        if (pick.ShowDialog(this) != true) return;
        MapDatabase? database = null;
        if (MessageBox.Show(this, "Check the files against a map database as well?", "Scan folder",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            var dlg = new OpenFileDialog { Filter = "TuneForge map database (*.mapdb)|*.mapdb" };
            if (dlg.ShowDialog(this) == true)
            {
                try { database = MapDatabase.Load(dlg.FileName); }
                catch (Exception ex) when (ex is IOException or FormatException)
                {
                    MessageBox.Show(this, "Could not read the database:" + Environment.NewLine + ex.Message,
                        "Scan folder", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }
        new Dialogs.FolderScanWindow(pick.FolderName, database) { Owner = this }.ShowDialog();
    }

    private void RunScript_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null) return;
        var dlg = new OpenFileDialog { Filter = "TuneForge script (*.tfs)|*.tfs|All files (*.*)|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        string script;
        try { script = File.ReadAllText(dlg.FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not read the script:" + Environment.NewLine + ex.Message,
                "Script", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // dry run first: the report is the only way to see what a script would do, and it costs one pass over the maps
        var comparison = (Comparison?.Image ?? _project.Original.Image);
        var dry = new ScriptContext(Current.Image, _project.Maps) { DryRun = true, Comparison = comparison };
        dry.Checksums.AddRange(_project.Checksums);
        var preview = MapScript.Run(script, dry);
        if (!preview.Ok)
        {
            MessageBox.Show(this, preview.Report(), "Script " + Path.GetFileName(dlg.FileName),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show(this,
                preview.Report() + Environment.NewLine + Environment.NewLine + "Apply it?",
                "Script " + Path.GetFileName(dlg.FileName), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;

        var ctx = new ScriptContext(Current.Image, _project.Maps) { Comparison = comparison };
        ctx.Checksums.AddRange(_project.Checksums);
        ScriptResult result;
        using (History?.Begin("Run script " + Path.GetFileName(dlg.FileName)))
        {
            result = MapScript.Run(script, ctx);
            if (result.Ok && result.CellsChanged > 0) OnEdited();
        }
        MessageBox.Show(this, result.Report(), "Script " + Path.GetFileName(dlg.FileName), MessageBoxButton.OK,
            result.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        if (result.Ok) { UpdateChecksumBadge(); Graph.InvalidateVisual(); }
    }

    private void LearnMapDatabase_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        if (_project.Maps.Count == 0)
        {
            MessageBox.Show(this, "This project has no maps to learn from. Import an A2L, DAMOS file, map pack or map list first.",
                "Map database", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new SaveFileDialog
        {
            Filter = "TuneForge map database (*.mapdb)|*.mapdb",
            FileName = SafeName(_project.Name) + ".mapdb",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var db = MapDatabase.Learn(_project.Maps, _project.Original.Image, name: _project.Name,
                software: _project.Info.SoftwareNumber);
            db.Save(dlg.FileName);

            // learn nothing you cannot reproduce: the database has to re-find what it was learned from
            var check = db.Apply(_project.Original.Image, positionOnly: true);
            string anchorLine = db.Anchors.Count > 0
                ? "Anchor: \"" + db.Anchors[0].Text + "\"" + Environment.NewLine
                : "No anchor text was found; rules match by shape only." + Environment.NewLine;
            string missing = check.Matches.Count < db.Rules.Count
                ? Environment.NewLine + Environment.NewLine + "Some rules could not be re-found - the database is incomplete."
                : "";
            MessageBox.Show(this,
                $"{db.Rules.Count} rule(s) written to {Path.GetFileName(dlg.FileName)}." + Environment.NewLine +
                anchorLine +
                $"Re-applied to this original: {check.Matches.Count} of {db.Rules.Count} found." + missing,
                "Map database", MessageBoxButton.OK,
                check.Matches.Count == db.Rules.Count ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            MessageBox.Show(this, "Could not write the database:" + Environment.NewLine + ex.Message,
                "Map database", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { Mouse.OverrideCursor = null; }
    }

    /// <summary>
    /// Opens the rule editor: the database's rules, their fields, and a per-rule preview against this original.
    /// </summary>
    private void MapDatabaseEditor_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        var window = new Dialogs.MapDatabaseWindow(_project.Original.Image, _project.Maps) { Owner = this };
        window.ShowDialog();
        if (window.Changed && window.Database.Rules.Count > 0) _dirty = true;
    }

    /// <summary>
    /// Applies a database to every ECU read in a folder and writes a WinOLS map list per recognised file: a folder of
    /// originals in, a folder of named definition sets out, and the files it does not know listed rather than labelled.
    /// </summary>
    private void BulkMapDatabase_Click(object sender, RoutedEventArgs e)
    {
        var dbPick = new OpenFileDialog { Filter = "TuneForge map database (*.mapdb)|*.mapdb" };
        if (dbPick.ShowDialog(this) != true) return;
        MapDatabase db;
        try { db = MapDatabase.Load(dbPick.FileName); }
        catch (Exception ex) when (ex is IOException or FormatException)
        {
            MessageBox.Show(this, "Could not read the database:" + Environment.NewLine + ex.Message,
                "Map database", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var input = new OpenFolderDialog { Title = "Folder of ECU reads" };
        if (input.ShowDialog(this) != true) return;
        var output = new OpenFolderDialog { Title = "Where to write the map lists" };
        if (output.ShowDialog(this) != true) return;

        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var result = MapDatabaseBulk.Run(input.FolderName, db, output.FolderName);
            var named = result.Files.Where(f => f.Total > 0).ToList();
            string details = string.Join(Environment.NewLine, named.Take(12)
                .Select(f => $"  {Path.GetFileName(f.Path)}: {f.Total} map(s)"));
            if (named.Count > 12) details += Environment.NewLine + $"  … and {named.Count - 12} more";
            MessageBox.Show(this,
                $"\"{db.Name}\": {result.Files.Count} file(s), {result.Named} recognised, {result.Maps} map(s) named." +
                (details.Length > 0 ? Environment.NewLine + Environment.NewLine + details : "") +
                Environment.NewLine + Environment.NewLine + "Map lists written to " + output.FolderName,
                "Map database", MessageBoxButton.OK,
                result.Named > 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            MessageBox.Show(this, "Could not run the bulk apply:" + Environment.NewLine + ex.Message,
                "Map database", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { Mouse.OverrideCursor = null; }
    }

    /// <summary>
    /// Applies a map database to the original: every rule whose anchor is present is matched, and the maps it names are
    /// added to the project. Rules that only match by shape are added too, but the summary says how many, because a
    /// shape match is weaker evidence than a position match and is worth checking.
    /// </summary>
    private void ApplyMapDatabase_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        var dlg = new OpenFileDialog { Filter = "TuneForge map database (*.mapdb)|*.mapdb" };
        if (dlg.ShowDialog(this) != true) return;
        RunImport(() =>
        {
            var db = MapDatabase.Load(dlg.FileName);
            var result = db.Apply(_project.Original.Image);
            var warnings = new List<string>(result.Warnings);
            if (result.Matches.Count == 0)
                warnings.Insert(0, db.Anchors.Count > 0
                    ? $"None of the {db.Rules.Count} rules apply: '{db.Anchors[0].Text}' is not in this file, so it is a different software version."
                    : $"None of the {db.Rules.Count} rules matched this file.");
            var imported = new ImportResult();
            imported.Maps.AddRange(result.Maps);
            imported.Warnings.AddRange(warnings);
            return imported;
        }, Path.GetFileName(dlg.FileName) + " (map database)");
    }

    private void RunImport(Func<ImportResult> import, string name)
    {
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var result = import();
            int len = _project!.Original.Image.Length;
            var inside = result.Maps.Where(m => m.Address >= 0 && m.EndAddress <= len).ToList();
            int outside = result.Maps.Count - inside.Count;
            var existing = _project.Maps.Select(m => (m.Address, m.Name)).ToHashSet();
            var added = inside.Where(m => !existing.Contains((m.Address, m.Name))).ToList();
            RecordDefinitions($"Import {name}", () => _project.Maps.AddRange(added));
            foreach (var m in added) _mapRows.Add(new MapRow(m));
            _dirty = true;
            UpdateMapRowState();
            Hex.InvalidateVisual();
            UpdateTitle();
            var msg = $"{added.Count} maps imported from {name}.";
            if (inside.Count - added.Count > 0) msg += $"\n{inside.Count - added.Count} already existed.";
            if (outside > 0) msg += $"\n{outside} lie outside this binary and were skipped.";
            if (result.Warnings.Count > 0) msg += $"\n\n{result.Warnings.Count} warning(s):\n" + string.Join("\n", result.Warnings.Take(15)) + (result.Warnings.Count > 15 ? "\n…" : "");
            MessageBox.Show(this, msg, "Import", MessageBoxButton.OK, result.Warnings.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or FormatException or System.Xml.XmlException or InvalidDataException)
        {
            MessageBox.Show(this, $"Import failed:\n{ex.Message}", "Import", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    // ---------------- versions ----------------

    private void AddVersion(ProjectVersion v)
    {
        _project!.Versions.Add(v);
        RefreshVersionBoxes(v);
        _dirty = true;
        UpdateTitle();
    }

    private void RefreshVersionBoxes(ProjectVersion select)
    {
        var cmp = Comparison;
        _loading = true;
        VersionBox.ItemsSource = null;
        VersionBox.ItemsSource = _project!.Versions;
        CompareBox.ItemsSource = null;
        CompareBox.ItemsSource = _project.Versions;
        VersionBox.SelectedItem = select;
        CompareBox.SelectedItem = cmp != null && _project.Versions.Contains(cmp) && cmp != select ? cmp : _project.Original;
        _loading = false;
        ShowVersion();
    }

    private void RefreshVersionList()
    {
        if (_project == null) { VersionList.ItemsSource = null; return; }
        var orig = _project.Original.Image;
        _loading = true;
        VersionList.ItemsSource = _project.Versions.Select(v => new VersionRow(v, v.Name, v.Created.LocalDateTime.ToString("dd.MM.yy HH:mm"),
            v == _project.Original ? "—" : $"{BinaryDiff.CountDifferentBytes(orig.Span, v.Image.Span):N0} B", v.Comment)).ToList();
        VersionList.SelectedItem = ((IEnumerable<VersionRow>)VersionList.ItemsSource).FirstOrDefault(r => r.Version == Current);
        _loading = false;
    }

    private void VersionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || VersionList.SelectedItem is not VersionRow r || r.Version == Current) return;
        VersionBox.SelectedItem = r.Version;
    }

    private void NewVersion_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null) return;
        var name = InputWindow.Ask(this, "New version", "Name", $"Version {_project.Versions.Count}");
        if (string.IsNullOrEmpty(name)) return;
        AddVersion(new ProjectVersion { Name = name, Image = Current.Image.Clone(), Comment = $"Based on {Current.Name}" });
    }

    /// <summary>
    /// Inserts or removes bytes and makes the result a <b>new version</b>: every definition after the change moves with
    /// the data, definitions inside removed bytes are dropped, and ones the change cuts through are reported instead of
    /// being quietly relocated. The version you were working on is untouched, which is the point - a structural edit is
    /// the one change that cannot be undone byte by byte.
    /// </summary>
    /// <summary>
    /// Translates map names, descriptions, folders and units with a glossary file. The built-in glossary covers Bosch's
    /// German vocabulary and its written units; the file is CSV so a tuner can extend it and keep it.
    /// </summary>
    /// <summary>
    /// Opens the customer book. With a project open, a customer can be chosen for it, which sets the project's customer
    /// name - the project stores the name only, so it stays readable when the book is not there.
    /// </summary>
    /// <summary>
    /// Searches the map definitions of every `.tfp` project in a folder: "which of my originals already defines KFMIOP".
    /// A hit can be opened as a project, which is the point - the answer is only useful if it takes you to the file.
    /// </summary>
    /// <summary>
    /// Writes a properties file into every project in a folder, showing what it would change first. Each rewritten project
    /// gets a .bak beside it, because a bulk edit over a project folder needs an undo that survives closing the program.
    /// </summary>
    private void BatchProperties_Click(object sender, RoutedEventArgs e)
    {
        var propsDlg = new OpenFileDialog { Filter = "TuneForge properties (*.json)|*.json" };
        if (propsDlg.ShowDialog(this) != true) return;
        ProjectPropertiesFile properties;
        try { properties = ProjectPropertiesFile.Load(propsDlg.FileName); }
        catch (Exception ex) when (ex is IOException or FormatException)
        {
            MessageBox.Show(this, "Could not read the properties:" + Environment.NewLine + ex.Message,
                "Apply properties", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        var pick = new OpenFolderDialog { Title = "Folder with .tfp projects" };
        if (pick.ShowDialog(this) != true) return;

        try
        {
            var preview = ProjectBatch.ApplyProperties(pick.FolderName, properties);
            if (preview.Changed == 0)
            {
                MessageBox.Show(this, $"{preview.Files.Count} project(s) already match this file.", "Apply properties",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string list = string.Join(Environment.NewLine, preview.Files.Where(f => f.Changes.Count > 0).Take(12)
                .Select(f => $"  {Path.GetFileName(f.Path)}: {f.Changes.Count} change(s)"));
            if (preview.Files.Count(f => f.Changes.Count > 0) > 12) list += Environment.NewLine + "  …";
            if (MessageBox.Show(this,
                    $"Apply to {preview.Changed} of {preview.Files.Count} project(s)?" + Environment.NewLine + Environment.NewLine +
                    list + Environment.NewLine + Environment.NewLine + "Each rewritten project gets a .bak beside it.",
                    "Apply properties", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

            var done = ProjectBatch.ApplyProperties(pick.FolderName, properties, commit: true);
            StatusText.Text = $"{done.Written} project(s) updated, backups written beside them.";
            if (done.Warnings.Count > 0)
                MessageBox.Show(this, $"{done.Written} updated, {done.Warnings.Count} problem(s):" + Environment.NewLine +
                                      string.Join(Environment.NewLine, done.Warnings.Take(10)),
                    "Apply properties", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            MessageBox.Show(this, "Could not run the batch:" + Environment.NewLine + ex.Message,
                "Apply properties", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SearchProjects_Click(object sender, RoutedEventArgs e)
    {
        var folder = new OpenFolderDialog { Title = "Folder with .tfp projects" };
        if (folder.ShowDialog(this) != true) return;
        string? query = InputWindow.Ask(this, "Search map definitions", "Name, folder, description or unit (empty for all)", "");
        if (query == null) return;

        ProjectSearchResult result;
        try { result = ProjectSearch.InFolder(folder.FolderName, query); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            MessageBox.Show(this, "Could not search:" + Environment.NewLine + ex.Message, "Search projects",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (result.Warnings.Count > 0)
            StatusText.Text = $"{result.Warnings.Count} project(s) could not be read.";

        var window = new Window
        {
            Title = $"{result.Hits.Count} map(s) in {result.FilesWithHits} project(s) — \"{query}\"",
            Width = 900,
            Height = 480,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        var list = new ListView();
        var view = new System.Windows.Controls.GridView();
        foreach (var (header, binding, width) in new[]
                 {
                     ("Project", "Project", 180.0), ("Map", "MapName", 200.0), ("Where", "Where", 140.0),
                     ("Unit", "Unit", 90.0), ("File", "File", 260.0),
                 })
            view.Columns.Add(new System.Windows.Controls.GridViewColumn
            {
                Header = header, Width = width, DisplayMemberBinding = new System.Windows.Data.Binding(binding),
            });
        list.View = view;
        list.ItemsSource = result.Hits.Select(h => new
        {
            h.Project, MapName = h.Map.Name, h.Where, h.Map.Unit, File = System.IO.Path.GetFileName(h.Path), h.Path,
        }).ToList();
        list.MouseDoubleClick += (_, _) =>
        {
            if (list.SelectedItem is not { } item) return;
            var path = item.GetType().GetProperty("Path")?.GetValue(item) as string;
            if (path != null) { window.Close(); OpenAny(path); }
        };
        window.Content = list;
        window.ShowDialog();
    }

    private void Customers_Click(object sender, RoutedEventArgs e)
    {
        var window = new Dialogs.CustomerWindow(_project?.Info.Customer) { Owner = this };
        window.ShowDialog();
        if (_project == null || window.ChosenCustomer == null) return;
        RecordDefinitions("Set customer", () => _project.Info.Customer = window.ChosenCustomer);
        FillInfoForm();
        _dirty = true;
        UpdateTitle();
        StatusText.Text = $"Customer set to \"{window.ChosenCustomer}\".";
    }

    private void Translate_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || _project.Maps.Count == 0) return;
        Glossary glossary;
        var choice = MessageBox.Show(this,
            "Use the built-in German glossary?" + Environment.NewLine + Environment.NewLine +
            "Yes: Bosch's German terms and written units.   No: choose your own glossary CSV.",
            "Translate map texts", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (choice == MessageBoxResult.Cancel) return;
        if (choice == MessageBoxResult.Yes)
        {
            glossary = Glossary.BoschGerman();
        }
        else
        {
            var dlg = new OpenFileDialog { Filter = "Glossary (*.csv)|*.csv" };
            if (dlg.ShowDialog(this) != true) return;
            try { glossary = Glossary.Load(dlg.FileName); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, "Could not read the glossary:" + Environment.NewLine + ex.Message,
                    "Translate", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }

        int changed = 0;
        var before = _project.Maps.Select(m => (m.Name, m.Description, m.Folder, m.Unit)).ToList();
        RecordDefinitions("Translate map texts", () => changed = glossary.ApplyTo(_project.Maps));
        // the counting happens inside the recorded action, so a dry count is taken first for the message
        int would = 0;
        foreach (var (name, description, folder, unit) in before)
            if (glossary.Translate(name) != name || glossary.Translate(description) != description ||
                glossary.Translate(folder) != folder || glossary.Translate(unit) != unit) would++;

        RebuildMapRows();
        _dirty = true;
        StatusText.Text = would > 0
            ? $"Translated {would} map(s). Ctrl+Z undoes it."
            : "No map text matched a glossary entry.";
        if (would == 0) MessageBox.Show(this, "No map text matched a glossary entry.", "Translate",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>3D: surface, wireframe, or both. Exactly one of the three is ticked at a time.</summary>
    private void ChartStyle_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDoc is not { } d || sender is not MenuItem item || item.Tag is not string tag) return;
        d.Chart.Surface = (SurfaceStyle)int.Parse(tag, CultureInfo.InvariantCulture);
        if (item.Parent is ItemsControl parent)
            foreach (var sibling in parent.Items.OfType<MenuItem>())
                if (sibling.Tag is string t && t is "0" or "1" or "2") sibling.IsChecked = sibling == item;
        d.Chart.Refresh();
    }

    /// <summary>Grid, colour legend and surface shading - each an independent switch.</summary>
    private void ChartOption_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDoc is not { } d || sender is not MenuItem item || item.Tag is not string tag) return;
        switch (tag)
        {
            case "grid": d.Chart.ShowGrid = item.IsChecked; break;
            case "legend": d.Chart.ShowLegend = item.IsChecked; break;
            case "shade": d.Chart.Shade = item.IsChecked; break;
        }
        d.Chart.Refresh();
    }

    private void ChartFit_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDoc is not { } d || sender is not MenuItem item) return;
        bool selection = (item.Tag as string) == "selection";
        d.Chart.FitRangeTo(selection ? d.Table.SelectionRect : null);
        StatusText.Text = selection
            ? "Colour and height range taken from the selected cells."
            : "Colour and height range taken from the whole map.";
    }

    private void ChartReset_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDoc is not { } d) return;
        d.Chart.ResetView();
        d.Chart.FitRangeTo(null);
        StatusText.Text = "View reset.";
    }

    /// <summary>
    /// The numbers along the map's edges. An image axis is written into the binary (one undo step); a fixed axis is part
    /// of the definition, which is recorded on its own, so undoing puts back whichever of the two was changed.
    /// </summary>
    private void EditAxis_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null) return;
        if (SelectedMap is not { } map) { StatusText.Text = "Open a map first."; return; }
        if (CurrentIsOriginal) { StatusText.Text = "The original is read only. Select or create another version."; return; }

        var before = _defs?.Capture();
        var dlg = new AxisWindow(map, Current.Image) { Owner = this };
        if (dlg.ShowDialog() != true || !dlg.Changed) return;

        if (before != null) _defs!.Commit($"Edit the axes of {map.Name}", before);
        _dirty = true;
        OnDefinitionsRestored();
        UpdateMapRowState();
        StatusText.Text = $"Axis values updated for {map.Name}. Ctrl+Z undoes it.";
    }

    private void Structure_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null) return;
        var dlg = new Dialogs.StructureWindow(Current.Image, _project.Maps) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        int at = dlg.Offset, length = dlg.SignedLength;
        byte[] data = length > 0
            ? ImageStructure.Insert(Current.Image.Span, at, Enumerable.Repeat(dlg.Fill, length).ToArray())
            : ImageStructure.Remove(Current.Image.Span, at, -length);

        var moved = new List<(MapDefinition From, int To)>();
        var removed = new List<MapDefinition>();
        var broken = new List<MapDefinition>();
        int unchanged = 0;
        foreach (var map in _project.Maps)
        {
            var shift = ImageStructure.Shift(map.Address, map.EndAddress, at, length);
            switch (shift.Outcome)
            {
                case ShiftOutcome.Moved: moved.Add((map, shift.Address)); break;
                case ShiftOutcome.Removed: removed.Add(map); break;
                case ShiftOutcome.Broken: broken.Add(map); break;
                default: unchanged++; break;
            }
        }

        string what = length > 0 ? $"insert {length} byte(s) at 0x{at:X}" : $"delete {-length} byte(s) at 0x{at:X}";
        if (MessageBox.Show(this,
                $"Make a new version with {what}?" + Environment.NewLine + Environment.NewLine +
                $"{moved.Count} definition(s) move, {unchanged} stay, {removed.Count} are dropped, {broken.Count} are cut in half." +
                (broken.Count > 0 ? Environment.NewLine + "Cut definitions are moved but marked in their description." : "") +
                Environment.NewLine + Environment.NewLine +
                "Definitions belong to the project, so this moves them for every version; older versions will no longer " +
                "line up with them. Checksums must be corrected afterwards.",
                "Insert / delete bytes", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        // The definitions belong to the project, not to a version, so the shift is a project change and is recorded as
        // one: undoing it restores both the addresses and the maps that were dropped.
        RecordDefinitions(length > 0 ? "Insert bytes" : "Delete bytes", () =>
        {
            foreach (var (map, to) in moved) map.Address = to;
            foreach (var map in broken)
            {
                map.Address = moved.First(m => m.From == map).To;
                map.Description = (map.Description + "  [bytes inserted/removed inside this map - check it]").Trim();
            }
            foreach (var map in removed) _project.Maps.Remove(map);
        });
        _mapRows.Clear();
        foreach (var map in _project.Maps) _mapRows.Add(new MapRow(map));
        var version = new ProjectVersion
        {
            Name = $"{Current.Name} ({(length > 0 ? "insert" : "delete")} {Math.Abs(length)} @0x{at:X})",
            Image = new BinaryImage(data),
            Comment = $"From {Current.Name}: {what}",
        };
        AddVersion(version);
        UpdateMapRowState();
        StatusText.Text = $"New version '{version.Name}': {moved.Count} definition(s) moved, {removed.Count} dropped. Correct the checksums before exporting.";
    }

    private void TrimRow_Click(object sender, RoutedEventArgs e) => TrimMap(TrimAxis.Row);

    private void TrimColumn_Click(object sender, RoutedEventArgs e) => TrimMap(TrimAxis.Column);

    /// <summary>
    /// Takes one row or column out of the open map. This is a change to the file's size, not to a value, so it follows
    /// the insert/delete rules: a new version is made, every definition after the removed cells moves, and the map keeps
    /// its shape minus the row or column that went.
    /// </summary>
    private void TrimMap(TrimAxis axis)
    {
        if (_project == null || Current == null) return;
        if (SelectedMap is not { } map) { StatusText.Text = "Open a map first."; return; }

        int count = axis == TrimAxis.Row ? map.Rows : map.Columns;
        int index = axis == TrimAxis.Row ? ActiveDoc?.Table.SelectionRect.Row0 ?? 0 : ActiveDoc?.Table.SelectionRect.Col0 ?? 0;
        string what = axis == TrimAxis.Row ? "row" : "column";

        string? answer = InputWindow.Ask(this, $"Remove a {what} from {map.Name}",
            $"{what} to remove (0 to {count - 1})", Math.Clamp(index, 0, count - 1).ToString(CultureInfo.InvariantCulture));
        if (answer == null) return;
        if (!int.TryParse(answer, NumberStyles.Integer, CultureInfo.InvariantCulture, out index))
        {
            StatusText.Text = $"'{answer}' is not a {what} number.";
            return;
        }

        TrimPlan plan;
        try
        {
            plan = MapTrim.Plan(map, axis, index, _project.Maps);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, $"Remove a {what}", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var moves = new List<(MapDefinition Map, int To)>();
        var dropped = new List<MapDefinition>();
        var broken = new List<MapDefinition>();
        int unchanged = 0;
        foreach (var other in _project.Maps)
        {
            if (ReferenceEquals(other, map)) continue;
            var shift = plan.Shift(other);
            switch (shift.Outcome)
            {
                case ShiftOutcome.Removed: dropped.Add(other); break;
                case ShiftOutcome.Broken: broken.Add(other); moves.Add((other, shift.Address)); break;
                case ShiftOutcome.Moved: moves.Add((other, shift.Address)); break;
                default: unchanged++; break;
            }
        }

        string result = axis == TrimAxis.Row ? $"{map.Rows - 1} rows x {map.Columns} columns" : $"{map.Rows} rows x {map.Columns - 1} columns";
        if (MessageBox.Show(this,
                $"Make a new version with {what} {index} of '{map.Name}' removed?" + Environment.NewLine + Environment.NewLine +
                $"The file gets {plan.RemovedBytes} byte(s) smaller and every address after the removed cells moves." + Environment.NewLine +
                $"'{map.Name}' becomes {result}." +
                plan.AxisEffect switch
                {
                    AxisTrim.ImageCell => Environment.NewLine + "Its own axis loses that value too.",
                    AxisTrim.FixedValue => Environment.NewLine + "The value also goes from its fixed axis.",
                    AxisTrim.SharedImageCell => Environment.NewLine + "Its axis is shared with other maps, so its value stays where it is.",
                    _ => "",
                } + Environment.NewLine + Environment.NewLine +
                $"{moves.Count} definition(s) move, {unchanged} stay, {dropped.Count} are dropped, {broken.Count} are cut through." + Environment.NewLine +
                "Definitions belong to the project, so this moves them for every version. Checksums must be corrected afterwards.",
                $"Remove a {what}", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        byte[] data;
        try
        {
            data = plan.Apply(Current.Image.Span);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            MessageBox.Show(this, ex.Message, $"Remove a {what}", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        RecordDefinitions($"Remove {what} {index} of {map.Name}", () =>
        {
            foreach (var (m, to) in moves) m.Address = to;
            foreach (var m in broken)
                m.Description = (m.Description + $"  [a {what} was removed beside this map - check it]").Trim();
            foreach (var m in dropped) _project.Maps.Remove(m);
            plan.ApplyTo(map);
        });
        RebuildMapRows();
        var version = new ProjectVersion
        {
            Name = $"{Current.Name} (no {what} {index} of {map.Name})",
            Image = new BinaryImage(data),
            Comment = $"From {Current.Name}: removed {what} {index} of {map.Name}, {plan.RemovedBytes} byte(s) smaller",
        };
        AddVersion(version);
        UpdateMapRowState();
        StatusText.Text = $"New version '{version.Name}': {moves.Count} definition(s) moved, {dropped.Count} dropped. Correct the checksums before exporting.";
    }

    private void RenameVersion_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null || CurrentIsOriginal) return;
        var name = InputWindow.Ask(this, "Rename version", "Name", Current.Name);
        if (string.IsNullOrEmpty(name)) return;
        Current.Name = name;
        RefreshVersionBoxes(Current);
        _dirty = true;
        UpdateTitle();
    }

    private void CommentVersion_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null) return;
        var c = InputWindow.Ask(this, "Version comment", "Comment", Current.Comment);
        if (c == null) return;
        Current.Comment = c;
        RefreshVersionList();
        _dirty = true;
        UpdateTitle();
    }

    private void DeleteVersion_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null) return;
        if (CurrentIsOriginal) { MessageBox.Show(this, "The original cannot be deleted.", "Versions"); return; }
        if (MessageBox.Show(this, $"Delete version '{Current.Name}'? This cannot be undone.", "Versions", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _histories.Remove(Current);
        _project.Versions.Remove(Current);
        RefreshVersionBoxes(_project.Versions[^1]);
        _dirty = true;
        UpdateTitle();
    }

    // ---------------- checksums ----------------

    private void Checksums_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null) return;
        var w = new ChecksumWindow(_project.Checksums, Current.Image, _project.Original.Image, Presets) { Owner = this };
        using (History?.Begin("Correct checksums")) w.ShowDialog();
        if (w.Changed) OnEdited();
        UpdateChecksumBadge();
    }

    private void FixChecksums_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null) return;
        if (CurrentIsOriginal) { StatusText.Text = "The original is not modified."; return; }
        if (_project.Checksums.Count == 0) { CorrectCurrentWithReaders(); return; }
        try
        {
            int n;
            using (History?.Begin("Correct checksums")) n = ChecksumEngine.FixAll(Current.Image, _project.Checksums);
            StatusText.Text = n == 0 ? "All checksums already correct." : $"{n} checksum(s) corrected.";
            if (n > 0) OnEdited();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            MessageBox.Show(this, ex.Message, "Checksums", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void AutoChecksum_Click(object sender, RoutedEventArgs e)
    {
        _settings.AutoChecksum = AutoChecksumItem.IsChecked;
        _settings.Save();
    }

    // ---------------- library ----------------

    private TuneLibrary? Library
    {
        get
        {
            if (!Require(Feature.Library)) return null;
            if (_library != null && _library.Folder == _settings.LibraryFolder) return _library;
            try { return _library = TuneLibrary.Open(_settings.LibraryFolder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                MessageBox.Show(this, $"The library at {_settings.LibraryFolder} could not be opened:\n{ex.Message}", "Library", MessageBoxButton.OK, MessageBoxImage.Error);
                return null;
            }
        }
    }

    private void LibFind_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Library is not { } lib) return;
        Sidebar.SelectedIndex = 3; // Library tab
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var matches = lib.FindMatches(_project.Original.Image.ToArray(), _project.Info.EcuName, _project.Info.SoftwareNumber);
            LibMatches.ItemsSource = matches.Select(m => new LibRow(m, m.Score == 100 ? "100 %" : $"{m.Score} %",
                m.Score >= 95 ? Theme.Status(BadgeKind.Good) : m.Score >= 80 ? Theme.Status(BadgeKind.Warning) : Theme.InkMuted,
                m.Entry.Title, m.Entry.OptionsText)).ToList();
            LibResult.Text = matches.Count == 0
                ? $"No similar originals among {lib.Entries.Count} library entries."
                : $"{matches.Count} match(es) among {lib.Entries.Count} entries. Select one and apply it.";
            if (matches.Count > 0) LibMatches.SelectedIndex = 0;
        }
        finally { Mouse.OverrideCursor = null; }
    }

    private void LibApply_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Library is not { } lib) return;
        if (LibMatches.SelectedItem is not LibRow row) { LibResult.Text = "Find matches first, then select one."; return; }
        // Checksum locations that are verified on this original are recalculated afterwards, so they must not block the patch.
        var setup = ChecksumSetupForOriginal();
        var result = lib.TryApply(row.Match.Entry, _project.Original.Image.ToArray(), setup.SelectMany(BatchProcessor.StoreRanges));
        if (!result.Ok)
        {
            LibResult.Text = "Not applied: " + result.Reason;
            MessageBox.Show(this, $"The tune '{row.Match.Entry.Title}' cannot be applied safely to this original:\n\n{result.Reason}\n\nIt has to be tuned by hand (you can still compare against it by importing the library file as a version).",
                "Library", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var v = new ProjectVersion { Name = $"Library: {row.Match.Entry.Title}", Comment = $"Applied from library ({row.Match.Label}, {row.Match.Score} %). {result.Reason}", Image = new BinaryImage(result.Data!) };
        AddVersion(v);
        if (setup.Count > 0)
        {
            using (History?.Begin("Correct checksums")) ChecksumEngine.FixAll(v.Image, setup);
            OnEdited();
        }
        lib.MarkUsed(row.Match.Entry);
        LibResult.Text = $"Applied: {result.Ranges} region(s), {result.Bytes:N0} bytes. Review the changes below before delivering.";
    }

    private void LibAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null || Library is not { } lib) return;
        if (CurrentIsOriginal) { MessageBox.Show(this, "Select the tuned version first — the library stores original → tuned pairs.", "Library"); return; }
        if (Current.Image.Length != _project.Original.Image.Length) { MessageBox.Show(this, "The version must have the same size as the original.", "Library"); return; }
        ReadInfoForm();
        var i = _project.Info;
        var entry = new LibraryEntry
        {
            Title = $"{_project.Name} {Current.Name}".Trim(),
            Vehicle = string.Join(" ", new[] { i.Make, i.Model, i.Engine }.Where(s => s.Length > 0)),
            Ecu = i.EcuName,
            HardwareNumber = i.HardwareNumber,
            SoftwareNumber = i.SoftwareNumber,
        };
        if (new LibraryEntryWindow(entry) { Owner = this }.ShowDialog() != true) return;
        try
        {
            var stored = lib.Add(_project.Original.Image.ToArray(), Current.Image.ToArray(), entry);
            StatusText.Text = stored == entry ? $"Added '{entry.Title}' to the library ({lib.Entries.Count} entries)." : $"This exact pair is already in the library as '{stored.Title}'.";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "Library", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void LibManage_Click(object sender, RoutedEventArgs e)
    {
        if (Library is { } lib) new LibraryManagerWindow(lib) { Owner = this }.ShowDialog();
    }

    private void LibFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Choose the tuning library folder (can be a shared network folder)", InitialDirectory = _settings.LibraryFolder };
        if (dlg.ShowDialog(this) != true) return;
        _settings.LibraryFolder = dlg.FolderName;
        _settings.Save();
        _library = null;
        LibFolderText.Text = "Library: " + _settings.LibraryFolder;
        StatusText.Text = $"Library folder set to {dlg.FolderName}.";
    }

    // ---------------- command palette ----------------

    private void Palette_Click(object sender, RoutedEventArgs e)
    {
        _paletteAll = BuildPaletteItems();
        PaletteOverlay.Visibility = Visibility.Visible;
        PaletteText.Text = "";
        FilterPalette();
        Dispatcher.BeginInvoke(() => PaletteText.Focus());
    }

    private List<PaletteItem> BuildPaletteItems()
    {
        var items = new List<PaletteItem>
        {
            new("New project from binary", "Ctrl+N", "", () => NewFromBinary_Click(this, new())),
            new("Open project", "Ctrl+O", "", () => Open_Click(this, new())),
        };
        if (_project != null)
        {
            items.AddRange(
            [
                new("Save", "Ctrl+S", "", () => Save_Click(this, new())),
                new("Export current version as .bin", "", "", () => ExportBin_Click(this, new())),
                new("Undo", "Ctrl+Z", "", () => Undo_Click(this, new())),
                new("Redo", "Ctrl+Y", "", () => Redo_Click(this, new())),
                new("Compare with another map", "Maps", "", () => CompareWithMap_Click(this, new())),
                new("Find copies of this map", "Maps", "", () => FindCopies_Click(this, new())),
                new("Write this map to its copies", "Maps", "", () => WriteToCopies_Click(this, new())),
                new("Theme: light", "View", "", () => SetTheme(ThemeChoice.Light)),
                new("Theme: dark", "View", "", () => SetTheme(ThemeChoice.Dark)),
                new("Find in binary", "Ctrl+F", "", () => Find_Click(this, new())),
                new("Go to address", "Ctrl+G", "", () => GoTo_Click(this, new())),
                new("New map at hex cursor", "K", "", () => NewMap_Click(this, new())),
                new("Find potential maps", "", "", () => FindMaps_Click(this, new())),
                new("Import TunerPro XDF", "", "", () => ImportXdf_Click(this, new())),
                new("Import A2L", "", "", () => ImportA2l_Click(this, new())),
                new("Import DAMOS", "", "", () => ImportDamos_Click(this, new())),
                new("Import WinOLS .kp", "", "", () => ImportKp_Click(this, new())),
                new("Import WinOLS map list", "", "", () => ImportWinOlsCsv_Click(this, new())),
                new("Import WinOLS .kp", "", "", () => ImportKp_Click(this, new())),
                new("New version", "", "", () => NewVersion_Click(this, new())),
                new("Manage checksums", "", "", () => Checksums_Click(this, new())),
                new("Correct checksums now", "", "", () => FixChecksums_Click(this, new())),
                new("Library: find matches", "", "", () => LibFind_Click(this, new())),
                new("Library: add current version", "", "", () => LibAdd_Click(this, new())),
                new("Batch processing", "", "", () => Batch_Click(this, new())),
                new("Checksums: auto-detect / presets", "", "", () => Checksums_Click(this, new())),
                new("Show hex view", "", "", () => Docs.SelectedItem = HexTab),
                new("Show project details", "", "", () => Docs.SelectedItem = InfoTab),
            ]);
            items.AddRange(_project.Maps.Select(m => new PaletteItem(m.Name, $"{m.Folder}  0x{m.Address:X}", "", () => OpenMap(m))));
        }
        return items;
    }

    private void FilterPalette()
    {
        string q = PaletteText.Text.Trim();
        var list = q.Length == 0
            ? _paletteAll.Take(60).ToList()
            : _paletteAll.Select(i => (i, s: FuzzyScore(i.Title + " " + i.Hint, q))).Where(t => t.s > 0).OrderByDescending(t => t.s).Take(60).Select(t => t.i).ToList();
        PaletteList.ItemsSource = list;
        if (list.Count > 0) PaletteList.SelectedIndex = 0;
    }

    /// <summary>Subsequence match: every query character must appear in order. Contiguous and word-start hits score higher.</summary>
    internal static int FuzzyScore(string text, string query)
    {
        int ti = 0, score = 0, run = 0;
        string t = text.ToLowerInvariant(), q = query.ToLowerInvariant();
        if (t.Contains(q)) return 1000 - t.IndexOf(q, StringComparison.Ordinal);
        foreach (char c in q)
        {
            if (c == ' ') continue;
            int found = t.IndexOf(c, ti);
            if (found < 0) return 0;
            run = found == ti ? run + 1 : 0;
            score += 1 + run * 3 + (found == 0 || !char.IsLetterOrDigit(t[found - 1]) ? 5 : 0);
            ti = found + 1;
        }
        return score;
    }

    private void PaletteText_TextChanged(object sender, TextChangedEventArgs e) => FilterPalette();

    private void PaletteText_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        int n = PaletteList.Items.Count;
        switch (e.Key)
        {
            case Key.Down when n > 0:
                PaletteList.SelectedIndex = (PaletteList.SelectedIndex + 1) % n;
                PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                e.Handled = true;
                break;
            case Key.Up when n > 0:
                PaletteList.SelectedIndex = (PaletteList.SelectedIndex - 1 + n) % n;
                PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter:
                RunPaletteSelection();
                e.Handled = true;
                break;
            case Key.Escape:
                ClosePalette();
                e.Handled = true;
                break;
        }
    }

    private void PaletteList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => RunPaletteSelection();

    private void RunPaletteSelection()
    {
        if (PaletteList.SelectedItem is not PaletteItem item) return;
        ClosePalette();
        item.Run();
    }

    private void ClosePalette() => PaletteOverlay.Visibility = Visibility.Collapsed;

    private void PaletteOverlay_MouseDown(object sender, MouseButtonEventArgs e) => ClosePalette();

    private void PaletteBox_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    // ---------------- project info tab ----------------

    private readonly Dictionary<string, TextBox> _info = [];

    private static readonly (string Key, string Label)[] InfoFields =
    [
        ("Name", "Project name"), ("VehicleType", "Vehicle type"), ("Make", "Make"), ("Model", "Model"), ("Engine", "Engine"),
        ("EcuManufacturer", "ECU manufacturer"), ("EcuName", "ECU"), ("HardwareNumber", "Hardware number"),
        ("SoftwareNumber", "Software number"), ("Customer", "Customer"), ("Notes", "Notes"),
    ];

    private void BuildInfoForm()
    {
        int row = 0;
        foreach (var (key, label) in InfoFields)
        {
            InfoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Margin = new Thickness(0, 6, 8, 6), VerticalAlignment = VerticalAlignment.Top, Foreground = (Brush)FindResource("Muted") };
            var t = new TextBox { Margin = new Thickness(0, 3, 0, 3), Padding = new Thickness(4) };
            if (key == "Notes") { t.AcceptsReturn = true; t.TextWrapping = TextWrapping.Wrap; t.MinHeight = 110; }
            t.TextChanged += (_, _) => { if (!_loading && _project != null) { _dirty = true; UpdateTitle(); } };
            Grid.SetRow(l, row);
            Grid.SetRow(t, row);
            Grid.SetColumn(t, 1);
            InfoGrid.Children.Add(l);
            InfoGrid.Children.Add(t);
            _info[key] = t;
            row++;
        }
    }

    private void FillInfoForm()
    {
        if (_project == null) return;
        _loading = true;
        var i = _project.Info;
        _info["Name"].Text = _project.Name;
        _info["VehicleType"].Text = i.VehicleType; _info["Make"].Text = i.Make; _info["Model"].Text = i.Model; _info["Engine"].Text = i.Engine;
        _info["EcuManufacturer"].Text = i.EcuManufacturer; _info["EcuName"].Text = i.EcuName; _info["HardwareNumber"].Text = i.HardwareNumber;
        _info["SoftwareNumber"].Text = i.SoftwareNumber; _info["Customer"].Text = i.Customer; _info["Notes"].Text = i.Notes;
        _loading = false;
    }

    private void ReadInfoForm()
    {
        if (_project == null) return;
        var i = _project.Info;
        if (_info["Name"].Text.Trim().Length > 0) _project.Name = _info["Name"].Text.Trim();
        i.VehicleType = _info["VehicleType"].Text; i.Make = _info["Make"].Text; i.Model = _info["Model"].Text; i.Engine = _info["Engine"].Text;
        i.EcuManufacturer = _info["EcuManufacturer"].Text; i.EcuName = _info["EcuName"].Text; i.HardwareNumber = _info["HardwareNumber"].Text;
        i.SoftwareNumber = _info["SoftwareNumber"].Text; i.Customer = _info["Customer"].Text; i.Notes = _info["Notes"].Text;
    }

    // ---------------- help ----------------

    private void Shortcuts_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "General\n" +
        "  Ctrl+P                   command palette (maps and commands)\n" +
        "  Ctrl+Z / Ctrl+Y          undo / redo\n" +
        "  Ctrl+F, F3, Shift+F3     find in binary, next, previous\n" +
        "  Ctrl+G                   go to address\n" +
        "  Ctrl+W                   close map tab\n\n" +
        "Map table\n" +
        "  type a number + Enter    set selected cells\n" +
        "  + / −  (Shift = ×10)     one raw step up/down\n" +
        "  Shift+arrows / drag      select cells\n" +
        "  Ctrl+A / Ctrl+C / Ctrl+V select all / copy / paste (WinOLS & Excel text)\n\n" +
        "Hex view\n" +
        "  0–9, A–F                 overwrite byte\n" +
        "  K                        new map at cursor / selection\n\n" +
        "Map list\n" +
        "  Enter / double-click     open map    F2 properties    Del delete",
        "Keyboard shortcuts");

    private void About_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        $"TuneForge {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}\nECU calibration editor (development build).\n\nWorking name — product name to be decided.",
        "About TuneForge");
}


