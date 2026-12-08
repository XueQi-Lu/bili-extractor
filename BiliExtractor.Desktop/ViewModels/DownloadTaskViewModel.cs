using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BiliExtractor.Desktop.ViewModels;

public sealed partial class DownloadTaskViewModel : ObservableObject
{
    private readonly DownloadTaskItem _item;
    private readonly DownloadEngine _engine;
    private readonly Action<DownloadTaskViewModel, DownloadTaskItem> _onRetryStarted;
    private readonly Action<string> _openPath;
    private readonly Action<string> _openDirectory;
    private readonly Action<DownloadTaskViewModel>? _onRemove;
    private DownloadStatus _lastStatus;
    private BiliErrorKind? _lastErrorKind;
    private string? _lastErrorMessage;
    private string? _lastFilePath;
    private bool _initialized;
    private bool _isRefreshing;

    public DownloadTaskViewModel(
        DownloadTaskItem item,
        DownloadEngine engine,
        Action<DownloadTaskViewModel, DownloadTaskItem> onRetryStarted,
        Action<string> openPath,
        Action<string> openDirectory,
        Action<DownloadTaskViewModel>? onRemove = null)
    {
        _item = item;
        _engine = engine;
        _onRetryStarted = onRetryStarted;
        _openPath = openPath;
        _openDirectory = openDirectory;
        _onRemove = onRemove;
        ModeText = item.Mode switch
        {
            ExtractMode.Video => "视频",
            ExtractMode.Audio => "音频",
            ExtractMode.Cover => "封面",
            _ => "任务",
        };
        QualityLabel = item.QualityLabel ?? string.Empty;
        Refresh();
    }

    public string Id => _item.Id;

    public string Title => _item.Title;

    public string ModeText { get; }

    public string QualityLabel { get; }

    public bool HasQualityLabel => !string.IsNullOrWhiteSpace(QualityLabel);

    public string SubtitleText => HasQualityLabel ? $"{ModeText} · {QualityLabel}" : ModeText;

    public string TaskTooltipText => string.IsNullOrWhiteSpace(FileName)
        ? Title
        : $"{Title}\n文件：{FileName}";

