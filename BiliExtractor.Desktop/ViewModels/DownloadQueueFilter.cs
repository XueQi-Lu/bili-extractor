using BiliExtractor.Core.Models;
using BiliExtractor.Desktop.Models;

namespace BiliExtractor.Desktop.ViewModels;

public static class DownloadQueueFilter
{
    public static bool Matches(DownloadTaskItem task, QueueFilter filter) => filter switch
    {
        QueueFilter.Active => task.IsActive,
        QueueFilter.Completed => task.Status == DownloadStatus.Completed,
        QueueFilter.Failed => task.Status == DownloadStatus.Failed,
        QueueFilter.Canceled => task.Status == DownloadStatus.Canceled,
        _ => true,
    };
}