using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using TuneForge.App.Dialogs;
using TuneForge.Core.Checksums;
using TuneForge.Core.Compare;
using TuneForge.Core.Library;
using TuneForge.Core.Licensing;
using TuneForge.Core.Projects;

namespace TuneForge.App;

/// <summary>Bookmarks, change reports, image export and autosave/recovery.</summary>
public partial class MainWindow
{
    public sealed record BookmarkRow(Bookmark Bookmark, string Address, string Note, string Map);

    // ---------------- checksum presets / batch ----------------

    private ChecksumPresetStore? _presetStore;

    private ChecksumPresetStore Presets
    {
        get
        {
            if (_presetStore != null) return _presetStore;
            string path = Path.Combine(AppSettings.Folder, "checksum-presets.json");
            try { _presetStore = ChecksumPresetStore.Open(path); }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
            {
                MessageBox.Show(this, $"Checksum presets could not be read ({ex.Message}). Starting with an empty list.", "Checksums");
                _presetStore = ChecksumPresetStore.Open(Path.Combine(AppSettings.Folder, $"checksum-presets-{DateTime.Now:yyyyMMddHHmmss}.json"));
            }
            return _presetStore;
        }
    }

    /// <summary>
    /// Checksums to recalculate for this project: the project's own blocks if they are correct on the original,
    /// otherwise those auto-detected on the original. Empty when nothing verifiable is known.
    /// </summary>
    private List<Core.Checksums.ChecksumBlock> ChecksumSetupForOriginal()
    {
        if (_project == null) return [];
        var orig = _project.Original.Image;
        if (_project.Checksums.Count > 0)
        {
            try
            {
                if (Core.Checksums.ChecksumEngine.VerifyAll(orig, _project.Checksums).All(r => r.IsValid)) return _project.Checksums;
            }
            catch (InvalidOperationException) { }
        }
        if (!_settings.AutoChecksum) return [];
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            return Core.Checksums.ChecksumDetector.Detect(orig, new Core.Checksums.ChecksumDetector.Options { IncludeMediumConfidence = false }).Select(d => d.Block).ToList();
        }
        finally { Mouse.OverrideCursor = null; }
    }

    private void Batch_Click(object sender, RoutedEventArgs e)
    {
        if (!Require(Feature.Batch)) return;
        TuneLibrary? lib = null;
        if (_license.Allows(Feature.Library))
        {
            try { lib = TuneLibrary.Open(_settings.LibraryFolder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        }
        new BatchWindow(lib, Presets) { Owner = this }.ShowDialog();
    }

    // ---------------- bookmarks ----------------

    private void RefreshBookmarks()
    {
        if (_project == null) { BookmarkList.ItemsSource = null; Hex.BookmarkSet = []; return; }
        BookmarkList.ItemsSource = _project.Bookmarks.OrderBy(b => b.Offset)
            .Select(b => new BookmarkRow(b, $"0x{b.Offset:X6}", b.Note, _project.Maps.FirstOrDefault(m => b.Offset >= m.Address && b.Offset < m.EndAddress)?.Name ?? ""))
            .ToList();
        Hex.BookmarkSet = _project.Bookmarks.Select(b => b.Offset).ToHashSet();
        Hex.InvalidateVisual();
    }

    private void ToggleBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Hex.Image == null) return;
        int o = Hex.Cursor_;
        if (_project.Bookmarks.Any(b => b.Offset == o))
        {
            _project.ToggleBookmark(o);
            StatusText.Text = $"Bookmark at 0x{o:X} removed.";
        }
        else
        {
            var note = InputWindow.Ask(this, "Bookmark", $"Note for 0x{o:X}", MapAt(o));
            if (note == null) return;
            _project.ToggleBookmark(o, note);
            StatusText.Text = $"Bookmark set at 0x{o:X}.";
        }
        _dirty = true;
        UpdateTitle();
        RefreshBookmarks();
    }

    private void JumpBookmark(bool forward)
    {
        if (_project?.NextBookmark(Hex.Cursor_, forward) is not { } b) { StatusText.Text = "No bookmarks yet (Ctrl+B sets one at the hex cursor)."; return; }
        SetHexLayout(0);
        Hex.GoTo(b.Offset);
        StatusText.Text = $"Bookmark 0x{b.Offset:X}: {b.Note}";
    }

    private void NextBookmark_Click(object sender, RoutedEventArgs e) => JumpBookmark(true);
    private void PrevBookmark_Click(object sender, RoutedEventArgs e) => JumpBookmark(false);

    private void BookmarkList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (BookmarkList.SelectedItem is not BookmarkRow r) return;
        SetHexLayout(0);
        Hex.GoTo(r.Bookmark.Offset);
    }

    private void EditBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (BookmarkList.SelectedItem is not BookmarkRow r) return;
        var note = InputWindow.Ask(this, "Bookmark", $"Note for 0x{r.Bookmark.Offset:X}", r.Bookmark.Note);
        if (note == null) return;
        r.Bookmark.Note = note;
        _dirty = true;
        UpdateTitle();
        RefreshBookmarks();
    }

    private void RemoveBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (BookmarkList.SelectedItem is not BookmarkRow r || _project == null) return;
        _project.Bookmarks.Remove(r.Bookmark);
        _dirty = true;
        UpdateTitle();
        RefreshBookmarks();
    }

    // ---------------- change report ----------------

    private CompareReport? BuildReport()
    {
        if (_project == null || Current == null || Comparison == null || Current == Comparison)
        {
            StatusText.Text = "Choose two different versions (Version / vs) to report on.";
            return null;
        }
        ReadInfoForm();
        return CompareReport.Build(_project, Comparison, Current);
    }

    private void ReportHtml_Click(object sender, RoutedEventArgs e)
    {
        if (BuildReport() is not { } r || !Require(Feature.Export)) return;
        var dlg = new SaveFileDialog { Filter = "HTML report (*.html)|*.html", FileName = $"{SafeName(_project!.Name)}_{SafeName(Current!.Name)}_report.html" };
        if (dlg.ShowDialog(this) != true) return;
        File.WriteAllText(dlg.FileName, r.ToHtml());
        StatusText.Text = $"Report saved: {Path.GetFileName(dlg.FileName)} ({r.Maps.Count} maps).";
        if (MessageBox.Show(this, "Open the report now?", "Change report", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
    }

    private void ReportText_Click(object sender, RoutedEventArgs e)
    {
        if (BuildReport() is not { } r) return;
        Clipboard.SetText(r.ToText());
        StatusText.Text = $"Change report copied to the clipboard ({r.Maps.Count} maps).";
    }

    // ---------------- image export ----------------

    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDoc is not { } doc) { StatusText.Text = "Open a map first."; return; }
        if (!Require(Feature.Export)) return;
        var dlg = new SaveFileDialog { Filter = "PNG image (*.png)|*.png", FileName = SafeName(doc.Map.Name) + ".png" };
        if (dlg.ShowDialog(this) != true) return;
        double dpi = VisualTreeHelper.GetDpi(doc).PixelsPerInchX;
        var bmp = new RenderTargetBitmap((int)(doc.ActualWidth * dpi / 96), (int)(doc.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        bmp.Render(doc);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(dlg.FileName)) enc.Save(fs);
        StatusText.Text = $"Saved {Path.GetFileName(dlg.FileName)}.";
    }

    // ---------------- autosave / recovery ----------------

    private DispatcherTimer? _autosave;
    private static string AutosaveFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TuneForge", "Autosave");
    private string AutosavePath => Path.Combine(AutosaveFolder, $"{SafeName(_project?.Name ?? "project")}-{_sessionId:N}.tfp");
    private readonly Guid _sessionId = Guid.NewGuid();

    /// <summary>Every 3 minutes, unsaved work is written to a recovery copy (deleted again after a normal save or close).</summary>
    private void StartAutosave()
    {
        _autosave = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
        _autosave.Tick += (_, _) => AutosaveNow();
        _autosave.Start();
        Closed += (_, _) => DeleteAutosave();
    }

    private void AutosaveNow()
    {
        if (_project == null || !_dirty || !_license.Allows(Feature.Save)) return;
        try
        {
            Directory.CreateDirectory(AutosaveFolder);
            ReadInfoForm();
            ProjectFile.Save(_project, AutosavePath);
            StatusText.Text = $"Recovery copy saved {DateTime.Now:HH:mm}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // recovery copies are best-effort
        }
    }

    private void DeleteAutosave()
    {
        try { if (File.Exists(AutosavePath)) File.Delete(AutosavePath); }
        catch (IOException) { }
    }

    /// <summary>On start: recovery copies left by a crash are offered for opening.</summary>
    private void OfferRecovery()
    {
        if (!Directory.Exists(AutosaveFolder)) return;
        var files = new DirectoryInfo(AutosaveFolder).GetFiles("*.tfp").OrderByDescending(f => f.LastWriteTime).ToList();
        if (files.Count == 0) return;
        var newest = files[0];
        var r = MessageBox.Show(this,
            $"TuneForge found unsaved work from a previous session:\n\n{newest.Name}\n{newest.LastWriteTime:dd.MM.yyyy HH:mm}\n\nOpen it now? (No = discard the recovery copies)",
            "Recover unsaved work", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) return;
        if (r == MessageBoxResult.Yes)
        {
            string target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TuneForge recovered " + newest.Name);
            File.Copy(newest.FullName, target, overwrite: true);
            OpenAny(target);
            StatusText.Text = $"Recovered to {target}. Save it under a proper name.";
        }
        foreach (var f in files)
            try { f.Delete(); } catch (IOException) { }
    }
}
