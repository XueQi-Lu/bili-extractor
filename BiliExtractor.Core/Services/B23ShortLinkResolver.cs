using System.Text.RegularExpressions;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Networking;

namespace BiliExtractor.Core.Services;

public interface IShortLinkResolver
{
    Task<Uri> ResolveAsync(string code, CancellationToken cancellationToken = default);
}

public sealed class B23ShortLinkResolver : IShortLinkResolver, IDisposable
{
    private const int MaxRedirects = 5;
    private static readonly Regex CodeRegex = new(@"^[A-Za-z0-9]+$", RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public B23ShortLinkResolver(HttpClient? httpClient = null)
    {
        if (httpClient is null)
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectTimeout = TimeSpan.FromSeconds(15),
                UseProxy = BiliConstants.UseSystemProxy,
            };
            _http = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(15),
            };
            _ownsClient = true;
        }
        else
        {
            _http = httpClient;
        }
    }

    public async Task<Uri> ResolveAsync(string code, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(code) || !CodeRegex.IsMatch(code))
        {
            throw new BiliException(BiliErrorKind.ShortLinkFailed, "b23.tv 短链格式不正确。");
        }

        var current = new Uri($"https://b23.tv/{Uri.EscapeDataString(code)}");

        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.TryAddWithoutValidation("User-Agent", BiliConstants.UserAgent);

            HttpResponseMessage response;
            try
            {
                response = await _http
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new BiliException(BiliErrorKind.Network, "短链解析超时。");
            }
            catch (HttpRequestException ex)
            {
                throw new BiliException(BiliErrorKind.Network, $"短链解析失败：{ex.Message}", null, ex);
            }

            using (response)
            {
                var location = response.Headers.Location;
                if (location is null)
                {
                    throw new BiliException(
                        BiliErrorKind.ShortLinkFailed,
                        response.IsSuccessStatusCode
                            ? "短链没有跳转地址，可能已失效。"
                            : $"短链解析失败（HTTP {(int)response.StatusCode}）。");
                }

                var next = location.IsAbsoluteUri ? location : new Uri(current, location);

                if (next.Scheme != Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttp)
                {
                    throw new BiliException(BiliErrorKind.UnsafeRedirect, "短链跳转到了不支持的协议。");
                }

                if (!string.IsNullOrEmpty(next.UserInfo))
                {
                    throw new BiliException(BiliErrorKind.UnsafeRedirect, "短链跳转地址包含可疑的用户信息。");
                }

                if (next.Port is not (80 or 443))
                {
                    throw new BiliException(BiliErrorKind.UnsafeRedirect, "短链跳转地址端口不受支持。");
                }

                if (LinkParser.IsB23Host(next.Host))
                {
                    current = next;
                    continue;
                }

                if (!LinkParser.IsBilibiliHost(next.Host))
                {
                    throw new BiliException(
                        BiliErrorKind.UnsafeRedirect,
                        $"短链跳转到了非 B 站域名（{next.Host}），已拒绝解析。");
                }

                return next;
            }
        }

        throw new BiliException(BiliErrorKind.ShortLinkFailed, "短链跳转次数过多，已终止解析。");
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }
}