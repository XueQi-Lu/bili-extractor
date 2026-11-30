namespace BiliExtractor.Core.Models;

public sealed class QualityOption
{
    public int Id { get; init; }

    public string Label { get; init; } = string.Empty;

    public bool IsAvailable { get; init; } = true;

    public bool IsDefault { get; init; }

    public StreamMode StreamMode { get; init; } = StreamMode.Durl;
}