using Avalonia;
using Avalonia.Styling;
using BiliExtractor.Desktop.Models;

namespace BiliExtractor.Desktop.Services;

public static class ThemeService
{
    public static void Apply(AppTheme theme)
    {
        if (Application.Current is { } application)
        {
            application.RequestedThemeVariant = theme == AppTheme.Dark
                ? ThemeVariant.Dark
                : ThemeVariant.Light;
        }
    }
}