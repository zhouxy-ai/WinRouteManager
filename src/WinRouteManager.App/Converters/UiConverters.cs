using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using WinRouteManager.Core.Models;

namespace WinRouteManager.App.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility.Visible;
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not Visibility.Visible;
}

public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string s && !string.IsNullOrWhiteSpace(s) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class IntEqualsToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is int current && parameter != null && int.TryParse(parameter.ToString(), out int expected))
        {
            return current == expected ? Visibility.Visible : Visibility.Collapsed;
        }
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class IntEqualsToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is int current && parameter != null && int.TryParse(parameter.ToString(), out int expected))
        {
            return current == expected;
        }
        return false;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is true && parameter != null && int.TryParse(parameter.ToString(), out int expected))
        {
            return expected;
        }
        return Binding.DoNothing;
    }
}

public sealed class RuleStatusToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush ActiveBrush = new(Color.FromRgb(0x3F, 0xB9, 0x50));
    private static readonly SolidColorBrush WarningBrush = new(Color.FromRgb(0xE3, 0xB3, 0x41));
    private static readonly SolidColorBrush OfflineBrush = new(Color.FromRgb(0x9E, 0x9E, 0x9E));
    private static readonly SolidColorBrush ErrorBrush = new(Color.FromRgb(0xF8, 0x51, 0x49));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is ManagedRuleStatus status
            ? status switch
            {
                ManagedRuleStatus.Active => ActiveBrush,
                ManagedRuleStatus.MissingInSystem => WarningBrush,
                ManagedRuleStatus.Overridden => ErrorBrush,
                _ => OfflineBrush
            }
            : OfflineBrush;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class AdapterKindToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush VpnBrush = new(Color.FromRgb(0x58, 0xA6, 0xFF));
    private static readonly SolidColorBrush PhysicalBrush = new(Color.FromRgb(0x3F, 0xB9, 0x50));
    private static readonly SolidColorBrush VirtualBrush = new(Color.FromRgb(0xB3, 0x92, 0xF0));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is EgressAdapterKind kind
            ? kind switch
            {
                EgressAdapterKind.VpnOrTunnel => VpnBrush,
                EgressAdapterKind.Physical => PhysicalBrush,
                _ => VirtualBrush
            }
            : VirtualBrush;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
