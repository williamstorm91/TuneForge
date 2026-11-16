using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace TuneForge.App.Dialogs;

/// <summary>Small code-built dialog: labelled rows plus OK/Cancel. Keeps the dialogs compact and consistent.</summary>
public class FormWindow : Window
{
    private readonly Grid _grid = new() { Margin = new Thickness(14) };
    private int _row;

    public FormWindow(string title, double width = 420)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var root = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(14, 0, 14, 14) };
        var ok = new Button { Content = "OK", Width = 84, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", Width = 84, IsCancel = true };
        ok.Click += (_, _) =>
        {
            string? error = Validate();
            if (error != null) { MessageBox.Show(this, error, Title, MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            DialogResult = true;
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(new ScrollViewer { Content = _grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 700 });
        Content = root;
    }

    protected virtual string? Validate() => null;

    protected void Section(string text)
    {
        _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var tb = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, _row == 0 ? 0 : 12, 0, 4) };
        Grid.SetRow(tb, _row++);
        Grid.SetColumnSpan(tb, 2);
        _grid.Children.Add(tb);
    }

    protected T Add<T>(string label, T control) where T : FrameworkElement
    {
        _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 8, 3) };
        Grid.SetRow(l, _row);
        control.Margin = new Thickness(0, 3, 0, 3);
        Grid.SetRow(control, _row++);
        Grid.SetColumn(control, 1);
        _grid.Children.Add(l);
        _grid.Children.Add(control);
        return control;
    }

    protected TextBox Field(string label, string value) => Add(label, new TextBox { Text = value });

    protected ComboBox Choice<TEnum>(string label, TEnum value) where TEnum : struct, Enum
    {
        var cb = new ComboBox { ItemsSource = Enum.GetValues<TEnum>(), SelectedItem = value };
        return Add(label, cb);
    }

    protected CheckBox Check(string label, bool value) => Add(label, new CheckBox { IsChecked = value, VerticalAlignment = VerticalAlignment.Center });

    public static string Hex(int v) => "0x" + v.ToString("X");

    public static bool TryParseInt(string s, out int value)
    {
        s = s.Trim().Replace("_", "");
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || s.StartsWith("$"))
            return int.TryParse(s.TrimStart('$').AsSpan(s.StartsWith("$") ? 0 : 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        if (s.EndsWith("h", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(s.AsSpan(0, s.Length - 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    public static bool TryParseDouble(string s, out double value) =>
        double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    public static string Num(double v) => v.ToString("0.##########", CultureInfo.InvariantCulture);
}

/// <summary>Single text prompt.</summary>
public sealed class InputWindow : FormWindow
{
    private readonly TextBox _box;

    public InputWindow(string title, string label, string value) : base(title, 380)
    {
        _box = Field(label, value);
        Loaded += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    public string Value => _box.Text.Trim();

    public static string? Ask(Window owner, string title, string label, string value = "")
    {
        var w = new InputWindow(title, label, value) { Owner = owner };
        return w.ShowDialog() == true ? w.Value : null;
    }
}
