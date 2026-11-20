using System.Windows;

namespace TuneForge.App.Controls;

/// <summary>Attached properties the shared control styles in App.xaml read.</summary>
public static class Ui
{
    /// <summary>Grey hint shown inside an empty TextBox (the app's TextBox template draws it).</summary>
    public static readonly DependencyProperty HintProperty =
        DependencyProperty.RegisterAttached("Hint", typeof(string), typeof(Ui), new FrameworkPropertyMetadata(null));

    public static string? GetHint(DependencyObject o) => (string?)o.GetValue(HintProperty);
    public static void SetHint(DependencyObject o, string? value) => o.SetValue(HintProperty, value);
}

/// <summary>true → Collapsed, false → Visible: shows an empty-state line while a list has no items.</summary>
public sealed class NotVisibleConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}
