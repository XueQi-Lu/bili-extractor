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
    private string? _qrCodeKey;
    private DateTimeOffset _expiresAt;
    private bool _polling;
    private bool _disposed;

    public LoginWindowViewModel(BiliSession session, IDesktopWindowService windowService)
    {
        _session = session;
        _windowService = windowService;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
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
        _qrCodeKey = null;
        ErrorMessage = null;
        IsBusy = true;
        StatusText = "正在生成二维码…";

        try
        {
            var qr = await CreateQrWithRetryAsync();
            _qrCodeKey = qr.QrCodeKey;
            _expiresAt = qr.ExpiresAt;
            LoginUrl = qr.LoginUrl;

            var image = CreateQrBitmap(qr.LoginUrl);
            var previous = QrImage;
            QrImage = image;

            try
            {
                previous?.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // 旧图已释放
            }

            StatusText = "请使用 B 站手机客户端扫码";
            _timer.Start();
        }
        catch (BiliException ex)
        {
            ErrorMessage = ex.Message;
            StatusText = "二维码获取失败";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"二维码生成失败：{ex.Message}";
            StatusText = "二维码获取失败";
        }
        finally
        {
            IsBusy = false;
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
        IsBusy = true;
        ErrorMessage = null;
        StatusText = "正在验证 SESSDATA…";

        try
        {
            await _session.SetSessDataAsync(sessData);
            var user = await _session.GetCurrentUserAsync();
            if (user is null)
            {
                await _session.LogoutAsync();
                StatusText = "登录失败";
                ErrorMessage = "SESSDATA 无效或已过期。";
                return;
            }

            StatusText = "登录成功";
            Completed?.Invoke(user);
        }
        catch (BiliException ex)
        {
            ErrorMessage = ex.Message;
            StatusText = "登录失败";
            await TryLogoutAsync();
        }
        catch (Exception ex)
        {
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

    private async void OnTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || _polling || _qrCodeKey is null)
        {
            return;
        }

        if (DateTimeOffset.UtcNow >= _expiresAt)
        {
            _timer.Stop();
            StatusText = "二维码已过期，请刷新";
            return;
        }

        _polling = true;

        try
        {
            var result = await _session.PollLoginAsync(_qrCodeKey);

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
                    StatusText = "二维码已过期，请刷新";
                    break;

                case LoginPollStatus.Succeeded:
                    _timer.Stop();
                    StatusText = "登录成功";
                    ErrorMessage = null;
                    Completed?.Invoke(result.User);
                    break;
            }
        }
        catch (BiliException ex) when (ex.Kind == BiliErrorKind.Network)
        {
            StatusText = "网络波动，正在重试…";
        }
        catch (BiliException ex)
        {
            _timer.Stop();
            ErrorMessage = ex.Message;
            StatusText = "登录状态查询失败";
        }
        catch (Exception ex)
        {
            _timer.Stop();
            ErrorMessage = $"登录状态查询失败：{ex.Message}";
            StatusText = "登录状态查询失败";
        }
        finally
        {
            _polling = false;
        }
    }

    private async Task<LoginQrSession> CreateQrWithRetryAsync()
    {
        try
        {
            return await _session.CreateLoginQrAsync();
        }
        catch (Exception)
        {
            await Task.Delay(700);
            return await _session.CreateLoginQrAsync();
        }
    }

    private static Bitmap CreateQrBitmap(string content)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(10);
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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTimerTick;

        var image = QrImage;
        QrImage = null;
        image?.Dispose();
    }
}