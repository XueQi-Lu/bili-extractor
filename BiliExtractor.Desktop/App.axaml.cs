using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.Services;
using BiliExtractor.Desktop.ViewModels;
using BiliExtractor.Desktop.Views;

namespace BiliExtractor.Desktop;

public partial class App : Application
{
    private MainWindowViewModel? _mainViewModel;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settingsService = new SettingsService();
            var settings = settingsService.Load();
            ThemeService.Apply(settings.Theme);
            DownloadTempCleaner.Cleanup(settings.DownloadDirectory, TimeSpan.FromHours(24));

            var session = BiliSession.CreateDefault();
            var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = settings.DownloadDirectory,
            });
            var thumbnailService = new ThumbnailService();

            _mainViewModel = new MainWindowViewModel(
                session,
                engine,
                settingsService,
                settings,
                thumbnailService);
            var window = new MainWindow(_mainViewModel, settings);
            window.Opened += (_, _) => UpdateHealthSignal.NotifyFromEnvironment();
            desktop.MainWindow = window;

            desktop.Exit += (_, _) =>
            {
                _mainViewModel?.Dispose();

                if (Application.Current is { } application
                    && application.Resources.TryGetResource("ThumbnailPathConverter", null, out var resource)
                    && resource is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}