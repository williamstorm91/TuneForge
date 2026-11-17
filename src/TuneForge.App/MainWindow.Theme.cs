using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TuneForge.App.Controls;

namespace TuneForge.App;

public partial class MainWindow
{
    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && Enum.TryParse<ThemeChoice>(tag, out var choice)) SetTheme(choice);
    }

    private void SetTheme(ThemeChoice choice)
    {
        _settings.Theme = choice;
        _settings.Save();
        Theme.Apply(choice);
        OnThemeChanged();
    }

    /// <summary>Redraws everything that paints its own colours.</summary>
    private void OnThemeChanged()
    {
        foreach (MenuItem item in ThemeMenu.Items)
            item.IsChecked = (string)item.Tag == Theme.Current.ToString();
        Hex.Background = Theme.Paper;
        Graph.Background = Theme.Paper;
        Hex.InvalidateVisual();
        Graph.InvalidateVisual();
        foreach (var tab in _openMaps.Values)
            if (tab.Content is MapDocument d) d.ApplyTheme();
        UpdateMapRowState();
        UpdateChecksumBadge();
        BuildRecent();
    }
}

internal static class VisualTreeExtensions
{
    public static IEnumerable<UIElement> FindVisualChildren(this DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement ui) yield return ui;
            foreach (var d in child.FindVisualChildren()) yield return d;
        }
    }
}
