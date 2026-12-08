using System.Diagnostics;
using BiliExtractor.Core.Updates;
using BiliExtractor.Desktop.Models;
using BiliExtractor.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BiliExtractor.Desktop.ViewModels;

public sealed partial class UpdateViewModel : ObservableObject, IDisposable
{
    private readonly AppSettings _settings;
    private readonly SettingsService _settingsService;
    private readonly Action _requestShutdown;
    private readonly GitHubUpdateClient _client;
    private readonly Version _currentVersion;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private CancellationTokenSource? _downloadCts;
    private UpdateRelease? _release;
    private DownloadedUpdate? _package;
    private bool _installing;
    private bool _disposed;

    public UpdateViewModel(
        AppSettings settings,
        SettingsService settingsService,
        Action requestShutdown,
        GitHubUpdateClient? client = null)
    {
        _settings = settings;
        _settingsService = settingsService;
        _requestShutdown = requestShutdown;
        _client = client ?? new GitHubUpdateClient();
        _currentVersion = UpdateVersion.Normalize(
            typeof(UpdateViewModel).Assembly.GetName().Version ?? new Version(1, 0, 0));
    }

    public string CurrentVersionText => $"当前版本 v{_currentVersion.ToString(3)}";

    [ObservableProperty]
    private string _statusText = "尚未检查更新。";

    [ObservableProperty]
    private string _latestVersionText = "尚未检查";

    [ObservableProperty]
    private string _releaseNotes = string.Empty;

    [ObservableProperty]
    private bool _hasReleaseNotes;

    [ObservableProperty]
    private bool _isChecking;

    [ObservableProperty]
    private bool _isDownloading;

    [ObservableProperty]
    private bool _isUpdateAvailable;

    [ObservableProperty]
    private bool _isUpdateReady;

    [ObservableProperty]
    private double _downloadProgress;

    public bool CanCheck => !IsChecking && !IsDownloading && !_installing;

    public bool CanDownload => IsUpdateAvailable && !IsDownloading && !IsUpdateReady && _release is not null;

    public bool CanInstall => IsUpdateReady && !_installing && _package is not null;

    public bool HasUpdateIndicator => IsUpdateAvailable || IsUpdateReady;

    public string SettingsTooltip => HasUpdateIndicator ? "设置（有可用更新）" : "设置";

    public bool UpdateCheckDaily
    {
        get => _settings.UpdateCheckFrequency == UpdateCheckFrequency.Daily;
        set
        {
            if (value)
            {
                SetFrequency(UpdateCheckFrequency.Daily);
            }
        }
    }

    public bool UpdateCheckWeekly
    {
        get => _settings.UpdateCheckFrequency == UpdateCheckFrequency.Weekly;
        set
        {
            if (value)
            {
                SetFrequency(UpdateCheckFrequency.Weekly);
            }
        }
    }

    public bool UpdateCheckNever
    {
        get => _settings.UpdateCheckFrequency == UpdateCheckFrequency.Never;
        set
        {
            if (value)
            {
                SetFrequency(UpdateCheckFrequency.Never);
            }
        }
    }

