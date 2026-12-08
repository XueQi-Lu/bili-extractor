using System.Net;
using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Networking;

public interface IBiliHttpTransport
{
    Task<BiliHttpResponse> SendAsync(
        Uri uri,
        HttpMethod method,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken cancellationToken = default);

    void SetCookies(IEnumerable<KeyValuePair<string, string>> cookies);

    IReadOnlyDictionary<string, string> GetCookies(Uri uri);

    void ClearCookies();
}

public sealed class BiliHttpResponse
{
    public int StatusCode { get; init; }

    public string Body { get; init; } = string.Empty;

    public IReadOnlyList<string> SetCookieHeaders { get; init; } = Array.Empty<string>();

    public Uri? Location { get; init; }

    public bool IsSuccessStatusCode => StatusCode is >= 200 and < 300;
}

public sealed class BiliHttpTransport : IBiliHttpTransport, IDisposable
{
    private readonly CookieContainer _cookies = new();
    private readonly HttpClient _http;

    public BiliHttpTransport(HttpMessageHandler? handler = null)
    {
        if (handler is null)
        {
            var httpHandler = new SocketsHttpHandler
            {
                CookieContainer = _cookies,
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectTimeout = TimeSpan.FromSeconds(15),
                EnableMultipleHttp2Connections = true,
                UseProxy = BiliConstants.UseSystemProxy,
            };
            _http = new HttpClient(httpHandler, disposeHandler: true);
        }
        else
        {
            if (handler is HttpClientHandler httpHandler)
            {
                httpHandler.CookieContainer = _cookies;
                httpHandler.AllowAutoRedirect = false;
                httpHandler.AutomaticDecompression = DecompressionMethods.All;
            }

            _http = new HttpClient(handler, disposeHandler: false);
        }

        _http.Timeout = TimeSpan.FromSeconds(20);
    }

    public async Task<BiliHttpResponse> SendAsync(
        Uri uri,
        HttpMethod method,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(method, uri);
        if (headers is not null)
        {
            foreach (var (name, value) in headers)
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }

        try
        {
            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                .ConfigureAwait(false);

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var setCookies = response.Headers.TryGetValues("Set-Cookie", out var values)
                ? values.ToArray()
                : Array.Empty<string>();

            return new BiliHttpResponse
            {
                StatusCode = (int)response.StatusCode,
                Body = body,
                SetCookieHeaders = setCookies,
                Location = response.Headers.Location,
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BiliException(BiliErrorKind.Network, "请求超时，请检查网络后重试。");
        }
        catch (HttpRequestException ex)
        {
            throw new BiliException(
                BiliErrorKind.Network,
                "网络请求失败，请检查网络或系统代理设置后重试。",
                innerException: ex);
        }
    }

    public void SetCookies(IEnumerable<KeyValuePair<string, string>> cookies)
    {
        foreach (var (name, value) in cookies)
        {
            if (string.IsNullOrWhiteSpace(name) || value is null)
            {
                continue;
            }

            try
            {
                _cookies.Add(new Uri("https://www.bilibili.com"), new Cookie(name, value, "/", ".bilibili.com"));
            }
            catch (CookieException)
            {
                // 单个畸形 Cookie 不应让整个登录失效
            }
        }
    }

    public IReadOnlyDictionary<string, string> GetCookies(Uri uri)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Cookie cookie in _cookies.GetCookies(uri))
        {
            result[cookie.Name] = cookie.Value;
        }

        return result;
    }

    public void ClearCookies()
    {
        foreach (var host in new[] { "https://www.bilibili.com", "https://passport.bilibili.com", "https://api.bilibili.com" })
        {
            var uri = new Uri(host);
            foreach (Cookie cookie in _cookies.GetCookies(uri))
            {
                cookie.Expired = true;
            }
        }
    }

    public void Dispose() => _http.Dispose();
}