using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BiliExtractor.Core.Updates;

public sealed class GitHubUpdateClient : IDisposable
{
    private const string GitHubApiBase = "https://api.github.com";
    private const string ShaAssetsName = "SHA256SUMS-native.txt";

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly string _owner;
    private readonly string _repository;
    private readonly object _cacheLock = new();
    private string? _releasesEtag;
    private List<GitHubRelease>? _cachedReleases;

    public GitHubUpdateClient(
        HttpClient? httpClient = null,
        string owner = "XueQi-Lu",
        string repository = "bili-extractor")
    {
        _owner = owner;
        _repository = repository;

        if (httpClient is null)
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectTimeout = TimeSpan.FromSeconds(15),
                UseProxy = BiliExtractor.Core.Networking.BiliConstants.UseSystemProxy,
            };
            _http = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromMinutes(10) };
            _ownsHttpClient = true;
        }
        else
        {
            _http = httpClient;
        }
    }

    public async Task<UpdateRelease?> CheckForUpdateAsync(
        Version currentVersion,
        CancellationToken cancellationToken = default)
    {
        var current = UpdateVersion.Normalize(currentVersion);
        var releases = await LoadReleasesAsync(cancellationToken).ConfigureAwait(false);

        UpdateRelease? latest = null;
        foreach (var release in releases)
        {
            if (release.Draft || release.Prerelease)
            {
                continue;
            }

            if (!UpdateVersion.TryParseFormalTag(release.TagName, out var version)
                || version <= current)
            {
                continue;
            }

            var zipName = $"bili-extractor-native-{version.ToString(3)}-win-x64.zip";
            var zipAsset = release.Assets.FirstOrDefault(asset =>
                string.Equals(asset.Name, zipName, StringComparison.Ordinal));
            var shaAsset = release.Assets.FirstOrDefault(asset =>
                string.Equals(asset.Name, ShaAssetsName, StringComparison.Ordinal));

            if (zipAsset is null || shaAsset is null
                || !IsAllowedAssetUri(zipAsset.DownloadUrl)
                || !IsAllowedAssetUri(shaAsset.DownloadUrl))
            {
                continue;
            }

            var candidate = new UpdateRelease(
                version,
                release.TagName,
                string.IsNullOrWhiteSpace(release.Name) ? release.TagName : release.Name!,
                release.Body ?? string.Empty,
                zipAsset,
                shaAsset);

            if (latest is null || candidate.Version > latest.Version)
            {
                latest = candidate;
            }
        }

        return latest;
    }

    public async Task<DownloadedUpdate> DownloadAsync(
        UpdateRelease release,
        string destinationDirectory,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsAllowedAssetUri(release.Zip.DownloadUrl) || !IsAllowedAssetUri(release.Sha256Sums.DownloadUrl))
        {
            throw new UpdateException("更新包下载地址不受信任。");
        }

        Directory.CreateDirectory(destinationDirectory);

        var zipName = Path.GetFileName(release.Zip.Name);
        var zipPath = Path.Combine(destinationDirectory, zipName);
        var partPath = zipPath + ".part";

        try
        {
            // 先拉取并校验 SHA256SUMS，缺失条目时提前失败，避免白白下载完整更新包。
            var shaText = await DownloadStringAsync(release.Sha256Sums, cancellationToken).ConfigureAwait(false);
            var expectedHash = ParseSha256Sums(shaText, zipName)
                ?? throw new UpdateChecksumException($"SHA256 校验文件没有 {zipName} 的条目。");

            var actualHash = await DownloadFileAndHashAsync(release.Zip, partPath, progress, cancellationToken)
                .ConfigureAwait(false);
            if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new UpdateChecksumException("更新包 SHA256 校验失败，文件可能不完整或已被篡改。");
            }

            File.Move(partPath, zipPath, overwrite: true);
            return new DownloadedUpdate(release, zipPath, actualHash);
        }
        catch
        {
            TryDelete(partPath);
            TryDelete(zipPath);
            throw;
        }
    }

    public static bool IsAllowedAssetUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || uri.Port != 443
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var host = uri.Host;
        return string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    public static string? ParseSha256Sums(string content, string fileName)
    {
        foreach (var line in content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Regex.Match(
                line.Trim(),
                @"^(?<hash>[0-9a-fA-F]{64})\s+\*?(?<name>.+)$",
                RegexOptions.CultureInvariant);
            if (match.Success
                && string.Equals(match.Groups["name"].Value.Trim(), fileName, StringComparison.Ordinal))
            {
                return match.Groups["hash"].Value.ToLowerInvariant();
            }
        }

        return null;
    }

    private async Task<List<GitHubRelease>> LoadReleasesAsync(CancellationToken cancellationToken)
    {
        var uri = new Uri($"{GitHubApiBase}/repos/{_owner}/{_repository}/releases?per_page=50");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("User-Agent", "BiliExtractor-Native");
        request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

        string? cachedEtag;
        List<GitHubRelease>? cachedReleases;
        lock (_cacheLock)
        {
            cachedEtag = _releasesEtag;
            cachedReleases = _cachedReleases;
        }

        if (!string.IsNullOrWhiteSpace(cachedEtag) && cachedReleases is not null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", cachedEtag);
        }

        HttpResponseMessage response;
        try
        {
            response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new UpdateException("无法连接更新服务器，请检查网络后重试。", ex);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotModified && cachedReleases is not null)
            {
                return cachedReleases;
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or (HttpStatusCode)429)
            {
                throw new UpdateException("GitHub 接口请求受限，请稍后再试。");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateException($"检查更新失败：GitHub 返回 {(int)response.StatusCode}。");
            }

            try
            {
                await using var stream = await response.Content
                    .ReadAsStreamAsync(cancellationToken)
                    .ConfigureAwait(false);
                using var document = await JsonDocument
                    .ParseAsync(stream, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                if (document.RootElement.ValueKind != JsonValueKind.Array)
                {
                    throw new UpdateException("更新服务器返回了无法识别的数据。");
                }

                var releases = new List<GitHubRelease>();
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    var tag = item.TryGetProperty("tag_name", out var tagElement)
                        ? tagElement.GetString()
                        : null;
                    if (string.IsNullOrWhiteSpace(tag))
                    {
                        continue;
                    }

                    var assets = new List<UpdateAsset>();
                    if (item.TryGetProperty("assets", out var assetsElement)
                        && assetsElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var asset in assetsElement.EnumerateArray())
                        {
                            var name = asset.TryGetProperty("name", out var nameElement)
                                ? nameElement.GetString()
                                : null;
                            var url = asset.TryGetProperty("browser_download_url", out var urlElement)
                                ? urlElement.GetString()
                                : null;

                            if (string.IsNullOrWhiteSpace(name)
                                || !Uri.TryCreate(url, UriKind.Absolute, out var downloadUrl))
                            {
                                continue;
                            }

                            var size = asset.TryGetProperty("size", out var sizeElement)
                                && sizeElement.TryGetInt64(out var value)
                                ? value
                                : 0;
                            assets.Add(new UpdateAsset(name, downloadUrl, size));
                        }
                    }

                    releases.Add(new GitHubRelease(
                        tag,
                        item.TryGetProperty("name", out var titleElement) ? titleElement.GetString() : null,
                        item.TryGetProperty("body", out var bodyElement) ? bodyElement.GetString() : null,
                        item.TryGetProperty("draft", out var draftElement) && draftElement.GetBoolean(),
                        item.TryGetProperty("prerelease", out var preElement) && preElement.GetBoolean(),
                        assets));
                }

                var etag = response.Headers.ETag?.ToString();
                if (!string.IsNullOrWhiteSpace(etag))
                {
                    lock (_cacheLock)
                    {
                        _releasesEtag = etag;
                        _cachedReleases = releases;
                    }
                }

                return releases;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (JsonException ex)
            {
                throw new UpdateException("更新服务器返回的数据格式不正确。", ex);
            }
        }
    }

    private async Task<string> DownloadFileAndHashAsync(
        UpdateAsset asset,
        string destinationPath,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await SendAssetAsync(
                    asset.DownloadUrl,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UpdateException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new UpdateException("下载更新包失败，请检查网络后重试。", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateException($"下载更新包失败：服务器返回 {(int)response.StatusCode}。");
            }

            var total = response.Content.Headers.ContentLength is > 0
                ? response.Content.Headers.ContentLength
                : asset.Size > 0 ? asset.Size : null;

            await using var source = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            await using var destination = new FileStream(
                destinationPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true);

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            var received = 0L;
            var lastProgressTimestamp = 0L;
            var minProgressTicks = Stopwatch.Frequency / 10;
            while (true)
            {
                var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                hasher.AppendData(buffer, 0, read);
                await destination
                    .WriteAsync(buffer.AsMemory(0, read), cancellationToken)
                    .ConfigureAwait(false);
                received += read;

                if (progress is not null)
                {
                    var now = Stopwatch.GetTimestamp();
                    var isComplete = total is > 0 && received >= total.Value;
                    if (lastProgressTimestamp == 0 || isComplete || now - lastProgressTimestamp >= minProgressTicks)
                    {
                        lastProgressTimestamp = now;
                        var percent = total is > 0
                            ? Math.Clamp(received * 100d / total.Value, 0, 100)
                            : 0;
                        progress.Report(new UpdateDownloadProgress(received, total, percent));
                    }
                }
            }

            if (progress is not null && received > 0)
            {
                var finalPercent = total is > 0
                    ? Math.Clamp(received * 100d / total.Value, 0, 100)
                    : 100;
                progress.Report(new UpdateDownloadProgress(received, total, finalPercent));
            }

            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        }
    }

    private async Task<string> DownloadStringAsync(
        UpdateAsset asset,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAssetAsync(
                    asset.DownloadUrl,
                    HttpCompletionOption.ResponseContentRead,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateException($"下载校验文件失败：服务器返回 {(int)response.StatusCode}。");
            }

            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UpdateException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new UpdateException("下载校验文件失败，请检查网络后重试。", ex);
        }
    }

    private async Task<HttpResponseMessage> SendAssetAsync(
        Uri initialUri,
        HttpCompletionOption completionOption,
        CancellationToken cancellationToken)
    {
        var current = initialUri;

        for (var redirectCount = 0; redirectCount <= 5; redirectCount++)
        {
            if (!IsAllowedAssetUri(current))
            {
                throw new UpdateException("更新下载地址不是受信任的 HTTPS GitHub 地址。");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.TryAddWithoutValidation("User-Agent", "BiliExtractor-Native");
            var response = await _http
                .SendAsync(request, completionOption, cancellationToken)
                .ConfigureAwait(false);

            var finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is not null
                && !string.Equals(finalUri.AbsoluteUri, current.AbsoluteUri, StringComparison.Ordinal)
                && !IsAllowedAssetUri(finalUri))
            {
                response.Dispose();
                throw new UpdateException("更新下载重定向到了不受信任的地址。");
            }

            if (!IsRedirect(response.StatusCode))
            {
                return response;
            }

            using (response)
            {
                var location = response.Headers.Location;
                if (location is null)
                {
                    throw new UpdateException("更新下载返回了缺少地址的重定向。");
                }

                Uri next;
                try
                {
                    next = location.IsAbsoluteUri ? location : new Uri(current, location);
                }
                catch (UriFormatException ex)
                {
                    throw new UpdateException("更新下载重定向地址格式无效。", ex);
                }

                if (!IsAllowedAssetUri(next))
                {
                    throw new UpdateException("更新下载重定向到了不受信任的地址。");
                }

                current = next;
            }
        }

        throw new UpdateException("更新下载重定向次数过多。");
    }

    private static bool IsRedirect(HttpStatusCode statusCode)
        => statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static async Task<string> ComputeSha256Async(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // 临时文件留给系统清理
        }
        catch (UnauthorizedAccessException)
        {
            // 同上
        }
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    private sealed record GitHubRelease(
        string TagName,
        string? Name,
        string? Body,
        bool Draft,
        bool Prerelease,
        IReadOnlyList<UpdateAsset> Assets);
}