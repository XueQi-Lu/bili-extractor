namespace BiliExtractor.Core.Models;

public enum VideoCodecPreference
{
    Auto,
    Avc,
    Hevc,
    Av1,
}

public sealed class VideoStreamInfo
{
    public int QualityId { get; init; }

    public string Label { get; init; } = string.Empty;

    public string Url { get; init; } = string.Empty;

    public string? BackupUrl { get; init; }

    public IReadOnlyList<string> BackupUrls { get; init; } = Array.Empty<string>();

    public string Codecs { get; init; } = string.Empty;

    public int CodecId { get; init; }

    public string FrameRate { get; init; } = string.Empty;

    public int Bandwidth { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }
}

public sealed class AudioStreamInfo
{
    public int Id { get; init; }

    public string Label { get; init; } = string.Empty;

    public string Url { get; init; } = string.Empty;

    public IReadOnlyList<string> BackupUrls { get; init; } = Array.Empty<string>();

    public int Bandwidth { get; init; }

    public string Codecs { get; init; } = string.Empty;
}

public sealed class AudioQualityOption
{
    public int Id { get; init; }

    public string Label { get; init; } = string.Empty;

    public int Bandwidth { get; init; }

    public bool IsDefault { get; init; }
}

public sealed class PlayUrlSnapshot
{
    public int DefaultQualityId { get; set; }

    public bool IsPreview { get; set; }

    public List<QualityLabel> AcceptedQualities { get; } = new();

    public List<string> MergedUrls { get; } = new();

    public List<string> MergedBackupUrls { get; } = new();

    public List<VideoStreamInfo> DashVideos { get; } = new();

    public List<AudioStreamInfo> DashAudios { get; } = new();
}

public sealed class QualityLabel
{
    public int Id { get; init; }

    public string Label { get; init; } = string.Empty;
}

public sealed class PlaybackInfo
{
    public IReadOnlyList<QualityOption> VideoQualities { get; init; } = Array.Empty<QualityOption>();

    public IReadOnlyList<AudioQualityOption> AudioQualities { get; init; } = Array.Empty<AudioQualityOption>();

    public IReadOnlyList<VideoStreamInfo> DashVideoStreams { get; init; } = Array.Empty<VideoStreamInfo>();

    public IReadOnlyList<AudioStreamInfo> DashAudioStreams { get; init; } = Array.Empty<AudioStreamInfo>();

    public IReadOnlyList<string> MergedVideoUrls { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> MergedVideoBackupUrls { get; init; } = Array.Empty<string>();

    public int DefaultQualityId { get; init; }

    public bool IsLoggedIn { get; init; }

    public string? Notice { get; init; }

    public bool HasDash => DashVideoStreams.Count > 0;
}