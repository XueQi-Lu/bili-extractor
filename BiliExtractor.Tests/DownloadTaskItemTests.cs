using BiliExtractor.Core.Models;

namespace BiliExtractor.Tests;

public class DownloadTaskItemTests
{
    [Fact]
    public void NewTask_StartsQueuedWithNoProgress()
    {
        var task = new DownloadTaskItem();

        Assert.Equal(DownloadStatus.Queued, task.Status);
        Assert.Equal("等待中", task.StatusText);
        Assert.True(task.IsActive);
        Assert.False(task.IsFinished);
        Assert.Equal(0, task.ProgressPercent);
        Assert.Equal(string.Empty, task.ProgressText);
        Assert.Equal(string.Empty, task.SpeedText);
        Assert.Null(task.ErrorMessage);
    }

    [Theory]
    [InlineData(DownloadStatus.Queued, "等待中", true, false)]
    [InlineData(DownloadStatus.Downloading, "正在下载", true, false)]
    [InlineData(DownloadStatus.Merging, "正在合并", true, false)]
    [InlineData(DownloadStatus.Completed, "已完成", false, true)]
    [InlineData(DownloadStatus.Failed, "失败", false, true)]
    [InlineData(DownloadStatus.Canceled, "已取消", false, true)]
    public void Status_UpdatesTextAndFlags(DownloadStatus status, string text, bool active, bool finished)
    {
        var task = new DownloadTaskItem { Status = status };

        Assert.Equal(text, task.StatusText);
        Assert.Equal(active, task.IsActive);
        Assert.Equal(finished, task.IsFinished);
    }

    [Fact]
    public void StatusChange_NotifiesDependentProperties()
    {
        var task = new DownloadTaskItem();
        var changed = new List<string?>();
        task.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        task.Status = DownloadStatus.Merging;

        Assert.Contains(nameof(DownloadTaskItem.Status), changed);
        Assert.Contains(nameof(DownloadTaskItem.StatusText), changed);
        Assert.Contains(nameof(DownloadTaskItem.IsActive), changed);
        Assert.Contains(nameof(DownloadTaskItem.IsFinished), changed);
    }

    [Fact]
    public void ProgressPercent_IsComputedAndNotifies()
    {
        var task = new DownloadTaskItem();
        var changed = new List<string?>();
        task.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        task.TotalBytes = 200;
        task.DownloadedBytes = 50;

        Assert.Equal(25, task.ProgressPercent);
        Assert.Contains(nameof(DownloadTaskItem.ProgressPercent), changed);
        Assert.Contains(nameof(DownloadTaskItem.ProgressText), changed);
    }

    [Fact]
    public void ProgressPercent_IsClampedToHundred()
    {
        var task = new DownloadTaskItem { TotalBytes = 100, DownloadedBytes = 150 };

        Assert.Equal(100, task.ProgressPercent);
    }

    [Fact]
    public void ProgressText_ShowsDownloadedSizeWhenTotalUnknown()
    {
        var task = new DownloadTaskItem { DownloadedBytes = 2048 };

        Assert.Equal("已下载 2.0 KB", task.ProgressText);
    }

    [Fact]
    public void SpeedText_FormatsBytesPerSecond()
    {
        var task = new DownloadTaskItem { SpeedBytesPerSecond = 1536 };

        Assert.Equal("1.5 KB/s", task.SpeedText);
    }
}