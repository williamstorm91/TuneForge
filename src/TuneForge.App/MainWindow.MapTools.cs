using System.Windows;
using TuneForge.App.Controls;
using TuneForge.App.Dialogs;
using TuneForge.Core.Maps;

namespace TuneForge.App;

public partial class MainWindow
{
    private void ChecksumModules_Click(object sender, RoutedEventArgs e)
    {
        new ChecksumModulesWindow { Owner = this }.ShowDialog();
        UpdateChecksumBadge();
    }

    /// <summary>Shows the open map against another map of the same size (e.g. bank 1 against bank 2).</summary>
    private void CompareWithMap_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || ActiveDoc is not { } doc) { StatusText.Text = "Open a map first."; return; }
        var candidates = _project.Maps.Where(m => m != doc.Map && m.Rows == doc.Map.Rows && m.Columns == doc.Map.Columns).ToList();
        if (candidates.Count == 0) { StatusText.Text = $"No other {doc.Map.Columns}×{doc.Map.Rows} map is defined. Use Find copies of this map, or define one."; return; }
        var picker = new PickerWindow("Compare with map", $"Compare '{doc.Map.Name}' with:",
            candidates.Select(m => new PickerWindow.Item(m, m.Name, $"0x{m.Address:X}", m.Folder)), ("Map", "Address", "Folder"), "Compare") { Owner = this };
        if (picker.ShowDialog() != true || picker.Selected is not MapDefinition other) return;
        doc.CompareWith = other;
        LoadDoc(doc);
        StatusText.Text = $"Comparing with {other.Name}. Differences, % and comparison values now refer to it; Ctrl+R copies from it.";
    }

    private void CompareWithVersion_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDoc is not { } doc) return;
        doc.CompareWith = null;
        LoadDoc(doc);
        StatusText.Text = "Comparing with the comparison version again.";
    }

    /// <summary>
    /// Finds the maps whose values sit outside the minimum and maximum their own definition declares, selects them in the
    /// map list and says what it found. This is the check no checksum can make: a cell that ran past the range its
    /// definition allows is intact bytes, so every checksum still holds - the value is what is wrong.
    /// </summary>
    private void AuditRanges_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null) { StatusText.Text = "Open a project first."; return; }
        var defined = _project.Maps.Where(m => m.Min != null || m.Max != null).ToList();
        if (defined.Count == 0)
        {
            MessageBox.Show(this,
                "None of this project's map definitions declares a minimum or maximum, so there is no range to check." +
                Environment.NewLine + Environment.NewLine +
                "The limits live in the definition - a WinOLS map list, an A2L or a DAMOS carries them - not in the file.",
                "Map ranges", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var breaches = MapLimits.Outside(Current.Image, _project.Maps);
        MapList.SelectedItems.Clear();
        if (breaches.Count == 0)
        {
            StatusText.Text = $"Map ranges: {defined.Count:N0} definition(s) declare a range, every one stays inside it.";
            MessageBox.Show(this, $"All {defined.Count:N0} map(s) that declare a range stay inside it on {Current.Name}.",
                "Map ranges", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // the list is a filtered view, so an active name filter has to go before the offending rows can be selected
        if (SearchBox != null && SearchBox.Text.Length > 0) SearchBox.Text = "";
        var ids = breaches.Select(b => b.Map.Id).ToHashSet();
        int shown = 0;
        foreach (var row in _mapRows.Where(r => ids.Contains(r.Map.Id)))
            if (MapList.Items.Contains(row)) { MapList.SelectedItems.Add(row); shown++; }

        int cells = breaches.Sum(b => b.Cells);
        string detail = string.Join(Environment.NewLine,
            breaches.OrderByDescending(b => b.Cells).Take(10).Select(b => "  " + b.Describe(b.Map.Unit)));
        string more = breaches.Count > 10 ? Environment.NewLine + $"  ... and {breaches.Count - 10} more" : "";
        MessageBox.Show(this,
            $"{breaches.Count:N0} map(s) hold {cells:N0} cell(s) outside the range their definition declares:" +
            Environment.NewLine + Environment.NewLine + detail + more + Environment.NewLine + Environment.NewLine +
            "A checksum cannot see this: the bytes are intact, the values are not.",
            "Map ranges", MessageBoxButton.OK, MessageBoxImage.Warning);
        StatusText.Text = $"Map ranges: {breaches.Count:N0} map(s) outside, {cells:N0} cell(s)" +
                          (shown < breaches.Count ? $" - {shown} selected, the rest are hidden by a filter" : " - selected in the map list") + ".";
    }

    /// <summary>Searches the original for byte-identical copies of the selected map and adds definitions for them.</summary>
    private void FindCopies_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || SelectedMap is not { } map) { StatusText.Text = "Select or open a map first."; return; }
        var original = _project.Original.Image;
        var known = _project.Maps.Select(m => m.Address).ToHashSet();
        var found = MapCopies.Find(original, map).Where(a => !known.Contains(a)).ToList();
        if (found.Count == 0)
        {
            MessageBox.Show(this, $"No further copies of '{map.Name}' were found in the original (identical bytes elsewhere).", "Find copies");
            return;
        }
        var picker = new PickerWindow("Find copies", $"{found.Count} copies of '{map.Name}' found in the original. Add definitions for:",
            found.Select(a => new PickerWindow.Item(a, $"0x{a:X}", $"{a - map.Address:+#,0;-#,0} bytes")), ("Address", "Distance", ""), "Add", multi: true) { Owner = this };
        if (picker.ShowDialog() != true) return;
        var defs = picker.SelectedValues.Cast<int>().Select(a => MapCopies.DefinitionFor(original, map, a)).ToList();
        RecordDefinitions($"Add {defs.Count} copies of {map.Name}", () => _project.Maps.AddRange(defs));
        foreach (var d in defs) _mapRows.Add(new MapRow(d));
        _dirty = true;
        UpdateMapRowState();
        Hex.InvalidateVisual();
        UpdateTitle();
        StatusText.Text = $"{defs.Count} copies of {map.Name} added. Use Maps › Write this map to its copies after editing it.";
    }

    /// <summary>Writes the selected map's current data into every copy of it in the current version (one undo step).</summary>
    private void WriteToCopies_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current == null || SelectedMap is not { } map) return;
        if (CurrentIsOriginal) { StatusText.Text = "The original is read only."; return; }
        var group = MapCopies.Group(_project.Maps, map);
        if (group.Count == 0) { StatusText.Text = $"'{map.Name}' has no copies defined. Use Find copies of this map first."; return; }
        int n = MapCopies.WriteToCopies(Current.Image, map, group);
        OnEdited();
        StatusText.Text = n == 0 ? $"All {group.Count} copies already match {map.Name}." : $"{map.Name} written to {n} of {group.Count} copies.";
    }
}
