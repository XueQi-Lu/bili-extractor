using Avalonia.Controls;
using Avalonia.Input;
using BiliExtractor.Core.Models;
using BiliExtractor.Desktop.Services;
using BiliExtractor.Desktop.ViewModels;

namespace BiliExtractor.Desktop.Views;

public partial class LoginWindow : Window
{
    private readonly LoginWindowViewModel _viewModel;

    public LoginWindow(LoginWindowViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        WindowChrome.Attach(this, closeButton: CloseButton);

        viewModel.Completed += OnCompleted;
        viewModel.CloseRequested += OnCloseRequested;
        Closed += OnClosed;
        Opened += OnOpened;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close(null);
            return;
        }

        base.OnKeyDown(e);
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        try
        {
            await _viewModel.InitializeAsync();
        }
        catch (Exception)
        {
            // 登录窗口初始化异常不导致进程崩溃
        }
    }

    private void OnCompleted(BiliUser? user) => Close(new LoginResult(true, user));

    private void OnCloseRequested() => Close(null);

    private void OnClosed(object? sender, EventArgs e)
    {
        _viewModel.Completed -= OnCompleted;
        _viewModel.CloseRequested -= OnCloseRequested;
        _viewModel.Dispose();
    }
}