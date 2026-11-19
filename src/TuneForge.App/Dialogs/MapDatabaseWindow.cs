using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.App.Dialogs;

/// <summary>
/// The rule editor: the list on the left, the selected rule's fields on the right, and a preview that says, for every
/// rule, whether it fires on the open original and where. The preview runs the same <see cref="MapDatabase.ApplyRule"/>
/// the bulk apply uses, so what it shows is what a run will do - there is no second implementation to drift.
/// </summary>
public sealed class MapDatabaseWindow : Window
{
    public sealed record Row(string Name, string Shape, string Factor, string Delta, string Preview);

    private readonly BinaryImage _original;
    private readonly IReadOnlyList<MapDefinition> _maps;
    private readonly TextBox _file = new() { IsReadOnly = true, Margin = new Thickness(0, 0, 8, 0), MinWidth = 380 };
    private readonly ListView _list = new();
    private readonly StackPanel _fields = new() { Margin = new Thickness(12, 8, 12, 8) };
    private readonly TextBlock _status = new() { Margin = new Thickness(12, 0, 12, 8), TextWrapping = TextWrapping.Wrap };
    private readonly Dictionary<string, TextBox> _editors = new(StringComparer.Ordinal);

    private MapDatabase _database = new();
    private MapRule? _selected;
    private List<Row> _rows = [];
    private bool _dirty;

