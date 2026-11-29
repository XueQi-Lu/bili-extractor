using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using BiliExtractor.Desktop.Models;
using BiliExtractor.Desktop.Services;
using BiliExtractor.Desktop.ViewModels;

namespace BiliExtractor.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private bool _queueExpanded = true;

    public MainWindow(MainWindowViewModel viewModel, AppSettings settings)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        WindowChrome.Attach(
            this,
            AppTitleBar,
            MinimizeButton,
            MaximizeButton,
            CloseButton,
            MaximizeGlyph,
            RestoreGlyph);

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

    private void OnToggleQueueClick(object? sender, RoutedEventArgs e)
    {
        _queueExpanded = !_queueExpanded;

        if (_queueExpanded)
        {
            WorkspaceGrid.RowDefinitions[3].Height = new GridLength(0.75, GridUnitType.Star);
            QueueSplitter.IsVisible = true;
            QueueBody.IsVisible = true;
        }
        else
        {
            WorkspaceGrid.RowDefinitions[3].Height = GridLength.Auto;
            QueueSplitter.IsVisible = false;
            QueueBody.IsVisible = false;
        }

        QueueChevronUp.IsVisible = _queueExpanded;
        QueueChevronDown.IsVisible = !_queueExpanded;
        ToolTip.SetTip(QueueToggleButton, _queueExpanded ? "折叠下载队列" : "展开下载队列");
        AutomationProperties.SetName(QueueToggleButton, _queueExpanded ? "折叠下载队列" : "展开下载队列");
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