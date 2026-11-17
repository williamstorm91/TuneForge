using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using TuneForge.Core.Checksums;
using TuneForge.Core.Library;

namespace TuneForge.App.Dialogs;

/// <summary>Run one action over many files: identify, apply library tunes, or correct checksums with a preset.</summary>
public sealed class BatchWindow : Window
{
    private readonly TuneLibrary? _library;
    private readonly ChecksumPresetStore _presets;
    private readonly ObservableCollection<string> _files = [];
    private readonly ObservableCollection<Row> _results = [];
    private readonly ListBox _fileList = new() { Height = 120 };
    private readonly ListView _resultList = new();
    private readonly RadioButton _identify = new() { Content = "Identify only (size, hash, library match, checksums, potential maps)", IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
    private readonly RadioButton _apply = new() { Content = "Apply best library tune, correct checksums, write tuned files", Margin = new Thickness(0, 2, 0, 2) };
    private readonly RadioButton _correct = new() { Content = "Correct checksums of modified files with a preset", Margin = new Thickness(0, 2, 0, 2) };
    private readonly TextBox _out = new() { Width = 360 };
    private readonly TextBox _suffix = new() { Width = 90, Text = "_tuned" };
    private readonly TextBox _options = new() { Width = 200 };
    private readonly TextBox _minScore = new() { Width = 50, Text = "60" };
    private readonly ComboBox _preset = new() { Width = 260, ItemTemplate = PresetTemplate() };
    private readonly CheckBox _autoDetect = new() { Content = "Auto-detect checksums on each original when no preset fits", IsChecked = true };
    private readonly ProgressBar _progress = new() { Height = 16, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _status = new() { Foreground = Theme.InkSoft, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button _run = new() { Content = "Run", Padding = new Thickness(18, 4, 18, 4) };
    private readonly Button _cancel = new() { Content = "Cancel", Padding = new Thickness(14, 4, 14, 4), IsEnabled = false, Margin = new Thickness(8, 0, 0, 0) };
    private CancellationTokenSource? _cts;

    public sealed record Row(BatchResult Result, string File, string Status, Brush Brush, string Detail);

    public BatchWindow(TuneLibrary? library, ChecksumPresetStore presets)
    {
        _library = library;
        _presets = presets;
        Title = "Batch processing";
        Width = 1020;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _run.Style = (Style)Application.Current.Resources["PrimaryButton"];

        var root = new DockPanel { Margin = new Thickness(14) };
        var top = new StackPanel();

        top.Children.Add(Header("1. Files"));
        _fileList.ItemsSource = _files;
        top.Children.Add(_fileList);
        var fileBar = Row_(B("Add files…", AddFiles), B("Add folder…", AddFolder), B("Remove", (_, _) => { if (_fileList.SelectedItem is string s) _files.Remove(s); }), B("Clear", (_, _) => _files.Clear()));
        top.Children.Add(fileBar);

        top.Children.Add(Header("2. Action"));
        top.Children.Add(_identify);
        top.Children.Add(_apply);
        top.Children.Add(_correct);

        top.Children.Add(Header("3. Options"));
        top.Children.Add(Row_(Label("Output folder"), _out, B("Browse…", BrowseOut), Label("  Suffix"), _suffix));
        top.Children.Add(Row_(Label("Library options required"), _options, Label("  (comma separated, e.g. Stage 1)"), Label("  Min. match %"), _minScore));
        _preset.ItemsSource = new List<ChecksumPreset?> { null }.Concat(presets.Presets).ToList();
        _preset.SelectedIndex = 0;
        top.Children.Add(Row_(Label("Checksum preset"), _preset, new Border { Width = 12 }, _autoDetect));
        _out.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TuneForge batch");

        var runBar = Row_(_run, _cancel, B("Save log (CSV)…", SaveLog));
        runBar.Margin = new Thickness(0, 12, 0, 0);
        top.Children.Add(runBar);
        top.Children.Add(_progress);
        top.Children.Add(_status);
        top.Children.Add(Header("Results"));
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "File", Width = 240, DisplayMemberBinding = new Binding("File") });
        var sf = new FrameworkElementFactory(typeof(TextBlock));
        sf.SetBinding(TextBlock.TextProperty, new Binding("Status"));
        sf.SetBinding(TextBlock.ForegroundProperty, new Binding("Brush"));
        sf.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        view.Columns.Add(new GridViewColumn { Header = "Status", Width = 70, CellTemplate = new DataTemplate { VisualTree = sf } });
        view.Columns.Add(new GridViewColumn { Header = "Detail", Width = 640, DisplayMemberBinding = new Binding("Detail") });
        _resultList.View = view;
        _resultList.ItemsSource = _results;
        _resultList.MouseDoubleClick += (_, _) =>
        {
            if (_resultList.SelectedItem is Row { Result.Output: { } o } && File.Exists(o))
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{o}\"");
        };
        _resultList.ToolTip = "Double-click a result to show the output file in Explorer";
        root.Children.Add(_resultList);
        Content = root;

        _run.Click += async (_, _) => await RunAsync();
        _cancel.Click += (_, _) => _cts?.Cancel();
        if (_library == null) { _apply.IsEnabled = false; _apply.Content += "  (library not available)"; }
    }

