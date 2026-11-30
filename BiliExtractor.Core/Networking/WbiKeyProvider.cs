using System.Text.Json;
using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Networking;

public interface IWbiKeyProvider
{
    Task<string> GetMixinKeyAsync(bool forceRefresh, CancellationToken cancellationToken = default);
}

public sealed class WbiKeyProvider : IWbiKeyProvider, IDisposable
{
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(10);

    private readonly IBiliHttpTransport _transport;
    private readonly TimeSpan _ttl;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _mixinKey;
    private DateTimeOffset _expiresAt;

    public WbiKeyProvider(IBiliHttpTransport transport, TimeSpan? ttl = null)
    {
        _transport = transport;
        _ttl = ttl ?? DefaultTtl;
    }

    public async Task<string> GetMixinKeyAsync(bool forceRefresh, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _mixinKey is not null && DateTimeOffset.UtcNow < _expiresAt)
            {
                return _mixinKey;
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
                if (!document.RootElement.TryGetProperty("data", out var data)
                    || !data.TryGetProperty("wbi_img", out var wbi)
                    || !wbi.TryGetProperty("img_url", out var imgUrlElement)
                    || !wbi.TryGetProperty("sub_url", out var subUrlElement))
                {
                    throw new BiliException(BiliErrorKind.Parse, "WBI 密钥返回格式异常。");
                }

                var imgKey = ExtractKey(imgUrlElement.GetString());
                var subKey = ExtractKey(subUrlElement.GetString());
                _mixinKey = WbiSigner.ComputeMixinKey(imgKey, subKey);
                _expiresAt = DateTimeOffset.UtcNow.Add(_ttl);
                return _mixinKey;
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
}