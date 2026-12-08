using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;
using BiliExtractor.Desktop.Services;
using BiliExtractor.Desktop.ViewModels;
using BiliExtractor.Tests.Support;

namespace BiliExtractor.Tests;

public class DownloadTaskViewModelTests
{
    [Fact]
    public void FailedTask_MapsFriendlySummaryButKeepsTechnicalDetail()
    {
        var directory = NewTempDirectory();
        try
        {
            using var engine = NewEngine(directory);
            var item = new DownloadTaskItem
            {
                Title = "测试视频",
                Status = DownloadStatus.Failed,
                ErrorMessage = "底层网络 socket 已断开",
                ErrorKind = BiliErrorKind.Network,
            };

            var viewModel = new DownloadTaskViewModel(
                item,
                engine,
                (_, _) => { },
                _ => { },
                _ => { });

            Assert.Equal("网络连接失败，请检查网络或系统代理后重试。", viewModel.ErrorSummary);
            Assert.Equal("底层网络 socket 已断开", viewModel.ErrorDetail);
            Assert.False(viewModel.NeedsLogin);
            Assert.True(viewModel.IsFailed);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void LoginFailure_ExposesReloginHint()
    {
        var directory = NewTempDirectory();
        try
        {
            using var engine = NewEngine(directory);
            var item = new DownloadTaskItem
            {
                Title = "测试视频",
                Status = DownloadStatus.Failed,
                ErrorMessage = "credential expired",
                ErrorKind = BiliErrorKind.LoginRequired,
            };

            var viewModel = new DownloadTaskViewModel(
                item,
                engine,
                (_, _) => { },
                _ => { },
                _ => { });

            Assert.True(viewModel.NeedsLogin);
            Assert.Contains("重新登录", viewModel.ErrorSummary);
            Assert.True(viewModel.HasErrorHint);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void FinishedTask_OpenCommandsUseTaskPath()
    {
        var directory = NewTempDirectory();
        try
        {
            var filePath = Path.Combine(directory, "video.mp4");
            var item = new DownloadTaskItem
            {
                Title = "测试视频",
                Status = DownloadStatus.Completed,
                FilePath = filePath,
            };
            var openedFile = string.Empty;
            var openedDirectory = string.Empty;

            using var engine = NewEngine(directory);
            var viewModel = new DownloadTaskViewModel(
                item,
                engine,
                (_, _) => { },
                path => openedFile = path,
                path => openedDirectory = path);

            Assert.True(viewModel.CanOpenFile);
            Assert.True(viewModel.CanOpenDirectory);

            viewModel.OpenFileCommand.Execute(null);
            viewModel.OpenDirectoryCommand.Execute(null);

            Assert.Equal(filePath, openedFile);
            Assert.Equal(directory, openedDirectory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Refresh_ProgressOnlyUpdate_DoesNotRaiseStatusOrErrorNotifications()
    {
        var directory = NewTempDirectory();
        try
        {
            using var engine = NewEngine(directory);
            var item = new DownloadTaskItem
            {
                Title = "进度测试",
                Status = DownloadStatus.Downloading,
                TotalBytes = 10_000,
                DownloadedBytes = 1_000,
            };

            var viewModel = new DownloadTaskViewModel(
                item,
                engine,
                (_, _) => { },
                _ => { },
                _ => { });

            var raisedProperties = new List<string?>();
            viewModel.PropertyChanged += (_, args) => raisedProperties.Add(args.PropertyName);

            item.DownloadedBytes = 5_000;
            item.SpeedBytesPerSecond = 2_048;
            var statusChanged = viewModel.Refresh();

            Assert.False(statusChanged);
            Assert.Contains(nameof(DownloadTaskViewModel.ProgressPercent), raisedProperties);
            Assert.Contains(nameof(DownloadTaskViewModel.ProgressText), raisedProperties);
            Assert.Contains(nameof(DownloadTaskViewModel.SpeedText), raisedProperties);
            Assert.DoesNotContain(nameof(DownloadTaskViewModel.IsFinished), raisedProperties);
            Assert.DoesNotContain(nameof(DownloadTaskViewModel.IsActive), raisedProperties);
            Assert.DoesNotContain(nameof(DownloadTaskViewModel.ErrorSummary), raisedProperties);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Queue_ProgressOnlyRefresh_DoesNotMutateVisibleTasks()
    {
        var directory = NewTempDirectory();
        try
        {
            var downloader = new BlockingDownloader();
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });
            using var queue = new DownloadQueueViewModel(engine, _ => { }, _ => { }, _ => { });

            queue.AddRequests(new[]
            {
                DownloadRequest.Video("队列进度", "720P", "https://cdn.example/queue-progress.mp4"),
            });

            await downloader.Started.WaitAsync(TimeSpan.FromSeconds(10));

            var taskVm = Assert.Single(queue.Tasks);
            taskVm.Refresh();
            Assert.Single(queue.VisibleTasks);

            var visibleMutations = 0;
            queue.VisibleTasks.CollectionChanged += (_, _) => visibleMutations++;

            taskVm.Item.TotalBytes = 10_000;
            taskVm.Item.DownloadedBytes = 2_500;
            taskVm.Refresh();

            taskVm.Item.DownloadedBytes = 5_000;
            taskVm.Refresh();

            Assert.Equal(0, visibleMutations);
            engine.CancelAll();
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void CreateRevealFileStartInfo_OnWindows_QuotesPathSeparatelyFromSelectSwitch()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        const string pathWithSpaces = @"C:\Users\Test User\Videos\My Video [1080P].mp4";
        var startInfo = DesktopWindowService.CreateRevealFileStartInfo(pathWithSpaces);

        Assert.Equal("explorer.exe", startInfo.FileName);
        Assert.False(startInfo.UseShellExecute);
        Assert.Equal($"/select,\"{pathWithSpaces}\"", startInfo.Arguments);
    }

    [Fact]
    public void DownloadTaskItem_EtaText_FormatsSecondsMinutesAndHours()
    {
        var item = new DownloadTaskItem
        {
            Status = DownloadStatus.Downloading,
            TotalBytes = 100_000,
            DownloadedBytes = 55_000,
            SpeedBytesPerSecond = 1_000,
        };
        Assert.Equal("剩余 45 秒", item.EtaText);

        item.TotalBytes = 1_000_000;
        item.DownloadedBytes = 875_000;
        Assert.Equal("剩余 2 分 5 秒", item.EtaText);

        item.TotalBytes = 10_000_000;
        item.DownloadedBytes = 6_340_000;
        Assert.Equal("剩余 1 小时 1 分", item.EtaText);

        item.Status = DownloadStatus.Completed;
        Assert.Equal(string.Empty, item.EtaText);
    }

    [Fact]
    public async Task Queue_RetryCanceledAndRetryAllFailedAndRemoveSingleRecord()
    {
        var directory = NewTempDirectory();
        try
        {
            var downloader = new FlakyDownloader(failures: 1);
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });
            using var queue = new DownloadQueueViewModel(engine, _ => { }, _ => { }, _ => { });

            queue.AddRequests(new[]
            {
                DownloadRequest.Video("单条失败", "720P", "https://cdn.example/fail-once.mp4"),
            });

            var firstTask = Assert.Single(queue.Tasks);
            await engine.WaitForAsync(firstTask.Id).WaitAsync(TimeSpan.FromSeconds(5));
            firstTask.Refresh();

            Assert.True(firstTask.IsFailed);
            Assert.True(firstTask.ShowRetry);
            Assert.True(queue.RetryAllFailedCommand.CanExecute(null));

            queue.RetryAllFailedCommand.Execute(null);
            var retriedTask = Assert.Single(queue.Tasks);
            Assert.NotEqual(firstTask.Id, retriedTask.Id);

            await engine.WaitForAsync(retriedTask.Id).WaitAsync(TimeSpan.FromSeconds(5));
            retriedTask.Refresh();
            Assert.True(retriedTask.IsCompleted);
            Assert.True(retriedTask.RemoveCommand.CanExecute(null));

            retriedTask.RemoveCommand.Execute(null);
            Assert.Empty(queue.Tasks);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task CanceledTask_CanBeRetriedInEngineAndViewModel()
    {
        var directory = NewTempDirectory();
        try
        {
            var downloader = new CancelThenSucceedDownloader();
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });
            using var queue = new DownloadQueueViewModel(engine, _ => { }, _ => { }, _ => { });

            queue.AddRequests(new[]
            {
                DownloadRequest.Video("取消后重试", "720P", "https://cdn.example/cancel-retry.mp4"),
            });

            await downloader.Started.WaitAsync(TimeSpan.FromSeconds(5));
            var taskVm = Assert.Single(queue.Tasks);
            engine.Cancel(taskVm.Id);
            await engine.WaitForAsync(taskVm.Id).WaitAsync(TimeSpan.FromSeconds(5));
            taskVm.Refresh();

            Assert.True(taskVm.IsCanceled);
            Assert.True(taskVm.ShowRetry);
            Assert.True(taskVm.RetryCommand.CanExecute(null));

            taskVm.RetryCommand.Execute(null);
            var retried = Assert.Single(queue.Tasks);
            var done = await engine.WaitForAsync(retried.Id).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(DownloadStatus.Completed, done.Status);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void TaskCardMeta_CombinesModeAndQualityAndIncludesFileNameInTooltip()
    {
        var directory = NewTempDirectory();
        try
        {
            using var engine = NewEngine(directory);
            var withQuality = new DownloadTaskItem
            {
                Title = "测试视频标题",
                Mode = ExtractMode.Video,
                QualityLabel = "1080P 高清",
                FileName = "测试视频标题_1080P.mp4",
                FilePath = Path.Combine(directory, "测试视频标题_1080P.mp4"),
                Status = DownloadStatus.Downloading,
            };
            var withoutQuality = new DownloadTaskItem
            {
                Title = "测试封面",
                Mode = ExtractMode.Cover,
                Status = DownloadStatus.Queued,
            };

            var vm1 = new DownloadTaskViewModel(withQuality, engine, (_, _) => { }, _ => { }, _ => { });
            var vm2 = new DownloadTaskViewModel(withoutQuality, engine, (_, _) => { }, _ => { }, _ => { });

            Assert.Equal("视频 · 1080P 高清", vm1.SubtitleText);
            Assert.Contains("测试视频标题_1080P.mp4", vm1.TaskTooltipText);
            Assert.Equal("封面", vm2.SubtitleText);
            Assert.Equal("测试封面", vm2.TaskTooltipText);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static DownloadEngine NewEngine(string directory)
        => new(new DownloadEngineOptions
        {
            DownloadDirectory = directory,
            Downloader = new ImmediateDownloader(),
            MaxRetries = 0,
            RetryDelay = TimeSpan.Zero,
        });

    private static string NewTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bili-extractor-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}