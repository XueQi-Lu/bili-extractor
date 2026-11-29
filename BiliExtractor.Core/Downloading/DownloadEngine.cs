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
    private readonly SemaphoreSlim _slots;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<string, WorkItem> _items = new(StringComparer.Ordinal);
    private readonly object _itemsLock = new();
    private readonly object _pathsLock = new();
    private readonly HashSet<string> _reservedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Task[] _workers;
    private bool _disposed;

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
        _slots = new SemaphoreSlim(_options.MaxConcurrency, _options.MaxConcurrency);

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
        ObjectDisposedException.ThrowIf(_disposed, this);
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
        var task = Enqueue(request);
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

        item.Cts.Dispose();
        return true;
    }

    public DownloadTaskItem? Retry(string taskId)
    {
        WorkItem? item;
        lock (_itemsLock)
        {
            if (!_items.TryGetValue(taskId, out item) || item.TaskItem.Status != DownloadStatus.Failed)
            {
                return null;
            }
        }

        return Enqueue(item.Request);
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

        try
        {
            item.Cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        if (item.TaskItem.Status == DownloadStatus.Queued)
        {
            item.TaskItem.SpeedBytesPerSecond = 0;
            item.TaskItem.FinishedAt = DateTimeOffset.Now;
            SetStatus(item.TaskItem, DownloadStatus.Canceled);
            item.Completion.TrySetResult(item.TaskItem);
        }

        return true;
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
            try
            {
                item.Cts.Cancel();
                canceled++;
            }
            catch (ObjectDisposedException)
            {
                // 已结束
            }
        }

        return canceled;
    }

    private async Task WorkerLoopAsync()
    {
        var reader = _channel.Reader;
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (reader.TryRead(out var item))
            {
                await _slots.WaitAsync().ConfigureAwait(false);
                try
                {
                    await ProcessAsync(item).ConfigureAwait(false);
                }
                finally
                {
                    _slots.Release();
                }
            }
        }
    }

    private async Task ProcessAsync(WorkItem item)
    {
        var task = item.TaskItem;
        var token = item.Cts.Token;

        try
        {
            token.ThrowIfCancellationRequested();

            item.ReservedPath = ReservePath(item.Request);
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
                item.TaskItem.DownloadedBytes = 0;
                item.TaskItem.TotalBytes = 0;
                item.TaskItem.SpeedBytesPerSecond = 0;
                item.LastSampleTimestamp = 0;
                item.LastSampleBytes = 0;
                CleanupPartials(item);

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
                CleanupPartials(item);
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
        var request = item.Request;
        var finalPath = item.ReservedPath!;

        switch (request.Mode)
        {
            case ExtractMode.Cover:
                await DownloadSingleAsync(
                    item,
                    BuildUris(request.CoverUrl, Array.Empty<string>()),
                    finalPath,
                    token).ConfigureAwait(false);
                return;

            case ExtractMode.Audio:
                await DownloadSingleAsync(
                    item,
                    BuildUris(request.AudioUrl, request.AudioBackupUrls),
                    finalPath,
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
        CancellationToken token)
    {
        var partPath = finalPath + ".part";

        await DownloadWithFallbackAsync(
            item,
            uris,
            partPath,
            progress => ReportProgress(item, progress.BytesReceived, progress.TotalBytes),
            token).ConfigureAwait(false);

        token.ThrowIfCancellationRequested();
        File.Move(partPath, finalPath);
    }

    private async Task DownloadDashAsync(WorkItem item, string finalPath, CancellationToken token)
    {
        var request = item.Request;
        var videoPart = finalPath + ".video.part";
        var audioPart = finalPath + ".audio.part";
        var videoBytes = 0L;

        await DownloadWithFallbackAsync(
            item,
            BuildUris(request.VideoUrl, request.VideoBackupUrls),
            videoPart,
            progress =>
            {
                videoBytes = progress.BytesReceived;
                ReportProgress(item, progress.BytesReceived, progress.TotalBytes);
            },
            token).ConfigureAwait(false);

        item.TaskItem.DownloadedBytes = videoBytes;

        await DownloadWithFallbackAsync(
            item,
            BuildUris(request.AudioUrl, request.AudioBackupUrls),
            audioPart,
            progress => ReportProgress(
                item,
                videoBytes + progress.BytesReceived,
                progress.TotalBytes is null ? null : videoBytes + progress.TotalBytes),
            token).ConfigureAwait(false);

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
                    .DownloadAsync(uris[index], destinationPath, onProgress, token)
                    .ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException)
            {
                DeleteIfExists(destinationPath);
                throw;
            }
            catch (Exception ex) when (index < uris.Count - 1 && RetryPolicy.ShouldRetry(ex))
            {
                lastError = ex;
                DeleteIfExists(destinationPath);
                item.TaskItem.ErrorMessage = ex.Message;
            }
        }

        throw lastError ?? new IOException("没有可用的下载地址。");
    }

    private static IReadOnlyList<Uri> BuildUris(string? primary, IReadOnlyList<string> backups)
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

        return uris;
    }

    private void ReportProgress(WorkItem item, long downloaded, long? total)
    {
        var task = item.TaskItem;
        task.DownloadedBytes = downloaded;

        if (total is > 0)
        {
            task.TotalBytes = total.Value;
        }

        var now = Stopwatch.GetTimestamp();
        if (item.LastSampleTimestamp == 0)
        {
            item.LastSampleTimestamp = now;
            item.LastSampleBytes = downloaded;
            return;
        }

        var seconds = (now - item.LastSampleTimestamp) / (double)Stopwatch.Frequency;
        if (seconds < 0.4)
        {
            return;
        }

        var speed = (downloaded - item.LastSampleBytes) / seconds;
        task.SpeedBytesPerSecond = Math.Max(0, speed);
        item.LastSampleTimestamp = now;
        item.LastSampleBytes = downloaded;
        Raise(task);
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
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _channel.Writer.TryComplete();

        List<WorkItem> pending;
        lock (_itemsLock)
        {
            pending = _items.Values.ToList();
        }

        foreach (var item in pending)
        {
            try
            {
                item.Cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 已结束
            }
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
                item.Cts.Dispose();
            }

            _items.Clear();
        }

        _slots.Dispose();
        _shutdown.Dispose();

        if (_ownsDownloader)
        {
            (_downloader as IDisposable)?.Dispose();
        }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private sealed class WorkItem
    {
        public WorkItem(DownloadTaskItem taskItem, DownloadRequest request, CancellationTokenSource cts)
        {
            TaskItem = taskItem;
            Request = request;
            Cts = cts;
        }

        public DownloadTaskItem TaskItem { get; }

        public DownloadRequest Request { get; }

        public CancellationTokenSource Cts { get; }

        public TaskCompletionSource<DownloadTaskItem> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? ReservedPath { get; set; }

        public long LastSampleTimestamp { get; set; }

        public long LastSampleBytes { get; set; }
    }
}