using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;

namespace BiliExtractor.Tests;

public class QualitySelectorTests
{
    [Fact]
    public void Build_Guest_DropsHighQualitiesAndDashAudioVipTracks()
    {
        var snapshot = Snapshot();

        var result = QualitySelector.Build(snapshot, isLoggedIn: false);

        Assert.False(result.IsLoggedIn);
        var quality = Assert.Single(result.VideoQualities);
        Assert.Equal(64, quality.Id);
        Assert.Equal(StreamMode.Durl, quality.StreamMode);
        Assert.True(quality.IsDefault);
        Assert.Empty(result.DashVideoStreams);

        var audio = Assert.Single(result.AudioQualities);
        Assert.Equal(30280, audio.Id);
        Assert.Equal("192K 高品质", audio.Label);
        Assert.True(audio.IsDefault);
    }

    [Fact]
    public void Build_LoggedIn_AddsDashQualitiesAbove720P()
    {
        var snapshot = Snapshot();
        snapshot.AcceptedQualities.Clear();
        snapshot.AcceptedQualities.Add(new QualityLabel { Id = 64, Label = "720P 高清" });

        var result = QualitySelector.Build(snapshot, isLoggedIn: true);

        Assert.Equal(new[] { 80, 64 }, result.VideoQualities.Select(q => q.Id).ToArray());

        var dash = result.VideoQualities.Single(q => q.Id == 80);
        Assert.Equal(StreamMode.Dash, dash.StreamMode);
        Assert.Equal("1080P", dash.Label);

        var merged = result.VideoQualities.Single(q => q.Id == 64);
        Assert.Equal(StreamMode.Durl, merged.StreamMode);
        Assert.True(merged.IsDefault);
        Assert.Equal(2, result.DashVideoStreams.Count);
    }

    [Fact]
    public void Build_LoggedIn_KeepsVipAudioAndSortsByBandwidth()
    {
        var result = QualitySelector.Build(Snapshot(), isLoggedIn: true);

        Assert.Equal(new[] { 30251, 30250, 30280 }, result.AudioQualities.Select(a => a.Id).ToArray());
        Assert.True(result.AudioQualities[0].IsDefault);
    }

    [Fact]
    public void Build_MarksHighestQualityDefaultWhenServerDefaultMissing()
    {
        var snapshot = new PlayUrlSnapshot { DefaultQualityId = 0 };
        snapshot.AcceptedQualities.Add(new QualityLabel { Id = 32, Label = "480P 清晰" });
        snapshot.AcceptedQualities.Add(new QualityLabel { Id = 16, Label = "360P 流畅" });

        var result = QualitySelector.Build(snapshot, isLoggedIn: false);

        Assert.Equal(32, result.DefaultQualityId);
        Assert.True(result.VideoQualities[0].IsDefault);
    }

    [Fact]
    public void Build_UsesFallbackQualityWhenAcceptListMissing()
    {
        var snapshot = new PlayUrlSnapshot { DefaultQualityId = 64 };

        var result = QualitySelector.Build(snapshot, isLoggedIn: false);

        var quality = Assert.Single(result.VideoQualities);
        Assert.Equal(64, quality.Id);
        Assert.Equal("720P", quality.Label);
        Assert.True(quality.IsDefault);
    }

    [Fact]
    public void Build_LoggedIn_WithHighAcceptedQualities_UsesDashNotDurlAndDropsUnavailable()
    {
        var result = QualitySelector.Build(Snapshot(), isLoggedIn: true);

        Assert.Equal(new[] { 80, 64 }, result.VideoQualities.Select(q => q.Id).ToArray());

        var quality1080 = result.VideoQualities.Single(q => q.Id == 80);
        Assert.Equal(StreamMode.Dash, quality1080.StreamMode);

        var quality720 = result.VideoQualities.Single(q => q.Id == 64);
        Assert.Equal(StreamMode.Durl, quality720.StreamMode);
        Assert.DoesNotContain(result.VideoQualities, q => q.Id == 127);
    }

    [Fact]
    public void Build_PassesNoticeThrough()
    {
        var result = QualitySelector.Build(Snapshot(), isLoggedIn: true, notice: "高清探测失败");

        Assert.Equal("高清探测失败", result.Notice);
    }

    private static PlayUrlSnapshot Snapshot()
    {
        var snapshot = new PlayUrlSnapshot { DefaultQualityId = 64 };
        snapshot.AcceptedQualities.Add(new QualityLabel { Id = 127, Label = "8K 超高清" });
        snapshot.AcceptedQualities.Add(new QualityLabel { Id = 80, Label = "1080P 高清" });
        snapshot.AcceptedQualities.Add(new QualityLabel { Id = 64, Label = "720P 高清" });
        snapshot.MergedUrls.Add("https://cdn.example/merged.mp4");

        snapshot.DashVideos.Add(new VideoStreamInfo
        {
            QualityId = 80,
            Label = "1080P",
            Url = "https://cdn.example/v80.m4s",
            Bandwidth = 2_000_000,
        });
        snapshot.DashVideos.Add(new VideoStreamInfo
        {
            QualityId = 64,
            Label = "720P",
            Url = "https://cdn.example/v64.m4s",
            Bandwidth = 1_000_000,
        });

        snapshot.DashAudios.Add(new AudioStreamInfo
        {
            Id = 30280,
            Label = "192K 高品质",
            Url = "https://cdn.example/a192.m4s",
            Bandwidth = 192_000,
        });
        snapshot.DashAudios.Add(new AudioStreamInfo
        {
            Id = 30250,
            Label = "杜比全景声",
            Url = "https://cdn.example/dolby.m4s",
            Bandwidth = 448_000,
        });
        snapshot.DashAudios.Add(new AudioStreamInfo
        {
            Id = 30251,
            Label = "Hi-Res 无损",
            Url = "https://cdn.example/flac.m4s",
            Bandwidth = 900_000,
        });

        return snapshot;
    }
}