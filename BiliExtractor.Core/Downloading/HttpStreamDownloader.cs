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

    public static bool IsAllowed(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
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

    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly Func<Uri, bool> _isAllowedHost;

    public HttpStreamDownloader(HttpClient? httpClient = null, Func<Uri, bool>? hostValidator = null)
    {
        _isAllowedHost = hostValidator ?? BiliStreamHostGuard.IsAllowed;

        if (httpClient is null)
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.All,
                UseProxy = BiliConstants.UseSystemProxy,
            };

            _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            _ownsClient = true;
        }
        else
        {
            _http = httpClient;
        }
    }

    public async Task DownloadAsync(
        Uri uri,
        string destinationPath,
        Action<StreamProgress>? onProgress,
        CancellationToken cancellationToken = default)
    {
        if (!_isAllowedHost(uri))
        {
            throw new BiliException(BiliErrorKind.Network, $"不允许的下载域名：{uri.Host}");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("User-Agent", BiliConstants.UserAgent);
        request.Headers.TryAddWithoutValidation("Referer", "https://www.bilibili.com/");
        request.Headers.TryAddWithoutValidation("Accept", "*/*");

        using var response = await SendWithFriendlyErrorsAsync(request, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw BiliErrorMapper.FromHttpStatus((int)response.StatusCode);
        }

        var total = response.Content.Headers.ContentLength;
        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var file = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            BufferSize,
            useAsync: true);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

        var buffer = new byte[BufferSize];
        long received = 0;
        int read;

        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            received += read;
            onProgress?.Invoke(new StreamProgress(received, total));
        }

        onProgress?.Invoke(new StreamProgress(received, total ?? received));
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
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
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BiliException(BiliErrorKind.Network, "下载超时，请检查网络后重试。");
        }
        catch (HttpRequestException ex)
        {
            throw new BiliException(
                BiliErrorKind.Network,
                "下载连接失败，请检查网络或系统代理设置后重试。",
                innerException: ex);
        }
    }
}