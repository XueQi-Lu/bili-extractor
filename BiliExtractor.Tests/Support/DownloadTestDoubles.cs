using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Security;

namespace BiliExtractor.Tests.Support;

internal sealed class ImmediateDownloader : IStreamDownloader
{
    public string Content { get; init; } = "data";

    public List<Uri> Requests { get; } = new();

    public Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        CancellationToken cancellationToken = default)
    {
        Requests.Add(uri);
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        File.WriteAllText(destinationPath, Content);
        onProgress?.Invoke(new StreamProgress(Content.Length, Content.Length));
        return Task.CompletedTask;
    }
}

internal sealed class GatedDownloader : IStreamDownloader
{
    private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _threeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _current;
    private int _startCount;
    private int _maxConcurrent;

    public int StartCount => Volatile.Read(ref _startCount);

    public int MaxConcurrent => Volatile.Read(ref _maxConcurrent);

    public Task WhenThreeStarted => _threeStarted.Task;

    public async Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        CancellationToken cancellationToken = default)
    {
        var current = Interlocked.Increment(ref _current);
        UpdateMax(current);

        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        await File.WriteAllTextAsync(destinationPath, "data", cancellationToken);

        var started = Interlocked.Increment(ref _startCount);
        if (started >= 3)
        {
            _threeStarted.TrySetResult();
        }

        try
        {
            await _gate.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _current);
        }

        onProgress?.Invoke(new StreamProgress(4, 4));
    }

    public void Release() => _gate.TrySetResult();

    private void UpdateMax(int current)
    {
        while (true)
        {
            var observed = Volatile.Read(ref _maxConcurrent);
            if (current <= observed || Interlocked.CompareExchange(ref _maxConcurrent, current, observed) == observed)
            {
                return;
            }
        }
    }
}

internal sealed class BlockingDownloader : IStreamDownloader
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Started => _started.Task;

    public async Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        await File.WriteAllTextAsync(destinationPath, "partial", cancellationToken);
        _started.TrySetResult();
        await Task.Delay(Timeout.Infinite, cancellationToken);
    }
}

internal sealed class FlakyDownloader : IStreamDownloader
{
    private readonly int _failures;
    private int _calls;

    public FlakyDownloader(int failures)
    {
        _failures = failures;
    }

    public int Calls => Volatile.Read(ref _calls);

    public async Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        CancellationToken cancellationToken = default)
    {
        var call = Interlocked.Increment(ref _calls);
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        await File.WriteAllTextAsync(destinationPath, "partial", cancellationToken);

        if (call <= _failures)
        {
            throw new IOException("模拟网络中断");
        }

        await File.WriteAllTextAsync(destinationPath, "ok", cancellationToken);
        onProgress?.Invoke(new StreamProgress(2, 2));
    }
}

internal sealed class CancelThenSucceedDownloader : IStreamDownloader
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _calls;

    public Task Started => _started.Task;

    public int Calls => Volatile.Read(ref _calls);

    public bool ObservedCancellation { get; private set; }

    public async Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        CancellationToken cancellationToken = default)
    {
        var call = Interlocked.Increment(ref _calls);
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

        if (call == 1)
        {
            await File.WriteAllTextAsync(destinationPath, "partial", cancellationToken);
            _started.TrySetResult();

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                ObservedCancellation = true;
                throw;
            }
        }

        await File.WriteAllTextAsync(destinationPath, "ok", cancellationToken);
        onProgress?.Invoke(new StreamProgress(2, 2));
    }
}

internal sealed class FailingDownloader : IStreamDownloader
{
    private readonly Func<Exception> _error;
    private int _calls;

    public FailingDownloader(Func<Exception> error)
    {
        _error = error;
    }

    public int Calls => Volatile.Read(ref _calls);

    public Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        return Task.FromException(_error());
    }
}

internal sealed class BackupFallbackDownloader : IStreamDownloader
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        if (uri.Host.Equals("bad.example", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromException(new BiliException(BiliErrorKind.Network, "主地址不可用"));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        File.WriteAllText(destinationPath, "backup-ok");
        onProgress?.Invoke(new StreamProgress(9, 9));
        return Task.CompletedTask;
    }
}

internal sealed class PrimaryErrorBackupFallbackDownloader : IStreamDownloader
{
    private readonly Func<Exception> _primaryError;
    private int _calls;

    public PrimaryErrorBackupFallbackDownloader(Func<Exception> primaryError)
    {
        _primaryError = primaryError;
    }

    public int Calls => Volatile.Read(ref _calls);

    public Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        if (uri.Host.Equals("bad.example", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromException(_primaryError());
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        File.WriteAllText(destinationPath, "backup-ok");
        onProgress?.Invoke(new StreamProgress(9, 9));
        return Task.CompletedTask;
    }
}

internal sealed class BurstProgressDownloader : IStreamDownloader
{
    private readonly int _chunks;

    public BurstProgressDownloader(int chunks = 200)
    {
        _chunks = chunks;
    }

    public Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        var total = _chunks * 1024L;
        for (var i = 1; i <= _chunks; i++)
        {
            onProgress?.Invoke(new StreamProgress(i * 1024L, total));
        }

        File.WriteAllText(destinationPath, "burst-ok");
        return Task.CompletedTask;
    }
}

internal sealed class FakeMuxer : IFfmpegMuxer
{
    private readonly object _lock = new();

    public List<(string Video, string Audio, string Output)> Calls { get; } = new();

    public Task MuxAsync(
        string videoPath,
        string audioPath,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            Calls.Add((videoPath, audioPath, outputPath));
        }

        if (!File.Exists(videoPath) || !File.Exists(audioPath))
        {
            throw new InvalidOperationException("合并输入文件不存在");
        }

        return File.WriteAllTextAsync(outputPath, "muxed", cancellationToken);
    }
}

internal sealed class FakeProcessRunner : IProcessRunner
{
    public List<(string FileName, IReadOnlyList<string> Arguments)> Calls { get; } = new();

    public Func<string, IReadOnlyList<string>, string?, CancellationToken, Task<ProcessResult>>? Handler { get; set; }

    public Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? standardInput = null,
        CancellationToken cancellationToken = default)
    {
        Calls.Add((fileName, arguments));
        return Handler is null
            ? Task.FromResult(new ProcessResult(0, string.Empty, string.Empty))
            : Handler(fileName, arguments, standardInput, cancellationToken);
    }
}