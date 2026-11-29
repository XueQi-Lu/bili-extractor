using System.Net;
using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;

namespace BiliExtractor.Tests;

public class HttpStreamDownloaderTests
{
    [Fact]
    public async Task NetworkFailure_ReturnsFriendlyMessage()
    {
        var handler = new ThrowingHandler(new HttpRequestException("SSL connection failed"));
        using var http = new HttpClient(handler);
        using var downloader = new HttpStreamDownloader(http, _ => true);
        var directory = NewTempDirectory();

        try
        {
            var exception = await Assert.ThrowsAsync<BiliException>(
                () => downloader.DownloadAsync(
                    new Uri("https://cdn.example/video.mp4"),
                    Path.Combine(directory, "video.mp4"),
                    null));

            Assert.Equal(BiliErrorKind.Network, exception.Kind);
            Assert.Contains("网络或系统代理", exception.Message);
            Assert.False(File.Exists(Path.Combine(directory, "video.mp4")));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static string NewTempDirectory()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "bili-extractor-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        private readonly Exception _exception;

        public ThrowingHandler(Exception exception)
        {
            _exception = exception;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => Task.FromException<HttpResponseMessage>(_exception);
    }
}