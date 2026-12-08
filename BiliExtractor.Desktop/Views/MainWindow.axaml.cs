using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using BiliExtractor.Desktop.Models;
using BiliExtractor.Desktop.Services;
using BiliExtractor.Desktop.ViewModels;

namespace BiliExtractor.Desktop.Views;

public partial class MainWindow : Window
{
    private const long MaxDroppedTextFileBytes = 256 * 1024;
    private static readonly BoxShadows NormalShellShadow = BoxShadows.Parse("0 5 20 0 #33000000");

    private readonly MainWindowViewModel _viewModel;
    private readonly StartupCloseState _startupState = new();
    private bool _queueExpanded = true;
    private GridLength _expandedQueueWidth = new(1, GridUnitType.Star);
    private bool _forceClose;
    private bool _confirmingClose;
    private PixelPoint? _savedPosition;
    private double _normalWidth;
    private double _normalHeight;
    private PixelPoint? _normalPosition;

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
            else if (args.Property == WidthProperty || args.Property == HeightProperty || args.Property == ClientSizeProperty)
            {
                CaptureNormalSize();
            }
        };
        PositionChanged += (_, _) => CaptureNormalPosition();

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Opened += OnOpened;
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        try
        {
            if (_savedPosition is PixelPoint saved && WindowState == WindowState.Normal)
            {
                WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.Manual;
                Position = saved;
            }

            CaptureNormalSize();
            CaptureNormalPosition();

            await StartupHealthCoordinator.RunAsync(
                _viewModel.InitializeAsync,
                () => _startupState.CanConfirmHealth,
                UpdateHealthSignal.NotifyFromEnvironment,
                () => _ = _viewModel.RunStartupUpdateCheckAsync(),
                _startupState.Token);
        }
        catch (Exception)
        {
            // 启动阶段异常不导致主窗口崩溃退出
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);

        if (!_forceClose
            && !e.Cancel
            && e.CloseReason == WindowCloseReason.WindowClosing
            && _viewModel.NeedsCloseConfirmation)
        {
            e.Cancel = true;
            _startupState.ConfirmCloseIf(cancelRequested: true);
            if (!_confirmingClose)
            {
                _ = ConfirmCloseAsync();
            }

            return;
        }

        if (!_startupState.ConfirmCloseIf(cancelRequested: e.Cancel))
        {
            return;
        }

        if (WindowState == Avalonia.Controls.WindowState.Normal)
        {
            CaptureNormalSize();
            CaptureNormalPosition();
        }

        var maximized = WindowState == Avalonia.Controls.WindowState.Maximized;
        var saveWidth = _normalWidth >= MinWidth ? _normalWidth : Math.Max(Width, MinWidth);
        var saveHeight = _normalHeight >= MinHeight ? _normalHeight : Math.Max(Height, MinHeight);
        var saveX = _normalPosition?.X ?? Position.X;
        var saveY = _normalPosition?.Y ?? Position.Y;
        _viewModel.SaveWindowState(saveWidth, saveHeight, saveX, saveY, maximized);
    }

    protected override void OnClosed(EventArgs e)
    {
        _startupState.Dispose();
        base.OnClosed(e);
    }

    private async Task ConfirmCloseAsync()
    {
        _confirmingClose = true;
        try
        {
            var confirmed = await ShowCloseConfirmationDialogAsync(_viewModel.CloseConfirmationMessage);
            if (confirmed)
            {
                _forceClose = true;
                Close();
            }
        }
        catch (Exception)
        {
            // 对话框意外失败时保持窗口打开，避免误中断下载
        }
        finally
        {
            _confirmingClose = false;
        }
    }

    private async Task<bool> ShowCloseConfirmationDialogAsync(string message)
    {
        var dialog = new Window
        {
            Title = "确认退出",
            Width = 400,
            Height = 180,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowDecorations = WindowDecorations.BorderOnly,
        };

        var keepButton = new Button
        {
            Content = "继续下载",
            MinWidth = 88,
        };
        keepButton.Classes.Add("tonal");

        var exitButton = new Button
        {
            Content = "仍然退出",
            MinWidth = 88,
        };
        exitButton.Classes.Add("primary");

        keepButton.Click += (_, _) => dialog.Close(false);
        exitButton.Click += (_, _) => dialog.Close(true);
        dialog.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                dialog.Close(false);
            }
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        buttons.Children.Add(keepButton);
        buttons.Children.Add(exitButton);

        var body = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        body.Children.Add(new TextBlock
        {
            Text = "仍有任务正在进行",
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
        });
        body.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
        });
        body.Children.Add(buttons);

        dialog.Content = body;
        return await dialog.ShowDialog<bool>(this);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var hasContent = e.DataTransfer.Contains(DataFormat.Text)
            || e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects = hasContent ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        try
        {
            var dropped = new List<string>();

            var text = e.DataTransfer.TryGetText();
            if (!string.IsNullOrWhiteSpace(text))
            {
                dropped.Add(text);
            }

            var files = e.DataTransfer.TryGetFiles();
            if (files is not null)
            {
                foreach (var item in files)
                {
                    var localPath = item.TryGetLocalPath();
                    if (string.IsNullOrWhiteSpace(localPath)
                        || !File.Exists(localPath)
                        || !localPath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var info = new FileInfo(localPath);
                    if (info.Length is > 0 and <= MaxDroppedTextFileBytes)
                    {
                        var content = await File.ReadAllTextAsync(localPath);
                        if (!string.IsNullOrWhiteSpace(content))
                        {
                            dropped.Add(content);
                        }
                    }
                }
            }

            if (dropped.Count > 0)
            {
                _viewModel.AppendDroppedLinks(dropped);
            }
        }
        catch (Exception)
        {
            // 忽略异常拖放内容，保持窗口可用
        }
    }

    private void UpdateShellForWindowState()
    {
        var maximized = WindowState == WindowState.Maximized;
        RootShell.Margin = maximized ? new Thickness(0) : new Thickness(8);
        RootShell.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(12);
        RootShell.BoxShadow = maximized ? default : NormalShellShadow;
        ResizeOverlay.IsVisible = !maximized;
    }

    private void CaptureNormalSize()
    {
        if (WindowState != WindowState.Normal)
        {
            return;
        }

        var width = ClientSize.Width >= MinWidth ? ClientSize.Width : Width;
        var height = ClientSize.Height >= MinHeight ? ClientSize.Height : Height;
        if (!double.IsNaN(width) && width >= MinWidth)
        {
            _normalWidth = width;
        }

        if (!double.IsNaN(height) && height >= MinHeight)
        {
            _normalHeight = height;
        }
    }

    private void CaptureNormalPosition()
    {
        if (WindowState == WindowState.Normal)
        {
            _normalPosition = Position;
        }
    }

    private void OnToggleQueueClick(object? sender, RoutedEventArgs e)
    {
        _queueExpanded = !_queueExpanded;

        if (_queueExpanded)
        {
            WorkspaceGrid.ColumnDefinitions[2].MinWidth = 350;
            WorkspaceGrid.ColumnDefinitions[2].Width = _expandedQueueWidth;
            QueueHeaderGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            QueueHeaderGrid.ColumnDefinitions[1].Width = GridLength.Auto;
            QueueCard.Padding = new Thickness(14, 14, 14, 12);
            QueueSplitter.IsVisible = true;
            QueueHeaderTitle.IsVisible = true;
            QueueBody.IsVisible = true;
            QueueCollapsedStrip.IsVisible = false;
        }
        else
        {
            var currentWidth = WorkspaceGrid.ColumnDefinitions[2].Width;
            if (currentWidth.IsStar || currentWidth.Value >= 200)
            {
                _expandedQueueWidth = currentWidth;
            }

            WorkspaceGrid.ColumnDefinitions[2].MinWidth = 52;
            WorkspaceGrid.ColumnDefinitions[2].Width = new GridLength(52);
            QueueHeaderGrid.ColumnDefinitions[0].Width = new GridLength(0);
            QueueHeaderGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
            QueueCard.Padding = new Thickness(6, 12);
            QueueSplitter.IsVisible = false;
            QueueHeaderTitle.IsVisible = false;
            QueueBody.IsVisible = false;
            QueueCollapsedStrip.IsVisible = true;
        }

        QueueChevronRight.IsVisible = _queueExpanded;
        QueueChevronLeft.IsVisible = !_queueExpanded;
        ToolTip.SetTip(QueueToggleButton, _queueExpanded ? "折叠下载队列" : "展开下载队列");
        AutomationProperties.SetName(QueueToggleButton, _queueExpanded ? "折叠下载队列" : "展开下载队列");
    }

    private void ApplySettings(AppSettings settings)
    {
        if (settings.WindowWidth >= MinWidth)
        {
            Width = settings.WindowWidth;
            _normalWidth = settings.WindowWidth;
        }
        else
        {
            _normalWidth = Width;
        }

        if (settings.WindowHeight >= MinHeight)
        {
            Height = settings.WindowHeight;
            _normalHeight = settings.WindowHeight;
        }
        else
        {
            _normalHeight = Height;
        }

        if (settings.WindowX is double savedX && settings.WindowY is double savedY)
        {
            var candidate = new PixelPoint((int)savedX, (int)savedY);
            if (IsPositionVisible(candidate))
            {
                _normalPosition = candidate;
                if (!settings.IsMaximized)
                {
                    _savedPosition = candidate;
                    WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.Manual;
                    Position = candidate;
                }
            }
        }

        if (settings.IsMaximized)
        {
            WindowState = Avalonia.Controls.WindowState.Maximized;
        }
    }

    private bool IsPositionVisible(PixelPoint position)
    {
        var screens = Screens.All;
        if (screens.Count == 0)
        {
            return true;
        }

        var dipWidth = Math.Max(Width, MinWidth);
        var dipHeight = Math.Max(Height, MinHeight);

        return screens.Any(screen =>
        {
            var scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
            var candidate = new PixelRect(
                position.X,
                position.Y,
                (int)Math.Round(dipWidth * scaling),
                (int)Math.Round(dipHeight * scaling));
            var visible = candidate.Intersect(screen.WorkingArea);
            return visible.Width >= (int)Math.Round(120 * scaling)
                && visible.Height >= (int)Math.Round(80 * scaling);
        });
    }
}