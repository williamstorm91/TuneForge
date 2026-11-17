using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Data;
using Microsoft.Win32;
using TuneForge.Core.Identification;
using TuneForge.Core.Maps;

namespace TuneForge.App.Dialogs;

/// <summary>
/// "What is in this folder?" - identifies every binary in a folder from what it says about itself and, when a map
/// database is chosen, says how many maps that database already knows for each file. Exportable as CSV, because the
/// answer usually belongs in a spreadsheet next to the customer's records.
/// </summary>
public sealed class FolderScanWindow : Window
{
    public sealed record Row(string File, string Size, string EcU, string PartNumbers, string Maps, string Note);

    private readonly ListView _list = new();
    private readonly TextBlock _summary = new() { Margin = new Thickness(10, 0, 10, 6), TextWrapping = TextWrapping.Wrap };
    private readonly string _folder;
    private readonly MapDatabase? _database;
    private List<ScannedFile> _files = [];

    public FolderScanWindow(string folder, MapDatabase? database)
    {
        _folder = folder;
        _database = database;
        Title = "Scan a folder of binaries";
        Width = 1080;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var view = new GridView();
        foreach (var (header, path, width) in new[]
                 {
                     ("File", nameof(Row.File), 330.0), ("Size", nameof(Row.Size), 90.0), ("ECU", nameof(Row.EcU), 170.0),
                     ("Part numbers", nameof(Row.PartNumbers), 200.0), ("Maps", nameof(Row.Maps), 70.0), ("Note", nameof(Row.Note), 200.0),
                 })
            view.Columns.Add(new GridViewColumn { Header = header, Width = width, DisplayMemberBinding = new Binding(path) });
        _list.View = view;

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10) };
        void B(string text, Action action, string tip = "")
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0) };
            if (tip.Length > 0) b.ToolTip = tip;
            b.Click += (_, _) => action();
            bar.Children.Add(b);
        }
        B("Export CSV…", ExportCsv, "One line per file, for a spreadsheet");
        B("Open folder", () => Process.Start(new ProcessStartInfo { FileName = _folder, UseShellExecute = true }));
        B("Rescan", Fill);
        B("Close", Close);
        _summary.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        dock.Children.Add(bar);
        var intro = new TextBlock
        {
            Text = _database == null
                ? _folder
                : _folder + "   —   checked against the map database \"" + _database.Name + "\" (" + _database.Rules.Count + " rules)",
            Margin = new Thickness(10, 8, 10, 4),
            TextWrapping = TextWrapping.Wrap,
        };
        DockPanel.SetDock(intro, Dock.Top);
        dock.Children.Add(intro);
        DockPanel.SetDock(_summary, Dock.Top);
        dock.Children.Add(_summary);
        dock.Children.Add(_list);
        Content = dock;
        Fill();
    }

    private void Fill()
    {
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            _files = FolderScan.Run(_folder, _database);
            _list.ItemsSource = _files
                .Select(f => new Row(
                    Path.GetRelativePath(_folder, f.Path),
                    $"{f.Size / 1024.0:N0} KB",
                    f.Identity.Summary.Length > 0 ? f.Identity.Summary : "(unknown)",
                    string.Join(", ", f.Identity.PartNumbers.Take(2)),
                    _database == null ? "" : f.MapsNamed.ToString(),
                    f.Note))
                .ToList();
            int known = _files.Count(f => f.Identity.Family.Length > 0);
            _summary.Text = $"{_files.Count} file(s), {known} identified" +
                            (_database != null ? $", {_files.Count(f => f.MapsNamed > 0)} with maps this database knows" : "") + ".";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            _summary.Text = "Could not scan: " + ex.Message;
        }
        finally { Mouse.OverrideCursor = null; }
    }

    private void ExportCsv()
    {
        if (_files.Count == 0) return;
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "scan.csv" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, FolderScan.ToCsv(_files, _folder));
            _summary.Text = "Written to " + dlg.FileName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not write the CSV:" + Environment.NewLine + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
