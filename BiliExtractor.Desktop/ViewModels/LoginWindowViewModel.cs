using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QRCoder;

namespace BiliExtractor.Desktop.ViewModels;

public sealed partial class LoginWindowViewModel : ObservableObject, IDisposable
{
    private readonly BiliSession _session;
    private readonly IDesktopWindowService _windowService;
    private readonly DispatcherTimer _timer;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Func<string, Bitmap?> _qrImageFactory;
    private QrSession? _qrSession;
    private int _sessionVersion;
    private bool _disposed;

    public LoginWindowViewModel(BiliSession session, IDesktopWindowService windowService)
        : this(session, windowService, CreateQrBitmap, TimeSpan.FromSeconds(2))
    {
    }

    internal LoginWindowViewModel(
        BiliSession session,
        IDesktopWindowService windowService,
        Func<string, Bitmap?> qrImageFactory,
        TimeSpan pollInterval)
    {
        _session = session;
        _windowService = windowService;
        _qrImageFactory = qrImageFactory;
        _timer = new DispatcherTimer { Interval = pollInterval };
        _timer.Tick += OnTimerTick;
    }

    public event Action<BiliUser?>? Completed;

    public event Action? CloseRequested;

    [ObservableProperty]
    private Bitmap? _qrImage;

    [ObservableProperty]
    private string _statusText = "正在生成二维码…";

    [ObservableProperty]
    private string? _loginUrl;

    [ObservableProperty]
    private string _sessDataInput = string.Empty;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    public async Task InitializeAsync() => await RefreshQrAsync();

    [RelayCommand]
    private async Task RefreshQrAsync()
    {
        if (_disposed || IsBusy)
        {
            return;
        }

        _timer.Stop();
        ErrorMessage = null;
        IsBusy = true;
        StatusText = "正在生成二维码…";

        var previous = _qrSession;
        var session = new QrSession(_lifetime.Token, ++_sessionVersion);
        session.IsRefreshing = true;
        _qrSession = session;
        EndSession(previous);

        try
        {
            var qr = await CreateQrWithRetryAsync(session.Token);
            if (!IsCurrent(session))
            {
                return;
            }

            session.QrCodeKey = qr.QrCodeKey;
            session.ExpiresAt = qr.ExpiresAt;
            LoginUrl = qr.LoginUrl;

            var image = _qrImageFactory(qr.LoginUrl);
            if (!IsCurrent(session))
            {
                image?.Dispose();
                return;
            }

            var previousImage = QrImage;
            QrImage = image;

            try
            {
                previousImage?.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // 旧图已释放
            }

            StatusText = "请使用 B 站手机客户端扫码";
            _timer.Start();
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested || _lifetime.IsCancellationRequested)
        {
            // 新会话或窗口关闭取代了当前二维码生成
        }
        catch (BiliException ex)
        {
            if (!IsCurrent(session))
            {
                return;
            }

            session.IsFinished = true;
            ErrorMessage = ex.Message;
            StatusText = "二维码获取失败";
        }
        catch (Exception ex)
        {
            if (!IsCurrent(session))
            {
                return;
            }

            session.IsFinished = true;
            ErrorMessage = $"二维码生成失败：{ex.Message}";
            StatusText = "二维码获取失败";
        }
        finally
        {
            IsBusy = false;
            session.IsRefreshing = false;

            if (!IsCurrent(session) || session.IsFinished)
            {
                if (ReferenceEquals(_qrSession, session))
                {
                    _qrSession = null;
                }

                session.Dispose();
            }
        }
    }

    [RelayCommand]
    private void OpenLoginPage()
    {
        if (!string.IsNullOrWhiteSpace(LoginUrl))
        {
            _windowService.OpenUrl(LoginUrl);
        }
    }

