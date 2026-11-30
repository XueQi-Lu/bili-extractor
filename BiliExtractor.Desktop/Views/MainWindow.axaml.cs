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
    private readonly StartupCloseState _startupState = new();
    private bool _queueExpanded = true;
    private PixelPoint? _savedPosition;

    public MainWindow(MainWindowViewModel viewModel, AppSettings settings)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        WindowChrome.Attach(
            this,
            MinimizeButton,
            MaximizeButton,
            CloseButton,
            MaximizeGlyph,
            RestoreGlyph);

        viewModel.AttachWindowService(new DesktopWindowService(this));
        ApplySettings(settings);
        UpdateShellForWindowState();
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty)
            {
                UpdateShellForWindowState();
            }
        };

        Opened += OnOpened;
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        if (_savedPosition is PixelPoint saved)
        {
            WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.Manual;
            Position = saved;
        }

        await StartupHealthCoordinator.RunAsync(
            _viewModel.InitializeAsync,
            () => _startupState.CanConfirmHealth,
            UpdateHealthSignal.NotifyFromEnvironment,
            () => _ = _viewModel.RunStartupUpdateCheckAsync(),
            _startupState.Token);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!_startupState.ConfirmCloseIf(cancelRequested: e.Cancel))
        {
            return;
        }

        var maximized = WindowState == Avalonia.Controls.WindowState.Maximized;
        _viewModel.SaveWindowState(Width, Height, Position.X, Position.Y, maximized);
    }

    protected override void OnClosed(EventArgs e)
    {
        _startupState.Dispose();
        base.OnClosed(e);
    }

    private void UpdateShellForWindowState()
    {
        var maximized = WindowState == WindowState.Maximized;
        RootShell.Margin = maximized ? new Thickness(0) : new Thickness(8);
        RootShell.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(12);
    }

    private void OnToggleQueueClick(object? sender, RoutedEventArgs e)
    {
        _queueExpanded = !_queueExpanded;

        if (_queueExpanded)
        {
            WorkspaceGrid.RowDefinitions[3].MinHeight = 190;
            WorkspaceGrid.RowDefinitions[3].Height = new GridLength(0.5, GridUnitType.Star);
            QueueSplitter.IsVisible = true;
            QueueBody.IsVisible = true;
        }
        else
        {
            WorkspaceGrid.RowDefinitions[3].MinHeight = 0;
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
            var saved = new PixelPoint((int)x, (int)y);
            _savedPosition = IsPositionVisible(saved) ? saved : null;
        }
    }

    private bool IsPositionVisible(PixelPoint position)
    {
        var screens = Screens.All;
        if (screens.Count == 0)
        {
            return true;
        }

        var candidate = new PixelRect(
            position.X,
            position.Y,
            (int)Math.Max(Width, MinWidth),
            (int)Math.Max(Height, MinHeight));

        return screens.Any(screen =>
        {
            var visible = candidate.Intersect(screen.WorkingArea);
            return visible.Width >= 120 && visible.Height >= 80;
        });
    }
}