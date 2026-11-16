using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TuneForge.Core.Checksums;

namespace TuneForge.App.Dialogs;

/// <summary>Choose a checksum preset; shows how many of its blocks are correct on the current original.</summary>
public sealed class PresetPickerWindow : Window
{
    private readonly ListView _list = new();

    public sealed record Row(PresetFit Fit, string Name, string Fits, string Blocks, string Description);

    public PresetFit? Selected => (_list.SelectedItem as Row)?.Fit;

    public PresetPickerWindow(List<PresetFit> fits)
    {
        Title = "Apply checksum preset";
        Width = 640;
        Height = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var view = new GridView();
        foreach (var (h, p, w) in new[] { ("Preset", "Name", 200), ("Correct on this original", "Fits", 150), ("Blocks", "Blocks", 60), ("Description", "Description", 200) })
            view.Columns.Add(new GridViewColumn { Header = h, Width = w, DisplayMemberBinding = new Binding(p) });
        _list.View = view;
        _list.ItemsSource = fits.Select(f => new Row(f, f.Preset.Name, f.AllValid ? $"✓ all {f.TotalBlocks}" : $"{f.ValidBlocks} of {f.TotalBlocks}", f.TotalBlocks.ToString(), f.Preset.Description)).ToList();
        _list.SelectedIndex = 0;
        _list.MouseDoubleClick += (_, _) => DialogResult = true;
        var ok = new Button { Content = "Apply", Padding = new Thickness(14, 3, 14, 3), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => DialogResult = Selected != null;
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(14, 3, 14, 3), IsCancel = true };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10) };
        bar.Children.Add(ok);
        bar.Children.Add(cancel);
        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        dock.Children.Add(bar);
        dock.Children.Add(_list);
        Content = dock;
    }
}
