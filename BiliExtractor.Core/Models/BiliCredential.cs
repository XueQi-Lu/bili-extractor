namespace BiliExtractor.Core.Models;

public sealed record BiliCredential
{
    public string SessData { get; init; } = string.Empty;

    public string? BiliJct { get; init; }

    public string? DedeUserId { get; init; }

    public string? DedeUserIdChecksum { get; init; }

    public DateTimeOffset SavedAt { get; init; } = DateTimeOffset.Now;

    public long? Mid { get; init; }

    public string? UserName { get; init; }

    public bool HasSession => !string.IsNullOrWhiteSpace(SessData);

    public IReadOnlyDictionary<string, string> ToCookies()
    {
        var cookies = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SESSDATA"] = SessData,
        };

        if (!string.IsNullOrWhiteSpace(BiliJct))
        {
            cookies["bili_jct"] = BiliJct;
        }

        if (!string.IsNullOrWhiteSpace(DedeUserId))
        {
            cookies["DedeUserID"] = DedeUserId;
        }

        if (!string.IsNullOrWhiteSpace(DedeUserIdChecksum))
        {
            cookies["DedeUserID__ckMd5"] = DedeUserIdChecksum;
        }

        return cookies;
    }
}

public sealed class BiliUser
{
    public long Mid { get; init; }

    public string Name { get; init; } = string.Empty;

    public string FaceUrl { get; init; } = string.Empty;

    public int Level { get; init; }

    public bool IsVip { get; init; }
}