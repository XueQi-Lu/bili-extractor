using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Downloading;

public sealed class DownloadRequest
{
    public ExtractMode Mode { get; init; }

    public string Title { get; init; } = string.Empty;

    public EpisodeItem? Episode { get; init; }

    public StreamMode StreamMode { get; init; } = StreamMode.Durl;

    public string? QualityLabel { get; init; }

    public string? AudioLabel { get; init; }

    public string? VideoUrl { get; init; }

    public string? AudioUrl { get; init; }

    public string? MergedUrl { get; init; }

    public IReadOnlyList<string> VideoBackupUrls { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> AudioBackupUrls { get; init; } = Array.Empty<string>();

    public string? CoverUrl { get; init; }

    public string? DownloadDirectory { get; init; }

    public int QualityId { get; init; }

    public int AudioId { get; init; }

    public static DownloadRequest Video(
        string title,
        string qualityLabel,
        string url,
        EpisodeItem? episode = null,
        string? downloadDirectory = null,
        IReadOnlyList<string>? backupUrls = null)
        => new()
        {
            Mode = ExtractMode.Video,
            Title = title,
            QualityLabel = qualityLabel,
            MergedUrl = url,
            VideoBackupUrls = backupUrls ?? Array.Empty<string>(),
            StreamMode = StreamMode.Durl,
            Episode = episode,
            DownloadDirectory = downloadDirectory,
        };

    public static DownloadRequest DashVideo(
        string title,
        string qualityLabel,
        string videoUrl,
        string audioUrl,
        string? audioLabel = null,
        EpisodeItem? episode = null,
        string? downloadDirectory = null,
        int qualityId = 0,
        int audioId = 0,
        IReadOnlyList<string>? videoBackupUrls = null,
        IReadOnlyList<string>? audioBackupUrls = null)
        => new()
        {
            Mode = ExtractMode.Video,
            Title = title,
            QualityLabel = qualityLabel,
            StreamMode = StreamMode.Dash,
            VideoUrl = videoUrl,
            AudioUrl = audioUrl,
            VideoBackupUrls = videoBackupUrls ?? Array.Empty<string>(),
            AudioBackupUrls = audioBackupUrls ?? Array.Empty<string>(),
            AudioLabel = audioLabel,
            Episode = episode,
            DownloadDirectory = downloadDirectory,
            QualityId = qualityId,
            AudioId = audioId,
        };

    public static DownloadRequest Audio(
        string title,
        string audioLabel,
        string url,
        EpisodeItem? episode = null,
        string? downloadDirectory = null,
        int audioId = 0,
        IReadOnlyList<string>? backupUrls = null)
        => new()
        {
            Mode = ExtractMode.Audio,
            Title = title,
            QualityLabel = audioLabel,
            AudioLabel = audioLabel,
            AudioUrl = url,
            AudioBackupUrls = backupUrls ?? Array.Empty<string>(),
            AudioId = audioId,
            Episode = episode,
            DownloadDirectory = downloadDirectory,
        };

    public static DownloadRequest Cover(string title, string coverUrl, string? downloadDirectory = null)
        => new()
        {
            Mode = ExtractMode.Cover,
            Title = title,
            CoverUrl = coverUrl,
            DownloadDirectory = downloadDirectory,
        };
}

public static class DownloadRequestFactory
{
    public static DownloadRequest FromPlayback(
        VideoMetadata metadata,
        EpisodeItem episode,
        PlaybackInfo playback,
        int qualityId,
        int? audioId = null,
        string? downloadDirectory = null,
        VideoCodecPreference codecPreference = VideoCodecPreference.Auto)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(episode);
        ArgumentNullException.ThrowIfNull(playback);

        var quality = playback.VideoQualities.FirstOrDefault(q => q.Id == qualityId)
            ?? throw new BiliException(BiliErrorKind.Unsupported, $"清晰度 {qualityId} 不在可下载列表中。");

        if (quality.StreamMode == StreamMode.Durl)
        {
            if (qualityId != playback.DefaultQualityId || playback.MergedVideoUrls.Count == 0)
            {
                throw new BiliException(
                    BiliErrorKind.Unsupported,
                    "该清晰度需要按所选 qn 重新请求 DURL 播放地址；当前播放信息只包含默认清晰度的合并流。");
            }

            return DownloadRequest.Video(
                metadata.Title,
                quality.Label,
                playback.MergedVideoUrls[0],
                episode,
                downloadDirectory,
                playback.MergedVideoBackupUrls);
        }

