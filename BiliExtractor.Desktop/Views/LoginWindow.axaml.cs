using Avalonia.Controls;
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

        WindowChrome.Attach(this, AppTitleBar, closeButton: CloseButton);

        viewModel.Completed += OnCompleted;
        viewModel.CloseRequested += OnCloseRequested;
        Closed += OnClosed;
        Opened += OnOpened;
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        await _viewModel.InitializeAsync();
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