using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;
using BiliExtractor.Tests.Support;

namespace BiliExtractor.Tests;

public class BiliApiClientTests
{
    private const string VideoBody =
        """{"code":0,"message":"0","data":{"bvid":"BV1GJ411x7h7","aid":170001,"title":"测试视频","pic":"http://i0.hdslb.com/cover.jpg@100w","duration":125,"owner":{"name":"测试 UP"},"pages":[{"cid":111,"page":1,"part":"P1 开头","duration":60},{"cid":222,"page":2,"part":"P2 结尾","duration":65}]}}""";

    private const string SeasonBody =
        """{"code":0,"message":"success","result":{"season_id":33415,"season_title":"名侦探柯南","cover":"http://i0.hdslb.com/bangumi.png","episodes":[{"id":323085,"cid":184593713,"aid":540491915,"bvid":"BV1wi4y1b7rM","title":"第1话","long_title":"云霄飞车杀人事件","duration":1494000}]}}""";

    private const string DurlBody =
        """{"code":0,"data":{"quality":64,"accept_quality":[127,80,64],"accept_description":["8K 超高清","1080P 高清","720P 高清"],"durl":[{"url":"https://cdn.example/merged.mp4"}]}}""";

    private const string DurlBody720 =
        """{"code":0,"data":{"quality":64,"accept_quality":[64],"accept_description":["720P 高清"],"durl":[{"url":"https://cdn.example/merged.mp4"}]}}""";

    private const string PreviewDurlBody =
        """{"code":0,"data":{"quality":64,"is_preview":1,"accept_quality":[64],"accept_description":["720P 高清"],"durl":[{"url":"https://cdn.example/preview.mp4"}]}}""";

    private const string DashBody =
        """{"code":0,"data":{"dash":{"video":[{"id":80,"baseUrl":"https://cdn.example/v80.m4s","bandwidth":2000000,"codecs":"avc1","width":1920,"height":1080},{"id":64,"baseUrl":"https://cdn.example/v64.m4s","bandwidth":1000000,"codecs":"avc1","width":1280,"height":720}],"audio":[{"id":30280,"baseUrl":"https://cdn.example/a192.m4s","bandwidth":192000,"codecs":"mp4a"}],"dolby":{"audio":{"id":30250,"baseUrl":"https://cdn.example/dolby.m4s","bandwidth":448000}},"flac":{"audio":{"id":30251,"baseUrl":"https://cdn.example/flac.m4s","bandwidth":900000}}}}}""";

    private const string LoggedInNavBody =
        """{"code":0,"message":"0","data":{"isLogin":true,"mid":42,"uname":"测试用户","face":"http://i0.hdslb.com/face.jpg","level_info":{"current_level":5},"vipStatus":1,"wbi_img":{"img_url":"https://i0.hdslb.com/bfs/wbi/7cd084941338484aae1ad9425b84077c.png","sub_url":"https://i0.hdslb.com/bfs/wbi/4932caff0ff746eab6f01bf08b70ac45.png"}}}""";

