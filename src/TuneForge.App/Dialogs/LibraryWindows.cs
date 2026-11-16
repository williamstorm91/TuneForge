using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TuneForge.Core.Library;

namespace TuneForge.App.Dialogs;

/// <summary>Metadata for a new library pair.</summary>
public sealed class LibraryEntryWindow : FormWindow
{
    private readonly LibraryEntry _e;
    private readonly TextBox _title, _vehicle, _ecu, _hw, _sw, _options, _notes;

    public LibraryEntryWindow(LibraryEntry e, string title = "Add to tuning library") : base(title, 460)
    {
        _e = e;
        _title = Field("Title", e.Title);
        _vehicle = Field("Vehicle", e.Vehicle);
        _ecu = Field("ECU", e.Ecu);
        _hw = Field("Hardware number", e.HardwareNumber);
        _sw = Field("Software number", e.SoftwareNumber);
        _options = Field("Options (comma separated)", string.Join(", ", e.Options));
        _notes = Field("Notes", e.Notes);
        Loaded += (_, _) => { _title.Focus(); _title.SelectAll(); };
    }

    protected override string? Validate()
    {
        if (string.IsNullOrWhiteSpace(_title.Text)) return "Enter a title, e.g. \"Golf 7 2.0 TDI Stage 1\".";
        _e.Title = _title.Text.Trim();
        _e.Vehicle = _vehicle.Text.Trim();
        _e.Ecu = _ecu.Text.Trim();
        _e.HardwareNumber = _hw.Text.Trim();
        _e.SoftwareNumber = _sw.Text.Trim();
        _e.Options = _options.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        _e.Notes = _notes.Text.Trim();
        return null;
    }
}

/// <summary>Browse, search, edit and delete library pairs.</summary>
public sealed class LibraryManagerWindow : Window
{
    private readonly TuneLibrary _lib;
    private readonly ListView _list = new();
    private readonly TextBox _search = new() { Margin = new Thickness(10, 10, 10, 6), Padding = new Thickness(4, 3, 4, 3) };

    public LibraryManagerWindow(TuneLibrary lib)
    {
        _lib = lib;
        Title = $"Tuning library — {lib.Folder}";
        Width = 980;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var view = new GridView();
        foreach (var (h, p, w) in new[] { ("Title", "Title", 230), ("Vehicle", "Vehicle", 150), ("ECU", "Ecu", 110), ("SW", "SoftwareNumber", 110), ("Options", "OptionsText", 160), ("Size", "Size", 80), ("Used", "TimesUsed", 50), ("Added", "Created", 130) })
            view.Columns.Add(new GridViewColumn { Header = h, Width = w, DisplayMemberBinding = new Binding(p) { StringFormat = p == "Created" ? "yyyy-MM-dd HH:mm" : p == "Size" ? "N0" : null } });
        _list.View = view;
        _list.MouseDoubleClick += (_, _) => Edit();

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10) };
        void B(string t, RoutedEventHandler h)
        {
            var b = new Button { Content = t, Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0) };
            b.Click += h;
            bar.Children.Add(b);
        }
        B("Edit…", (_, _) => Edit());
        B("Delete", (_, _) => Delete());
        B("Close", (_, _) => Close());

        var dock = new DockPanel();
        DockPanel.SetDock(_search, Dock.Top);
        DockPanel.SetDock(bar, Dock.Bottom);
        dock.Children.Add(_search);
        dock.Children.Add(bar);
        dock.Children.Add(_list);
        Content = dock;
        _search.TextChanged += (_, _) => Reload();
        _search.ToolTip = "Search title, vehicle, ECU, software number or options";
        Reload();
    }

    private void Reload()
    {
        string q = _search.Text.Trim();
        _list.ItemsSource = _lib.Entries
            .Where(e => q.Length == 0 || $"{e.Title} {e.Vehicle} {e.Ecu} {e.SoftwareNumber} {e.HardwareNumber} {e.OptionsText}".Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => e.Created).ToList();
    }

    private void Edit()
    {
        if (_list.SelectedItem is not LibraryEntry e) return;
        if (new LibraryEntryWindow(e, "Edit library entry") { Owner = this }.ShowDialog() == true) { _lib.Update(e); Reload(); }
    }

    private void Delete()
    {
        if (_list.SelectedItem is not LibraryEntry e) return;
        if (MessageBox.Show(this, $"Delete '{e.Title}' and its files from the library? This cannot be undone.", "Library", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _lib.Remove(e);
        Reload();
    }
}
