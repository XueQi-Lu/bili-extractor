using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;

namespace BiliExtractor.Tests;

public class LinkParserTests
{
    private readonly LinkParser _parser = new();

    [Fact]
    public void Parse_BareBv_ReturnsVideo()
    {
        var link = _parser.Parse("BV1GJ411x7h7");

        Assert.Equal(LinkKind.Video, link.Kind);
        Assert.Equal("BV1GJ411x7h7", link.Bvid);
        Assert.Equal(1, link.Page);
    }

    [Theory]
    [InlineData("av170001", 170001L)]
    [InlineData("170001", 170001L)]
    public void Parse_BareAvOrAid_ReturnsVideo(string input, long expectedAid)
    {
        var link = _parser.Parse(input);

        Assert.Equal(LinkKind.Video, link.Kind);
        Assert.Equal(expectedAid, link.Aid);
    }

    [Fact]
    public void Parse_FullUrlWithPage_ExtractsBvidAndPage()
    {
        var link = _parser.Parse("https://www.bilibili.com/video/BV1GJ411x7h7/?p=3");

        Assert.Equal(LinkKind.Video, link.Kind);
        Assert.Equal("BV1GJ411x7h7", link.Bvid);
        Assert.Equal(3, link.Page);
    }

    [Fact]
    public void Parse_MobileUrl_IsSupported()
    {
        var link = _parser.Parse("https://m.bilibili.com/video/av170001");

        Assert.Equal(LinkKind.Video, link.Kind);
        Assert.Equal(170001L, link.Aid);
    }

    [Fact]
    public void Parse_ShareText_ExtractsUrl()
    {
        var link = _parser.Parse("【标题】 https://www.bilibili.com/video/BV1GJ411x7h7?p=2 提取码 abcd");

        Assert.Equal(LinkKind.Video, link.Kind);
        Assert.Equal("BV1GJ411x7h7", link.Bvid);
        Assert.Equal(2, link.Page);
    }

    [Fact]
    public void Parse_SchemeLessUrl_IsSupported()
    {
        var link = _parser.Parse("www.bilibili.com/video/BV1GJ411x7h7");

        Assert.Equal(LinkKind.Video, link.Kind);
        Assert.Equal("BV1GJ411x7h7", link.Bvid);
    }

    [Theory]
    [InlineData("https://b23.tv/AbCd12")]
    [InlineData("b23.tv/AbCd12")]
    public void Parse_B23ShortLink_ReturnsShortCode(string input)
    {
        var link = _parser.Parse(input);

        Assert.Equal(LinkKind.ShortLink, link.Kind);
        Assert.Equal("AbCd12", link.ShortCode);
    }

    [Fact]
    public void Parse_ShortLinkWithPage_KeepsPage()
    {
        var link = _parser.Parse("b23.tv/AbCd12?p=4");

        Assert.Equal(LinkKind.ShortLink, link.Kind);
        Assert.Equal(4, link.Page);
    }

    [Fact]
    public void Parse_BangumiEpisodeUrl_ReturnsEpisodeId()
    {
        var link = _parser.Parse("https://www.bilibili.com/bangumi/play/ep323085");

        Assert.Equal(LinkKind.BangumiEpisode, link.Kind);
        Assert.Equal(323085L, link.EpisodeId);
    }

    [Fact]
    public void Parse_BangumiSeasonUrl_ReturnsSeasonId()
    {
        var link = _parser.Parse("https://www.bilibili.com/bangumi/play/ss33415");

        Assert.Equal(LinkKind.BangumiSeason, link.Kind);
        Assert.Equal(33415L, link.SeasonId);
    }

    [Fact]
    public void Parse_BareEpText_ReturnsEpisode()
    {
        var link = _parser.Parse("ep323085");

        Assert.Equal(LinkKind.BangumiEpisode, link.Kind);
        Assert.Equal(323085L, link.EpisodeId);
    }

    [Fact]
    public void Parse_QueryBvid_IsSupported()
    {
        var link = _parser.Parse("https://www.bilibili.com/list/watchlater?bvid=BV1GJ411x7h7");

        Assert.Equal(LinkKind.Video, link.Kind);
        Assert.Equal("BV1GJ411x7h7", link.Bvid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://example.com/video/BV1GJ411x7h7")]
    [InlineData("https://user@www.bilibili.com/video/BV1GJ411x7h7")]
    [InlineData("https://www.bilibili.com:8443/video/BV1GJ411x7h7")]
    [InlineData("随便一段没有编号的文字")]
    public void Parse_InvalidInput_ThrowsInvalidLink(string input)
    {
        var exception = Assert.Throws<BiliException>(() => _parser.Parse(input));

        Assert.Equal(BiliErrorKind.InvalidLink, exception.Kind);
    }

    [Fact]
    public async Task ParseAsync_ResolvesShortLink()
    {
        var resolver = new StubShortLinkResolver(new Uri("https://www.bilibili.com/video/BV1GJ411x7h7?p=5"));

        var link = await _parser.ParseAsync("https://b23.tv/AbCd12", resolver);

        Assert.Equal(LinkKind.Video, link.Kind);
        Assert.Equal("BV1GJ411x7h7", link.Bvid);
        Assert.Equal(5, link.Page);
    }

    [Fact]
    public async Task ParseAsync_ShortLinkPageOverridesWhenTargetHasNone()
    {
        var resolver = new StubShortLinkResolver(new Uri("https://www.bilibili.com/video/BV1GJ411x7h7"));

        var link = await _parser.ParseAsync("b23.tv/AbCd12?p=2", resolver);

        Assert.Equal(2, link.Page);
    }

    [Fact]
    public async Task ParseAsync_ShortLinkResolvingToForeignHost_IsRejected()
    {
        var resolver = new StubShortLinkResolver(new Uri("https://evil.example/video/BV1GJ411x7h7"));

        var exception = await Assert.ThrowsAsync<BiliException>(
            () => _parser.ParseAsync("b23.tv/AbCd12", resolver));

        Assert.Equal(BiliErrorKind.InvalidLink, exception.Kind);
    }

    [Fact]
    public async Task ParseAsync_ShortLinkWithoutResolver_Throws()
    {
        var exception = await Assert.ThrowsAsync<BiliException>(
            () => _parser.ParseAsync("b23.tv/AbCd12", null));

        Assert.Equal(BiliErrorKind.ShortLinkFailed, exception.Kind);
    }

    [Fact]
    public void Parse_DirectB23KnownIdsAndMobileHost_AvoidsShortLinkResolution()
    {
        var b23Bv = _parser.Parse("https://b23.tv/BV1GJ411x7h7?p=3");
        Assert.Equal(LinkKind.Video, b23Bv.Kind);
        Assert.Equal("BV1GJ411x7h7", b23Bv.Bvid);
        Assert.Equal(3, b23Bv.Page);

        var b23Ep = _parser.Parse("b23.tv/ep123456");
        Assert.Equal(LinkKind.BangumiEpisode, b23Ep.Kind);
        Assert.Equal(123456, b23Ep.EpisodeId);

        var mobile = _parser.Parse("m.bilibili.com/video/BV1GJ411x7h7");
        Assert.Equal(LinkKind.Video, mobile.Kind);
        Assert.Equal("BV1GJ411x7h7", mobile.Bvid);
    }

    private sealed class StubShortLinkResolver : IShortLinkResolver
    {
        private readonly Uri _target;

        public StubShortLinkResolver(Uri target)
        {
            _target = target;
        }

        public Task<Uri> ResolveAsync(string code, CancellationToken cancellationToken = default)
            => Task.FromResult(_target);
    }
}