    public async Task CheckOnStartupAsync()
    {
        if (_disposed || IsChecking || IsDownloading || _installing)
        {
            return;
        }

        var frequency = _settings.UpdateCheckFrequency;
        if (frequency == UpdateCheckFrequency.Never)
        {
            return;
        }

        var interval = frequency == UpdateCheckFrequency.Weekly
            ? TimeSpan.FromDays(7)
            : TimeSpan.FromDays(1);
        if (_settings.LastUpdateCheckUtc is { } last
            && DateTimeOffset.UtcNow - last < interval)
        {
            return;
        }

        try
        {
            await CheckCoreAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                StatusText = $"检查更新失败：{ex.Message}";
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        await CheckCoreAsync().ConfigureAwait(true);
    }

    private async Task CheckCoreAsync()
    {
        if (_disposed || IsChecking || IsDownloading || _installing)
        {
            return;
        }

        IsChecking = true;
        ErrorMessageReset();
        StatusText = "正在检查更新…";
        LatestVersionText = "正在检查…";

        var checkSucceeded = false;

        try
        {
            var release = await _client
                .CheckForUpdateAsync(_currentVersion, _lifetimeCts.Token)
                .ConfigureAwait(true);
            if (_disposed)
            {
                return;
            }

            checkSucceeded = true;

            if (release is null)
            {
                _release = null;
                IsUpdateAvailable = false;
                IsUpdateReady = false;
                LatestVersionText = "已是最新版本";
                ReleaseNotes = string.Empty;
                HasReleaseNotes = false;
                StatusText = $"当前已是最新版本 v{_currentVersion.ToString(3)}。";
                return;
            }

            _release = release;
            _package = null;
            IsUpdateAvailable = true;
            IsUpdateReady = false;
            DownloadProgress = 0;
            LatestVersionText = $"最新版本 v{release.Version.ToString(3)}";
            ReleaseNotes = release.Notes.Trim();
            HasReleaseNotes = !string.IsNullOrWhiteSpace(ReleaseNotes);
            StatusText = $"发现新版本 v{release.Version.ToString(3)}。";
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
            {
                StatusText = "检查更新已取消。";
            }
        }
        catch (UpdateException ex)
        {
            if (!_disposed)
            {
                StatusText = ex.Message;
            }
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                StatusText = $"检查更新失败：{ex.Message}";
            }
        }
        finally
        {
            IsChecking = false;
            if (checkSucceeded && !_disposed)
            {
                _settings.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
                _settingsService.Save(_settings);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadAsync()
    {
        if (_disposed || _release is null || IsDownloading)
        {
            return;
        }

        var release = _release;
        var destination = Path.Combine(
            Path.GetTempPath(),
            "BiliExtractorUpdate",
            release.Version.ToString(3));

        var downloadCts = new CancellationTokenSource();
        _downloadCts = downloadCts;
        IsDownloading = true;
        IsUpdateReady = false;
        DownloadProgress = 0;
        StatusText = "正在下载更新…";

        var progress = new Progress<UpdateDownloadProgress>(value =>
        {
            if (_disposed)
            {
                return;
            }

            DownloadProgress = value.Percent;
            StatusText = value.TotalBytes is > 0
                ? $"正在下载更新… {value.Percent:0}%"
                : $"正在下载更新… {value.ReceivedBytes / 1024d / 1024d:0.0} MB";
        });

        try
        {
            var package = await _client
                .DownloadAsync(release, destination, progress, downloadCts.Token)
                .ConfigureAwait(true);

            if (_disposed)
            {
                return;
            }

            _package = package;
            IsUpdateAvailable = false;
            IsUpdateReady = true;
            DownloadProgress = 100;
            StatusText = "更新已下载并通过 SHA256 校验。";
        }
        catch (OperationCanceledException) when (downloadCts.IsCancellationRequested)
        {
            if (!_disposed)
            {
                DownloadProgress = 0;
                IsUpdateReady = false;
                StatusText = "已取消下载，可重新下载。";
            }
        }
        catch (UpdateChecksumException ex)
        {
            if (!_disposed)
            {
                IsUpdateReady = false;
                DownloadProgress = 0;
                StatusText = $"更新包校验失败，已删除临时文件：{ex.Message}";
            }
        }
        catch (UpdateException ex)
        {
            if (!_disposed)
            {
                IsUpdateReady = false;
                DownloadProgress = 0;
                StatusText = $"下载失败：{ex.Message}";
            }
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                IsUpdateReady = false;
                DownloadProgress = 0;
                StatusText = $"下载失败：{ex.Message}";
            }
        }
        finally
        {
            downloadCts.Dispose();
            if (ReferenceEquals(_downloadCts, downloadCts))
            {
                _downloadCts = null;
            }

            IsDownloading = false;
        }
    }

    [RelayCommand]
    private void CancelDownload() => _downloadCts?.Cancel();

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private void Install()
    {
        if (_disposed || _installing || _package is null)
        {
            return;
        }

        var updaterSource = Path.Combine(
            AppContext.BaseDirectory,
            "updater",
            "BiliExtractor.Updater.exe");
        if (!File.Exists(updaterSource))
        {
            StatusText = "当前安装缺少更新器，请重新下载完整发布包后再试。";
            return;
        }

        try
        {
            _installing = true;
            NotifyCommandStates();

            var packageDirectory = Path.GetDirectoryName(_package.ZipPath)
                ?? Path.GetTempPath();
            var updaterDirectory = Path.Combine(packageDirectory, "updater");
            Directory.CreateDirectory(updaterDirectory);
            var updaterPath = Path.Combine(updaterDirectory, "BiliExtractor.Updater.exe");
            File.Copy(updaterSource, updaterPath, overwrite: true);

            var backupDirectory = Path.Combine(
                packageDirectory,
                "backup-" + DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss"));
            var logPath = Path.Combine(packageDirectory, "updater.log");

            var startInfo = new ProcessStartInfo(updaterPath)
            {
                WorkingDirectory = packageDirectory,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add("--wait-pid");
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
            startInfo.ArgumentList.Add("--zip");
            startInfo.ArgumentList.Add(_package.ZipPath);
            startInfo.ArgumentList.Add("--sha");
            startInfo.ArgumentList.Add(_package.Sha256);
            startInfo.ArgumentList.Add("--target");
            startInfo.ArgumentList.Add(AppContext.BaseDirectory.TrimEnd('\\', '/'));
            startInfo.ArgumentList.Add("--backup");
            startInfo.ArgumentList.Add(backupDirectory);
            startInfo.ArgumentList.Add("--launch");
            startInfo.ArgumentList.Add("BiliExtractor.Desktop.exe");
            startInfo.ArgumentList.Add("--log");
            startInfo.ArgumentList.Add(logPath);

            using var updaterProcess = Process.Start(startInfo);
            if (updaterProcess is null)
            {
                throw new InvalidOperationException("未能启动更新器进程。");
            }

            StatusText = "正在重启以完成更新…";
            _requestShutdown();
        }
        catch (Exception ex)
        {
            _installing = false;
            NotifyCommandStates();
            StatusText = $"启动更新器失败：{ex.Message}";
        }
    }

    private void SetFrequency(UpdateCheckFrequency frequency)
    {
        if (_settings.UpdateCheckFrequency == frequency)
        {
            return;
        }

        _settings.UpdateCheckFrequency = frequency;
        _settingsService.Save(_settings);
        OnPropertyChanged(nameof(UpdateCheckDaily));
        OnPropertyChanged(nameof(UpdateCheckWeekly));
        OnPropertyChanged(nameof(UpdateCheckNever));
    }

    private void ErrorMessageReset()
    {
        ReleaseNotes = string.Empty;
        HasReleaseNotes = false;
    }

    private void NotifyCommandStates()
    {
        OnPropertyChanged(nameof(CanCheck));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(HasUpdateIndicator));
        OnPropertyChanged(nameof(SettingsTooltip));
        CheckCommand.NotifyCanExecuteChanged();
        DownloadCommand.NotifyCanExecuteChanged();
        InstallCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsCheckingChanged(bool value) => NotifyCommandStates();

    partial void OnIsDownloadingChanged(bool value) => NotifyCommandStates();

    partial void OnIsUpdateAvailableChanged(bool value) => NotifyCommandStates();

    partial void OnIsUpdateReadyChanged(bool value) => NotifyCommandStates();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetimeCts.Cancel();
        _lifetimeCts.Dispose();
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        _downloadCts = null;
        _client.Dispose();
    }
}