    [RelayCommand]
    private async Task ManualLoginAsync()
    {
        if (_disposed || IsBusy)
        {
            return;
        }

        var sessData = SessDataInput.Trim();
        if (sessData.Length == 0)
        {
            ErrorMessage = "请输入 SESSDATA 或完整 Cookie。";
            return;
        }

        _timer.Stop();
        EndCurrentSession();
        IsBusy = true;
        ErrorMessage = null;
        StatusText = "正在验证 SESSDATA…";

        try
        {
            await _session.SetSessDataAsync(sessData, _lifetime.Token);
            if (_disposed)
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
                try
                {
                    await _session.LogoutAsync(_lifetime.Token);
                }
                catch (BiliException)
                {
                    // 内存凭据已清空；清理失败不覆盖“会话无效”的主错误
                }

                if (_disposed)
                {
                    return;
                }

                StatusText = "登录失败";
                ErrorMessage = "SESSDATA 无效或已过期。";
                return;
            }

            StatusText = "登录成功";
            Completed?.Invoke(user);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // 窗口关闭时取消手动登录
        }
        catch (BiliException ex)
        {
            if (_disposed)
            {
                return;
            }

            ErrorMessage = ex.Message;
            StatusText = "登录失败";
            await TryLogoutAsync();
        }
        catch (Exception ex)
        {
            if (_disposed)
            {
                return;
            }

            ErrorMessage = $"登录失败：{ex.Message}";
            StatusText = "登录失败";
            await TryLogoutAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    private async void OnTimerTick(object? sender, EventArgs e) => await PollOnceAsync();

    internal async Task PollOnceAsync()
    {
        var session = _qrSession;
        if (_disposed || session is null || session.IsPolling || session.QrCodeKey is null || !IsCurrent(session))
        {
            return;
        }

        if (DateTimeOffset.UtcNow >= session.ExpiresAt)
        {
            _timer.Stop();
            session.IsFinished = true;
            StatusText = "二维码已过期，请刷新";

            if (ReferenceEquals(_qrSession, session))
            {
                _qrSession = null;
            }

            session.Dispose();
            return;
        }

        session.IsPolling = true;

        try
        {
            var result = await _session.PollLoginAsync(session.QrCodeKey, session.Token);
            if (!IsCurrent(session))
            {
                return;
            }

            switch (result.Status)
            {
                case LoginPollStatus.Waiting:
                    StatusText = "等待扫码…";
                    break;

                case LoginPollStatus.Scanned:
                    StatusText = "已扫码，请在手机上确认";
                    break;

                case LoginPollStatus.Expired:
                    _timer.Stop();
                    session.IsFinished = true;
                    StatusText = "二维码已过期，请刷新";
                    break;

                case LoginPollStatus.Succeeded:
                    _timer.Stop();
                    session.IsFinished = true;
                    StatusText = "登录成功";
                    ErrorMessage = null;
                    Completed?.Invoke(result.User);
                    break;
            }
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested || _lifetime.IsCancellationRequested)
        {
            // 新二维码或窗口关闭取代了当前轮询
        }
        catch (BiliException ex) when (ex.Kind == BiliErrorKind.Network)
        {
            if (IsCurrent(session))
            {
                StatusText = "网络波动，正在重试…";
            }
        }
        catch (BiliException ex)
        {
            if (!IsCurrent(session))
            {
                return;
            }

            _timer.Stop();
            session.IsFinished = true;
            ErrorMessage = ex.Message;
            StatusText = "登录状态查询失败";
        }
        catch (Exception ex)
        {
            if (!IsCurrent(session))
            {
                return;
            }

            _timer.Stop();
            session.IsFinished = true;
            ErrorMessage = $"登录状态查询失败：{ex.Message}";
            StatusText = "登录状态查询失败";
        }
        finally
        {
            session.IsPolling = false;

            if (!IsCurrent(session) || session.IsFinished)
            {
                if (ReferenceEquals(_qrSession, session))
                {
                    _qrSession = null;
                }

                session.Dispose();
            }
        }
    }

    private bool IsCurrent(QrSession session)
        => !_disposed
            && ReferenceEquals(_qrSession, session)
            && session.Version == _sessionVersion;

    private void EndSession(QrSession? session)
    {
        if (session is null)
        {
            return;
        }

        session.TryCancel();

        if (!session.IsPolling && !session.IsRefreshing)
        {
            session.Dispose();
        }
    }

    private void EndCurrentSession()
    {
        var session = _qrSession;
        _qrSession = null;
        _sessionVersion++;
        EndSession(session);
    }

    private async Task<LoginQrSession> CreateQrWithRetryAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _session.CreateLoginQrAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(700, cancellationToken);
            return await _session.CreateLoginQrAsync(cancellationToken);
        }
    }

    private static Bitmap CreateQrBitmap(string content)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
        using var qrCode = new PngByteQRCode(data);
        var png = qrCode.GetGraphic(10);
        using var stream = new MemoryStream(png);
        return new Bitmap(stream);
    }

    private async Task TryLogoutAsync()
    {
        try
        {
            await _session.LogoutAsync();
        }
        catch (Exception)
        {
            // 清理失败不覆盖原始错误
        }
    }

    private sealed class QrSession : IDisposable
    {
        private readonly object _gate = new();
        private readonly CancellationTokenSource _cts;
        private bool _disposed;
        private bool _canceled;
        private int _cancelInProgress;

        public QrSession(CancellationToken lifetimeToken, int version)
        {
            Version = version;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
        }

        public int Version { get; }

        public string? QrCodeKey { get; set; }

        public DateTimeOffset ExpiresAt { get; set; }

        public bool IsPolling { get; set; }

        public bool IsRefreshing { get; set; }

        public bool IsFinished { get; set; }

        public CancellationToken Token => _cts.Token;

        public bool IsCancellationRequested => _cts.IsCancellationRequested;

        public bool TryCancel()
        {
            lock (_gate)
            {
                if (_disposed || _canceled)
                {
                    return false;
                }

                _canceled = true;
                _cancelInProgress++;
            }

            try
            {
                _cts.Cancel();
                return true;
            }
            finally
            {
                bool dispose;
                lock (_gate)
                {
                    _cancelInProgress--;
                    dispose = _disposed && _cancelInProgress == 0;
                }

                if (dispose)
                {
                    _cts.Dispose();
                }
            }
        }

        public void Dispose()
        {
            bool dispose;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                dispose = _cancelInProgress == 0;
            }

            if (dispose)
            {
                _cts.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTimerTick;

        var session = _qrSession;
        _qrSession = null;
        _sessionVersion++;
        EndSession(session);

        _lifetime.Cancel();

        var image = QrImage;
        QrImage = null;
        image?.Dispose();

        _lifetime.Dispose();
    }
}