    [Fact]
    public async Task ResolveVideo_ParsesMetadataAndPages()
    {
        var fake = new FakeBiliTransport().Route("/x/web-interface/wbi/view", VideoBody);
        using var client = new BiliApiClient(fake);

        var metadata = await client.ResolveAsync(new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7" });

        Assert.Equal("BV1GJ411x7h7", metadata.Bvid);
        Assert.Equal(170001, metadata.Aid);
        Assert.Equal("测试视频", metadata.Title);
        Assert.Equal("https://i0.hdslb.com/cover.jpg", metadata.CoverUrl);
        Assert.Equal("测试 UP", metadata.OwnerName);
        Assert.Equal(TimeSpan.FromSeconds(125), metadata.Duration);
        Assert.False(metadata.IsBangumi);
        Assert.Equal(2, metadata.PageCount);
        Assert.Equal("P2 结尾", metadata.Episodes[1].Title);
        Assert.Equal(222, metadata.Episodes[1].Cid);
        Assert.Equal("BV1GJ411x7h7", metadata.Episodes[1].Bvid);
        Assert.Contains(fake.Requests, uri => uri.Query.Contains("w_rid=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ResolveVideo_DeletedVideo_ThrowsNotFound()
    {
        var fake = new FakeBiliTransport().Route("/x/web-interface/wbi/view", """{"code":-404,"message":"啥都木有"}""");
        using var client = new BiliApiClient(fake);

        var exception = await Assert.ThrowsAsync<BiliException>(
            () => client.ResolveAsync(new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7" }));

        Assert.Equal(BiliErrorKind.NotFound, exception.Kind);
        Assert.Equal(-404, exception.ApiCode);
        Assert.Contains("删除", exception.Message);
    }

    [Fact]
    public async Task ResolveVideo_RegionRestricted_ThrowsRegionRestricted()
    {
        var fake = new FakeBiliTransport().Route("/x/web-interface/wbi/view", """{"code":-10403,"message":"地区限制"}""");
        using var client = new BiliApiClient(fake);

        var exception = await Assert.ThrowsAsync<BiliException>(
            () => client.ResolveAsync(new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7" }));

        Assert.Equal(BiliErrorKind.RegionRestricted, exception.Kind);
    }

    [Fact]
    public async Task ResolveSeason_UsesResultPayloadAndEpisodeId()
    {
        var fake = new FakeBiliTransport().Route("/pgc/view/web/season", SeasonBody);
        using var client = new BiliApiClient(fake);

        var metadata = await client.ResolveAsync(new BiliLink { Kind = LinkKind.BangumiEpisode, EpisodeId = 323085 });

        Assert.True(metadata.IsBangumi);
        Assert.Equal("名侦探柯南", metadata.Title);
        Assert.Equal(33415, metadata.SeasonId);
        Assert.Equal("番剧", metadata.OwnerName);
        var episode = Assert.Single(metadata.Episodes);
        Assert.Equal(323085, episode.EpisodeId);
        Assert.Equal("云霄飞车杀人事件", episode.Title);
        Assert.Equal(TimeSpan.FromMilliseconds(1494000), episode.Duration);
    }

    [Fact]
    public async Task ProbePlayback_Guest_FiltersToMergedQualitiesAndStandardAudio()
    {
        using var client = new BiliApiClient(PlaybackTransport());

        var result = await client.ProbePlaybackAsync(
            new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7" },
            new EpisodeItem { Cid = 111 });

        Assert.False(result.IsLoggedIn);
        var quality = Assert.Single(result.VideoQualities);
        Assert.Equal(64, quality.Id);
        Assert.Equal(StreamMode.Durl, quality.StreamMode);
        Assert.Single(result.MergedVideoUrls);
        Assert.Empty(result.DashVideoStreams);
        Assert.Equal(new[] { 30280 }, result.AudioQualities.Select(a => a.Id).ToArray());
        Assert.Null(result.Notice);
    }

    [Fact]
    public async Task ProbePlayback_LoggedIn_AddsDashQualitiesAndVipAudio()
    {
        var fake = new FakeBiliTransport()
            .Route("fnval=4048", DashBody)
            .Route("fnval=1", DurlBody720);
        using var client = new BiliApiClient(fake);
        client.SetCredential(new BiliCredential { SessData = "sess" });

        var result = await client.ProbePlaybackAsync(
            new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7" },
            new EpisodeItem { Cid = 111 });

        Assert.True(result.IsLoggedIn);
        Assert.Equal(new[] { 80, 64 }, result.VideoQualities.Select(q => q.Id).ToArray());
        Assert.Equal(StreamMode.Dash, result.VideoQualities[0].StreamMode);
        Assert.Equal(64, result.DefaultQualityId);
        Assert.Equal(2, result.DashVideoStreams.Count);
        Assert.Equal(new[] { 30251, 30250, 30280 }, result.AudioQualities.Select(a => a.Id).ToArray());
    }

    [Fact]
    public async Task ProbePlayback_DashFailure_ReturnsMergedQualitiesWithNotice()
    {
        var fake = new FakeBiliTransport()
            .Route("fnval=4048", """{"code":-352,"message":"风控"}""")
            .Route("fnval=1", DurlBody);
        using var client = new BiliApiClient(fake);

        var result = await client.ProbePlaybackAsync(
            new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7" },
            new EpisodeItem { Cid = 111 });

        Assert.Single(result.VideoQualities);
        Assert.NotNull(result.Notice);
        Assert.Contains("探测失败", result.Notice);
    }

    [Fact]
    public async Task CreateLoginQr_ReturnsKeyAndUrl()
    {
        var fake = new FakeBiliTransport().Route(
            "qrcode/generate",
            """{"code":0,"data":{"url":"https://account.bilibili.com/h5/account-h5/auth/scan-web?qrcode_key=KEY","qrcode_key":"KEY"}}""");
        using var client = new BiliApiClient(fake);

        var qr = await client.CreateLoginQrAsync();

        Assert.Equal("KEY", qr.QrCodeKey);
        Assert.Contains("qrcode_key=KEY", qr.LoginUrl);
        Assert.True(qr.ExpiresAt > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task PollLogin_Waiting_ReturnsWaiting()
    {
        var fake = new FakeBiliTransport().Route("qrcode/poll", """{"code":0,"data":{"code":86101}}""");
        using var client = new BiliApiClient(fake);

        var result = await client.PollLoginAsync("KEY");

        Assert.Equal(LoginPollStatus.Waiting, result.Status);
    }

    [Fact]
    public async Task PollLogin_Success_ExtractsCredentialAndUser()
    {
        var fake = new FakeBiliTransport().Route(
            "qrcode/poll",
            """{"code":0,"data":{"code":0,"url":"https://passport.biligame.com/crossDomain?SESSDATA=abc%2C123&bili_jct=J&DedeUserID=42&DedeUserID__ckMd5=M"}}""",
            200,
            "SESSDATA=abc%2C123; Path=/; Domain=.bilibili.com",
            "bili_jct=J; Path=/; Domain=.bilibili.com");
        fake.NavBody = LoggedInNavBody;
        using var client = new BiliApiClient(fake);

        var result = await client.PollLoginAsync("KEY");

        Assert.Equal(LoginPollStatus.Succeeded, result.Status);
        Assert.NotNull(result.Credential);
        Assert.Equal("abc%2C123", result.Credential!.SessData);
        Assert.Equal("J", result.Credential.BiliJct);
        Assert.Equal(42, result.Credential.Mid);
        Assert.Equal("测试用户", result.Credential.UserName);
        Assert.NotNull(result.User);
        Assert.Equal("测试用户", result.User!.Name);
        Assert.Equal("https://i0.hdslb.com/face.jpg", result.User.FaceUrl);
        Assert.True(client.IsLoggedIn);
        Assert.Equal("abc%2C123", fake.Cookies["SESSDATA"]);
    }

    [Fact]
    public async Task GetMergedVideoUrlAsync_RequestsRequestedQuality()
    {
        var fake = new FakeBiliTransport().Route(
            "fnval=1",
            """{"code":0,"data":{"quality":80,"accept_quality":[80],"accept_description":["1080P 高清"],"durl":[{"url":"https://cdn.example/1080.mp4"}]}}""");
        using var client = new BiliApiClient(fake);

        var url = await client.GetMergedVideoUrlAsync(
            new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7" },
            new EpisodeItem { Cid = 111 },
            80);

        Assert.Equal("https://cdn.example/1080.mp4", url);
        Assert.Contains(fake.Requests, uri => uri.Query.Contains("qn=80", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetMergedVideoUrlAsync_LowerQuality_ThrowsLoginRequired()
    {
        var fake = new FakeBiliTransport().Route(
            "fnval=1",
            """{"code":0,"data":{"quality":64,"accept_quality":[64],"accept_description":["720P 高清"],"durl":[{"url":"https://cdn.example/720.mp4"}]}}""");
        using var client = new BiliApiClient(fake);

        var exception = await Assert.ThrowsAsync<BiliException>(
            () => client.GetMergedVideoUrlAsync(
                new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7" },
                new EpisodeItem { Cid = 111 },
                80));

        Assert.Equal(BiliErrorKind.LoginRequired, exception.Kind);
        Assert.Contains("720P", exception.Message);
    }

    [Fact]
    public async Task GetCurrentUser_WhenNotLoggedIn_ReturnsNull()
    {
        using var client = new BiliApiClient(new FakeBiliTransport());

        var user = await client.GetCurrentUserAsync();

        Assert.Null(user);
    }

    [Fact]
    public async Task ProbePlayback_PreviewContent_ReportsTrialNotice()
    {
        var fake = new FakeBiliTransport()
            .Route("fnval=4048", DashBody)
            .Route("fnval=1", PreviewDurlBody);
        using var client = new BiliApiClient(fake);

        var result = await client.ProbePlaybackAsync(
            new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7" },
            new EpisodeItem { Cid = 111 });

        Assert.NotNull(result.Notice);
        Assert.Contains("试看", result.Notice);
    }

    [Fact]
    public async Task ProbePlayback_DolbyAudioAsArray_ParsesDolbyTrack()
    {
        const string dashWithArrayDolby =
            """{"code":0,"data":{"dash":{"video":[{"id":80,"baseUrl":"https://cdn.example/v80.m4s","bandwidth":2000000,"codecs":"avc1","width":1920,"height":1080}],"audio":[{"id":30280,"baseUrl":"https://cdn.example/a192.m4s","bandwidth":192000,"codecs":"mp4a"}],"dolby":{"audio":[{"id":30250,"baseUrl":"https://cdn.example/dolby-arr.m4s","bandwidth":448000}]}}}}""";

        var fake = new FakeBiliTransport()
            .Route("fnval=4048", dashWithArrayDolby)
            .Route("fnval=1", DurlBody);
        using var client = new BiliApiClient(fake);
        client.SetCredential(new BiliCredential { SessData = "valid-sess" });

        var result = await client.ProbePlaybackAsync(
            new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7" },
            new EpisodeItem { Cid = 111 });

        Assert.Contains(result.AudioQualities, a => a.Id == 30250);
        Assert.Contains(result.DashAudioStreams, a => a.Id == 30250 && a.Url == "https://cdn.example/dolby-arr.m4s");
    }

    [Fact]
    public async Task EnsureGuestCookies_TransientSpiFailure_RetriesOnSubsequentRequest()
    {
        var spiAttempts = 0;
        var fake = new FakeBiliTransport
        {
            SpiHandler = () =>
            {
                spiAttempts++;
                return spiAttempts == 1
                    ? FakeBiliTransport.Json("{}", statusCode: 500)
                    : FakeBiliTransport.Json("""{"code":0,"data":{"b_3":"recovered-b3","b_4":"recovered-b4"}}""");
            },
        }.Route("/x/web-interface/wbi/view", VideoBody);

        using var client = new BiliApiClient(fake);

        await client.ResolveAsync(new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7" });
        Assert.False(fake.Cookies.ContainsKey("buvid3"));

        await client.ResolveAsync(new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7" });
        Assert.Equal("recovered-b3", fake.Cookies["buvid3"]);
        Assert.Equal("recovered-b4", fake.Cookies["buvid4"]);
        Assert.Equal(2, fake.SpiRequestCount);
    }

    [Fact]
    public async Task ResolveVideo_WithUgcSeason_ParsesCollectionEpisodes()
    {
        const string collectionVideoBody =
            """{"code":0,"message":"0","data":{"bvid":"BV1GJ411x7h7","aid":170001,"title":"合集单集","pic":"http://i0.hdslb.com/c.jpg","duration":60,"owner":{"name":"合集 UP"},"pages":[{"cid":111,"page":1,"part":"P1","duration":60}],"ugc_season":{"title":"完整合集","sections":[{"episodes":[{"aid":170001,"cid":111,"bvid":"BV1GJ411x7h7","title":"第1期","arc":{"duration":60}},{"aid":170002,"cid":222,"bvid":"BV1dw1gzDErU","title":"第2期","arc":{"duration":120}}]}]}}}""";

        var fake = new FakeBiliTransport().Route("/x/web-interface/wbi/view", collectionVideoBody);
        using var client = new BiliApiClient(fake);

        var metadata = await client.ResolveAsync(new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7" });

        Assert.Equal(2, metadata.Episodes.Count);
        Assert.Equal("第1期", metadata.Episodes[0].Title);
        Assert.Equal("BV1GJ411x7h7", metadata.Episodes[0].Bvid);
        Assert.Equal("第2期", metadata.Episodes[1].Title);
        Assert.Equal("BV1dw1gzDErU", metadata.Episodes[1].Bvid);
        Assert.Equal(TimeSpan.FromSeconds(120), metadata.Episodes[1].Duration);
    }

    [Fact]
    public async Task ResolveSeason_WithExtraSections_AppendsExtraEpisodes()
    {
        const string seasonWithSections =
            """{"code":0,"message":"success","result":{"season_id":33415,"season_title":"测试番剧","cover":"http://i0.hdslb.com/b.png","episodes":[{"id":101,"cid":1001,"aid":1,"bvid":"BV1GJ411x7h7","title":"第1话","long_title":"正片一","duration":1400000}],"section":[{"title":"PV","episodes":[{"id":201,"cid":2001,"aid":2,"bvid":"BV1dw1gzDErU","title":"PV1","long_title":"先导预告","duration":90000}]}]}}""";

        var fake = new FakeBiliTransport().Route("/pgc/view/web/season", seasonWithSections);
        using var client = new BiliApiClient(fake);

        var metadata = await client.ResolveAsync(new BiliLink { Kind = LinkKind.BangumiSeason, SeasonId = 33415 });

        Assert.Equal(2, metadata.Episodes.Count);
        Assert.Equal("正片一", metadata.Episodes[0].Title);
        Assert.Equal("[PV] 先导预告", metadata.Episodes[1].Title);
        Assert.Equal(201, metadata.Episodes[1].EpisodeId);
    }

    private static FakeBiliTransport PlaybackTransport()
        => new FakeBiliTransport()
            .Route("fnval=4048", DashBody)
            .Route("fnval=1", DurlBody);
}