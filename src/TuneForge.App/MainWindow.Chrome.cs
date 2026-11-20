using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using TuneForge.App.Controls;

namespace TuneForge.App;

/// <summary>
/// The context strip under the toolbar: it shows the hexdump settings while the hexdump is open, the map tools
/// (view, show, interpolate …) while a map is open, and a hint otherwise. The toggles mirror the open map's state.
/// </summary>
public partial class MainWindow
{
    private bool _chromeSyncQueued;

    /// <summary>Any click, selection change or menu command may have changed the tab, view or comparison; resync once, after it settled.</summary>
    private void Chrome_StateChanged(object sender, RoutedEventArgs e)
    {
        if (_chromeSyncQueued) return;
        _chromeSyncQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _chromeSyncQueued = false;
            SyncContextStrip();
        });
    }

    private void SyncContextStrip()
    {
        var doc = ActiveDoc;
        bool hex = Docs.SelectedItem == HexTab;
        HexGroup.Visibility = hex ? Visibility.Visible : Visibility.Collapsed;
        MapGroup.Visibility = doc != null ? Visibility.Visible : Visibility.Collapsed;
        StripHint.Visibility = !hex && doc == null ? Visibility.Visible : Visibility.Collapsed;
        StripHintText.Text = _project == null
            ? "Open a project to start. Its maps, versions and the hexdump appear here."
            : "Open a map from the list, or the Hexdump tab, to see its tools here.";
        if (doc == null) return;

        ToggleButton[] views = [ViewBtn0, ViewBtn1, ViewBtn2, ViewBtn3, ViewBtn4];
        for (int i = 0; i < views.Length; i++) views[i].IsChecked = doc.View == i;

        bool comparable = doc.Table.Comparison != null;
        ToggleButton[] shows = [ShowBtn0, ShowBtn1, ShowBtn2, ShowBtn3];
        for (int i = 0; i < shows.Length; i++)
        {
            shows[i].IsChecked = (int)doc.Table.Display == i;
            shows[i].IsEnabled = i == 0 || comparable;
        }
    }
}
