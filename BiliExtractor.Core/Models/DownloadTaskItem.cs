using CommunityToolkit.Mvvm.ComponentModel;

namespace BiliExtractor.Core.Models;

public sealed partial class DownloadTaskItem : ObservableObject
{
    public string Id { get; } = Guid.NewGuid().ToString("N");

    public ExtractMode Mode { get; init; }

    public string Title { get; init; } = string.Empty;

    public string? CoverUrl { get; init; }

    public string? QualityLabel { get; init; }

    public EpisodeItem? Episode { get; init; }

    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.Now;

    [ObservableProperty]
    private DateTimeOffset? _startedAt;

    [ObservableProperty]
    private int _retryCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    [NotifyPropertyChangedFor(nameof(IsFinished))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private DownloadStatus _status = DownloadStatus.Queued;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercent))]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    [NotifyPropertyChangedFor(nameof(EtaText))]
    private long _downloadedBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercent))]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    [NotifyPropertyChangedFor(nameof(EtaText))]
    private long _totalBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpeedText))]
    [NotifyPropertyChangedFor(nameof(EtaText))]
    private double _speedBytesPerSecond;

    [ObservableProperty]
    private string? _fileName;

    [ObservableProperty]
    private string? _filePath;

    [ObservableProperty]
    private string? _errorMessage;

    public BiliErrorKind? ErrorKind { get; set; }

    [ObservableProperty]
    private DateTimeOffset? _finishedAt;

    public bool IsActive => Status is DownloadStatus.Queued or DownloadStatus.Downloading or DownloadStatus.Merging;

    public bool IsFinished => Status is DownloadStatus.Completed or DownloadStatus.Failed or DownloadStatus.Canceled;

    public double ProgressPercent =>
        TotalBytes <= 0 ? 0 : Math.Clamp(DownloadedBytes * 100d / TotalBytes, 0, 100);

    public string ProgressText => TotalBytes <= 0
        ? DownloadedBytes > 0 ? $"已下载 {FormatBytes(DownloadedBytes)}" : string.Empty
        : $"{ProgressPercent:0.0}% · {FormatBytes(DownloadedBytes)} / {FormatBytes(TotalBytes)}";

    public string SpeedText => SpeedBytesPerSecond <= 0 ? string.Empty : $"{FormatBytes((long)SpeedBytesPerSecond)}/s";

    public string EtaText
    {
        get
        {
            if (Status != DownloadStatus.Downloading
                || SpeedBytesPerSecond <= 0
                || TotalBytes <= 0
                || DownloadedBytes >= TotalBytes)
            {
                return string.Empty;
            }

            var remainingSeconds = (TotalBytes - DownloadedBytes) / SpeedBytesPerSecond;
            if (double.IsNaN(remainingSeconds) || double.IsInfinity(remainingSeconds) || remainingSeconds <= 0)
            {
                return string.Empty;
            }

            var seconds = (long)Math.Ceiling(remainingSeconds);
            if (seconds < 60)
            {
                return $"剩余 {seconds} 秒";
            }

            var minutes = seconds / 60;
            var remSec = seconds % 60;
            if (minutes < 60)
            {
                return remSec > 0 ? $"剩余 {minutes} 分 {remSec} 秒" : $"剩余 {minutes} 分";
            }

            var hours = minutes / 60;
            var remMin = minutes % 60;
            return remMin > 0 ? $"剩余 {hours} 小时 {remMin} 分" : $"剩余 {hours} 小时";
        }
    }

    public string StatusText => Status switch
    {
        DownloadStatus.Queued => "等待中",
        DownloadStatus.Downloading => "正在下载",
        DownloadStatus.Merging => "正在合并",
        DownloadStatus.Completed => "已完成",
        DownloadStatus.Failed => "失败",
        DownloadStatus.Canceled => "已取消",
        _ => string.Empty,
    };

    private static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024d:0.0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024d / 1024:0.0} MB",
        _ => $"{bytes / 1024d / 1024 / 1024:0.00} GB",
    };
}