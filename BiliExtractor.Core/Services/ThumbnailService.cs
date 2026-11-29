using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace BiliExtractor.Core.Services;

public sealed class ThumbnailService : IThumbnailService, IDisposable
{
    private const int JpegQuality = 82;

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly string _cacheDirectory;

    public ThumbnailService(HttpClient? httpClient = null, string? cacheDirectory = null)
    {
        if (httpClient is null)
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                UseProxy = Networking.BiliConstants.UseSystemProxy,
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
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

        Directory.CreateDirectory(_cacheDirectory);

        var bytes = await _http.GetByteArrayAsync(uri, cancellationToken).ConfigureAwait(false);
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