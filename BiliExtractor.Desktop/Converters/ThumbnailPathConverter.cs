using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;
using BiliExtractor.Desktop.Services;

namespace BiliExtractor.Desktop.Converters;

public sealed class ThumbnailPathConverter : IValueConverter, IDisposable
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is string path ? ThumbnailImageCache.Shared.Get(path) : null;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    public void Dispose() => ThumbnailImageCache.Shared.Dispose();
}