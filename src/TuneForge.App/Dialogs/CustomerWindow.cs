using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TuneForge.Core.Projects;

namespace TuneForge.App.Dialogs;

/// <summary>
/// The customer book: who a file belongs to, and how to reach them. A project stores only the customer's name, so it stays
/// readable without this file; the book adds contact details and history, and is where a workshop looks when a customer
/// rings about a tune from two years ago.
/// </summary>
public sealed class CustomerWindow : Window
{
    public sealed record Row(string Name, string Contact, string Email, string Phone, string Vehicle, string Notes)
    {
        public CustomerRecord? Record { get; init; }
    }

    private readonly CustomerStore _store;
    private readonly string _path;
    private readonly ListView _list = new();
    private readonly TextBox _search = new() { Padding = new Thickness(4, 3, 4, 3), Margin = new Thickness(10, 8, 10, 4) };
    private readonly TextBlock _status = new() { Margin = new Thickness(10, 0, 10, 6), TextWrapping = TextWrapping.Wrap };
    private readonly string? _projectCustomer;

    /// <summary>Set when the user picks a customer for the project.</summary>
    public string? ChosenCustomer { get; private set; }

    public static string DefaultPath => Path.Combine(AppSettings.Folder, "customers.json");

    public CustomerWindow(string? projectCustomer = null, string path = "")
    {
        _projectCustomer = projectCustomer;
        _path = path.Length > 0 ? path : DefaultPath;
        Title = "Customers";
        Width = 980;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        try { _store = CustomerStore.LoadOrEmpty(_path); }
        catch (Exception ex) when (ex is IOException or FormatException)
        {
            MessageBox.Show(this, "Could not read the customer book:" + Environment.NewLine + ex.Message, Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            _store = new CustomerStore();
        }

        var view = new GridView();
        foreach (var (header, path1, width) in new[]
                 {
                     ("Customer", nameof(Row.Name), 190.0), ("Contact", nameof(Row.Contact), 150.0),
                     ("Email", nameof(Row.Email), 190.0), ("Phone", nameof(Row.Phone), 120.0),
                     ("Vehicle", nameof(Row.Vehicle), 160.0), ("Notes", nameof(Row.Notes), 160.0),
                 })
            view.Columns.Add(new GridViewColumn { Header = header, Width = width, DisplayMemberBinding = new Binding(path1) });
        _list.View = view;
        _list.MouseDoubleClick += (_, _) => Edit();
        _search.TextChanged += (_, _) => Fill();

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10) };
        void B(string text, Action action, string tip = "")
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0) };
            if (tip.Length > 0) b.ToolTip = tip;
            b.Click += (_, _) => action();
            bar.Children.Add(b);
        }
        B("New…", () => { _list.SelectedItem = null; Edit(); }, "Add a customer");
        B("Edit…", () => Edit(), "Change the selected customer");
        B("Delete", Delete, "Remove the selected customer");
        if (_projectCustomer != null) B("Use for this project", UseForProject, "Set this project's customer");
        B("Close", Close);
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        dock.Children.Add(bar);
        DockPanel.SetDock(_search, Dock.Top);
        dock.Children.Add(_search);
        DockPanel.SetDock(_status, Dock.Top);
        dock.Children.Add(_status);
        dock.Children.Add(_list);
        Content = dock;
        Fill();
    }

    private void Fill()
    {
        _list.ItemsSource = _store.Find(_search.Text)
            .Select(c => new Row(c.Name, c.Contact, c.Email, c.Phone, c.Vehicle, c.Notes) { Record = c })
            .ToList();
        _status.Text = $"{_store.Customers.Count} customer(s) in {_path}" +
                       (_projectCustomer != null ? $"   —   this project: \"{_projectCustomer}\"" : "");
    }

    private CustomerRecord? Selected => (_list.SelectedItem as Row)?.Record;

    private void Edit()
    {
        var current = Selected?.Clone() ?? new CustomerRecord();
        var window = new CustomerEditWindow(current) { Owner = this };
        if (window.ShowDialog() != true) return;
        _store.Upsert(window.Record);
        Save();
        Fill();
    }

    private void Delete()
    {
        if (Selected is not { } record) return;
        if (MessageBox.Show(this, $"Delete \"{record.Display}\"?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _store.Remove(record.Id);
        Save();
        Fill();
    }

    private void UseForProject()
    {
        if (Selected is not { } record) return;
        ChosenCustomer = record.Name;
        DialogResult = true;
        Close();
    }

    private void Save()
    {
        try { _store.Save(_path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not write the customer book:" + Environment.NewLine + ex.Message, Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

/// <summary>Add or edit one customer. Only the name is required; everything else is there to be useful later.</summary>
public sealed class CustomerEditWindow : FormWindow
{
    private readonly TextBox _name, _contact, _email, _phone, _vehicle, _notes;

    public CustomerRecord Record { get; }

    public CustomerEditWindow(CustomerRecord record) : base(record.Name.Length > 0 ? "Edit customer" : "New customer", 480)
    {
        Record = record;
        _name = Field("Customer", record.Name);
        _contact = Field("Contact person", record.Contact);
        _email = Field("Email", record.Email);
        _phone = Field("Phone", record.Phone);
        _vehicle = Field("Vehicle", record.Vehicle);
        _notes = Field("Notes", record.Notes);
    }

    protected override string? Validate()
    {
        if (string.IsNullOrWhiteSpace(_name.Text)) return "A customer needs a name.";
        Record.Name = _name.Text.Trim();
        Record.Contact = _contact.Text.Trim();
        Record.Email = _email.Text.Trim();
        Record.Phone = _phone.Text.Trim();
        Record.Vehicle = _vehicle.Text.Trim();
        Record.Notes = _notes.Text.Trim();
        return null;
    }
}
