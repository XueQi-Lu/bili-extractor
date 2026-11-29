namespace BiliExtractor.Core.Models;

public sealed class EpisodeItem
{
    public int Index { get; init; }

    public long Cid { get; init; }

    public long Aid { get; init; }

    public string Bvid { get; init; } = string.Empty;

    public long? EpisodeId { get; init; }

    public string Title { get; init; } = string.Empty;

    public TimeSpan Duration { get; init; }
}