using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;

namespace BiliExtractor.Tests;

public class DownloadRequestFactoryTests
{
    [Fact]
    public void FromPlayback_DashQuality_SelectsVideoAndDefaultAudio()
    {
        var (metadata, episode, playback) = Fixture();

        var request = DownloadRequestFactory.FromPlayback(metadata, episode, playback, qualityId: 80);

        Assert.Equal(ExtractMode.Video, request.Mode);
        Assert.Equal(StreamMode.Dash, request.StreamMode);
        Assert.Equal("1080P", request.QualityLabel);
        Assert.Equal("https://cdn.example/v80.m4s", request.VideoUrl);
        Assert.Equal("https://cdn.example/a192.m4s", request.AudioUrl);
        Assert.Equal("192K 高品质", request.AudioLabel);
        Assert.Same(episode, request.Episode);
    }

    [Fact]
    public void FromPlayback_DefaultDurlQuality_UsesMergedUrl()
    {
        var (metadata, episode, playback) = Fixture();

        var request = DownloadRequestFactory.FromPlayback(metadata, episode, playback, qualityId: 64);

        Assert.Equal(StreamMode.Durl, request.StreamMode);
        Assert.Equal("https://cdn.example/merged.mp4", request.MergedUrl);
        Assert.Null(request.VideoUrl);
    }

    [Fact]
    public void FromPlayback_NonDefaultDurlQuality_ThrowsUnsupported()
    {
        var (metadata, episode, playback) = Fixture();

        var exception = Assert.Throws<BiliException>(
            () => DownloadRequestFactory.FromPlayback(metadata, episode, playback, qualityId: 32));

        Assert.Equal(BiliErrorKind.Unsupported, exception.Kind);
        Assert.Contains("重新请求", exception.Message);
    }

    [Fact]
    public void FromPlayback_UnknownQuality_ThrowsUnsupported()
    {
        var (metadata, episode, playback) = Fixture();

        var exception = Assert.Throws<BiliException>(
            () => DownloadRequestFactory.FromPlayback(metadata, episode, playback, qualityId: 999));

        Assert.Equal(BiliErrorKind.Unsupported, exception.Kind);
    }

    [Fact]
    public void FromAudio_SelectsRequestedQuality()
    {
        var (metadata, episode, playback) = Fixture();

        var request = DownloadRequestFactory.FromAudio(metadata, episode, playback, audioId: 30216);

        Assert.Equal(ExtractMode.Audio, request.Mode);
        Assert.Equal("64K 流畅", request.AudioLabel);
        Assert.Equal("https://cdn.example/a64.m4s", request.AudioUrl);
    }

    [Fact]
    public void FromAudio_WithoutAudio_ThrowsUnsupported()
    {
        var (metadata, episode, playback) = Fixture();
        var empty = new PlaybackInfo();

        var exception = Assert.Throws<BiliException>(
            () => DownloadRequestFactory.FromAudio(metadata, episode, empty));

        Assert.Equal(BiliErrorKind.Unsupported, exception.Kind);
    }

    [Fact]
    public void FromCover_UsesMetadataCover()
    {
        var (metadata, _, _) = Fixture();

        var request = DownloadRequestFactory.FromCover(metadata);

        Assert.Equal(ExtractMode.Cover, request.Mode);
        Assert.Equal(metadata.CoverUrl, request.CoverUrl);
        Assert.Null(request.Episode);
    }

    [Fact]
    public void FromCover_WithoutCover_ThrowsUnsupported()
    {
        var metadata = new VideoMetadata { Title = "无封面" };

        var exception = Assert.Throws<BiliException>(() => DownloadRequestFactory.FromCover(metadata));

        Assert.Equal(BiliErrorKind.Unsupported, exception.Kind);
    }

    [Fact]
    public void FromPlayback_RespectsCodecPreferenceAndFallsBackWhenUnavailable()
    {
        var (metadata, episode, _) = Fixture();
        var playback = new PlaybackInfo
        {
            DefaultQualityId = 80,
            VideoQualities = new[]
            {
                new QualityOption { Id = 80, Label = "1080P", StreamMode = StreamMode.Dash, IsDefault = true },
            },
            AudioQualities = new[]
            {
                new AudioQualityOption { Id = 30280, Label = "192K 高品质", Bandwidth = 192_000, IsDefault = true },
            },
            DashVideoStreams = new[]
            {
                new VideoStreamInfo { QualityId = 80, Url = "https://cdn.example/avc.m4s", CodecId = 7, Codecs = "avc1.640032", Bandwidth = 4_000_000 },
                new VideoStreamInfo { QualityId = 80, Url = "https://cdn.example/hevc.m4s", CodecId = 12, Codecs = "hev1.1.6.L120", Bandwidth = 2_500_000 },
            },
            DashAudioStreams = new[]
            {
                new AudioStreamInfo { Id = 30280, Url = "https://cdn.example/a192.m4s", Bandwidth = 192_000 },
            },
        };

        var hevc = DownloadRequestFactory.FromPlayback(
            metadata, episode, playback, 80, codecPreference: VideoCodecPreference.Hevc);
        Assert.Equal("https://cdn.example/hevc.m4s", hevc.VideoUrl);

        var avc = DownloadRequestFactory.FromPlayback(
            metadata, episode, playback, 80, codecPreference: VideoCodecPreference.Avc);
        Assert.Equal("https://cdn.example/avc.m4s", avc.VideoUrl);

        // AV1 不可用时平滑回退到最高码率流
        var fallback = DownloadRequestFactory.FromPlayback(
            metadata, episode, playback, 80, codecPreference: VideoCodecPreference.Av1);
        Assert.Equal("https://cdn.example/avc.m4s", fallback.VideoUrl);
    }

    private static (VideoMetadata Metadata, EpisodeItem Episode, PlaybackInfo Playback) Fixture()
    {
        var metadata = new VideoMetadata
        {
            Title = "测试视频",
            CoverUrl = "https://i0.hdslb.com/cover.jpg",
        };

        var episode = new EpisodeItem { Index = 2, Cid = 111, Title = "分集" };

        var playback = new PlaybackInfo
        {
            DefaultQualityId = 64,
            VideoQualities = new[]
            {
                new QualityOption { Id = 80, Label = "1080P", StreamMode = StreamMode.Dash },
                new QualityOption { Id = 64, Label = "720P", StreamMode = StreamMode.Durl, IsDefault = true },
                new QualityOption { Id = 32, Label = "480P", StreamMode = StreamMode.Durl },
            },
            AudioQualities = new[]
            {
                new AudioQualityOption { Id = 30280, Label = "192K 高品质", Bandwidth = 192_000, IsDefault = true },
                new AudioQualityOption { Id = 30216, Label = "64K 流畅", Bandwidth = 64_000 },
            },
            DashVideoStreams = new[]
            {
                new VideoStreamInfo { QualityId = 80, Url = "https://cdn.example/v80.m4s", Bandwidth = 2_000_000 },
            },
            DashAudioStreams = new[]
            {
                new AudioStreamInfo { Id = 30280, Url = "https://cdn.example/a192.m4s", Bandwidth = 192_000 },
                new AudioStreamInfo { Id = 30216, Url = "https://cdn.example/a64.m4s", Bandwidth = 64_000 },
            },
            MergedVideoUrls = new[] { "https://cdn.example/merged.mp4" },
        };

        return (metadata, episode, playback);
    }
}