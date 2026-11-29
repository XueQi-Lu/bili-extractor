namespace BiliExtractor.Core.Models;

public enum DownloadStatus
{
    Queued,
    Downloading,
    Merging,
    Completed,
    Failed,
    Canceled,
}