    public MapDatabaseWindow(BinaryImage original, IReadOnlyList<MapDefinition>? maps = null)
    {
        _original = original;
        _maps = maps ?? [];
        Title = "Map database";
        Width = 1080;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        // ---- toolbar
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10) };
        void B(string text, Action action, string tip = "")
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0) };
            if (tip.Length > 0) b.ToolTip = tip;
            b.Click += (_, _) => action();
            bar.Children.Add(b);
        }
        B("Open…", Open, "Open a .mapdb");
        B("Save", Save);
        B("Save as…", SaveAs);
        B("Preview on this original", Preview, "Which of these rules fire on the open file, and where");
        B("Add rule from map…", AddFromProjectMap, "Create a rule from a map of this project, positioned from the anchor");
        B("Delete rule", DeleteRule);
        B("Close", Close);

        // ---- rule list
        var view = new GridView();
        foreach (var (header, path, width) in new[]
                 {
                     ("Rule", nameof(Row.Name), 220.0), ("Shape", nameof(Row.Shape), 80.0),
                     ("Factor", nameof(Row.Factor), 80.0), ("Delta", nameof(Row.Delta), 90.0),
                     ("Preview", nameof(Row.Preview), 320.0),
                 })
            view.Columns.Add(new GridViewColumn { Header = header, Width = width, DisplayMemberBinding = new Binding(path) });
        _list.View = view;
        _list.SelectionChanged += (_, _) => ShowSelected();

        // ---- detail editor
        foreach (var (key, label) in new[]
                 {
                     ("Name", "Map name"), ("Folder", "Folder"), ("Unit", "Unit"),
                     ("Columns", "Columns"), ("Rows", "Rows"),
                     ("Factor", "Factor"), ("Offset", "Offset"),
                     ("Delta", "Address delta"), ("MinRaw", "Min raw"), ("MaxRaw", "Max raw"),
                 })
        {
            var box = new TextBox { Width = 260, Margin = new Thickness(0, 0, 0, 6) };
            _editors[key] = box;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
            row.Children.Add(new TextBlock { Text = label, Width = 100, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(box);
            _fields.Children.Add(row);
        }
        var apply = new Button { Content = "Apply to rule", Padding = new Thickness(12, 3, 12, 3), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(100, 6, 0, 0) };
        apply.Click += (_, _) => ApplyFields();
        _fields.Children.Add(apply);
        _fields.Children.Add(new TextBlock
        {
            Text = "Address delta is the distance from the end of the rule's anchor text. Leave it empty to match by shape " +
                   "and value range instead.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(100, 8, 0, 0), MaxWidth = 320,
        });

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var scroll = new ScrollViewer { Content = _fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(scroll, 1);
        split.Children.Add(_list);
        split.Children.Add(scroll);

        var top = new DockPanel { Margin = new Thickness(12, 10, 12, 0) };
        top.Children.Add(new TextBlock { Text = "Database", Width = 80, VerticalAlignment = VerticalAlignment.Center });
        top.Children.Add(_file);
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        dock.Children.Add(bar);
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        DockPanel.SetDock(_status, Dock.Top);
        dock.Children.Add(_status);
        dock.Children.Add(split);
        Content = dock;

        Fill();
    }

    /// <summary>The database and whether it changed, for the caller to use if it wants to.</summary>
    public MapDatabase Database => _database;
    public bool Changed => _dirty;

    private void Open()
    {
        var dlg = new OpenFileDialog { Filter = "TuneForge map database (*.mapdb)|*.mapdb" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _database = MapDatabase.Load(dlg.FileName);
            _file.Text = dlg.FileName;
            _dirty = false;
            Fill();
        }
        catch (Exception ex) when (ex is IOException or FormatException)
        {
            MessageBox.Show(this, "Could not read the database:" + Environment.NewLine + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Save()
    {
        if (_file.Text.Length == 0 || !File.Exists(_file.Text)) { SaveAs(); return; }
        Write(_file.Text);
    }

    private void SaveAs()
    {
        var dlg = new SaveFileDialog { Filter = "TuneForge map database (*.mapdb)|*.mapdb", FileName = "database.mapdb" };
        if (dlg.ShowDialog(this) != true) return;
        Write(dlg.FileName);
    }

    private void Write(string path)
    {
        try
        {
            _database.Save(path);
            _file.Text = path;
            _dirty = false;
            _status.Text = $"Saved {_database.Rules.Count} rule(s) to {path}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not write the database:" + Environment.NewLine + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Fill()
    {
        if (_database.Rules.Count == 0)
        {
            _status.Text = "No database is open. Open one, or add rules from this project's maps.";
        }
        _rows = _database.Rules.Select(r => new Row(
            r.MapName,
            $"{r.Columns}x{r.Rows}",
            r.Factor.ToString("0.####", CultureInfo.InvariantCulture),
            r.AddressDelta?.ToString("+#;-#;0", CultureInfo.InvariantCulture) ?? "-",
            "")).ToList();
        _list.ItemsSource = _rows;
        if (_rows.Count > 0) _list.SelectedIndex = 0;
    }

    /// <summary>
    /// Preview: every rule is run against the open original with the same code the apply uses, and the list says per rule
    /// whether it fired and where. Rules that fail are not hidden - they are the ones worth fixing.
    /// </summary>
    private void Preview()
    {
        if (_database.Rules.Count == 0) return;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            int fired = 0;
            int byPosition = 0, byShape = 0;
            for (int i = 0; i < _database.Rules.Count && i < _rows.Count; i++)
            {
                var rule = _database.Rules[i];
                var hit = _database.ApplyRule(rule, _original);
                string text;
                if (hit == null)
                {
                    text = rule.AddressDelta != null && rule.PrimaryAnchor.Length > 0
                        ? "no match - anchor or data wrong for this file"
                        : "no match";
                }
                else
                {
                    fired++;
                    if (hit.Kind == RuleMatchKind.Position) byPosition++; else byShape++;
                    text = $"0x{hit.Map.Address:X6}  {hit.Kind}  score {hit.Score}";
                }
                _rows[i] = _rows[i] with { Preview = text };
            }
            _list.ItemsSource = null;
            _list.ItemsSource = _rows;
            _status.Text = $"{fired} of {_database.Rules.Count} rule(s) fire on this original " +
                           $"({byPosition} by position, {byShape} by shape)." +
                           (_database.Anchors.Count > 0 ? $"  Anchor: \"{_database.Anchors[0].Text}\"" : "  No anchor: shape matching only.");
        }
        finally { Mouse.OverrideCursor = null; }
    }

    private void ShowSelected()
    {
        int index = _list.SelectedIndex;
        _selected = index >= 0 && index < _database.Rules.Count ? _database.Rules[index] : null;
        var rule = _selected;
        void Set(string key, string value) => _editors[key].Text = value;
        if (rule == null)
        {
            foreach (var box in _editors.Values) box.Text = "";
            return;
        }
        Set("Name", rule.MapName);
        Set("Folder", rule.Folder);
        Set("Unit", rule.Unit);
        Set("Columns", rule.Columns.ToString(CultureInfo.InvariantCulture));
        Set("Rows", rule.Rows.ToString(CultureInfo.InvariantCulture));
        Set("Factor", rule.Factor.ToString("0.########", CultureInfo.InvariantCulture));
        Set("Offset", rule.Offset.ToString("0.########", CultureInfo.InvariantCulture));
        Set("Delta", rule.AddressDelta?.ToString(CultureInfo.InvariantCulture) ?? "");
        Set("MinRaw", rule.MinRaw?.ToString(CultureInfo.InvariantCulture) ?? "");
        Set("MaxRaw", rule.MaxRaw?.ToString(CultureInfo.InvariantCulture) ?? "");
    }

    private void ApplyFields()
    {
        if (_selected == null) return;
        try
        {
            _selected.MapName = _editors["Name"].Text.Trim();
            _selected.Folder = _editors["Folder"].Text.Trim();
            _selected.Unit = _editors["Unit"].Text.Trim();
            _selected.Columns = PositiveInt(_editors["Columns"].Text, _selected.Columns);
            _selected.Rows = PositiveInt(_editors["Rows"].Text, _selected.Rows);
            _selected.Factor = Number(_editors["Factor"].Text, _selected.Factor);
            _selected.Offset = Number(_editors["Offset"].Text, _selected.Offset);
            _selected.AddressDelta = _editors["Delta"].Text.Trim() is { Length: > 0 } delta ? (int)Number(delta, 0) : null;
            _selected.MinRaw = _editors["MinRaw"].Text.Trim() is { Length: > 0 } min ? (int)Number(min, 0) : null;
            _selected.MaxRaw = _editors["MaxRaw"].Text.Trim() is { Length: > 0 } max ? (int)Number(max, 0) : null;
            _dirty = true;
            Fill();
            _status.Text = "Rule updated. Preview it before saving.";
        }
        catch (FormatException ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// One rule from one map of the open project - "create a rule from this selection". Whatever the map came from (a
    /// description file, the map finder, or cells drawn in the hex dump and turned into a map) already has the shape, the
    /// address and the raw values a rule needs; the anchor is the database's, or the best one in the file.
    /// </summary>
    private void AddFromProjectMap()
    {
        if (_maps.Count == 0)
        {
            MessageBox.Show(this, "This window was opened without a project, so there are no maps to learn a rule from." +
                                  Environment.NewLine + Environment.NewLine +
                                  "Open a project and use Map database › rules editor, where 'Add rule from map…' lists its maps.",
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var items = _maps
            .OrderBy(m => m.Folder, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(m => new PickerWindow.Item(m, m.Name, $"{m.Columns}x{m.Rows}", $"0x{m.Address:X}"))
            .ToList();
        var picker = new PickerWindow("Add a rule from a map", "Which map should become a rule?", items,
            ("Map", "Shape", "Address"), "Add rule") { Owner = this };
        if (picker.ShowDialog() != true || picker.Selected is not MapDefinition map) return;

        var rule = _database.AddRule(map, _original);
        if (rule == null)
        {
            MessageBox.Show(this, $"'{map.Name}' does not fit inside this image, so it cannot be learned from it.",
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _dirty = true;
        Fill();
        _list.SelectedItem = _rows.FirstOrDefault(r => r.Name == rule.MapName);
        _status.Text = $"Added '{rule.MapName}' ({rule.Columns}x{rule.Rows}, " +
                       $"{(rule.AddressDelta is { } d ? $"delta {d:+#;-#;0}" : "shape only")}) — " +
                       $"{_database.Rules.Count} rule(s). Preview to see where it fires.";
    }

    private void DeleteRule()
    {
        int index = _list.SelectedIndex;
        if (index < 0 || index >= _database.Rules.Count) return;
        string name = _database.Rules[index].MapName;
        if (MessageBox.Show(this, $"Delete the rule for \"{name}\"?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _database.Rules.RemoveAt(index);
        _dirty = true;
        Fill();
    }

    private static int PositiveInt(string text, int fallback) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v > 0 ? v : fallback;

    private static double Number(string text, double fallback) => text.Trim() switch
    {
        "" => fallback,
        var s when s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) =>
            long.Parse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
        var s => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture),
    } is var value ? value : throw new FormatException("Not a number: " + text);
}
