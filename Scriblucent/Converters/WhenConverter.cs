using System.Globalization;
using System.Windows.Data;
using Scriblucent.Localization;

namespace Scriblucent.Converters;

/// <summary>A date as <see cref="LocalizationService.When"/> writes it.</summary>
public sealed class WhenConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is DateTime at ? LocalizationService.When(at) : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
