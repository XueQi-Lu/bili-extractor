using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;
using BiliExtractor.Tests.Support;

namespace BiliExtractor.Tests;

public class DownloadEngineTests
{
    [Fact]
    public async Task EnforcesMaximumConcurrencyOfThree()
    {
        var directory = NewTempDirectory();
        var downloader = new GatedDownloader();

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxConcurrency = 3,
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var tasks = Enumerable.Range(0, 4)
                .Select(index => engine.Enqueue(DownloadRequest.Video(
                    $"任务 {index}",
                    "720P",
                    $"https://cdn.example/{index}.mp4")))
                .ToArray();

            await downloader.WhenThreeStarted.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(3, downloader.StartCount);
            Assert.Equal(3, downloader.MaxConcurrent);

            downloader.Release();

            var completed = await Task.WhenAll(tasks.Select(task => WaitAsync(engine, task)));

            Assert.All(completed, task => Assert.Equal(DownloadStatus.Completed, task.Status));
            Assert.Equal(4, downloader.StartCount);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Cancel_DeletesPartFileAndMarksCanceled()
    {
        var directory = NewTempDirectory();
        var downloader = new BlockingDownloader();

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var task = engine.Enqueue(DownloadRequest.Video(
                "取消测试",
                "720P",
                "https://cdn.example/cancel.mp4"));

            await downloader.Started.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(engine.Cancel(task.Id));

            var finished = await WaitAsync(engine, task);

            Assert.Equal(DownloadStatus.Canceled, finished.Status);
            Assert.False(File.Exists(finished.FilePath!));
            Assert.Empty(Directory.GetFiles(directory, "*.part"));
            Assert.Equal(0, finished.SpeedBytesPerSecond);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Retry_TransientFailure_ThenCompletes()
    {
        var directory = NewTempDirectory();
        var downloader = new FlakyDownloader(failures: 1);

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxRetries = 1,
                RetryDelay = TimeSpan.Zero,
            });

            var task = engine.Enqueue(DownloadRequest.Video(
                "重试测试",
                "720P",
                "https://cdn.example/retry.mp4"));

            var finished = await WaitAsync(engine, task);

            Assert.Equal(DownloadStatus.Completed, finished.Status);
            Assert.Equal(1, finished.RetryCount);
            Assert.Equal(2, downloader.Calls);
            Assert.Null(finished.ErrorMessage);
            Assert.Equal("ok", await File.ReadAllTextAsync(finished.FilePath!));
            Assert.Empty(Directory.GetFiles(directory, "*.part"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Retry_Exhausted_MarksFailed()
    {
        var directory = NewTempDirectory();
        var downloader = new FlakyDownloader(failures: 10);

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxRetries = 1,
                RetryDelay = TimeSpan.Zero,
            });

            var task = engine.Enqueue(DownloadRequest.Video(
                "失败测试",
                "720P",
                "https://cdn.example/fail.mp4"));

            var finished = await WaitAsync(engine, task);

            Assert.Equal(DownloadStatus.Failed, finished.Status);
            Assert.Equal(1, finished.RetryCount);
            Assert.Contains("模拟网络中断", finished.ErrorMessage);
            Assert.Equal(2, downloader.Calls);
            Assert.Empty(Directory.GetFiles(directory, "*.part"));
            Assert.False(File.Exists(finished.FilePath!));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task DirectoryAtTargetPath_IsTreatedAsConflict()
    {
        var directory = NewTempDirectory();
        var conflictingDirectory = Path.Combine(directory, "标题 [720P].mp4");
        Directory.CreateDirectory(conflictingDirectory);

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = new ImmediateDownloader { Content = "new" },
                Muxer = new FakeMuxer(),
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var task = engine.Enqueue(DownloadRequest.Video(
                "标题",
                "720P",
                "https://cdn.example/directory-conflict.mp4"));

            var finished = await WaitAsync(engine, task);

            Assert.Equal(DownloadStatus.Completed, finished.Status);
            Assert.Equal("标题 [720P] (1).mp4", finished.FileName);
            Assert.True(Directory.Exists(conflictingDirectory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task FilenameConflict_AppendsSequenceSuffix()
    {
        var directory = NewTempDirectory();
        var existingPath = Path.Combine(directory, "标题 [1080P].mp4");
        await File.WriteAllTextAsync(existingPath, "old");

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = new ImmediateDownloader { Content = "new" },
                Muxer = new FakeMuxer(),
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var task = engine.Enqueue(DownloadRequest.Video(
                "标题",
                "1080P",
                "https://cdn.example/conflict.mp4"));

            var finished = await WaitAsync(engine, task);

            Assert.Equal("标题 [1080P] (1).mp4", finished.FileName);
            Assert.Equal("old", await File.ReadAllTextAsync(existingPath));
            Assert.Equal("new", await File.ReadAllTextAsync(finished.FilePath!));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task DashDownload_ReportsMergingAndCleansParts()
    {
        var directory = NewTempDirectory();
        var muxer = new FakeMuxer();
        var statuses = new List<DownloadStatus>();
        var sync = new object();

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = new ImmediateDownloader(),
                Muxer = muxer,
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            engine.TaskChanged += (_, args) =>
            {
                lock (sync)
                {
                    statuses.Add(args.Task.Status);
                }
            };

            var task = engine.Enqueue(DownloadRequest.DashVideo(
                "视频",
                "1080P",
                "https://cdn.example/video.m4s",
                "https://cdn.example/audio.m4s",
                "192K 高品质"));

            var finished = await WaitAsync(engine, task);

            Assert.Equal(DownloadStatus.Completed, finished.Status);
            Assert.Equal(
                new[]
                {
                    DownloadStatus.Queued,
                    DownloadStatus.Downloading,
                    DownloadStatus.Merging,
                    DownloadStatus.Completed,
                },
                statuses);

            var call = Assert.Single(muxer.Calls);
            Assert.EndsWith(".video.part", call.Video);
            Assert.EndsWith(".audio.part", call.Audio);
            Assert.Equal(finished.FilePath, call.Output);
            Assert.Equal("muxed", await File.ReadAllTextAsync(finished.FilePath!));
            Assert.Empty(Directory.GetFiles(directory, "*.part"));
            Assert.True(finished.DownloadedBytes > 0);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task AudioAndCover_UseExpectedFileNames()
    {
        var directory = NewTempDirectory();

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = new ImmediateDownloader(),
                Muxer = new FakeMuxer(),
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var audioTask = engine.Enqueue(DownloadRequest.Audio(
                "视频",
                "192K 高品质",
                "https://cdn.example/audio.m4a",
                new EpisodeItem { Index = 2, Title = "分集" }));
            var coverTask = engine.Enqueue(DownloadRequest.Cover(
                "视频",
                "https://i0.hdslb.com/cover.jpg"));

            var audio = await WaitAsync(engine, audioTask);
            var cover = await WaitAsync(engine, coverTask);

            Assert.Equal("视频 - P2 分集 [192K 高品质].m4a", audio.FileName);
            Assert.Equal("视频 - 封面.jpg", cover.FileName);
            Assert.True(audio.Status == DownloadStatus.Completed, audio.ErrorMessage);
            Assert.True(cover.Status == DownloadStatus.Completed, cover.ErrorMessage);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task FailedTask_PreservesBiliErrorKind()
    {
        var directory = NewTempDirectory();
        var downloader = new FailingDownloader(
            () => new BiliException(BiliErrorKind.Network, "模拟网络中断"));

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var task = engine.Enqueue(DownloadRequest.Video(
                "错误种类",
                "720P",
                "https://cdn.example/error-kind.mp4"));

            var finished = await WaitAsync(engine, task);

            Assert.Equal(DownloadStatus.Failed, finished.Status);
            Assert.Equal(BiliErrorKind.Network, finished.ErrorKind);
            Assert.Equal("模拟网络中断", finished.ErrorMessage);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RemoveFinished_RemovesOnlyTerminalTask()
    {
        var directory = NewTempDirectory();

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = new ImmediateDownloader(),
                Muxer = new FakeMuxer(),
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var task = engine.Enqueue(DownloadRequest.Video(
                "清理终态",
                "720P",
                "https://cdn.example/remove-finished.mp4"));

            await WaitAsync(engine, task);

            Assert.True(engine.RemoveFinished(task.Id));
            Assert.Null(engine.GetTask(task.Id));
            Assert.False(engine.RemoveFinished(task.Id));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RemoveFinished_DoesNotRemoveActiveTask()
    {
        var directory = NewTempDirectory();
        var downloader = new BlockingDownloader();

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var task = engine.Enqueue(DownloadRequest.Video(
                "活跃任务",
                "720P",
                "https://cdn.example/remove-active.mp4"));

            await downloader.Started.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.False(engine.RemoveFinished(task.Id));
            Assert.NotNull(engine.GetTask(task.Id));

            Assert.True(engine.Cancel(task.Id));
            await WaitAsync(engine, task);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RemoveCanceledQueuedTask_WhileWorkersBusy_SkipsTaskSafely()
    {
        var directory = NewTempDirectory();
        var downloader = new GatedDownloader();

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxConcurrency = 3,
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var active = Enumerable.Range(0, 3)
                .Select(index => engine.Enqueue(DownloadRequest.Video(
                    $"占用 {index}",
                    "720P",
                    $"https://cdn.example/active-{index}.mp4")))
                .ToArray();

            await downloader.WhenThreeStarted.WaitAsync(TimeSpan.FromSeconds(10));

            var queued = engine.Enqueue(DownloadRequest.Video(
                "排队后清理",
                "720P",
                "https://cdn.example/remove-canceled-queued.mp4"));

            Assert.Equal(DownloadStatus.Queued, queued.Status);
            Assert.True(engine.Cancel(queued.Id));
            Assert.Equal(DownloadStatus.Canceled, queued.Status);

            // 前三个任务仍被 GatedDownloader 阻塞，第四个 WorkItem 仍在队列中。
            Assert.True(engine.RemoveFinished(queued.Id));
            Assert.Null(engine.GetTask(queued.Id));
            Assert.DoesNotContain(engine.Tasks, task => task.Id == queued.Id);

            downloader.Release();

            var completed = await Task.WhenAll(active.Select(task => WaitAsync(engine, task)));

            Assert.All(completed, task => Assert.Equal(DownloadStatus.Completed, task.Status));
            Assert.Equal(DownloadStatus.Canceled, queued.Status);
            Assert.Equal(3, downloader.StartCount);
            Assert.False(engine.RemoveFinished(queued.Id));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RetryFailedTask_CreatesNewTaskAndCompletes()
    {
        var directory = NewTempDirectory();
        var downloader = new FlakyDownloader(failures: 2);

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxRetries = 1,
                RetryDelay = TimeSpan.Zero,
            });

            var failed = engine.Enqueue(DownloadRequest.Video(
                "重试入口",
                "720P",
                "https://cdn.example/retry-entry.mp4"));
            var failedResult = await WaitAsync(engine, failed);

            Assert.Equal(DownloadStatus.Failed, failedResult.Status);

            var retried = engine.Retry(failed.Id);

            Assert.NotNull(retried);
            Assert.NotEqual(failed.Id, retried!.Id);

            var completed = await WaitAsync(engine, retried);

            Assert.Equal(DownloadStatus.Completed, completed.Status);
            Assert.Equal("ok", await File.ReadAllTextAsync(completed.FilePath!));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task CancelQueuedTask_MarksCanceledWithoutStartingDownload()
    {
        var directory = NewTempDirectory();
        var downloader = new GatedDownloader();

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxConcurrency = 3,
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var tasks = Enumerable.Range(0, 4)
                .Select(index => engine.Enqueue(DownloadRequest.Video(
                    $"排队 {index}",
                    "720P",
                    $"https://cdn.example/queued-{index}.mp4")))
                .ToArray();

            await downloader.WhenThreeStarted.WaitAsync(TimeSpan.FromSeconds(10));

            var queued = tasks[3];
            Assert.Equal(DownloadStatus.Queued, queued.Status);
            Assert.True(engine.Cancel(queued.Id));
            Assert.Equal(DownloadStatus.Canceled, queued.Status);

            downloader.Release();
            var results = await Task.WhenAll(tasks.Take(3).Select(task => WaitAsync(engine, task)));

            Assert.All(results, task => Assert.Equal(DownloadStatus.Completed, task.Status));
            Assert.Equal(DownloadStatus.Canceled, tasks[3].Status);
            Assert.Equal(3, downloader.StartCount);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ExternalCancellation_CancelsDownloadAndReleasesSlot()
    {
        var directory = NewTempDirectory();
        var downloader = new CancelThenSucceedDownloader();

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxConcurrency = 1,
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            using var cts = new CancellationTokenSource();
            var first = engine.Enqueue(
                DownloadRequest.Video("外部取消", "720P", "https://cdn.example/cancel-token.mp4"),
                cts.Token);

            await downloader.Started.WaitAsync(TimeSpan.FromSeconds(10));
            cts.Cancel();

            var canceled = await WaitAsync(engine, first);

            Assert.Equal(DownloadStatus.Canceled, canceled.Status);
            Assert.True(downloader.ObservedCancellation);
            Assert.Empty(Directory.GetFiles(directory, "*.part"));

            var second = engine.Enqueue(
                DownloadRequest.Video("复用槽位", "720P", "https://cdn.example/second.mp4"));
            var completed = await WaitAsync(engine, second);

            Assert.Equal(DownloadStatus.Completed, completed.Status);
            Assert.Equal(2, downloader.Calls);
            Assert.Equal("ok", await File.ReadAllTextAsync(completed.FilePath!));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(BiliErrorKind.Forbidden, 403, false)]
    [InlineData(BiliErrorKind.NotFound, 404, false)]
    [InlineData(BiliErrorKind.Network, 0, true)]
    [InlineData(BiliErrorKind.Network, 500, true)]
    [InlineData(BiliErrorKind.RiskControl, 412, true)]
    public async Task RetryPolicy_ControlsAttemptCount(
        BiliErrorKind kind,
        int httpStatusCode,
        bool retryable)
    {
        var directory = NewTempDirectory();
        var downloader = new FailingDownloader(
            () => new BiliException(
                kind,
                $"模拟错误 {httpStatusCode}",
                httpStatusCode: httpStatusCode == 0 ? null : httpStatusCode));

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxRetries = 2,
                RetryDelay = TimeSpan.Zero,
            });

            var task = engine.Enqueue(DownloadRequest.Video(
                "策略测试",
                "720P",
                "https://cdn.example/policy.mp4"));

            var finished = await WaitAsync(engine, task);

            Assert.Equal(DownloadStatus.Failed, finished.Status);
            Assert.Equal(retryable ? 3 : 1, downloader.Calls);
            Assert.Equal(retryable ? 2 : 0, finished.RetryCount);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task BackupUrl_IsUsedWhenPrimaryFails()
    {
        var directory = NewTempDirectory();
        var downloader = new BackupFallbackDownloader();

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var task = engine.Enqueue(DownloadRequest.Video(
                "备份测试",
                "720P",
                "https://bad.example/primary.mp4",
                backupUrls: new[] { "https://good.example/backup.mp4" }));

            var finished = await WaitAsync(engine, task);

            Assert.Equal(DownloadStatus.Completed, finished.Status);
            Assert.Equal(2, downloader.Calls);
            Assert.Equal("backup-ok", await File.ReadAllTextAsync(finished.FilePath!));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(BiliErrorKind.Forbidden, 403)]
    [InlineData(BiliErrorKind.NotFound, 404)]
    public async Task BackupUrl_IsUsedWhenPrimaryReturnsHttp403Or404(BiliErrorKind kind, int statusCode)
    {
        var directory = NewTempDirectory();
        var downloader = new PrimaryErrorBackupFallbackDownloader(
            () => new BiliException(kind, $"CDN {statusCode}", httpStatusCode: statusCode));

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var task = engine.Enqueue(DownloadRequest.Video(
                "403回退",
                "720P",
                "https://bad.example/primary.mp4",
                backupUrls: new[] { "https://good.example/backup.mp4" }));

            var finished = await WaitAsync(engine, task);

            Assert.Equal(DownloadStatus.Completed, finished.Status);
            Assert.Equal(2, downloader.Calls);
            Assert.Equal("backup-ok", await File.ReadAllTextAsync(finished.FilePath!));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task EnqueueAsync_CancelledToken_CancelsUnderlyingDownload()
    {
        var directory = NewTempDirectory();
        var downloader = new CancelThenSucceedDownloader();

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxConcurrency = 1,
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            using var cts = new CancellationTokenSource();
            var enqueueTask = engine.EnqueueAsync(
                DownloadRequest.Video("异步取消", "720P", "https://cdn.example/async-cancel.mp4"),
                cts.Token);

            await downloader.Started.WaitAsync(TimeSpan.FromSeconds(10));
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => enqueueTask);

            var task = Assert.Single(engine.Tasks);
            var finished = await WaitAsync(engine, task);

            Assert.Equal(DownloadStatus.Canceled, finished.Status);
            Assert.True(downloader.ObservedCancellation);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task CancelAll_MarksQueuedTasksCanceledImmediately()
    {
        var directory = NewTempDirectory();
        var downloader = new GatedDownloader();

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxConcurrency = 3,
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var tasks = Enumerable.Range(0, 4)
                .Select(index => engine.Enqueue(DownloadRequest.Video(
                    $"全取消 {index}",
                    "720P",
                    $"https://cdn.example/cancel-all-{index}.mp4")))
                .ToArray();

            await downloader.WhenThreeStarted.WaitAsync(TimeSpan.FromSeconds(10));

            var queued = tasks[3];
            Assert.Equal(DownloadStatus.Queued, queued.Status);

            var count = engine.CancelAll();

            Assert.Equal(4, count);
            Assert.Equal(DownloadStatus.Canceled, queued.Status);

            var queuedDone = await WaitAsync(engine, queued);
            Assert.Equal(DownloadStatus.Canceled, queuedDone.Status);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ReportProgress_ThrottlesFrequentChunkNotifications()
    {
        var directory = NewTempDirectory();
        var downloader = new BurstProgressDownloader(chunks: 200);

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var progressNotifications = 0;
            var task = engine.Enqueue(DownloadRequest.Video(
                "进度节流",
                "720P",
                "https://cdn.example/burst.mp4"));
            task.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(DownloadTaskItem.DownloadedBytes))
                {
                    Interlocked.Increment(ref progressNotifications);
                }
            };

            var finished = await WaitAsync(engine, task);

            Assert.Equal(DownloadStatus.Completed, finished.Status);
            Assert.Equal(200 * 1024L, finished.DownloadedBytes);
            Assert.Equal(200 * 1024L, finished.TotalBytes);
            Assert.True(progressNotifications < 20, $"期望节流后通知次数远小于分片数，实际为 {progressNotifications}");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void BuildUris_PrioritizesOfficialMirrorCdnOverPcdn()
    {
        var uris = DownloadEngine.BuildUris(
            "https://xy123.mcdn.bilivideo.cn/v.m4s",
            new[]
            {
                "https://node1.szbdyd.com/v.m4s",
                "https://upos-sz-mirrorcos.bilivideo.com/v.m4s",
                "https://upos-sz-mirrorhw.bilivideo.com/v.m4s",
            });

        Assert.Equal(
            new[]
            {
                "upos-sz-mirrorcos.bilivideo.com",
                "upos-sz-mirrorhw.bilivideo.com",
                "xy123.mcdn.bilivideo.cn",
                "node1.szbdyd.com",
            },
            uris.Select(uri => uri.Host).ToArray());
    }

    [Fact]
    public async Task DashDownload_DownloadsVideoAndAudioConcurrently()
    {
        var directory = NewTempDirectory();
        var downloader = new ConcurrentDashBarrierDownloader();

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });

            var task = engine.Enqueue(DownloadRequest.DashVideo(
                "并发DASH",
                "1080P",
                "https://cdn.example/video.m4s",
                "https://cdn.example/audio.m4s",
                "192K 高品质"));

            var finished = await WaitAsync(engine, task);

            Assert.Equal(DownloadStatus.Completed, finished.Status);
            Assert.True(downloader.ObservedBothConcurrent);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task DashRetry_PreservesCompletedVideoStreamAndOnlyRetriesAudio()
    {
        var directory = NewTempDirectory();
        var downloader = new AudioFlakyDashDownloader();

        try
        {
            await using var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = downloader,
                Muxer = new FakeMuxer(),
                MaxRetries = 1,
                RetryDelay = TimeSpan.Zero,
            });

            var task = engine.Enqueue(DownloadRequest.DashVideo(
                "视频续传保留",
                "1080P",
                "https://cdn.example/video.m4s",
                "https://cdn.example/audio.m4s",
                "192K 高品质"));

            var finished = await WaitAsync(engine, task);

            Assert.Equal(DownloadStatus.Completed, finished.Status);
            Assert.Equal(1, downloader.VideoCalls);
            Assert.Equal(2, downloader.AudioCalls);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private sealed class ConcurrentDashBarrierDownloader : IStreamDownloader
    {
        private readonly TaskCompletionSource _bothEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _entered;

        public bool ObservedBothConcurrent { get; private set; }

        public async Task DownloadAsync(
            Uri uri,
            string destinationPath,
            Action<StreamProgress>? onProgress,
            CancellationToken cancellationToken = default)
        {
            var count = Interlocked.Increment(ref _entered);
            if (count >= 2)
            {
                ObservedBothConcurrent = true;
                _bothEntered.TrySetResult();
            }

            await _bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            await File.WriteAllTextAsync(destinationPath, "stream", cancellationToken);
            onProgress?.Invoke(new StreamProgress(6, 6));
        }
    }

    private sealed class AudioFlakyDashDownloader : IStreamDownloader
    {
        private readonly TaskCompletionSource _videoDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _videoCalls;
        private int _audioCalls;

        public int VideoCalls => Volatile.Read(ref _videoCalls);

        public int AudioCalls => Volatile.Read(ref _audioCalls);

        public async Task DownloadAsync(
            Uri uri,
            string destinationPath,
            Action<StreamProgress>? onProgress,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

            if (uri.AbsolutePath.Contains("video", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref _videoCalls);
                await File.WriteAllTextAsync(destinationPath, "video-data", cancellationToken);
                onProgress?.Invoke(new StreamProgress(10, 10));
                _videoDone.TrySetResult();
                return;
            }

            var audioCall = Interlocked.Increment(ref _audioCalls);
            if (audioCall == 1)
            {
                // 确保视频流先完成，再模拟音频流瞬断。
                await _videoDone.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                throw new IOException("模拟音频瞬断");
            }

            await File.WriteAllTextAsync(destinationPath, "audio-data", cancellationToken);
            onProgress?.Invoke(new StreamProgress(10, 10));
        }
    }

    private static Task<DownloadTaskItem> WaitAsync(DownloadEngine engine, DownloadTaskItem task)
        => engine.WaitForAsync(task.Id).WaitAsync(TimeSpan.FromSeconds(10));

    private static string NewTempDirectory()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "bili-extractor-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}