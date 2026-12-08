using System.Diagnostics;
using System.Threading.Channels;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Utilities;

namespace BiliExtractor.Core.Downloading;

public sealed class DownloadTaskChangedEventArgs : EventArgs
{
    public DownloadTaskChangedEventArgs(DownloadTaskItem task)
    {
        Task = task;
    }

    public DownloadTaskItem Task { get; }
}

public sealed class DownloadEngine : IAsyncDisposable, IDisposable
{
    private readonly DownloadEngineOptions _options;
    private readonly IStreamDownloader _downloader;
    private readonly IFfmpegMuxer _muxer;
    private readonly bool _ownsDownloader;
    private readonly Channel<WorkItem> _channel;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<string, WorkItem> _items = new(StringComparer.Ordinal);
    private readonly object _itemsLock = new();
    private readonly object _pathsLock = new();
    private readonly HashSet<string> _reservedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Task[] _workers;
    private int _disposed;

    public DownloadEngine(DownloadEngineOptions? options = null)
    {
        _options = options ?? new DownloadEngineOptions();

        if (_options.MaxConcurrency is < 1 or > 3)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "并发下载数必须在 1 到 3 之间。");
        }

        if (_options.MaxRetries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "重试次数不能为负数。");
        }

        _downloader = _options.Downloader ?? new HttpStreamDownloader();
        _ownsDownloader = _options.Downloader is null;
        _muxer = _options.Muxer ?? new FfmpegMuxer();

        _channel = Channel.CreateUnbounded<WorkItem>(new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = false,
        });

        _workers = Enumerable
            .Range(0, _options.MaxConcurrency)
            .Select(_ => Task.Run(WorkerLoopAsync))
            .ToArray();
    }

    public event EventHandler<DownloadTaskChangedEventArgs>? TaskChanged;

    public IReadOnlyList<DownloadTaskItem> Tasks
    {
        get
        {
            lock (_itemsLock)
            {
                return _items.Values.Select(item => item.TaskItem).ToArray();
            }
        }
    }

    public DownloadTaskItem Enqueue(DownloadRequest request)
        => Enqueue(request, CancellationToken.None);

    public DownloadTaskItem Enqueue(DownloadRequest request, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ValidateRequest(request);

        var task = new DownloadTaskItem
        {
            Mode = request.Mode,
            Title = request.Title,
            CoverUrl = request.CoverUrl,
            QualityLabel = request.Mode == ExtractMode.Audio
                ? request.AudioLabel ?? request.QualityLabel
                : request.QualityLabel,
            Episode = request.Episode,
        };

        var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, cancellationToken);
        var item = new WorkItem(task, request, cts);

        lock (_itemsLock)
        {
            _items[task.Id] = item;
        }

        Raise(task);

        if (!_channel.Writer.TryWrite(item))
        {
            throw new InvalidOperationException("下载队列已关闭，无法加入新任务。");
        }

        return task;
    }

    public async Task<DownloadTaskItem> EnqueueAsync(DownloadRequest request, CancellationToken cancellationToken = default)
    {
        var task = Enqueue(request, cancellationToken);
        return await WaitForAsync(task, cancellationToken).ConfigureAwait(false);
    }

    public Task<DownloadTaskItem> WaitForAsync(string taskId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);

        WorkItem item;
        lock (_itemsLock)
        {
            if (!_items.TryGetValue(taskId, out item!))
            {
                throw new KeyNotFoundException($"未找到下载任务：{taskId}");
            }
        }

        return item.Completion.Task.WaitAsync(cancellationToken);
    }

    public Task<DownloadTaskItem> WaitForAsync(DownloadTaskItem task, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        return WaitForAsync(task.Id, cancellationToken);
    }

    public DownloadTaskItem? GetTask(string taskId)
    {
        lock (_itemsLock)
        {
            return _items.TryGetValue(taskId, out var item) ? item.TaskItem : null;
        }
    }

    public bool RemoveFinished(string taskId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);

        WorkItem? item;
        lock (_itemsLock)
        {
            if (!_items.TryGetValue(taskId, out item) || !item.TaskItem.IsFinished)
            {
                return false;
            }

            _items.Remove(taskId);
        }

        // 任务结束不等于 Worker 已停止访问 WorkItem：排队中的已取消项仍可能被 Worker 取出，
        // 处理中的项仍在使用 CTS。由 WorkItem 根据生命周期决定立即释放或交给 Worker 收尾。
        item.MarkRemoved();
        return true;
    }

    public DownloadTaskItem? Retry(string taskId)
    {
        WorkItem? item;
        lock (_itemsLock)
        {
            if (!_items.TryGetValue(taskId, out item)
                || item.TaskItem.Status is not (DownloadStatus.Failed or DownloadStatus.Canceled))
            {
                return null;
            }
        }

        return item.TryGetRequest(out var request) ? Enqueue(request) : null;
    }

    public bool Cancel(string taskId)
    {
        WorkItem? item;
        lock (_itemsLock)
        {
            if (!_items.TryGetValue(taskId, out item) || item.TaskItem.IsFinished)
            {
                return false;
            }
        }

        return CancelWorkItem(item);
    }

    public int CancelAll()
    {
        List<WorkItem> items;
        lock (_itemsLock)
        {
            items = _items.Values.Where(item => !item.TaskItem.IsFinished).ToList();
        }

        var canceled = 0;
        foreach (var item in items)
        {
            if (CancelWorkItem(item))
            {
                canceled++;
            }
        }

        return canceled;
    }

    private bool CancelWorkItem(WorkItem item)
    {
        if (!item.TryCancel(out var canceledWhileQueued))
        {
            return false;
        }

        if (canceledWhileQueued)
        {
            item.TaskItem.SpeedBytesPerSecond = 0;
            item.TaskItem.FinishedAt = DateTimeOffset.Now;
            SetStatus(item.TaskItem, DownloadStatus.Canceled);
            item.Completion.TrySetResult(item.TaskItem);
        }

        return true;
    }

    private async Task WorkerLoopAsync()
    {
        var reader = _channel.Reader;
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (reader.TryRead(out var item))
            {
                // 已取消并在排队阶段被清理的任务不再进入下载流程。
                if (!item.TryBeginProcessing())
                {
                    continue;
                }

                try
                {
                    await ProcessAsync(item).ConfigureAwait(false);
                }
                finally
                {
                    item.CompleteProcessing();
                }
            }
        }
    }

    private async Task ProcessAsync(WorkItem item)
    {
        var task = item.TaskItem;
        var token = item.GetToken();

        try
        {
            token.ThrowIfCancellationRequested();

            item.ReservedPath = ReservePath(item.GetRequest());
            var finalPath = item.ReservedPath;
            var directory = Path.GetDirectoryName(finalPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            task.FileName = Path.GetFileName(finalPath);
            task.FilePath = finalPath;
            task.StartedAt = DateTimeOffset.Now;
            SetStatus(task, DownloadStatus.Downloading);

            await RunWithRetryAsync(item, token).ConfigureAwait(false);

            if (task.TotalBytes <= 0 || task.TotalBytes < task.DownloadedBytes)
            {
                task.TotalBytes = task.DownloadedBytes;
            }

            task.SpeedBytesPerSecond = 0;
            task.ErrorMessage = null;
            task.ErrorKind = null;
            task.FinishedAt = DateTimeOffset.Now;
            SetStatus(task, DownloadStatus.Completed);
        }
        catch (OperationCanceledException)
        {
            CleanupPartials(item);
            task.SpeedBytesPerSecond = 0;
            task.ErrorMessage = null;
            task.ErrorKind = null;
            task.FinishedAt = DateTimeOffset.Now;
            SetStatus(task, DownloadStatus.Canceled);
        }
        catch (Exception ex)
        {
            CleanupPartials(item);
            task.SpeedBytesPerSecond = 0;
            task.ErrorMessage = ex.Message;
            task.ErrorKind = DescribeErrorKind(ex);
            task.FinishedAt = DateTimeOffset.Now;
            SetStatus(task, DownloadStatus.Failed);
        }
        finally
        {
            ReleasePath(item.ReservedPath);
            item.ReservedPath = null;
            item.Completion.TrySetResult(task);
        }
    }

    private async Task RunWithRetryAsync(WorkItem item, CancellationToken token)
    {
        var attempt = 0;

        while (true)
        {
            try
            {
                if (attempt == 0)
                {
                    item.TaskItem.DownloadedBytes = 0;
                    item.TaskItem.TotalBytes = 0;
                    item.LatestDownloadedBytes = 0;
                    item.LatestTotalBytes = 0;
                    item.DashVideoCompleted = false;
                    item.DashAudioCompleted = false;
                    item.DashVideoBytes = 0;
                    item.DashAudioBytes = 0;
                    CleanupPartials(item);
                }

                item.TaskItem.SpeedBytesPerSecond = 0;
                item.LastSampleTimestamp = 0;
                item.LastSampleBytes = 0;
                item.SmoothedSpeedBytesPerSecond = 0;

                await DownloadCoreAsync(item, token).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (attempt < _options.MaxRetries && RetryPolicy.ShouldRetry(ex))
            {
                attempt++;
                item.TaskItem.RetryCount = attempt;
                item.TaskItem.ErrorMessage = ex.Message;
                item.TaskItem.ErrorKind = DescribeErrorKind(ex);
                // 保留已下载的 .part 分片，下一次重试通过 HTTP Range 断点续传。
                Raise(item.TaskItem);

                if (_options.RetryDelay > TimeSpan.Zero)
                {
                    var delay = RetryPolicy.GetDelay(_options.RetryDelay, attempt);
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task DownloadCoreAsync(WorkItem item, CancellationToken token)
    {
        var request = item.GetRequest();
        var finalPath = item.ReservedPath!;

        switch (request.Mode)
        {
            case ExtractMode.Cover:
                await DownloadSingleAsync(
                    item,
                    BuildUris(request.CoverUrl, Array.Empty<string>()),
                    finalPath,
                    remuxAudio: false,
                    token).ConfigureAwait(false);
                return;

            case ExtractMode.Audio:
                await DownloadSingleAsync(
                    item,
                    BuildUris(request.AudioUrl, request.AudioBackupUrls),
                    finalPath,
                    remuxAudio: true,
                    token).ConfigureAwait(false);
                return;

            case ExtractMode.Video when request.StreamMode == StreamMode.Dash:
                await DownloadDashAsync(item, finalPath, token).ConfigureAwait(false);
                return;

            case ExtractMode.Video:
                await DownloadSingleAsync(
                    item,
                    BuildUris(request.MergedUrl ?? request.VideoUrl, request.VideoBackupUrls),
                    finalPath,
                    remuxAudio: false,
                    token).ConfigureAwait(false);
                return;

            default:
                throw new BiliException(BiliErrorKind.Unsupported, "不支持的下载类型。");
        }
    }

    private async Task DownloadSingleAsync(
        WorkItem item,
        IReadOnlyList<Uri> uris,
        string finalPath,
        bool remuxAudio,
        CancellationToken token)
    {
        var partPath = finalPath + ".part";

        await DownloadWithFallbackAsync(
            item,
            uris,
            partPath,
            progress => ReportProgress(item, progress.BytesReceived, progress.TotalBytes),
            token).ConfigureAwait(false);

        FlushProgress(item);
        token.ThrowIfCancellationRequested();

        if (remuxAudio)
        {
            await _muxer.RemuxAudioAsync(partPath, finalPath, token).ConfigureAwait(false);
        }
        else
        {
            File.Move(partPath, finalPath, overwrite: true);
        }
    }

    private async Task DownloadDashAsync(WorkItem item, string finalPath, CancellationToken token)
    {
        var request = item.GetRequest();
        var videoPart = finalPath + ".video.part";
        var audioPart = finalPath + ".audio.part";
        var videoUris = BuildUris(request.VideoUrl, request.VideoBackupUrls);
        var audioUris = BuildUris(request.AudioUrl, request.AudioBackupUrls);

        var videoReceived = item.DashVideoCompleted ? item.DashVideoBytes : 0L;
        var videoTotal = item.DashVideoCompleted ? item.DashVideoBytes : 0L;
        var audioReceived = item.DashAudioCompleted ? item.DashAudioBytes : 0L;
        var audioTotal = item.DashAudioCompleted ? item.DashAudioBytes : 0L;
        var progressLock = new object();

        void ReportCombinedProgress()
        {
            var received = Volatile.Read(ref videoReceived) + Volatile.Read(ref audioReceived);
            var vTotal = Volatile.Read(ref videoTotal);
            var aTotal = Volatile.Read(ref audioTotal);
            long? combinedTotal = vTotal > 0 && aTotal > 0 ? vTotal + aTotal : null;

            lock (progressLock)
            {
                ReportProgress(item, received, combinedTotal);
            }
        }

        using var dashCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var dashToken = dashCts.Token;

        async Task RunStreamAsync(
            bool alreadyCompleted,
            IReadOnlyList<Uri> uris,
            string partPath,
            bool isVideo)
        {
            if (alreadyCompleted && File.Exists(partPath))
            {
                return;
            }

            try
            {
                await DownloadWithFallbackAsync(
                    item,
                    uris,
                    partPath,
                    progress =>
                    {
                        if (isVideo)
                        {
                            Interlocked.Exchange(ref videoReceived, progress.BytesReceived);
                            if (progress.TotalBytes is > 0)
                            {
                                Interlocked.Exchange(ref videoTotal, progress.TotalBytes.Value);
                            }
                        }
                        else
                        {
                            Interlocked.Exchange(ref audioReceived, progress.BytesReceived);
                            if (progress.TotalBytes is > 0)
                            {
                                Interlocked.Exchange(ref audioTotal, progress.TotalBytes.Value);
                            }
                        }

                        ReportCombinedProgress();
                    },
                    dashToken).ConfigureAwait(false);

                if (isVideo)
                {
                    var finalVideoBytes = Volatile.Read(ref videoReceived);
                    if (finalVideoBytes <= 0 && File.Exists(partPath))
                    {
                        finalVideoBytes = new FileInfo(partPath).Length;
                        Interlocked.Exchange(ref videoReceived, finalVideoBytes);
                    }

                    if (Volatile.Read(ref videoTotal) <= 0)
                    {
                        Interlocked.Exchange(ref videoTotal, finalVideoBytes);
                    }

                    item.DashVideoBytes = finalVideoBytes;
                    item.DashVideoCompleted = true;
                }
                else
                {
                    var finalAudioBytes = Volatile.Read(ref audioReceived);
                    if (finalAudioBytes <= 0 && File.Exists(partPath))
                    {
                        finalAudioBytes = new FileInfo(partPath).Length;
                        Interlocked.Exchange(ref audioReceived, finalAudioBytes);
                    }

                    if (Volatile.Read(ref audioTotal) <= 0)
                    {
                        Interlocked.Exchange(ref audioTotal, finalAudioBytes);
                    }

                    item.DashAudioBytes = finalAudioBytes;
                    item.DashAudioCompleted = true;
                }

                ReportCombinedProgress();
            }
            catch
            {
                // 任一条流失败时立即停止另一条流，避免浪费带宽；局部 .part 保留用于重试续传。
                dashCts.Cancel();
                throw;
            }
        }

        var videoTask = RunStreamAsync(item.DashVideoCompleted, videoUris, videoPart, isVideo: true);
        var audioTask = RunStreamAsync(item.DashAudioCompleted, audioUris, audioPart, isVideo: false);

        try
        {
            await Task.WhenAll(videoTask, audioTask).ConfigureAwait(false);
        }
        catch when (!token.IsCancellationRequested)
        {
            // 若某条流因真正业务/网络错误触发 dashCts 取消了另一条流，优先抛出原始非取消异常。
            if (videoTask.IsFaulted && videoTask.Exception?.InnerException is { } videoEx
                && videoEx is not OperationCanceledException)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(videoEx).Throw();
            }

            if (audioTask.IsFaulted && audioTask.Exception?.InnerException is { } audioEx
                && audioEx is not OperationCanceledException)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(audioEx).Throw();
            }

            throw;
        }

        FlushProgress(item);
        token.ThrowIfCancellationRequested();
        SetStatus(item.TaskItem, DownloadStatus.Merging);

        await _muxer.MuxAsync(videoPart, audioPart, finalPath, token).ConfigureAwait(false);

        DeleteIfExists(videoPart);
        DeleteIfExists(audioPart);
    }

    private async Task DownloadWithFallbackAsync(
        WorkItem item,
        IReadOnlyList<Uri> uris,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        CancellationToken token)
    {
        Exception? lastError = null;

        for (var index = 0; index < uris.Count; index++)
        {
            try
            {
                await _downloader
                    .DownloadAsync(uris[index], destinationPath, onProgress, resume: true, token)
                    .ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (index < uris.Count - 1 && RetryPolicy.ShouldFallbackToBackup(ex))
            {
                lastError = ex;
                item.TaskItem.ErrorMessage = ex.Message;
            }
        }

        throw lastError ?? new IOException("没有可用的下载地址。");
    }

    internal static IReadOnlyList<Uri> BuildUris(string? primary, IReadOnlyList<string> backups)
    {
        var uris = new List<Uri>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)
                || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
                || !seen.Add(value))
            {
                return;
            }

            uris.Add(uri);
        }

        Add(primary);
        foreach (var backup in backups)
        {
            Add(backup);
        }

        return uris.OrderBy(GetCdnPriority).ToList();
    }

    private static int GetCdnPriority(Uri uri)
    {
        var host = uri.Host;

        if (host.EndsWith(".mcdn.bilivideo.cn", StringComparison.OrdinalIgnoreCase)
            || host.Contains(".mcdn.", StringComparison.OrdinalIgnoreCase)
            || host.Contains(".pcdn.", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".szbdyd.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("szbdyd.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".mountaintoys.cn", StringComparison.OrdinalIgnoreCase)
            || host.Equals("mountaintoys.cn", StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        if (host.StartsWith("upos-", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".bilivideo.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".akamaized.net", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        return 1;
    }

    private void ReportProgress(WorkItem item, long downloaded, long? total)
    {
        item.LatestDownloadedBytes = downloaded;
        if (total is > 0)
        {
            item.LatestTotalBytes = total.Value;
        }

        var now = Stopwatch.GetTimestamp();
        if (item.LastSampleTimestamp == 0)
        {
            item.LastSampleTimestamp = now;
            item.LastSampleBytes = downloaded;
            ApplyProgressToTask(item, downloaded, total);
            return;
        }

        var seconds = (now - item.LastSampleTimestamp) / (double)Stopwatch.Frequency;
        if (seconds < 0.25)
        {
            return;
        }

        var instantSpeed = Math.Max(0, (downloaded - item.LastSampleBytes) / seconds);
        var smoothedSpeed = item.SmoothedSpeedBytesPerSecond <= 0
            ? instantSpeed
            : item.SmoothedSpeedBytesPerSecond * 0.65 + instantSpeed * 0.35;
        item.SmoothedSpeedBytesPerSecond = smoothedSpeed;
        item.LastSampleTimestamp = now;
        item.LastSampleBytes = downloaded;

        ApplyProgressToTask(item, downloaded, total);
        item.TaskItem.SpeedBytesPerSecond = smoothedSpeed;
        Raise(item.TaskItem);
    }

    private static void ApplyProgressToTask(WorkItem item, long downloaded, long? total)
    {
        var task = item.TaskItem;
        task.DownloadedBytes = downloaded;

        var resolvedTotal = total is > 0 ? total.Value : item.LatestTotalBytes;
        if (resolvedTotal > 0)
        {
            task.TotalBytes = resolvedTotal;
        }
    }

    private static void FlushProgress(WorkItem item)
    {
        if (item.LatestDownloadedBytes > item.TaskItem.DownloadedBytes
            || (item.LatestTotalBytes > 0 && item.TaskItem.TotalBytes != item.LatestTotalBytes))
        {
            ApplyProgressToTask(
                item,
                item.LatestDownloadedBytes,
                item.LatestTotalBytes > 0 ? item.LatestTotalBytes : null);
        }
    }

    private string ReservePath(DownloadRequest request)
    {
        var directory = string.IsNullOrWhiteSpace(request.DownloadDirectory)
            ? _options.DownloadDirectory
            : request.DownloadDirectory;

        var fileName = BuildFileName(request);

        lock (_pathsLock)
        {
            var path = FileNameSanitizer.ResolveUniquePath(
                directory,
                fileName,
                candidate => File.Exists(candidate)
                    || Directory.Exists(candidate)
                    || _reservedPaths.Contains(candidate));

            _reservedPaths.Add(path);
            return path;
        }
    }

    private void ReleasePath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        lock (_pathsLock)
        {
            _reservedPaths.Remove(path);
        }
    }

    private static string BuildFileName(DownloadRequest request) => request.Mode switch
    {
        ExtractMode.Video => FileNameSanitizer.BuildVideoFileName(
            request.Title,
            request.QualityLabel,
            request.Episode),
        ExtractMode.Audio => FileNameSanitizer.BuildAudioFileName(
            request.Title,
            request.AudioLabel ?? request.QualityLabel,
            request.Episode),
        ExtractMode.Cover => FileNameSanitizer.BuildCoverFileName(request.Title),
        _ => throw new BiliException(BiliErrorKind.Unsupported, "不支持的下载类型。"),
    };

    private static BiliErrorKind? DescribeErrorKind(Exception ex) => ex switch
    {
        BiliException biliException => biliException.Kind,
        IOException or UnauthorizedAccessException => BiliErrorKind.Storage,
        _ => null,
    };

    private static void CleanupPartials(WorkItem item)
    {
        if (item.ReservedPath is null)
        {
            return;
        }

        DeleteIfExists(item.ReservedPath + ".part");
        DeleteIfExists(item.ReservedPath + ".video.part");
        DeleteIfExists(item.ReservedPath + ".audio.part");
        DeleteIfExists(item.ReservedPath + ".tmp");
    }

    private static void DeleteIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // 文件仍被占用时，交给后续重试或系统清理
        }
        catch (UnauthorizedAccessException)
        {
            // 同上
        }
    }

    private static void ValidateRequest(DownloadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        switch (request.Mode)
        {
            case ExtractMode.Video when request.StreamMode == StreamMode.Dash:
                if (string.IsNullOrWhiteSpace(request.VideoUrl) || string.IsNullOrWhiteSpace(request.AudioUrl))
                {
                    throw new BiliException(BiliErrorKind.Unsupported, "DASH 下载需要同时提供视频流与音频流地址。");
                }

                break;

            case ExtractMode.Video:
                if (string.IsNullOrWhiteSpace(request.MergedUrl) && string.IsNullOrWhiteSpace(request.VideoUrl))
                {
                    throw new BiliException(BiliErrorKind.Unsupported, "视频下载缺少播放地址。");
                }

                break;

            case ExtractMode.Audio:
                if (string.IsNullOrWhiteSpace(request.AudioUrl))
                {
                    throw new BiliException(BiliErrorKind.Unsupported, "音频下载缺少播放地址。");
                }

                break;

            case ExtractMode.Cover:
                if (string.IsNullOrWhiteSpace(request.CoverUrl))
                {
                    throw new BiliException(BiliErrorKind.Unsupported, "封面下载缺少图片地址。");
                }

                break;

            default:
                throw new BiliException(BiliErrorKind.Unsupported, "不支持的下载类型。");
        }
    }

    private void SetStatus(DownloadTaskItem task, DownloadStatus status)
    {
        task.Status = status;
        Raise(task);
    }

    private void Raise(DownloadTaskItem task)
    {
        var handler = TaskChanged;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, new DownloadTaskChangedEventArgs(task));
        }
        catch
        {
            // 单个订阅者异常不能影响下载工作线程
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _channel.Writer.TryComplete();

        List<WorkItem> pending;
        lock (_itemsLock)
        {
            pending = _items.Values.ToList();
        }

        foreach (var item in pending)
        {
            item.TryCancel(out _);
        }

        try
        {
            await Task.WhenAll(_workers).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 工作线程正常退出
        }

        lock (_itemsLock)
        {
            foreach (var item in _items.Values)
            {
                item.Release();
            }

            _items.Clear();
        }

        _shutdown.Dispose();

        if (_ownsDownloader)
        {
            (_downloader as IDisposable)?.Dispose();
        }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private sealed class WorkItem
    {
        private readonly object _gate = new();
        private DownloadRequest? _request;
        private CancellationTokenSource? _cts;
        private WorkItemState _state = WorkItemState.Queued;
        private int _cancelsInProgress;
        private bool _released;
        private bool _releaseDeferred;

        public WorkItem(DownloadTaskItem taskItem, DownloadRequest request, CancellationTokenSource cts)
        {
            TaskItem = taskItem;
            _request = request;
            _cts = cts;
        }

        public DownloadTaskItem TaskItem { get; }

        public TaskCompletionSource<DownloadTaskItem> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? ReservedPath { get; set; }

        public long LastSampleTimestamp { get; set; }

        public long LastSampleBytes { get; set; }

        public long LatestDownloadedBytes { get; set; }

        public long LatestTotalBytes { get; set; }

        public double SmoothedSpeedBytesPerSecond { get; set; }

        public bool DashVideoCompleted { get; set; }

        public bool DashAudioCompleted { get; set; }

        public long DashVideoBytes { get; set; }

        public long DashAudioBytes { get; set; }

        public bool TryBeginProcessing()
        {
            lock (_gate)
            {
                if (_state != WorkItemState.Queued)
                {
                    return false;
                }

                _state = WorkItemState.Processing;
                return true;
            }
        }

        public void CompleteProcessing()
        {
            bool release;
            lock (_gate)
            {
                if (_state == WorkItemState.Processing)
                {
                    _state = WorkItemState.WorkerDone;
                    release = false;
                }
                else
                {
                    release = _state == WorkItemState.Removed;
                }
            }

            if (release)
            {
                Release();
            }
        }

        public void MarkRemoved()
        {
            bool processing;
            lock (_gate)
            {
                processing = _state == WorkItemState.Processing;
                _state = WorkItemState.Removed;
            }

            if (!processing)
            {
                Release();
            }
        }

        public CancellationToken GetToken()
        {
            lock (_gate)
            {
                return _cts is null
                    ? throw new InvalidOperationException("下载任务资源已释放。")
                    : _cts.Token;
            }
        }

        public DownloadRequest GetRequest()
        {
            lock (_gate)
            {
                return _request ?? throw new InvalidOperationException("下载任务资源已释放。");
            }
        }

        public bool TryGetRequest(out DownloadRequest request)
        {
            lock (_gate)
            {
                if (_request is null)
                {
                    request = null!;
                    return false;
                }

                request = _request;
                return true;
            }
        }

        public bool TryCancel(out bool canceledWhileQueued)
        {
            CancellationTokenSource cts;
            canceledWhileQueued = false;
            lock (_gate)
            {
                if (_cts is null)
                {
                    return false;
                }

                if (_state == WorkItemState.Queued)
                {
                    _state = WorkItemState.CanceledQueued;
                    canceledWhileQueued = true;
                }

                cts = _cts;
                _cancelsInProgress++;
            }

            try
            {
                cts.Cancel();
                return true;
            }
            finally
            {
                CancellationTokenSource? dispose = null;
                lock (_gate)
                {
                    _cancelsInProgress--;
                    if (_cancelsInProgress == 0 && _releaseDeferred)
                    {
                        _releaseDeferred = false;
                        dispose = _cts;
                        _cts = null;
                        _request = null;
                    }
                }

                dispose?.Dispose();
            }
        }

        public void Release()
        {
            CancellationTokenSource? cts;
            lock (_gate)
            {
                if (_released)
                {
                    return;
                }

                _released = true;
                _request = null;

                if (_cancelsInProgress > 0)
                {
                    _releaseDeferred = true;
                    return;
                }

                cts = _cts;
                _cts = null;
            }

            cts?.Dispose();
        }

        private enum WorkItemState
        {
            Queued,
            CanceledQueued,
            Processing,
            WorkerDone,
            Removed,
        }
    }
}