    private static DataTemplate PresetTemplate()
    {
        var f = new FrameworkElementFactory(typeof(TextBlock));
        f.SetBinding(TextBlock.TextProperty, new Binding("Name") { TargetNullValue = "(none)", FallbackValue = "(none)" });
        return new DataTemplate { VisualTree = f };
    }

    private static TextBlock Header(string t) => new() { Text = t, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) };
    private static TextBlock Label(string t) => new() { Text = t, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };

    private static Button B(string t, RoutedEventHandler h)
    {
        var b = new Button { Content = t, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 6, 0) };
        b.Click += h;
        return b;
    }

    private static StackPanel Row_(params UIElement[] items)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var i in items) sp.Children.Add(i);
        return sp;
    }

    private static readonly string[] Extensions = [".bin", ".ori", ".mod", ".org", ".hex"];

    private void AddFiles(object? s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true, Filter = "ECU binaries (*.bin;*.ori;*.mod)|*.bin;*.ori;*.mod|All files (*.*)|*.*" };
        if (dlg.ShowDialog(this) == true) foreach (var f in dlg.FileNames) if (!_files.Contains(f)) _files.Add(f);
    }

    private void AddFolder(object? s, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Folder with ECU files" };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in Directory.EnumerateFiles(dlg.FolderName, "*", SearchOption.AllDirectories)
                     .Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())))
            if (!_files.Contains(f)) _files.Add(f);
        _status.Text = $"{_files.Count} file(s) queued.";
    }

    private void BrowseOut(object? s, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Output folder" };
        if (dlg.ShowDialog(this) == true) _out.Text = dlg.FolderName;
    }

    private async Task RunAsync()
    {
        if (_files.Count == 0) { MessageBox.Show(this, "Add some files first.", Title); return; }
        var action = _apply.IsChecked == true ? BatchAction.ApplyLibraryTune : _correct.IsChecked == true ? BatchAction.CorrectChecksums : BatchAction.Identify;
        var opts = new BatchOptions
        {
            Action = action,
            OutputFolder = action == BatchAction.Identify ? "" : _out.Text.Trim(),
            Suffix = _suffix.Text,
            Library = _library,
            RequiredOptions = _options.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            MinScore = int.TryParse(_minScore.Text, out int ms) ? Math.Clamp(ms, 1, 100) : 60,
            Preset = _preset.SelectedItem as ChecksumPreset,
            AutoDetectChecksums = _autoDetect.IsChecked == true,
        };
        if (action != BatchAction.Identify && opts.OutputFolder.Length == 0) { MessageBox.Show(this, "Choose an output folder.", Title); return; }
        if (action == BatchAction.CorrectChecksums && opts.Preset == null) { MessageBox.Show(this, "Choose a checksum preset. (Modified files can't be auto-detected because their checksums are already wrong.)", Title); return; }

        _results.Clear();
        var files = _files.ToList();
        _progress.Maximum = files.Count;
        _progress.Value = 0;
        _run.IsEnabled = false;
        _cancel.IsEnabled = true;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        int ok = 0, skipped = 0, failed = 0;
        try
        {
            await Task.Run(() =>
            {
                foreach (var r in BatchProcessor.Run(files, opts, token))
                {
                    Dispatcher.Invoke(() =>
                    {
                        _results.Add(new Row(r, Path.GetFileName(r.File), r.Status.ToString(),
                            r.Status switch { BatchStatus.Ok => Theme.Status(BadgeKind.Good), BatchStatus.Skipped => Theme.Status(BadgeKind.Warning), _ => Theme.Status(BadgeKind.Bad) },
                            r.Detail + (action == BatchAction.Identify ? $"   · {r.Size:N0} B · checksums {r.Checksums} · potential maps {r.PotentialMaps}" : "")));
                        _progress.Value++;
                        _status.Text = $"{_progress.Value} of {files.Count}: {Path.GetFileName(r.File)}";
                    });
                    switch (r.Status) { case BatchStatus.Ok: ok++; break; case BatchStatus.Skipped: skipped++; break; default: failed++; break; }
                }
            }, token);
            _status.Text = $"Done: {ok} OK, {skipped} skipped, {failed} failed." + (opts.OutputFolder.Length > 0 && ok > 0 ? $" Output in {opts.OutputFolder}" : "");
        }
        catch (OperationCanceledException)
        {
            _status.Text = $"Cancelled after {_progress.Value} file(s).";
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _run.IsEnabled = true;
            _cancel.IsEnabled = false;
        }
    }

    private void SaveLog(object? s, RoutedEventArgs e)
    {
        if (_results.Count == 0) return;
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = $"batch_{DateTime.Now:yyyyMMdd_HHmm}.csv" };
        if (dlg.ShowDialog(this) != true) return;
        File.WriteAllText(dlg.FileName, BatchProcessor.ToCsv(_results.Select(r => r.Result)));
        _status.Text = $"Log saved to {dlg.FileName}.";
    }
}
