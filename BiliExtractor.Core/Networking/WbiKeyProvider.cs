using System.Text.Json;
using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Networking;

public interface IWbiKeyProvider
{
    Task<string> GetMixinKeyAsync(bool forceRefresh, CancellationToken cancellationToken = default);
}

public sealed class WbiKeyProvider : IWbiKeyProvider, IDisposable
{
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromHours(2);

    private readonly IBiliHttpTransport _transport;
    private readonly TimeSpan _ttl;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile CachedWbiKey? _cached;

    public WbiKeyProvider(IBiliHttpTransport transport, TimeSpan? ttl = null)
    {
        _transport = transport;
        _ttl = ttl ?? DefaultTtl;
    }

    public async Task<string> GetMixinKeyAsync(bool forceRefresh, CancellationToken cancellationToken = default)
    {
        if (!forceRefresh)
        {
            var cached = _cached;
            if (cached is not null && DateTimeOffset.UtcNow < cached.ExpiresAt)
            {
                return cached.MixinKey;
            }
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh)
            {
                var cached = _cached;
                if (cached is not null && DateTimeOffset.UtcNow < cached.ExpiresAt)
                {
                    return cached.MixinKey;
                }
            }

            var response = await _transport.SendAsync(
                new Uri(BiliConstants.ApiBase + "/x/web-interface/nav"),
                HttpMethod.Get,
                BiliConstants.CreateHeaders(),
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                throw new BiliException(BiliErrorKind.Network, $"获取 WBI 密钥失败（HTTP {response.StatusCode}）。");
            }

            try
            {
                using var document = JsonDocument.Parse(response.Body);
                if (!TryExtractMixinKey(document.RootElement, out var mixinKey))
                {
                    throw new BiliException(BiliErrorKind.Parse, "WBI 密钥返回格式异常。");
                }

                _cached = new CachedWbiKey(mixinKey, DateTimeOffset.UtcNow.Add(_ttl));
                return mixinKey;
            }
            catch (JsonException ex)
            {
                throw new BiliException(BiliErrorKind.Parse, "WBI 密钥返回的不是有效 JSON。", null, ex);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    internal bool TrySeedFromNavPayload(JsonElement root)
    {
        try
        {
            if (!TryExtractMixinKey(root, out var mixinKey))
            {
                return false;
            }

            _cached = new CachedWbiKey(mixinKey, DateTimeOffset.UtcNow.Add(_ttl));
            return true;
        }
        catch (BiliException)
        {
            return false;
        }
    }

    private static bool TryExtractMixinKey(JsonElement root, out string mixinKey)
    {
        mixinKey = string.Empty;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("wbi_img", out var wbi)
            || wbi.ValueKind != JsonValueKind.Object
            || !wbi.TryGetProperty("img_url", out var imgUrlElement)
            || !wbi.TryGetProperty("sub_url", out var subUrlElement))
        {
            return false;
        }

        var imgKey = ExtractKey(imgUrlElement.GetString());
        var subKey = ExtractKey(subUrlElement.GetString());
        mixinKey = WbiSigner.ComputeMixinKey(imgKey, subKey);
        return true;
    }

    private static string ExtractKey(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new BiliException(BiliErrorKind.Parse, "WBI 密钥为空。");
        }

        var name = url.Contains('/') ? url[(url.LastIndexOf('/') + 1)..] : url;
        var dot = name.IndexOf('.');
        if (dot > 0)
        {
            name = name[..dot];
        }

        if (name.Length == 0)
        {
            throw new BiliException(BiliErrorKind.Parse, "WBI 密钥格式异常。");
        }

        return name;
    }

    public void Dispose() => _gate.Dispose();

    private sealed record CachedWbiKey(string MixinKey, DateTimeOffset ExpiresAt);
}