    public DownloadTaskItem Item => _item;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TaskTooltipText))]
    private string _fileName = string.Empty;

    [ObservableProperty]
    private string? _filePath;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private string _speedText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEta))]
    private string _etaText = string.Empty;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private bool _isQueued;

    [ObservableProperty]
    private bool _isDownloading;

    [ObservableProperty]
    private bool _isMerging;

    [ObservableProperty]
    private bool _isFailed;

    [ObservableProperty]
    private bool _isCompleted;

    [ObservableProperty]
    private bool _isCanceled;

    [ObservableProperty]
    private bool _isRetrying;

    [ObservableProperty]
    private int _retryCount;

    public bool IsFinished => IsCompleted || IsFailed || IsCanceled;

    public bool ShowRetry => IsFailed || IsCanceled;

    public bool HasEta => !string.IsNullOrWhiteSpace(EtaText);

    public BiliErrorKind? ErrorKind => _item.ErrorKind;

    public string ErrorSummary => ErrorMessage is null
        ? string.Empty
        : ErrorKind switch
        {
            BiliErrorKind.Network => "网络连接失败，请检查网络或系统代理后重试。",
            BiliErrorKind.LoginRequired or BiliErrorKind.Credential => "登录状态已失效，请重新登录后再试。",
            BiliErrorKind.Forbidden => "当前账号无权访问该内容。",
            BiliErrorKind.NotFound => "视频已失效或不可用。",
            BiliErrorKind.RiskControl => "请求触发风控，请稍后重试。",
            BiliErrorKind.RegionRestricted => "该内容受地区限制，当前地区无法下载。",
            BiliErrorKind.PaidContent or BiliErrorKind.ChargingExclusive => "该内容需要购买或充电后才能下载。",
            BiliErrorKind.Storage => "保存文件失败，请检查磁盘空间和目录权限。",
            BiliErrorKind.Mux => "音视频合并失败，请重试。",
            BiliErrorKind.Unsupported => "当前任务不受支持。",
            _ => "下载失败，请重试。",
        };

    public string ErrorDetail => ErrorMessage ?? string.Empty;

    public bool NeedsLogin => ErrorKind is BiliErrorKind.LoginRequired or BiliErrorKind.Credential;

    public string ErrorHint => NeedsLogin ? "请到设置重新登录后再重试。" : string.Empty;

    public bool HasErrorHint => !string.IsNullOrWhiteSpace(ErrorHint);

    public bool CanOpenFile => IsCompleted && !string.IsNullOrWhiteSpace(FilePath);

    public bool CanOpenDirectory => IsFinished && !string.IsNullOrWhiteSpace(FilePath);

    public bool Refresh()
    {
        var currentStatus = _item.Status;
        var currentErrorKind = _item.ErrorKind;
        var currentErrorMessage = _item.ErrorMessage;
        var currentFilePath = _item.FilePath;

        var statusChanged = !_initialized || currentStatus != _lastStatus;
        var errorChanged = !_initialized
            || currentErrorKind != _lastErrorKind
            || !string.Equals(currentErrorMessage, _lastErrorMessage, StringComparison.Ordinal);
        var filePathChanged = !_initialized
            || !string.Equals(currentFilePath, _lastFilePath, StringComparison.Ordinal);

        _isRefreshing = true;
        try
        {
            FileName = _item.FileName ?? string.Empty;
            FilePath = currentFilePath;
            StatusText = _item.StatusText;
            ProgressText = _item.ProgressText;
            SpeedText = _item.SpeedText;
            EtaText = _item.EtaText;
            ErrorMessage = currentErrorMessage;
            ProgressPercent = _item.ProgressPercent;
            RetryCount = _item.RetryCount;

            if (statusChanged)
            {
                IsActive = _item.IsActive;
                IsQueued = currentStatus == DownloadStatus.Queued;
                IsDownloading = currentStatus == DownloadStatus.Downloading;
                IsMerging = currentStatus == DownloadStatus.Merging;
                IsFailed = currentStatus == DownloadStatus.Failed;
                IsCompleted = currentStatus == DownloadStatus.Completed;
                IsCanceled = currentStatus == DownloadStatus.Canceled;
            }
        }
        finally
        {
            _isRefreshing = false;
        }

        _lastStatus = currentStatus;
        _lastErrorKind = currentErrorKind;
        _lastErrorMessage = currentErrorMessage;
        _lastFilePath = currentFilePath;
        _initialized = true;

        if (errorChanged)
        {
            NotifyErrorProperties();
        }

        if (statusChanged || filePathChanged)
        {
            NotifyFileCommands();
        }

        if (statusChanged)
        {
            CancelCommand.NotifyCanExecuteChanged();
            RetryCommand.NotifyCanExecuteChanged();
            RemoveCommand.NotifyCanExecuteChanged();
        }

        return statusChanged;
    }

    private bool CanCancel() => IsActive;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        _engine.Cancel(Id);
    }

    private bool CanRetry() => (IsFailed || IsCanceled) && !IsRetrying;

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private void Retry()
    {
        if (IsRetrying)
        {
            return;
        }

        IsRetrying = true;

        try
        {
            var newTask = _engine.Retry(Id);
            if (newTask is null)
            {
                ErrorMessage = "任务状态已变化或仍不可用，无法重试。";
                return;
            }

            _onRetryStarted(this, newTask);
        }
        finally
        {
            IsRetrying = false;
        }
    }

    private bool CanRemove() => IsFinished && _onRemove is not null;

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove()
    {
        if (CanRemove())
        {
            _onRemove!(this);
        }
    }

    private bool CanOpenTaskFile()
        => IsCompleted && !string.IsNullOrWhiteSpace(FilePath);

    [RelayCommand(CanExecute = nameof(CanOpenTaskFile))]
    private void OpenFile()
    {
        if (!string.IsNullOrWhiteSpace(FilePath))
        {
            _openPath(FilePath);
        }
    }

    private bool CanOpenTaskDirectory()
        => IsFinished && !string.IsNullOrWhiteSpace(FilePath);

    [RelayCommand(CanExecute = nameof(CanOpenTaskDirectory))]
    private void OpenDirectory()
    {
        var directory = string.IsNullOrWhiteSpace(FilePath)
            ? null
            : Path.GetDirectoryName(FilePath);

        if (!string.IsNullOrWhiteSpace(directory))
        {
            _openDirectory(directory);
        }
    }

    partial void OnFilePathChanged(string? value)
    {
        if (!_isRefreshing)
        {
            NotifyFileCommands();
        }
    }

    partial void OnIsCompletedChanged(bool value)
    {
        if (!_isRefreshing)
        {
            NotifyFileCommands();
        }
    }

    partial void OnIsFailedChanged(bool value)
    {
        if (!_isRefreshing)
        {
            NotifyFileCommands();
        }
    }

    partial void OnIsCanceledChanged(bool value)
    {
        if (!_isRefreshing)
        {
            NotifyFileCommands();
        }
    }

    partial void OnIsRetryingChanged(bool value) => RetryCommand.NotifyCanExecuteChanged();

    partial void OnErrorMessageChanged(string? value)
    {
        if (!_isRefreshing)
        {
            NotifyErrorProperties();
        }
    }

    private void NotifyErrorProperties()
    {
        OnPropertyChanged(nameof(ErrorKind));
        OnPropertyChanged(nameof(ErrorSummary));
        OnPropertyChanged(nameof(ErrorDetail));
        OnPropertyChanged(nameof(NeedsLogin));
        OnPropertyChanged(nameof(ErrorHint));
        OnPropertyChanged(nameof(HasErrorHint));
    }

    private void NotifyFileCommands()
    {
        OnPropertyChanged(nameof(IsFinished));
        OnPropertyChanged(nameof(ShowRetry));
        OnPropertyChanged(nameof(CanOpenFile));
        OnPropertyChanged(nameof(CanOpenDirectory));
        OpenFileCommand.NotifyCanExecuteChanged();
        OpenDirectoryCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
    }
}