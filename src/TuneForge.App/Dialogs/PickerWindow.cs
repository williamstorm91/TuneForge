using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace TuneForge.App.Dialogs;

/// <summary>A simple list to pick one (or several) items from, with up to three text columns.</summary>
public sealed class PickerWindow : Window
{
    private readonly ListView _list = new();

    public sealed record Item(object Value, string A, string B = "", string C = "");

    public object? Selected => (_list.SelectedItem as Item)?.Value;

    public IReadOnlyList<object> SelectedValues => _list.SelectedItems.Cast<Item>().Select(i => i.Value).ToList();

    public PickerWindow(string title, string prompt, IEnumerable<Item> items, (string A, string B, string C) headers, string okText = "OK", bool multi = false)
    {
        Title = title;
        Width = 620;
        Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var view = new GridView();
        foreach (var (h, p, w) in new[] { (headers.A, "A", 260.0), (headers.B, "B", 150.0), (headers.C, "C", 160.0) })
            if (h.Length > 0) view.Columns.Add(new GridViewColumn { Header = h, Width = w, DisplayMemberBinding = new Binding(p) });
        _list.View = view;
        _list.SelectionMode = multi ? SelectionMode.Extended : SelectionMode.Single;
        _list.ItemsSource = items.ToList();
        if (multi) _list.SelectAll(); else _list.SelectedIndex = 0;
        _list.MouseDoubleClick += (_, _) => { if (!multi && Selected != null) DialogResult = true; };
        var ok = new Button { Content = okText, Padding = new Thickness(14, 3, 14, 3), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => DialogResult = _list.SelectedItems.Count > 0;
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(14, 3, 14, 3), IsCancel = true };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10) };
        bar.Children.Add(ok);
        bar.Children.Add(cancel);
        var dock = new DockPanel();
        var label = new TextBlock { Text = prompt, Margin = new Thickness(10, 10, 10, 6), TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(label, Dock.Top);
        DockPanel.SetDock(bar, Dock.Bottom);
        dock.Children.Add(label);
        dock.Children.Add(bar);
        dock.Children.Add(_list);
        Content = dock;
    }
}
