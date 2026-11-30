namespace BiliExtractor.Core.Models;

public sealed class VideoMetadata
{
    public long Aid { get; init; }

    public string Bvid { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public string CoverUrl { get; init; } = string.Empty;

    public TimeSpan Duration { get; init; }

    public string OwnerName { get; init; } = string.Empty;

    public bool IsBangumi { get; init; }

    public long? SeasonId { get; init; }

    public string? SeasonTitle { get; init; }

    public IReadOnlyList<EpisodeItem> Episodes { get; init; } = Array.Empty<EpisodeItem>();

    public int PageCount => Episodes.Count;
}