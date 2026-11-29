using System.Net;
using BiliExtractor.Core.Services;
using SkiaSharp;

namespace BiliExtractor.Tests;

public class ThumbnailServiceTests
{
    [Fact]
    public async Task CacheMiss_DownloadsAndWritesThumbnail()
    {
        var directory = NewTempDirectory();
        try
        {
            var handler = new BytesHandler(CreatePng(64, 36));
            using var http = new HttpClient(handler);
            using var service = new ThumbnailService(http, directory);

            var path = await service.GetThumbnailAsync("https://i0.hdslb.com/cover.png", 32, 32);

            Assert.True(File.Exists(path));
            Assert.StartsWith(directory, path, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, handler.Calls);

            using var bitmap = SKBitmap.Decode(path);
            Assert.NotNull(bitmap);
            Assert.True(bitmap.Width <= 32);
            Assert.True(bitmap.Height <= 32);
            Assert.Equal(32, bitmap.Width);
            Assert.Equal(18, bitmap.Height);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task CacheHit_DoesNotDownloadAgain()
    {
        var directory = NewTempDirectory();
        try
        {
            var handler = new BytesHandler(CreatePng(64, 36));
            using var http = new HttpClient(handler);
            using var service = new ThumbnailService(http, directory);

            var first = await service.GetThumbnailAsync("https://i0.hdslb.com/cover.png", 40, 40);
            var second = await service.GetThumbnailAsync("https://i0.hdslb.com/cover.png", 40, 40);

            Assert.Equal(first, second);
            Assert.Equal(1, handler.Calls);
            Assert.True(File.Exists(second));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Cache_TrimsToConfiguredFileLimit()
    {
        var directory = NewTempDirectory();
        try
        {
            var handler = new BytesHandler(CreatePng(64, 36));
            using var http = new HttpClient(handler);
            using var service = new ThumbnailService(http, directory, maxCacheFiles: 1);

            var first = await service.GetThumbnailAsync("https://i0.hdslb.com/one.png", 32, 32);
            File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddHours(-1));

            await service.GetThumbnailAsync("https://i0.hdslb.com/two.png", 32, 32);

            var files = Directory.GetFiles(directory, "*.jpg");
            Assert.Single(files);
            Assert.False(File.Exists(first));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task InvalidImage_ThrowsWithoutLeavingCache()
    {
        var directory = NewTempDirectory();
        try
        {
            var handler = new BytesHandler("not-an-image"u8.ToArray());
            using var http = new HttpClient(handler);
            using var service = new ThumbnailService(http, directory);

            await Assert.ThrowsAsync<InvalidDataException>(
                () => service.GetThumbnailAsync("https://i0.hdslb.com/cover.png", 32, 32));

            Assert.Empty(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static byte[] CreatePng(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.OrangeRed);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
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

    private sealed class BytesHandler : HttpMessageHandler
    {
        private readonly byte[] _bytes;

        public BytesHandler(byte[] bytes)
        {
            _bytes = bytes;
        }

        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(_bytes),
            };

            return Task.FromResult(response);
        }
    }
}