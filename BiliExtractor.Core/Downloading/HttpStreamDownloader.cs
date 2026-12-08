using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Networking;
using BiliExtractor.Core.Services;

namespace BiliExtractor.Core.Downloading;

public readonly record struct StreamProgress(long BytesReceived, long? TotalBytes);

public interface IStreamDownloader
{
    Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        CancellationToken cancellationToken = default);

    Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        bool resume,
        CancellationToken cancellationToken = default)
        => DownloadAsync(uri, destinationPath, onProgress, cancellationToken);
}

public static class BiliStreamHostGuard
{
    private static readonly string[] AllowedSuffixes =
    {
        "bilivideo.com",
        "bilivideo.cn",
        "biliapi.net",
        "biliapi.com",
        "bilibili.com",
        "bilibili.cn",
        "hdslb.com",
        "biliimg.com",
        "akamaized.net",
        "szbdyd.com",
        "mountaintoys.cn",
    };

    public static bool IsSchemeAndPortAllowed(Uri uri)
    {
        return uri.Scheme switch
        {
            "https" => uri.Port == 443,
            "http" => uri.Port == 80,
            _ => false,
        };
    }

    public static bool IsAllowed(Uri uri)
    {
        if (!IsSchemeAndPortAllowed(uri))
        {
            return false;
        }

        var host = uri.Host;
        return AllowedSuffixes.Any(suffix =>
            host.Equals(suffix, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class HttpStreamDownloader : IStreamDownloader, IDisposable
{
    private const int BufferSize = 131072;
    private const int MaxRedirects = 5;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly Func<Uri, bool> _isAllowedHost;
    private readonly TimeSpan _timeout;

    public HttpStreamDownloader(
        Func<Uri, bool>? additionalHostRestriction = null,
        TimeSpan? timeout = null)
        : this(
            CreateDefaultHandler(),
            uri => BiliStreamHostGuard.IsAllowed(uri)
                && (additionalHostRestriction is null || additionalHostRestriction(uri)),
            timeout,
            ownsHandler: true)
    {
    }

    internal HttpStreamDownloader(
        HttpMessageHandler handler,
        Func<Uri, bool>? hostValidatorOverride = null,
        TimeSpan? timeout = null)
        : this(
            handler,
            hostValidatorOverride ?? BiliStreamHostGuard.IsAllowed,
            timeout,
            ownsHandler: false)
    {
    }

    private HttpStreamDownloader(
        HttpMessageHandler handler,
        Func<Uri, bool> isAllowedHost,
        TimeSpan? timeout,
        bool ownsHandler)
    {
        _isAllowedHost = isAllowedHost;
        _timeout = timeout ?? DefaultTimeout;

        if (_timeout <= TimeSpan.Zero && _timeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "下载超时必须大于 0。");
        }

        // 生产路径只在这里创建 Handler；外部禁止注入可能自带自动重定向的 HttpClient。
        _http = new HttpClient(handler, disposeHandler: ownsHandler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    private static SocketsHttpHandler CreateDefaultHandler()
    {
        return new SocketsHttpHandler
        {
            // 重定向由下载器逐跳校验，避免 HttpClient 自动跳到未授权域名。
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            MaxConnectionsPerServer = 16,
            UseProxy = BiliConstants.UseSystemProxy,
        };
    }

    public TimeSpan DownloadTimeout => _timeout;

    public Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        CancellationToken cancellationToken = default)
        => DownloadAsync(uri, destinationPath, onProgress, resume: false, cancellationToken);

    public async Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        bool resume,
        CancellationToken cancellationToken = default)
    {
        ValidateUri(uri, "下载地址");
        ValidateDestination(destinationPath);

        var directory = Path.GetDirectoryName(destinationPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Environment.CurrentDirectory;
        }

        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BiliException(BiliErrorKind.Storage, $"无法创建下载目录：{ex.Message}", innerException: ex);
        }

        var existingBytes = 0L;
        if (resume)
        {
            existingBytes = TryGetExistingLength(destinationPath);
        }

        var writePath = resume
            ? destinationPath
            : Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ResetIdleTimeout(timeoutCts);
        var token = timeoutCts.Token;

        try
        {
            var response = await SendFollowingRedirectsAsync(
                uri,
                rangeFrom: existingBytes > 0 ? existingBytes : null,
                token).ConfigureAwait(false);

            try
            {
                if (existingBytes > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    var rangeTotal = response.Content.Headers.ContentRange?.Length;
                    if (rangeTotal is > 0 && rangeTotal.Value == existingBytes)
                    {
                        onProgress?.Invoke(new StreamProgress(existingBytes, existingBytes));
                        return;
                    }

                    // 本地残留分片长度已失效，清空后从头下载。
                    response.Dispose();
                    existingBytes = 0;
                    await DeleteIfExistsAsync(destinationPath).ConfigureAwait(false);
                    ResetIdleTimeout(timeoutCts);
                    response = await SendFollowingRedirectsAsync(uri, rangeFrom: null, token).ConfigureAwait(false);
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw BiliErrorMapper.FromHttpStatus((int)response.StatusCode);
                }

                var appending = false;
                long? total;
                long received = 0;

                if (existingBytes > 0 && response.StatusCode == HttpStatusCode.PartialContent)
                {
                    var contentRange = response.Content.Headers.ContentRange;
                    if (contentRange is not null && contentRange.From == existingBytes)
                    {
                        appending = true;
                        received = existingBytes;
                        total = contentRange.Length
                            ?? (response.Content.Headers.ContentLength is long remaining
                                ? existingBytes + remaining
                                : null);
                    }
                    else
                    {
                        // 服务器返回的区间不匹配，回退为从头覆盖写入。
                        existingBytes = 0;
                        total = response.Content.Headers.ContentLength;
                    }
                }
                else
                {
                    existingBytes = 0;
                    total = response.Content.Headers.ContentLength;
                }

                var remainingToWrite = total is > 0 ? Math.Max(0, total.Value - received) : 0;
                if (remainingToWrite > 0)
                {
                    EnsureDiskSpace(directory, remainingToWrite);
                }

                FileStream file;
                try
                {
                    var options = new FileStreamOptions
                    {
                        Mode = appending
                            ? FileMode.Append
                            : (resume ? FileMode.Create : FileMode.CreateNew),
                        Access = FileAccess.Write,
                        Share = FileShare.None,
                        BufferSize = BufferSize,
                        Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                        PreallocationSize = !appending && total is > 0 ? total.Value : 0,
                    };
                    file = new FileStream(writePath, options);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new BiliException(BiliErrorKind.Storage, $"无法创建下载临时文件：{ex.Message}", innerException: ex);
                }

                if (appending)
                {
                    onProgress?.Invoke(new StreamProgress(received, total));
                }

                await using (file)
                {
                    Stream stream;
                    try
                    {
                        ResetIdleTimeout(timeoutCts);
                        stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex) when (ex is IOException or HttpRequestException or TimeoutException)
                    {
                        throw new BiliException(
                            BiliErrorKind.Network,
                            "下载连接在传输前中断，请检查网络后重试。",
                            innerException: ex);
                    }

                    await using (stream)
                    {
                        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                        try
                        {
                            while (true)
                            {
                                int read;
                                try
                                {
                                    ResetIdleTimeout(timeoutCts);
                                    read = await stream
                                        .ReadAsync(buffer.AsMemory(0, BufferSize), token)
                                        .ConfigureAwait(false);
                                }
                                catch (OperationCanceledException)
                                {
                                    throw;
                                }
                                catch (Exception ex) when (ex is IOException or HttpRequestException or TimeoutException)
                                {
                                    throw new BiliException(
                                        BiliErrorKind.Network,
                                        "下载过程中网络中断，请检查网络后重试。",
                                        innerException: ex);
                                }

                                if (read == 0)
                                {
                                    break;
                                }

                                try
                                {
                                    await file.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                                }
                                catch (OperationCanceledException)
                                {
                                    throw;
                                }
                                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                                {
                                    throw new BiliException(
                                        BiliErrorKind.Storage,
                                        $"写入下载文件失败，请检查磁盘空间和权限：{ex.Message}",
                                        innerException: ex);
                                }

                                received += read;
                                onProgress?.Invoke(new StreamProgress(received, total));
                            }
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(buffer);
                        }
                    }

                    try
                    {
                        await file.FlushAsync(token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        throw new BiliException(
                            BiliErrorKind.Storage,
                            $"刷新下载文件失败，请检查磁盘空间和权限：{ex.Message}",
                            innerException: ex);
                    }
                }

                if (total is > 0
                    && received < total
                    && response.Content.Headers.ContentEncoding.Count == 0)
                {
                    throw new BiliException(BiliErrorKind.Network, "下载不完整，连接提前结束，请重试。");
                }

                if (!resume)
                {
                    try
                    {
                        File.Move(writePath, destinationPath, overwrite: true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        throw new BiliException(
                            BiliErrorKind.Storage,
                            $"无法保存下载文件，目标文件可能正被占用：{ex.Message}",
                            innerException: ex);
                    }
                }

                onProgress?.Invoke(new StreamProgress(received, total ?? received));
            }
            finally
            {
                response.Dispose();
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var timeoutLabel = _timeout == Timeout.InfiniteTimeSpan
                ? "下载超时。"
                : _timeout < TimeSpan.FromMinutes(1)
                    ? $"下载超时（{_timeout.TotalSeconds:0.#} 秒无数据响应），请检查网络后重试。"
                    : $"下载超时（{_timeout.TotalMinutes:0.#} 分钟无数据响应），请检查网络后重试。";
            throw new BiliException(BiliErrorKind.Network, timeoutLabel);
        }
        finally
        {
            if (!resume)
            {
                await DeleteIfExistsAsync(writePath).ConfigureAwait(false);
            }
        }
    }

    public void Dispose() => _http.Dispose();

    private void ResetIdleTimeout(CancellationTokenSource timeoutCts)
    {
        if (_timeout != Timeout.InfiniteTimeSpan)
        {
            timeoutCts.CancelAfter(_timeout);
        }
    }

    private async Task<HttpResponseMessage> SendFollowingRedirectsAsync(
        Uri initialUri,
        long? rangeFrom,
        CancellationToken cancellationToken)
    {
        var current = initialUri;

        for (var redirectCount = 0; ; redirectCount++)
        {
            ValidateUri(current, "下载地址");

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.TryAddWithoutValidation("User-Agent", BiliConstants.UserAgent);
            request.Headers.TryAddWithoutValidation("Referer", "https://www.bilibili.com/");
            request.Headers.TryAddWithoutValidation("Accept", "*/*");
            if (rangeFrom is > 0)
            {
                request.Headers.Range = new RangeHeaderValue(rangeFrom.Value, null);
            }

            var response = await SendWithFriendlyErrorsAsync(request, cancellationToken).ConfigureAwait(false);

            if (!IsRedirect(response.StatusCode))
            {
                return response;
            }

            using (response)
            {
                var location = response.Headers.Location;
                if (location is null)
                {
                    throw new BiliException(BiliErrorKind.Network, "下载服务器返回了缺少地址的重定向。");
                }

                Uri next;
                try
                {
                    next = location.IsAbsoluteUri ? location : new Uri(current, location);
                }
                catch (UriFormatException ex)
                {
                    throw new BiliException(BiliErrorKind.UnsafeRedirect, "下载重定向地址格式无效。", innerException: ex);
                }

                ValidateRedirect(current, next);

                if (redirectCount >= MaxRedirects)
                {
                    throw new BiliException(BiliErrorKind.UnsafeRedirect, "下载重定向次数过多，已终止。");
                }

                current = next;
            }
        }
    }

    private async Task<HttpResponseMessage> SendWithFriendlyErrorsAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            throw new BiliException(
                BiliErrorKind.Network,
                "下载连接失败，请检查网络或系统代理设置后重试。",
                innerException: ex);
        }
    }

    private void ValidateRedirect(Uri current, Uri next)
    {
        if (!string.IsNullOrEmpty(next.UserInfo))
        {
            throw new BiliException(BiliErrorKind.UnsafeRedirect, "下载重定向包含不受信任的用户信息。");
        }

        if (!BiliStreamHostGuard.IsSchemeAndPortAllowed(next))
        {
            throw new BiliException(BiliErrorKind.UnsafeRedirect, "下载重定向的协议或端口不受支持。");
        }

        if (current.Scheme == Uri.UriSchemeHttps && next.Scheme == Uri.UriSchemeHttp)
        {
            throw new BiliException(BiliErrorKind.UnsafeRedirect, "下载重定向不允许从 HTTPS 降级到 HTTP。");
        }

        if (!_isAllowedHost(next))
        {
            throw new BiliException(
                BiliErrorKind.UnsafeRedirect,
                $"下载重定向到了未授权域名：{next.Host}");
        }
    }

    private void ValidateUri(Uri uri, string label)
    {
        if (!string.IsNullOrEmpty(uri.UserInfo)
            || !BiliStreamHostGuard.IsSchemeAndPortAllowed(uri)
            || !_isAllowedHost(uri))
        {
            throw new BiliException(BiliErrorKind.UnsafeRedirect, $"{label}协议、端口或域名未授权：{uri.Host}");
        }
    }

    private static bool IsRedirect(HttpStatusCode statusCode)
        => statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static void ValidateDestination(string destinationPath)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            throw new ArgumentException("下载目标路径不能为空。", nameof(destinationPath));
        }
    }

    private static long TryGetExistingLength(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0;
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static void EnsureDiskSpace(string directory, long requiredBytes)
    {
        try
        {
            var fullPath = Path.GetFullPath(directory);
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrWhiteSpace(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return;
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return;
            }

            if (drive.AvailableFreeSpace < requiredBytes)
            {
                throw new BiliException(
                    BiliErrorKind.Storage,
                    $"磁盘剩余空间不足（需要约 {FormatSize(requiredBytes)}，可用 {FormatSize(drive.AvailableFreeSpace)}），请清理空间或更换下载目录。");
            }
        }
        catch (BiliException)
        {
            throw;
        }
        catch (Exception)
        {
            // 部分虚拟文件系统或网络挂载不支持 DriveInfo，跳过预检。
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 * 1024 => $"{bytes / 1024d:0.0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024d / 1024:0.0} MB",
        _ => $"{bytes / 1024d / 1024 / 1024:0.00} GB",
    };

    private static async Task DeleteIfExistsAsync(string path)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                return;
            }
            catch (IOException) when (attempt < 2)
            {
                await Task.Delay(50).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException) when (attempt < 2)
            {
                await Task.Delay(50).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return;
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }
        }
    }
}