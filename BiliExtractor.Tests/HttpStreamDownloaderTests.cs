using System.Net;
using System.Net.Http.Headers;
using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;

namespace BiliExtractor.Tests;

public class HttpStreamDownloaderTests
{
    [Fact]
    public async Task NetworkFailure_ReturnsFriendlyMessage()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("SSL connection failed"));
        using var downloader = new HttpStreamDownloader(handler, _ => true);
        var directory = NewTempDirectory();

        try
        {
            var exception = await Assert.ThrowsAsync<BiliException>(
                () => Download(downloader, "https://cdn.example/video.mp4", directory));

            Assert.Equal(BiliErrorKind.Network, exception.Kind);
            Assert.Contains("网络或系统代理", exception.Message);
            AssertNoFiles(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ReadFailureAfterPartialData_CleansTempAndKeepsExistingTarget()
    {
        var handler = new StubHandler(_ => Ok(new StreamContent(new FaultingStream())));
        using var downloader = new HttpStreamDownloader(handler, _ => true);
        var directory = NewTempDirectory();
        var target = Path.Combine(directory, "video.mp4");

        try
        {
            await File.WriteAllTextAsync(target, "old");

            var exception = await Assert.ThrowsAsync<BiliException>(
                () => Download(downloader, "https://cdn.example/video.mp4", directory));

            Assert.Equal(BiliErrorKind.Network, exception.Kind);
            Assert.Contains("网络中断", exception.Message);
            Assert.Equal("old", await File.ReadAllTextAsync(target));
            AssertNoTemporaryFiles(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task UserCancellation_StaysCancellationAndCleansTemp()
    {
        var handler = new StubHandler(_ => Ok(new StreamContent(new EndlessStream())));
        using var downloader = new HttpStreamDownloader(handler, _ => true);
        var directory = NewTempDirectory();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        try
        {
            var target = Path.Combine(directory, "video.mp4");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => downloader.DownloadAsync(
                    new Uri("https://cdn.example/video.mp4"),
                    target,
                    null,
                    cts.Token));

            Assert.False(File.Exists(target));
            AssertNoTemporaryFiles(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Timeout_ReturnsNetworkErrorAndCleansTemp()
    {
        var handler = new StubHandler(_ => Ok(new StreamContent(new EndlessStream())));
        using var downloader = new HttpStreamDownloader(handler, _ => true, TimeSpan.FromMilliseconds(100));
        var directory = NewTempDirectory();

        try
        {
            var exception = await Assert.ThrowsAsync<BiliException>(
                () => Download(downloader, "https://cdn.example/video.mp4", directory));

            Assert.Equal(BiliErrorKind.Network, exception.Kind);
            Assert.Contains("下载超时", exception.Message);
            AssertNoFiles(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LocalStorageFailure_IsNotReportedAsNetwork()
    {
        var handler = new StubHandler(_ => Ok(new StringContent("hello")));
        using var downloader = new HttpStreamDownloader(handler, _ => true);
        var directory = NewTempDirectory();
        var blocker = Path.Combine(directory, "blocker");

        try
        {
            await File.WriteAllTextAsync(blocker, "file");
            var target = Path.Combine(blocker, "video.mp4");

            var exception = await Assert.ThrowsAsync<BiliException>(
                () => downloader.DownloadAsync(new Uri("https://cdn.example/video.mp4"), target, null));

            Assert.Equal(BiliErrorKind.Storage, exception.Kind);
            Assert.NotEqual(BiliErrorKind.Network, exception.Kind);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Success_WritesTempThenAtomicallyReplacesTarget()
    {
        var handler = new StubHandler(_ => Ok(new StringContent("hello")));
        using var downloader = new HttpStreamDownloader(handler, _ => true);
        var directory = NewTempDirectory();
        var target = Path.Combine(directory, "video.mp4");

        try
        {
            await File.WriteAllTextAsync(target, "old");

            await Download(downloader, "https://cdn.example/video.mp4", directory);

            Assert.Equal("hello", await File.ReadAllTextAsync(target));
            AssertNoTemporaryFiles(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task IncompleteContentLength_IsRejected()
    {
        var handler = new StubHandler(_ =>
        {
            var content = new StreamContent(new StringReaderStream("abc"))
            {
                Headers = { ContentLength = 10 },
            };
            content.Headers.ContentLength = 10;
            return Ok(content);
        });
        using var downloader = new HttpStreamDownloader(handler, _ => true);
        var directory = NewTempDirectory();

        try
        {
            var exception = await Assert.ThrowsAsync<BiliException>(
                () => Download(downloader, "https://cdn.example/video.mp4", directory));

            Assert.Equal(BiliErrorKind.Network, exception.Kind);
            Assert.Contains("下载不完整", exception.Message);
            AssertNoFiles(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Redirect_ToAllowedCdn_IsFollowed()
    {
        var handler = new StubHandler(request =>
        {
            if (request.RequestUri!.Host.Equals("www.bilibili.com", StringComparison.OrdinalIgnoreCase))
            {
                return Redirect("https://upos-sz-estgoss.bilivideo.com/file.mp4");
            }

            Assert.True(request.Headers.TryGetValues("Referer", out var referers));
            Assert.Equal("https://www.bilibili.com/", Assert.Single(referers));
            Assert.True(request.Headers.TryGetValues("User-Agent", out _));
            return Ok(new StringContent("cdn-data"));
        });

        using var downloader = new HttpStreamDownloader(handler);
        var directory = NewTempDirectory();

        try
        {
            await Download(downloader, "https://www.bilibili.com/file.mp4", directory, "video.mp4");

            Assert.Equal("cdn-data", await File.ReadAllTextAsync(Path.Combine(directory, "video.mp4")));
            Assert.Equal(2, handler.Requests.Count);
            Assert.Equal("upos-sz-estgoss.bilivideo.com", handler.Requests[^1].Host);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Redirect_ToForbiddenHost_IsRejected()
    {
        var handler = new StubHandler(_ => Redirect("https://evil.example/file.mp4"));
        using var downloader = new HttpStreamDownloader(handler);
        var directory = NewTempDirectory();

        try
        {
            var exception = await Assert.ThrowsAsync<BiliException>(
                () => Download(downloader, "https://www.bilibili.com/file.mp4", directory));

            Assert.Equal(BiliErrorKind.UnsafeRedirect, exception.Kind);
            Assert.Single(handler.Requests);
            AssertNoFiles(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Redirect_HttpsToHttpDowngrade_IsRejected()
    {
        var handler = new StubHandler(_ => Redirect("http://upos-sz-estgoss.bilivideo.com/file.mp4"));
        using var downloader = new HttpStreamDownloader(handler);
        var directory = NewTempDirectory();

        try
        {
            var exception = await Assert.ThrowsAsync<BiliException>(
                () => Download(downloader, "https://www.bilibili.com/file.mp4", directory));

            Assert.Equal(BiliErrorKind.UnsafeRedirect, exception.Kind);
            Assert.Single(handler.Requests);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Redirect_Loop_IsRejectedAfterLimit()
    {
        var handler = new StubHandler(_ => Redirect("https://www.bilibili.com/loop"));
        using var downloader = new HttpStreamDownloader(handler);
        var directory = NewTempDirectory();

        try
        {
            var exception = await Assert.ThrowsAsync<BiliException>(
                () => Download(downloader, "https://www.bilibili.com/loop", directory));

            Assert.Equal(BiliErrorKind.UnsafeRedirect, exception.Kind);
            Assert.Contains("重定向次数过多", exception.Message);
            Assert.Empty(Directory.GetFileSystemEntries(directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("https://www.bilibili.com:80/file.mp4")]
    [InlineData("http://www.bilibili.com:443/file.mp4")]
    public async Task Initial_UnsupportedSchemePort_IsRejectedWithoutRequest(string url)
    {
        var handler = new StubHandler(_ => Ok(new StringContent("unexpected")));
        using var downloader = new HttpStreamDownloader(handler);
        var directory = NewTempDirectory();

        try
        {
            var exception = await Assert.ThrowsAsync<BiliException>(
                () => Download(downloader, url, directory));

            Assert.Equal(BiliErrorKind.UnsafeRedirect, exception.Kind);
            Assert.Empty(handler.Requests);
            AssertNoFiles(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("https://upos-sz-estgoss.bilivideo.com:80/file.mp4")]
    [InlineData("http://upos-sz-estgoss.bilivideo.com:443/file.mp4")]
    public async Task Redirect_UnsupportedSchemePort_IsRejectedBeforeNextRequest(string location)
    {
        var handler = new StubHandler(_ => Redirect(location));
        using var downloader = new HttpStreamDownloader(handler);
        var directory = NewTempDirectory();

        try
        {
            var exception = await Assert.ThrowsAsync<BiliException>(
                () => Download(downloader, "https://www.bilibili.com/file.mp4", directory));

            Assert.Equal(BiliErrorKind.UnsafeRedirect, exception.Kind);
            Assert.Single(handler.Requests);
            AssertNoFiles(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task PublicHostRestriction_CannotWidenDefaultWhitelist()
    {
        using var downloader = new HttpStreamDownloader(_ => true);
        var directory = NewTempDirectory();

        try
        {
            var exception = await Assert.ThrowsAsync<BiliException>(
                () => Download(downloader, "https://example.com/video.mp4", directory));

            Assert.Equal(BiliErrorKind.UnsafeRedirect, exception.Kind);
            AssertNoFiles(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task PublicHostRestriction_CanFurtherRestrictDefaultWhitelist()
    {
        using var downloader = new HttpStreamDownloader(_ => false);
        var directory = NewTempDirectory();

        try
        {
            var exception = await Assert.ThrowsAsync<BiliException>(
                () => Download(downloader, "https://www.bilibili.com/video.mp4", directory));

            Assert.Equal(BiliErrorKind.UnsafeRedirect, exception.Kind);
            AssertNoFiles(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Resume_SendsRangeHeaderAndAppendsRemainingBytes()
    {
        RangeHeaderValue? observedRange = null;
        var handler = new StubHandler(request =>
        {
            observedRange = request.Headers.Range;
            var content = new StringContent(" world");
            content.Headers.ContentRange = new ContentRangeHeaderValue(5, 10, 11);
            return new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = content,
            };
        });
        using var downloader = new HttpStreamDownloader(handler, _ => true);
        var directory = NewTempDirectory();
        var part = Path.Combine(directory, "video.mp4.part");

        try
        {
            await File.WriteAllTextAsync(part, "hello");

            await downloader.DownloadAsync(
                new Uri("https://cdn.example/video.mp4"),
                part,
                null,
                resume: true);

            Assert.NotNull(observedRange);
            Assert.Equal(5, Assert.Single(observedRange!.Ranges).From);
            Assert.Equal("hello world", await File.ReadAllTextAsync(part));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Resume_Range416MatchingExistingLength_CompletesWithoutRedownload()
    {
        var handler = new StubHandler(_ =>
        {
            var content = new ByteArrayContent(Array.Empty<byte>());
            content.Headers.ContentRange = new ContentRangeHeaderValue(5);
            return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                Content = content,
            };
        });
        using var downloader = new HttpStreamDownloader(handler, _ => true);
        var directory = NewTempDirectory();
        var part = Path.Combine(directory, "video.mp4.part");

        try
        {
            await File.WriteAllTextAsync(part, "hello");

            await downloader.DownloadAsync(
                new Uri("https://cdn.example/video.mp4"),
                part,
                null,
                resume: true);

            Assert.Single(handler.Requests);
            Assert.Equal("hello", await File.ReadAllTextAsync(part));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Resume_ServerIgnoresRangeWith200_OverwritesCleanly()
    {
        var handler = new StubHandler(_ => Ok(new StringContent("fresh-data")));
        using var downloader = new HttpStreamDownloader(handler, _ => true);
        var directory = NewTempDirectory();
        var part = Path.Combine(directory, "video.mp4.part");

        try
        {
            await File.WriteAllTextAsync(part, "stale-prefix");

            await downloader.DownloadAsync(
                new Uri("https://cdn.example/video.mp4"),
                part,
                null,
                resume: true);

            Assert.Equal("fresh-data", await File.ReadAllTextAsync(part));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task IdleTimeout_ResetsOnActiveChunks()
    {
        var handler = new StubHandler(_ => Ok(new StreamContent(new PacedChunkStream(chunks: 4, delayMs: 60))));
        using var downloader = new HttpStreamDownloader(handler, _ => true, TimeSpan.FromMilliseconds(180));
        var directory = NewTempDirectory();
        var target = Path.Combine(directory, "video.mp4");

        try
        {
            await downloader.DownloadAsync(new Uri("https://cdn.example/video.mp4"), target, null);

            Assert.Equal("aaaa", await File.ReadAllTextAsync(target));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static Task Download(
        HttpStreamDownloader downloader,
        string url,
        string directory,
        string fileName = "video.mp4")
    {
        return downloader.DownloadAsync(new Uri(url), Path.Combine(directory, fileName), null);
    }

    private static HttpResponseMessage Ok(HttpContent content)
        => new(HttpStatusCode.OK) { Content = content };

    private static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location);
        return response;
    }

    private static void AssertNoFiles(string directory)
        => Assert.False(Directory.Exists(directory) && Directory.EnumerateFiles(directory).Any());

    private static void AssertNoTemporaryFiles(string directory)
    {
        var temporaryFiles = Directory.GetFiles(directory, "*.tmp");
        Assert.Empty(temporaryFiles);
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

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(_responder(request));
        }
    }

    private sealed class FaultingStream : Stream
    {
        private int _reads;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
            => throw new IOException("connection reset");

        public override async Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            await Task.Yield();
            if (_reads++ == 0)
            {
                buffer[offset] = 42;
                return 1;
            }

            throw new IOException("connection reset");
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken)
            => new(ReadAsync(buffer.ToArray(), 0, buffer.Length, cancellationToken));

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class EndlessStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
            => throw new NotSupportedException();

        public override async Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken)
            => new(ReadAsync(buffer.ToArray(), 0, buffer.Length, cancellationToken));

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StringReaderStream : Stream
    {
        private readonly byte[] _data;
        private int _position;

        public StringReaderStream(string value)
        {
            _data = System.Text.Encoding.UTF8.GetBytes(value);
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _data.Length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = _data.Length - _position;
            var length = Math.Min(remaining, count);
            if (length <= 0)
            {
                return 0;
            }

            Array.Copy(_data, _position, buffer, offset, length);
            _position += length;
            return length;
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class PacedChunkStream : Stream
    {
        private readonly int _chunks;
        private readonly int _delayMs;
        private int _sent;

        public PacedChunkStream(int chunks, int delayMs)
        {
            _chunks = chunks;
            _delayMs = delayMs;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _chunks;

        public override long Position
        {
            get => _sent;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent >= _chunks)
            {
                return 0;
            }

            await Task.Delay(_delayMs, cancellationToken);
            buffer.Span[0] = (byte)'a';
            _sent++;
            return 1;
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}