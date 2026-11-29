using Avalonia;
using Avalonia.Controls;
using BiliExtractor.Desktop.Models;
using BiliExtractor.Desktop.Services;
using BiliExtractor.Desktop.ViewModels;

namespace BiliExtractor.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;

    public MainWindow(MainWindowViewModel viewModel, AppSettings settings)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        viewModel.AttachWindowService(new DesktopWindowService(this));
        ApplySettings(settings);

        Opened += OnOpened;
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        try
        {
            await _viewModel.InitializeAsync();
        }
        catch (Exception)
        {
            // 初始化失败不阻断主界面
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        var maximized = WindowState == Avalonia.Controls.WindowState.Maximized;
        _viewModel.SaveWindowState(Width, Height, Position.X, Position.Y, maximized);
        base.OnClosing(e);
    }

    private void ApplySettings(AppSettings settings)
    {
        if (settings.WindowWidth >= MinWidth)
        {
            Width = settings.WindowWidth;
        }

        if (settings.WindowHeight >= MinHeight)
        {
            Height = settings.WindowHeight;
        }

        if (settings.IsMaximized)
        {
            WindowState = Avalonia.Controls.WindowState.Maximized;
        }
        else if (settings.WindowX is double x && settings.WindowY is double y)
        {
            WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.Manual;
            Position = new PixelPoint((int)x, (int)y);
        }
    }
}