        var video = playback.DashVideoStreams
            .Where(v => v.QualityId == qualityId)
            .OrderByDescending(v => MatchesCodecPreference(v, codecPreference))
            .ThenByDescending(v => v.Bandwidth)
            .FirstOrDefault()
            ?? throw new BiliException(BiliErrorKind.Unsupported, $"缺少清晰度 {qualityId} 的 DASH 视频流。");

        AudioQualityOption? audioQuality;
        if (audioId is int requestedAudioId)
        {
            audioQuality = playback.AudioQualities.FirstOrDefault(a => a.Id == requestedAudioId)
                ?? throw new BiliException(BiliErrorKind.Unsupported, $"音频档位 {requestedAudioId} 不在可下载列表中。");
        }
        else
        {
            audioQuality = playback.AudioQualities.FirstOrDefault(a => a.IsDefault)
                ?? playback.AudioQualities.FirstOrDefault();
        }

        if (audioQuality is null)
        {
            throw new BiliException(BiliErrorKind.Unsupported, "当前播放信息没有可用的音频轨。");
        }

        var audio = playback.DashAudioStreams
            .Where(a => a.Id == audioQuality.Id)
            .OrderByDescending(a => a.Bandwidth)
            .FirstOrDefault()
            ?? throw new BiliException(BiliErrorKind.Unsupported, $"缺少音频档位 {audioQuality.Id} 的 DASH 音频流。");

        return DownloadRequest.DashVideo(
            metadata.Title,
            quality.Label,
            video.Url,
            audio.Url,
            audioQuality.Label,
            episode,
            downloadDirectory,
            qualityId,
            audioQuality.Id,
            video.BackupUrls,
            audio.BackupUrls);
    }

    public static DownloadRequest FromAudio(
        VideoMetadata metadata,
        EpisodeItem episode,
        PlaybackInfo playback,
        int? audioId = null,
        string? downloadDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(episode);
        ArgumentNullException.ThrowIfNull(playback);

        AudioQualityOption? quality;
        if (audioId is int requestedAudioId)
        {
            quality = playback.AudioQualities.FirstOrDefault(a => a.Id == requestedAudioId)
                ?? throw new BiliException(BiliErrorKind.Unsupported, $"音频档位 {requestedAudioId} 不在可下载列表中。");
        }
        else
        {
            quality = playback.AudioQualities.FirstOrDefault(a => a.IsDefault)
                ?? playback.AudioQualities.FirstOrDefault();
        }

        if (quality is null)
        {
            throw new BiliException(BiliErrorKind.Unsupported, "当前播放信息没有可用的音频轨。");
        }

        var audio = playback.DashAudioStreams
            .Where(a => a.Id == quality.Id)
            .OrderByDescending(a => a.Bandwidth)
            .FirstOrDefault()
            ?? throw new BiliException(BiliErrorKind.Unsupported, $"缺少音频档位 {quality.Id} 的音频流。");

        return DownloadRequest.Audio(
            metadata.Title,
            quality.Label,
            audio.Url,
            episode,
            downloadDirectory,
            quality.Id,
            audio.BackupUrls);
    }

    public static DownloadRequest FromCover(VideoMetadata metadata, string? downloadDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        if (string.IsNullOrWhiteSpace(metadata.CoverUrl))
        {
            throw new BiliException(BiliErrorKind.Unsupported, "该视频没有可下载的封面。");
        }

        return DownloadRequest.Cover(metadata.Title, metadata.CoverUrl, downloadDirectory);
    }

    private static bool MatchesCodecPreference(VideoStreamInfo stream, VideoCodecPreference preference)
        => preference switch
        {
            VideoCodecPreference.Avc => stream.CodecId == 7
                || stream.Codecs.StartsWith("avc", StringComparison.OrdinalIgnoreCase),
            VideoCodecPreference.Hevc => stream.CodecId == 12
                || stream.Codecs.StartsWith("hev", StringComparison.OrdinalIgnoreCase)
                || stream.Codecs.StartsWith("hvc", StringComparison.OrdinalIgnoreCase),
            VideoCodecPreference.Av1 => stream.CodecId == 13
                || stream.Codecs.StartsWith("av01", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
}