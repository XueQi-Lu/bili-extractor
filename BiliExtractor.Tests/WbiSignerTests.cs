using BiliExtractor.Core.Networking;

namespace BiliExtractor.Tests;

public class WbiSignerTests
{
    [Fact]
    public void ComputeMixinKey_MatchesDocumentedVector()
    {
        var key = WbiSigner.ComputeMixinKey(
            "7cd084941338484aae1ad9425b84077c",
            "4932caff0ff746eab6f01bf08b70ac45");

        Assert.Equal("ea1db124af3c7062474693fa704f4ff8", key);
    }

    [Fact]
    public void Sign_MatchesReferenceImplementation()
    {
        var parameters = new Dictionary<string, string>
        {
            ["foo"] = "114",
            ["bar"] = "514",
            ["zab"] = "1919810",
        };

        var query = WbiSigner.Sign(
            parameters,
            "ea1db124af3c7062474693fa704f4ff8",
            DateTimeOffset.FromUnixTimeSeconds(1702204169));

        Assert.Equal(
            "bar=514&foo=114&wts=1702204169&zab=1919810&w_rid=8f6f2b5b3d485fe1886cec6a0be8c5d4",
            query);
    }

    [Fact]
    public void Sign_SortsKeysAndAppendsWtsBeforeSignature()
    {
        var parameters = new Dictionary<string, string>
        {
            ["b"] = "2",
            ["a"] = "1",
        };

        var query = WbiSigner.Sign(parameters, "mixin", DateTimeOffset.FromUnixTimeSeconds(100));

        Assert.StartsWith("a=1&b=2&wts=100&w_rid=", query);
    }

    [Fact]
    public void Sign_RemovesFilteredCharactersFromValues()
    {
        var parameters = new Dictionary<string, string>
        {
            ["v"] = "a!b'c(d)e*f",
        };

        var query = WbiSigner.Sign(parameters, "mixin", DateTimeOffset.FromUnixTimeSeconds(100));

        Assert.Contains("v=abcdef&", query);
    }

    [Fact]
    public void Sign_PercentEncodesChinese()
    {
        var parameters = new Dictionary<string, string>
        {
            ["keyword"] = "测试",
        };

        var query = WbiSigner.Sign(parameters, "mixin", DateTimeOffset.FromUnixTimeSeconds(100));

        Assert.Contains("keyword=%E6%B5%8B%E8%AF%95&", query);
    }

    [Fact]
    public void ComputeMixinKey_RejectsEmptyKeys()
    {
        Assert.Throws<ArgumentException>(() => WbiSigner.ComputeMixinKey("", "sub"));
    }
}