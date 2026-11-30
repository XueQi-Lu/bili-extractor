using System.Net;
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
    private const int BufferSize = 81920;
    private const int MaxRedirects = 5;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(30);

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

    private static HttpClientHandler CreateDefaultHandler()
    {
        return new HttpClientHandler
        {
            // 重定向由下载器逐跳校验，避免 HttpClient 自动跳到未授权域名。
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            UseProxy = BiliConstants.UseSystemProxy,
        };
    }

    public TimeSpan DownloadTimeout => _timeout;

    public async Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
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

        var temporaryPath = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (_timeout != Timeout.InfiniteTimeSpan)
        {
            timeoutCts.CancelAfter(_timeout);
        }

        var token = timeoutCts.Token;

        try
        {
            using var response = await SendFollowingRedirectsAsync(uri, token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                throw BiliErrorMapper.FromHttpStatus((int)response.StatusCode);
            }

            var total = response.Content.Headers.ContentLength;

            FileStream file;
            try
            {
                file = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    BufferSize,
                    useAsync: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new BiliException(BiliErrorKind.Storage, $"无法创建下载临时文件：{ex.Message}", innerException: ex);
            }

            var received = 0L;

            await using (file)
            {
                Stream stream;
                try
                {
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
                    var buffer = new byte[BufferSize];
                    int read;

                    while (true)
                    {
                        try
                        {
                            read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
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

            try
            {
                File.Move(temporaryPath, destinationPath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new BiliException(
                    BiliErrorKind.Storage,
                    $"无法保存下载文件，目标文件可能正被占用：{ex.Message}",
                    innerException: ex);
            }

            onProgress?.Invoke(new StreamProgress(received, total ?? received));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BiliException(
                BiliErrorKind.Network,
                _timeout == Timeout.InfiniteTimeSpan
                    ? "下载超时。"
                    : $"下载超时（{_timeout.TotalMinutes:0.#} 分钟），请检查网络后重试。");
        }
        finally
        {
            DeleteIfExists(temporaryPath);
        }
    }

    public void Dispose() => _http.Dispose();

    private async Task<HttpResponseMessage> SendFollowingRedirectsAsync(
        Uri initialUri,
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

    private static void DeleteIfExists(string path)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                return;
            }
            catch (Exception) when (attempt < 3)
            {
                Thread.Sleep(100);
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