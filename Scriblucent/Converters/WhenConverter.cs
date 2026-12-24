using System.Globalization;
using System.Windows.Data;
using Scriblucent.Localization;

namespace Scriblucent.Converters;

/// <summary>A date as <see cref="LocalizationService.When"/> writes it, or with the parameter "Day" the day alone.</summary>
public sealed class WhenConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is not DateTime at ? string.Empty : parameter is "Day" ? LocalizationService.Day(at) : LocalizationService.When(at);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
