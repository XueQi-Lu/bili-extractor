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
            application.RequestedThemeVariant = theme switch
            {
                AppTheme.Dark => ThemeVariant.Dark,
                AppTheme.System => ThemeVariant.Default,
                _ => ThemeVariant.Light,
            };
        }
    }
}