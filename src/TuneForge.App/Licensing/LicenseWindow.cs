using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace TuneForge.App.Licensing;

/// <summary>Shows licence status and machine id; activate by pasting a key or loading a .tflic file.</summary>
public sealed class LicenseWindow : Window
{
    private readonly LicenseManager _lm;
    private readonly TextBlock _status = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _detail = new() { Foreground = Theme.InkSoft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBox _key = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 90, FontFamily = new FontFamily("Consolas"), FontSize = 11, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    public LicenseWindow(LicenseManager lm)
    {
        _lm = lm;
        Title = "TuneForge licence";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(_status);
        root.Children.Add(_detail);

        var machine = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var copy = new Button { Content = "Copy", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0) };
        copy.Click += (_, _) => Clipboard.SetText(_lm.MachineId);
        DockPanel.SetDock(copy, Dock.Right);
        machine.Children.Add(copy);
        machine.Children.Add(new TextBlock { Text = $"Machine ID:  {_lm.MachineId}", FontFamily = new FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center });
        root.Children.Add(machine);
        root.Children.Add(new TextBlock { Text = "Send the machine ID with your order if you buy a licence bound to this computer.", Foreground = Theme.InkMuted, FontSize = 11, Margin = new Thickness(0, 2, 0, 12) });

        root.Children.Add(new TextBlock { Text = "Licence key", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        root.Children.Add(_key);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        Button B(string t, RoutedEventHandler h, bool primary = false)
        {
            var b = new Button { Content = t, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0) };
            if (primary) b.Style = (Style)Application.Current.Resources["PrimaryButton"];
            b.Click += h;
            buttons.Children.Add(b);
            return b;
        }
        B("Load file…", (_, _) => LoadFile());
        B("Remove licence", (_, _) => { _lm.Deactivate(); Refresh(); });
        B("Activate", (_, _) => Activate(_key.Text), primary: true);
        B("Close", (_, _) => Close());
        root.Children.Add(buttons);
        Content = root;
        Refresh();
    }

    private void Refresh()
    {
        _status.Text = _lm.Describe();
        _status.Foreground = _lm.State switch
        {
            LicenseState.Licensed => Theme.Status(BadgeKind.Good),
            LicenseState.Trial => Theme.Status(BadgeKind.Warning),
            _ => Theme.Status(BadgeKind.Bad),
        };
        _detail.Text = _lm.State switch
        {
            LicenseState.Licensed => $"Serial {_lm.License!.Serial}{(_lm.License.Email.Length > 0 ? " · " + _lm.License.Email : "")}. " +
                                     (_lm.License.Edition == Core.Licensing.Edition.Pro ? "All features enabled." : "Library and map finder need the Pro edition."),
            LicenseState.Trial => "All features are enabled during the trial. Afterwards TuneForge keeps working as a viewer until a licence is activated.",
            _ => "You can still open and inspect projects. Saving, exporting, the library and the map finder need a licence.",
        } + (_lm.LastError is { } err ? "\n" + err : "");
    }

    private void Activate(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) { MessageBox.Show(this, "Paste your licence key first.", Title); return; }
        var error = _lm.Activate(key);
        if (error != null) { MessageBox.Show(this, error, Title, MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        _key.Clear();
        Refresh();
        MessageBox.Show(this, $"Activated: {_lm.Describe()}.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void LoadFile()
    {
        var dlg = new OpenFileDialog { Filter = "TuneForge licence (*.tflic)|*.tflic|All files (*.*)|*.*" };
        if (dlg.ShowDialog(this) == true) Activate(File.ReadAllText(dlg.FileName));
    }
}
