using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace BiliExtractor.Core.Services;

public sealed class ThumbnailService : IThumbnailService, IDisposable
{
    private const int JpegQuality = 82;
    private const int MaxThumbnailBytes = 15 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly string _cacheDirectory;
    private readonly int _maxCacheFiles;
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _inFlight = new(StringComparer.OrdinalIgnoreCase);

    public ThumbnailService(HttpClient? httpClient = null, string? cacheDirectory = null, int maxCacheFiles = 256)
    {
        if (maxCacheFiles <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCacheFiles), "缩略图缓存数量必须大于 0。");
        }

        _maxCacheFiles = maxCacheFiles;

        if (httpClient is null)
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectTimeout = TimeSpan.FromSeconds(15),
                UseProxy = Networking.BiliConstants.UseSystemProxy,
            };
            _http = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(20) };
            _ownsHttpClient = true;
        }
        else
        {
            _http = httpClient;
        }

        _cacheDirectory = cacheDirectory ?? DefaultCacheDirectory();
    }

    public string CacheDirectory => _cacheDirectory;

    public async Task<string> GetThumbnailAsync(
        string url,
        int targetWidth,
        int targetHeight,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new ArgumentException("缩略图地址无效。", nameof(url));
        }

        if (targetWidth <= 0 || targetHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetWidth), "缩略图尺寸必须大于 0。");
        }

        var cachePath = BuildCachePath(url, targetWidth, targetHeight);
        if (File.Exists(cachePath) && new FileInfo(cachePath).Length > 0)
        {
            return cachePath;
        }

        // 相同封面与尺寸的并发请求复用同一个在途下载与解码任务。
        var lazy = _inFlight.GetOrAdd(
            cachePath,
            _ => new Lazy<Task<string>>(
                () => FetchAndCacheAsync(uri, cachePath, targetWidth, targetHeight),
                LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            return await lazy.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (lazy.IsValueCreated && lazy.Value.IsCompleted)
            {
                _inFlight.TryRemove(new KeyValuePair<string, Lazy<Task<string>>>(cachePath, lazy));
            }
        }
    }

    private async Task<string> FetchAndCacheAsync(
        Uri uri,
        string cachePath,
        int targetWidth,
        int targetHeight)
    {
        if (File.Exists(cachePath) && new FileInfo(cachePath).Length > 0)
        {
            return cachePath;
        }

        Directory.CreateDirectory(_cacheDirectory);

        var bytes = await DownloadImageBytesAsync(uri).ConfigureAwait(false);
        using var thumbnail = CreateThumbnail(bytes, targetWidth, targetHeight);

        var temporaryPath = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                useAsync: true))
            {
                thumbnail.SaveTo(file);
            }

            File.Move(temporaryPath, cachePath, overwrite: true);
            TrimDiskCache();
            return cachePath;
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (IOException)
                {
                    // 临时文件由系统稍后回收
                }
            }
        }
    }

    private async Task<byte[]> DownloadImageBytesAsync(Uri uri)
    {
        using var response = await _http
            .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is > MaxThumbnailBytes)
        {
            throw new InvalidDataException("封面图片体积超过限制。");
        }

        await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        while (true)
        {
            var read = await stream.ReadAsync(chunk).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > MaxThumbnailBytes)
            {
                throw new InvalidDataException("封面图片体积超过限制。");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static SKData CreateThumbnail(byte[] source, int targetWidth, int targetHeight)
    {
        using var stream = new MemoryStream(source);
        using var codec = SKCodec.Create(stream);
        if (codec is null)
        {
            throw new InvalidDataException("封面不是受支持的图片格式。");
        }

        var info = codec.Info;
        var scale = Math.Min(
            1d,
            Math.Min((double)targetWidth / info.Width, (double)targetHeight / info.Height));
        var width = Math.Max(1, (int)Math.Round(info.Width * scale));
        var height = Math.Max(1, (int)Math.Round(info.Height * scale));

        var targetInfo = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(targetInfo);
        var result = codec.GetPixels(targetInfo, bitmap.GetPixels());

        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            using var full = SKBitmap.Decode(source)
                ?? throw new InvalidDataException("封面解码失败。");
            using var fallback = new SKBitmap(width, height);
            using var canvas = new SKCanvas(fallback);
            canvas.DrawBitmap(full, new SKRect(0, 0, width, height));
            canvas.Flush();
            using var fallbackImage = SKImage.FromBitmap(fallback);
            return fallbackImage.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
        }

        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
    }

    private string BuildCachePath(string url, int targetWidth, int targetHeight)
    {
        var key = $"{url}|{targetWidth}x{targetHeight}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        return Path.Combine(_cacheDirectory, hash + ".jpg");
    }

    private void TrimDiskCache()
    {
        try
        {
            var stale = new DirectoryInfo(_cacheDirectory)
                .EnumerateFiles("*.jpg")
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .Skip(_maxCacheFiles)
                .ToArray();

            foreach (var file in stale)
            {
                try
                {
                    file.Delete();
                }
                catch (IOException)
                {
                    // 由下一次写入继续清理
                }
                catch (UnauthorizedAccessException)
                {
                    // 同上
                }
            }
        }
        catch (IOException)
        {
            // 缓存目录暂时不可用时不影响下载
        }
        catch (UnauthorizedAccessException)
        {
            // 同上
        }
    }

    public static string DefaultCacheDirectory()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local",
                "share");
        }

        return Path.Combine(root, "bili-extractor", "thumbnails");
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }
}