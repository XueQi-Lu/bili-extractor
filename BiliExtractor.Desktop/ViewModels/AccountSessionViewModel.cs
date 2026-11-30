using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BiliExtractor.Desktop.ViewModels;

public sealed partial class AccountSessionViewModel : ObservableObject, IDisposable
{
    private readonly BiliSession _session;
    private readonly Func<BiliSession, Task<LoginResult?>> _showLogin;
    private readonly Func<Task> _refreshQualities;
    private readonly Action<string> _setStatus;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _operationInProgress;
    private bool _disposed;

    public AccountSessionViewModel(
        BiliSession session,
        Func<BiliSession, Task<LoginResult?>> showLogin,
        Func<Task> refreshQualities,
        Action<string> setStatus)
    {
        _session = session;
        _showLogin = showLogin;
        _refreshQualities = refreshQualities;
        _setStatus = setStatus;
    }

    [ObservableProperty]
    private string _loginStatusText = "游客模式";

    [ObservableProperty]
    private bool _isLoggedIn;

    public async Task InitializeAsync()
    {
        if (_disposed || _operationInProgress)
        {
            return;
        }

        _operationInProgress = true;
        NotifySessionCommands();

        try
        {
            if (!await _session.RestoreAsync(_lifetime.Token))
            {
                return;
            }

            var user = await _session.GetCurrentUserAsync(_lifetime.Token);
            if (_disposed)
            {
                return;
            }

            if (user is null)
            {
                await _session.LogoutAsync(_lifetime.Token);
                return;
            }

            IsLoggedIn = true;
            LoginStatusText = $"已登录 · {user.Name}";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // 窗口关闭时取消初始化
        }
        catch (BiliException ex)
        {
            SetStatus(ex.Message);
        }
        finally
        {
            _operationInProgress = false;
            NotifySessionCommands();
        }
    }

    private bool CanStartSessionOperation() => !_operationInProgress;

    [RelayCommand(CanExecute = nameof(CanStartSessionOperation))]
    private async Task LoginAsync()
    {
        if (_operationInProgress || _disposed)
        {
            return;
        }

        _operationInProgress = true;
        NotifySessionCommands();

        try
        {
            LoginResult? result;
            try
            {
                result = await _showLogin(_session);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                SetStatus($"打开登录窗口失败：{ex.Message}");
                return;
            }

            if (_disposed || result is not { Succeeded: true })
            {
                return;
            }

            IsLoggedIn = true;
            LoginStatusText = string.IsNullOrWhiteSpace(result.User?.Name)
                ? "已登录"
                : $"已登录 · {result.User!.Name}";
            SetStatus("登录成功，正在刷新画质选项…");
            await _refreshQualities();

            if (_disposed)
            {
                return;
            }

            SetStatus("登录成功，画质选项已刷新。");
        }
        finally
        {
            _operationInProgress = false;
            NotifySessionCommands();
        }
    }

    [RelayCommand(CanExecute = nameof(CanStartSessionOperation))]
    private async Task LogoutAsync()
    {
        if (_operationInProgress || _disposed)
        {
            return;
        }

        _operationInProgress = true;
        NotifySessionCommands();

        try
        {
            string? cleanupError = null;

            try
            {
                await _session.LogoutAsync(_lifetime.Token);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                return;
            }
            catch (BiliException ex)
            {
                // 内存凭据已清空，但持久化删除失败；仍然反映为游客并提示用户。
                cleanupError = ex.Message;
            }

            if (_disposed)
            {
                return;
            }

            IsLoggedIn = false;
            LoginStatusText = "游客模式";
            SetStatus(cleanupError is null
                ? "已退出登录，正在恢复游客画质…"
                : $"已退出登录，但本地凭据删除失败：{cleanupError}");
            await _refreshQualities();

            if (_disposed)
            {
                return;
            }

            SetStatus(cleanupError is null
                ? "已退出登录。"
                : "已退出登录，但本地凭据可能仍存在，请重新登录后再次退出或手动清理。");
        }
        finally
        {
            _operationInProgress = false;
            NotifySessionCommands();
        }
    }

    private void NotifySessionCommands()
    {
        LoginCommand.NotifyCanExecuteChanged();
        LogoutCommand.NotifyCanExecuteChanged();
    }

    private void SetStatus(string message)
    {
        if (!_disposed)
        {
            _setStatus(message);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}