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

    public DownloadTaskViewModel(
        DownloadTaskItem item,
        DownloadEngine engine,
        Action<DownloadTaskViewModel, DownloadTaskItem> onRetryStarted,
        Action<string> openPath)
    {
        _item = item;
        _engine = engine;
        _onRetryStarted = onRetryStarted;
        _openPath = openPath;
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

    public DownloadTaskItem Item => _item;

    [ObservableProperty]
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
    private int _retryCount;

    public void Refresh()
    {
        FileName = _item.FileName ?? string.Empty;
        FilePath = _item.FilePath;
        StatusText = _item.StatusText;
        ProgressText = _item.ProgressText;
        SpeedText = _item.SpeedText;
        ErrorMessage = _item.ErrorMessage;
        ProgressPercent = _item.ProgressPercent;
        RetryCount = _item.RetryCount;
        IsActive = _item.IsActive;
        IsQueued = _item.Status == DownloadStatus.Queued;
        IsDownloading = _item.Status == DownloadStatus.Downloading;
        IsMerging = _item.Status == DownloadStatus.Merging;
        IsFailed = _item.Status == DownloadStatus.Failed;
        IsCompleted = _item.Status == DownloadStatus.Completed;
        IsCanceled = _item.Status == DownloadStatus.Canceled;

        CancelCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        OpenFileCommand.NotifyCanExecuteChanged();
    }

    private bool CanCancel() => IsActive;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        _engine.Cancel(Id);
    }

    private bool CanRetry() => IsFailed;

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private void Retry()
    {
        var newTask = _engine.Retry(Id);
        if (newTask is null)
        {
            ErrorMessage = "当前任务无法重试。";
            return;
        }

        _onRetryStarted(this, newTask);
    }

    private bool CanOpenFile()
        => IsCompleted && !string.IsNullOrWhiteSpace(FilePath) && File.Exists(FilePath);

    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private void OpenFile()
    {
        if (!string.IsNullOrWhiteSpace(FilePath))
        {
            _openPath(FilePath);
        }
    }

    partial void OnErrorMessageChanged(string? value)
        => OpenFileCommand.NotifyCanExecuteChanged();

    partial void OnIsCompletedChanged(bool value)
        => OpenFileCommand.NotifyCanExecuteChanged();
}