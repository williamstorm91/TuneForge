using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;

namespace TuneForge.App.Dialogs;

/// <summary>
/// The drop folder: what arrived since last time, identified, and what to do with it. A workshop drops reads into a folder
/// and wants to know what they are before deciding; this keeps the checking in one place and re-runs it while it is open.
///
/// State lives in the folder itself (<c>.tuneforge-autoimport.json</c>), so a scheduled <c>tf-inspect autoimport</c> and this
/// window agree on what has been handled.
/// </summary>
public sealed class AutoImportWindow : Window
{
    public sealed record Row(string File, string Size, string Kind, string Ecu, string Maps, string PartNumbers)
    {
        public PendingFile? Pending { get; init; }
    }

    private readonly string _folder;
    private readonly MapDatabase? _database;
    private readonly Func<int> _currentImageLength;
    private readonly Action<string> _openFile;
    private readonly Action<byte[], string> _addVersion;
    private readonly ListView _list = new();
    private readonly TextBlock _status = new() { Margin = new Thickness(10, 0, 10, 6), TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox _watch = new() { Content = "Check again every minute", Margin = new Thickness(10, 0, 10, 6), IsChecked = true };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(60) };
    private List<PendingFile> _pending = [];

    public AutoImportWindow(string folder, MapDatabase? database, Func<int> currentImageLength,
        Action<string> openFile, Action<byte[], string> addVersion)
    {
        _folder = folder;
        _database = database;
        _currentImageLength = currentImageLength;
        _openFile = openFile;
        _addVersion = addVersion;

        Title = "Drop folder";
        Width = 1000;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var view = new GridView();
        foreach (var (header, member, width) in new[]
                 {
                     ("File", "File", 300.0), ("Size", "Size", 90.0), ("Kind", "Kind", 80.0),
                     ("ECU", "Ecu", 170.0), ("Maps", "Maps", 70.0), ("Part numbers", "PartNumbers", 240.0),
                 })
            view.Columns.Add(new GridViewColumn { Header = header, Width = width, DisplayMemberBinding = new Binding(member) });
        _list.View = view;
        _list.MouseDoubleClick += (_, _) => OpenSelected();

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10) };
        void B(string text, Action action, string tip = "")
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0) };
            if (tip.Length > 0) b.ToolTip = tip;
            b.Click += (_, _) => action();
            bar.Children.Add(b);
        }
        B("Check now", Check);
        B("Open as project", OpenSelected, "Open the selected read as its own TuneForge project");
        B("Add as version", AddSelected, "Add the selected read to this project as a new version (same size required)");
        B("Record all", Record, "Remember these as handled, so they are not reported again");
        B("Close", Close);
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        dock.Children.Add(bar);
        DockPanel.SetDock(_watch, Dock.Bottom);
        dock.Children.Add(_watch);
        var intro = new TextBlock { Text = _folder, Margin = new Thickness(10, 8, 10, 4), TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(intro, Dock.Top);
        dock.Children.Add(intro);
        DockPanel.SetDock(_status, Dock.Top);
        dock.Children.Add(_status);
        dock.Children.Add(_list);
        Content = dock;

        _timer.Tick += (_, _) => { if (_watch.IsChecked == true) Check(); };
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
        Check();
    }

    /// <summary>Files the user asked to handle, for the caller that owns the project.</summary>
    public int HandledCount { get; private set; }

    private void Check()
    {
        try
        {
            var state = AutoImportState.Load(AutoImport.DefaultStatePath(_folder));
            _pending = AutoImport.Scan(_folder, state, _database);
            _list.ItemsSource = _pending.Select(f => new Row(
                f.Name,
                $"{f.Size / 1024.0:N0} KB",
                f.Kind,
                f.Identity.Summary.Length > 0 ? f.Identity.Summary : "(unknown)",
                _database == null ? "" : f.MapsNamed.ToString(),
                string.Join(", ", f.Identity.PartNumbers.Take(2))) { Pending = f }).ToList();
            _status.Text = _pending.Count == 0
                ? "Nothing new."
                : $"{_pending.Count} new or changed file(s)" +
                  (_database != null ? $", {_pending.Count(f => f.MapsNamed > 0)} with maps this database knows" : "") + ".";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            _status.Text = "Could not check: " + ex.Message;
        }
    }

    private PendingFile? Selected => (_list.SelectedItem as Row)?.Pending;

    private void OpenSelected()
    {
        if (Selected is not { } file) return;
        _openFile(file.Path);
    }

    private void AddSelected()
    {
        if (Selected is not { } file) return;
        int length = _currentImageLength();
        if (length != file.Size)
        {
            MessageBox.Show(this,
                $"{file.Name} is {file.Size:N0} bytes; this project's original is {length:N0}. A version must be the same size.",
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try { _addVersion(File.ReadAllBytes(file.Path), file.Name); HandledCount++; Record(new[] { file }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not read the file:" + Environment.NewLine + ex.Message, Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Record() => Record(_pending);

    private void Record(IEnumerable<PendingFile> files)
    {
        var list = files.ToList();
        if (list.Count == 0) return;
        try
        {
            string path = AutoImport.DefaultStatePath(_folder);
            var state = AutoImportState.Load(path);
            AutoImport.Remember(state, list);
            state.Save(path);
            Check();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not write the state file:" + Environment.NewLine + ex.Message, Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
