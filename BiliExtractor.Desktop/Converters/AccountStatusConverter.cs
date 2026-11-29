using System.Globalization;
using Avalonia.Data.Converters;

namespace BiliExtractor.Desktop.Converters;

public sealed class AccountStatusConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string text)
        {
            return value;
        }

        var separator = text.IndexOf(" · ", StringComparison.Ordinal);
        return separator > 0 ? text[..separator] : text;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}