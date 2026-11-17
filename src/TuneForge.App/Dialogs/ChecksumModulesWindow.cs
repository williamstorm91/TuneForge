using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TuneForge.Core.Checksums;

namespace TuneForge.App.Dialogs;

/// <summary>
/// Lists the installed checksum modules (built-in CRC catalogue, definition files, plugin DLLs) and creates new
/// CRC or sum modules without code.
/// </summary>
public sealed class ChecksumModulesWindow : Window
{
    public static string Folder => Path.Combine(AppSettings.Folder, "ChecksumModules");

    private readonly ListView _list = new();
    private readonly TextBlock _messages = new() { Margin = new Thickness(10, 0, 10, 6), TextWrapping = TextWrapping.Wrap };

    public sealed record Row(string Name, string Family, string Source, string Origin, string Size, string Description)
    {
        public string FamilyGroup => string.IsNullOrWhiteSpace(Family) ? "Generic / unclassified" : Family;
    }

    public ChecksumModulesWindow()
    {
        Title = "Checksum modules";
        Width = 900;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var view = new GridView();
        foreach (var (h, p, w) in new[] { ("Module", "Name", 180.0), ("ECU family", "Family", 150.0), ("Source", "Source", 90.0), ("File", "Origin", 110.0), ("Size", "Size", 48.0), ("Description", "Description", 300.0) })
            view.Columns.Add(new GridViewColumn { Header = h, Width = w, DisplayMemberBinding = new Binding(p) });
        _list.View = view;

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10) };
        void B(string text, Action a, string tip = "")
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0) };
            if (tip.Length > 0) b.ToolTip = tip;
            b.Click += (_, _) => a();
            bar.Children.Add(b);
        }
        B("New CRC module…", NewCrc, "Any CRC in the Rocksoft model: width, polynomial, initial value, reflection, final XOR; family is descriptive and does not prove compatibility");
        B("New sum module…", NewSum, "Sum or XOR of 8/16/32-bit words, optional end-around carry; family is descriptive and does not prove compatibility");
        B("Open folder", OpenFolder, "Put *.json module definitions and plugin *.dll files here");
        B("Reload", Reload);
        B("Close", Close);
        _messages.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        dock.Children.Add(bar);
        var intro = new TextBlock
        {
            Text = $"Modules are grouped by declared ECU family. A family label is metadata, not proof that the module suits a ROM: only verified checksums count. Definition files (*.json) and plugin assemblies (*.dll implementing TuneForge.Core.Checksums.IChecksumModule) are loaded from {Folder}. DLL plugins run with the app's full permissions; only install trusted code.",
            Margin = new Thickness(10, 8, 10, 4),
            TextWrapping = TextWrapping.Wrap,
        };
        DockPanel.SetDock(intro, Dock.Top);
        dock.Children.Add(intro);
        DockPanel.SetDock(_messages, Dock.Top);
        dock.Children.Add(_messages);
        dock.Children.Add(_list);
        Content = dock;
        Fill();
    }

    private void Fill()
    {
        _list.ItemsSource = ChecksumModules.All.Select(e => new Row(e.Module.Name, e.Module.Family, e.Source switch
        {
            ModuleSource.BuiltIn => "Built in",
            ModuleSource.DefinitionFile => "Definition",
            _ => "Plugin",
        }, e.Origin, $"{e.Module.ResultSize * 8} bit", e.Module.Description)).ToList();
        if (_list.ItemsSource != null)
            CollectionViewSource.GetDefaultView(_list.ItemsSource).GroupDescriptions.Add(new PropertyGroupDescription(nameof(Row.FamilyGroup)));
        var msgs = ChecksumModules.LoadMessages;
        _messages.Text = msgs.Count == 0 ? "" : "Problems while loading: " + string.Join("  •  ", msgs);
    }

    private void Reload()
    {
        ChecksumModules.Load(Folder);
        Fill();
    }

    private void OpenFolder()
    {
        Directory.CreateDirectory(Folder);
        Process.Start(new ProcessStartInfo { FileName = Folder, UseShellExecute = true });
    }

    private void NewCrc()
    {
        var w = new CrcModuleWindow { Owner = this };
        if (w.ShowDialog() != true) return;
        Save(w.Definition);
        var m = (CrcModule)w.Definition.Build();
        MessageBox.Show(this, $"Module '{m.Name}' saved.\nCheck value (CRC of \"123456789\"): 0x{m.Check():X}", Title);
    }

    private void NewSum()
    {
        var w = new SumModuleWindow { Owner = this };
        if (w.ShowDialog() != true) return;
        Save(w.Definition);
    }

    private void Save(ChecksumModuleDefinition def)
    {
        try
        {
            ChecksumModules.SaveDefinition(Folder, def);
            Fill();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            MessageBox.Show(this, $"Could not save the module: {ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

public sealed class CrcModuleWindow : FormWindow
{
    private readonly TextBox _name, _family, _poly, _init, _xor;
    private readonly ComboBox _width;
    private readonly CheckBox _refIn, _refOut;
    private readonly TextBlock _check = new();

    public ChecksumModuleDefinition Definition { get; private set; } = new();

    public CrcModuleWindow() : base("New CRC module", 440)
    {
        _name = Field("Name", "CRC-16/My ECU");
        _family = Field("ECU family (metadata)", "e.g. Bosch EDC17 or Bosch ME7.x");
        _width = Add("Width", new ComboBox { ItemsSource = new[] { 8, 16, 24, 32 }, SelectedItem = 16 });
        _poly = Field("Polynomial", "0x1021");
        _init = Field("Initial value", "0xFFFF");
        _refIn = Check("Reflect input", false);
        _refOut = Check("Reflect output", false);
        _xor = Field("Final XOR", "0x0");
        Add("Check value", _check);
        foreach (var tb in new[] { _poly, _init, _xor }) tb.TextChanged += (_, _) => UpdateCheck();
        _width.SelectionChanged += (_, _) => UpdateCheck();
        _refIn.Click += (_, _) => UpdateCheck();
        _refOut.Click += (_, _) => UpdateCheck();
        UpdateCheck();
    }

    private ChecksumModuleDefinition Current() => new()
    {
        Type = "crc", Name = _name.Text.Trim(), Family = _family.Text.Trim(), Width = (int)_width.SelectedItem, Poly = _poly.Text.Trim(), Init = _init.Text.Trim(),
        RefIn = _refIn.IsChecked == true, RefOut = _refOut.IsChecked == true, XorOut = _xor.Text.Trim(),
    };

    private void UpdateCheck()
    {
        try { _check.Text = $"0x{((CrcModule)Current().Build()).Check():X}  of \"123456789\""; }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException) { _check.Text = "—"; }
    }

    protected override string? Validate()
    {
        if (string.IsNullOrWhiteSpace(_name.Text)) return "Enter a name.";
        var d = Current();
        try { d.Build(); }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException) { return $"Invalid value: {ex.Message} Use 0x… for hex."; }
        if (ChecksumModules.All.Any(e => e.Module.Name == d.Name && e.Source != ModuleSource.DefinitionFile)) return "A built-in or plugin module already has this name.";
        Definition = d;
        return null;
    }
}

public sealed class SumModuleWindow : FormWindow
{
    private readonly TextBox _name, _family;
    private readonly ComboBox _word, _result;
    private readonly CheckBox _xor, _carry;

    public ChecksumModuleDefinition Definition { get; private set; } = new();

    public SumModuleWindow() : base("New sum module", 420)
    {
        _name = Field("Name", "My sum");
        _family = Field("ECU family (metadata)", "e.g. Bosch EDC17 or Bosch ME7.x");
        _word = Add("Word size (bytes)", new ComboBox { ItemsSource = new[] { 1, 2, 4 }, SelectedItem = 2 });
        _result = Add("Result size (bytes)", new ComboBox { ItemsSource = new[] { 1, 2, 4 }, SelectedItem = 2 });
        _xor = Check("XOR instead of add", false);
        _carry = Check("End-around carry (one's complement)", false);
    }

    protected override string? Validate()
    {
        if (string.IsNullOrWhiteSpace(_name.Text)) return "Enter a name.";
        var d = new ChecksumModuleDefinition
        {
            Type = "sum", Name = _name.Text.Trim(), Family = _family.Text.Trim(), WordSize = (int)_word.SelectedItem, ResultSize = (int)_result.SelectedItem,
            Xor = _xor.IsChecked == true, EndAroundCarry = _carry.IsChecked == true,
        };
        if (ChecksumModules.All.Any(e => e.Module.Name == d.Name && e.Source != ModuleSource.DefinitionFile)) return "A built-in or plugin module already has this name.";
        Definition = d;
        return null;
    }
}
