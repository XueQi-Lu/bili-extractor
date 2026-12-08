using BiliExtractor.Core.Networking;

namespace BiliExtractor.Tests.Support;

internal sealed class FakeBiliTransport : IBiliHttpTransport
{
    public const string DefaultNavBody =
        """{"code":-101,"message":"账号未登录","ttl":1,"data":{"isLogin":false,"wbi_img":{"img_url":"https://i0.hdslb.com/bfs/wbi/7cd084941338484aae1ad9425b84077c.png","sub_url":"https://i0.hdslb.com/bfs/wbi/4932caff0ff746eab6f01bf08b70ac45.png"}}}""";

    private readonly List<(string Fragment, BiliHttpResponse Response)> _routes = new();

    public string NavBody { get; set; } = DefaultNavBody;

    public int NavRequestCount { get; private set; }

    public int SpiRequestCount { get; private set; }

    public Func<BiliHttpResponse>? SpiHandler { get; set; }

    public List<Uri> Requests { get; } = new();

    public Dictionary<string, string> Cookies { get; } = new(StringComparer.Ordinal);

    public FakeBiliTransport Route(string fragment, string body, int statusCode = 200, params string[] setCookies)
        => Route(fragment, Json(body, statusCode, setCookies));

    public FakeBiliTransport Route(string fragment, BiliHttpResponse response)
    {
        _routes.Add((fragment, response));
        return this;
    }

    public Task<BiliHttpResponse> SendAsync(
        Uri uri,
        HttpMethod method,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken cancellationToken = default)
    {
        Requests.Add(uri);
        var url = uri.AbsoluteUri;

        if (url.Contains("/x/frontend/finger/spi", StringComparison.Ordinal))
        {
            SpiRequestCount++;
            var response = SpiHandler is not null
                ? SpiHandler()
                : Json("""{"code":0,"data":{"b_3":"guest-b3","b_4":"guest-b4"}}""");
            return Task.FromResult(response);
        }

        if (url.Contains("/x/web-interface/nav", StringComparison.Ordinal))
        {
            NavRequestCount++;
            return Task.FromResult(Json(NavBody));
        }

        foreach (var (fragment, response) in _routes)
        {
            if (url.Contains(fragment, StringComparison.Ordinal))
            {
                return Task.FromResult(response);
            }
        }

        throw new InvalidOperationException("Unexpected request: " + url);
    }

    public void SetCookies(IEnumerable<KeyValuePair<string, string>> cookies)
    {
        foreach (var (name, value) in cookies)
        {
            Cookies[name] = value;
        }
    }

    public IReadOnlyDictionary<string, string> GetCookies(Uri uri) => new Dictionary<string, string>(Cookies);

    public void ClearCookies() => Cookies.Clear();

    public static BiliHttpResponse Json(string body, int statusCode = 200, params string[] setCookies)
        => new()
        {
            StatusCode = statusCode,
            Body = body,
            SetCookieHeaders = setCookies,
        };
}

internal sealed class ThrowingCredentialBackend : Core.Security.ICredentialBackend
{
    public ThrowingCredentialBackend(string name = "故障后端", bool available = true)
    {
        Name = name;
        IsAvailable = available;
    }

    public string Name { get; }

    public bool IsAvailable { get; }

    public Task<byte[]?> LoadAsync(CancellationToken cancellationToken = default)
        => throw new IOException("读取失败");

    public Task SaveAsync(byte[] payload, CancellationToken cancellationToken = default)
        => throw new IOException("写入失败");

    public Task DeleteAsync(CancellationToken cancellationToken = default)
        => throw new IOException("删除失败");
}