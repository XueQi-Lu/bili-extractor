using System.Net;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;

namespace BiliExtractor.Tests;

public class B23ShortLinkResolverTests
{
    [Fact]
    public async Task Resolve_FollowsB23AndBilibiliRedirects()
    {
        var handler = new StubHandler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == "https://b23.tv/AbCd12")
            {
                return Redirect("https://b23.tv/NextHop");
            }

            if (url.Equals("https://b23.tv/NextHop", StringComparison.OrdinalIgnoreCase))
            {
                return Redirect("https://www.bilibili.com/video/BV1GJ411x7h7");
            }

            throw new InvalidOperationException("Unexpected request: " + url);
        });

        using var resolver = new B23ShortLinkResolver(new HttpClient(handler));
        var target = await resolver.ResolveAsync("AbCd12");

        Assert.Equal("https://www.bilibili.com/video/BV1GJ411x7h7", target.AbsoluteUri);
    }

    [Fact]
    public async Task Resolve_ForeignHostRedirect_IsRejected()
    {
        var handler = new StubHandler(_ => Redirect("https://evil.example/phish"));

        using var resolver = new B23ShortLinkResolver(new HttpClient(handler));

        var exception = await Assert.ThrowsAsync<BiliException>(() => resolver.ResolveAsync("AbCd12"));
        Assert.Equal(BiliErrorKind.UnsafeRedirect, exception.Kind);
    }

    [Fact]
    public async Task Resolve_NonHttpRedirect_IsRejected()
    {
        var handler = new StubHandler(_ => Redirect("ftp://b23.tv/file"));

        using var resolver = new B23ShortLinkResolver(new HttpClient(handler));

        var exception = await Assert.ThrowsAsync<BiliException>(() => resolver.ResolveAsync("AbCd12"));
        Assert.Equal(BiliErrorKind.UnsafeRedirect, exception.Kind);
    }

    [Fact]
    public async Task Resolve_NoLocation_ThrowsShortLinkFailed()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));

        using var resolver = new B23ShortLinkResolver(new HttpClient(handler));

        var exception = await Assert.ThrowsAsync<BiliException>(() => resolver.ResolveAsync("AbCd12"));
        Assert.Equal(BiliErrorKind.ShortLinkFailed, exception.Kind);
    }

    [Fact]
    public async Task Resolve_TooManyRedirects_Throws()
    {
        var handler = new StubHandler(_ => Redirect("https://b23.tv/AbCd12"));

        using var resolver = new B23ShortLinkResolver(new HttpClient(handler));

        var exception = await Assert.ThrowsAsync<BiliException>(() => resolver.ResolveAsync("AbCd12"));
        Assert.Equal(BiliErrorKind.ShortLinkFailed, exception.Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad-code!")]
    public async Task Resolve_InvalidCode_Throws(string code)
    {
        using var resolver = new B23ShortLinkResolver(new HttpClient(new StubHandler(_ =>
            throw new InvalidOperationException("不应发起请求"))));

        var exception = await Assert.ThrowsAsync<BiliException>(() => resolver.ResolveAsync(code));
        Assert.Equal(BiliErrorKind.ShortLinkFailed, exception.Kind);
    }

    private static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location);
        return response;
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => Task.FromResult(_responder(request));
    }
}