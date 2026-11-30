namespace BiliExtractor.Core.Models;

public enum LinkKind
{
    Video,
    BangumiEpisode,
    BangumiSeason,
    ShortLink,
}

public sealed record BiliLink
{
    public LinkKind Kind { get; init; }

    public string? Bvid { get; init; }

    public long? Aid { get; init; }

    public long? EpisodeId { get; init; }

    public long? SeasonId { get; init; }

    public string? ShortCode { get; init; }

    public int Page { get; init; } = 1;

    public string? Source { get; init; }
}