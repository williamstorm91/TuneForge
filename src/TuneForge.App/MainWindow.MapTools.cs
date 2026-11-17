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
