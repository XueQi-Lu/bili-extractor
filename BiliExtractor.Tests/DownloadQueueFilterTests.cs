using BiliExtractor.Core.Models;
using BiliExtractor.Desktop.Models;
using BiliExtractor.Desktop.ViewModels;

namespace BiliExtractor.Tests;

public class DownloadQueueFilterTests
{
    [Theory]
    [InlineData(DownloadStatus.Queued, QueueFilter.All, true)]
    [InlineData(DownloadStatus.Queued, QueueFilter.Active, true)]
    [InlineData(DownloadStatus.Downloading, QueueFilter.Active, true)]
    [InlineData(DownloadStatus.Merging, QueueFilter.Active, true)]
    [InlineData(DownloadStatus.Completed, QueueFilter.Active, false)]
    [InlineData(DownloadStatus.Completed, QueueFilter.Completed, true)]
    [InlineData(DownloadStatus.Failed, QueueFilter.Failed, true)]
    [InlineData(DownloadStatus.Canceled, QueueFilter.Failed, false)]
    [InlineData(DownloadStatus.Canceled, QueueFilter.Canceled, true)]
    [InlineData(DownloadStatus.Failed, QueueFilter.Canceled, false)]
    [InlineData(DownloadStatus.Canceled, QueueFilter.All, true)]
    public void Matches_MapsTaskStatusToFilter(
        DownloadStatus status,
        QueueFilter filter,
        bool expected)
    {
        var task = new DownloadTaskItem { Status = status };

        Assert.Equal(expected, DownloadQueueFilter.Matches(task, filter));
    }
}