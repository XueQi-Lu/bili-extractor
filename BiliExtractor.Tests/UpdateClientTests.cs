using System.Net;
using System.Security.Cryptography;
using System.Text;
using BiliExtractor.Core.Updates;
using BiliExtractor.Desktop.Models;
using BiliExtractor.Desktop.Services;
using BiliExtractor.Desktop.ViewModels;
using BiliExtractor.Tests.Support;

namespace BiliExtractor.Tests;

public class UpdateClientTests
{
    private const string ZipName = "bili-extractor-native-1.1.0-win-x64.zip";
    private const string ShaName = "SHA256SUMS-native.txt";

    [Fact]
    public async Task CheckForUpdate_IgnoresDraftAndPrereleaseAndPicksLatestFormal()
    {
        var json = """
        [
          {
            "tag_name": "native-v1.2.0-rc.1", "draft": false, "prerelease": true,
            "assets": [
              { "name": "bili-extractor-native-1.2.0-rc.1-win-x64.zip", "browser_download_url": "https://github.com/XueQi-Lu/bili-extractor/releases/download/native-v1.2.0-rc.1/rc.zip", "size": 1 },
              { "name": "SHA256SUMS-native.txt", "browser_download_url": "https://github.com/XueQi-Lu/bili-extractor/releases/download/native-v1.2.0-rc.1/rc.sha", "size": 1 }
            ]
          },
          {
            "tag_name": "native-v1.3.0", "draft": true, "prerelease": false,
            "assets": [
              { "name": "bili-extractor-native-1.3.0-win-x64.zip", "browser_download_url": "https://github.com/XueQi-Lu/bili-extractor/releases/download/native-v1.3.0/draft.zip", "size": 1 },
              { "name": "SHA256SUMS-native.txt", "browser_download_url": "https://github.com/XueQi-Lu/bili-extractor/releases/download/native-v1.3.0/draft.sha", "size": 1 }
            ]
          },
          {
            "tag_name": "native-v1.1.0", "draft": false, "prerelease": false, "name": "正式版", "body": "更新说明",
            "assets": [
              { "name": "bili-extractor-native-1.1.0-win-x64.zip", "browser_download_url": "https://github.com/XueQi-Lu/bili-extractor/releases/download/native-v1.1.0/zip", "size": 10 },
              { "name": "SHA256SUMS-native.txt", "browser_download_url": "https://github.com/XueQi-Lu/bili-extractor/releases/download/native-v1.1.0/sha", "size": 10 }
            ]
          },
          {
            "tag_name": "native-v1.4.0-beta", "draft": false, "prerelease": true,
            "assets": []
          }
        ]
        """;

        using var http = new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(json)));
        using var client = new GitHubUpdateClient(http);

        var release = await client.CheckForUpdateAsync(new Version(1, 0, 0));

        Assert.NotNull(release);
        Assert.Equal(new Version(1, 1, 0), release!.Version);
        Assert.Equal(ZipName, release.Zip.Name);
        Assert.Equal(ShaName, release.Sha256Sums.Name);
        Assert.Equal("更新说明", release.Notes);
    }

    [Fact]
    public async Task CheckForUpdate_NoNewerFormalRelease_ReturnsNull()
    {
        var json = """
        [
          {
            "tag_name": "native-v1.0.0", "draft": false, "prerelease": false,
            "assets": [
              { "name": "bili-extractor-native-1.0.0-win-x64.zip", "browser_download_url": "https://github.com/XueQi-Lu/bili-extractor/releases/download/native-v1.1.0/zip", "size": 10 },
              { "name": "SHA256SUMS-native.txt", "browser_download_url": "https://github.com/XueQi-Lu/bili-extractor/releases/download/native-v1.1.0/sha", "size": 10 }
            ]
          }
        ]
        """;

        using var http = new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(json)));
        using var client = new GitHubUpdateClient(http);

        Assert.Null(await client.CheckForUpdateAsync(new Version(1, 0, 0)));
    }

    [Fact]
    public async Task CheckForUpdate_ApiFailure_ThrowsFriendlyUpdateException()
    {
        using var http = new HttpClient(new StubHttpMessageHandler(_ =>
            StubHttpMessageHandler.Json("{}", HttpStatusCode.InternalServerError)));
        using var client = new GitHubUpdateClient(http);

        await Assert.ThrowsAsync<UpdateException>(() =>
            client.CheckForUpdateAsync(new Version(1, 0, 0)));
    }

    [Fact]
    public async Task CheckForUpdate_NetworkFailure_ThrowsFriendlyUpdateException()
    {
        using var http = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("offline"))));
        using var client = new GitHubUpdateClient(http);

        await Assert.ThrowsAsync<UpdateException>(() =>
            client.CheckForUpdateAsync(new Version(1, 0, 0)));
    }

    [Fact]
    public async Task Download_VerifiesShaAndSavesZip()
    {
        var zipBytes = Encoding.UTF8.GetBytes("package-bytes");
        var hash = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        using var http = new HttpClient(new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("sha"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{hash}  {ZipName}"),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zipBytes),
            };
        }));
        using var client = new GitHubUpdateClient(http);
        var directory = NewTempDirectory();

        try
        {
            var package = await client.DownloadAsync(NewRelease(), directory);

            Assert.Equal(Path.Combine(directory, ZipName), package.ZipPath);
            Assert.Equal(hash, package.Sha256);
            Assert.Equal(zipBytes, await File.ReadAllBytesAsync(package.ZipPath));
            Assert.False(File.Exists(package.ZipPath + ".part"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Download_ChecksumMismatch_DeletesPartialFile()
    {
        using var http = new HttpClient(new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("sha"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{new string('0', 64)}  {ZipName}"),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes("package-bytes")),
            };
        }));
        using var client = new GitHubUpdateClient(http);
        var directory = NewTempDirectory();

        try
        {
            await Assert.ThrowsAsync<UpdateChecksumException>(() =>
                client.DownloadAsync(NewRelease(), directory));

            Assert.Empty(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Download_CancellationStopsAndLeavesNoPackage()
    {
        using var cts = new CancellationTokenSource();
        using var http = new HttpClient(new StubHttpMessageHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        using var client = new GitHubUpdateClient(http);
        var directory = NewTempDirectory();

        try
        {
            var download = client.DownloadAsync(NewRelease(), directory, cancellationToken: cts.Token);
            cts.CancelAfter(50);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
            Assert.Empty(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Download_NetworkFailureCanBeRetried()
    {
        var zipBytes = Encoding.UTF8.GetBytes("retry-package");
        var hash = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var zipCalls = 0;
        using var http = new HttpClient(new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("sha"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{hash}  {ZipName}"),
                };
            }

            if (Interlocked.Increment(ref zipCalls) == 1)
            {
                throw new HttpRequestException("temporary");
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zipBytes),
            };
        }));
        using var client = new GitHubUpdateClient(http);
        var directory = NewTempDirectory();

        try
        {
            await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(NewRelease(), directory));
            var package = await client.DownloadAsync(NewRelease(), directory);

            Assert.True(File.Exists(package.ZipPath));
            Assert.Equal(hash, package.Sha256);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task CheckForUpdate_RejectsNonHttpsAsset()
    {
        var json = """
        [
          {
            "tag_name": "native-v1.1.0", "draft": false, "prerelease": false,
            "assets": [
              { "name": "bili-extractor-native-1.1.0-win-x64.zip", "browser_download_url": "http://github.com/a.zip", "size": 1 },
              { "name": "SHA256SUMS-native.txt", "browser_download_url": "https://github.com/a.sha", "size": 1 }
            ]
          }
        ]
        """;
        using var http = new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(json)));
        using var client = new GitHubUpdateClient(http);

        Assert.Null(await client.CheckForUpdateAsync(new Version(1, 0, 0)));
    }

    [Fact]
    public async Task CheckForUpdate_RejectsUnexpectedAssetHost()
    {
        var json = """
        [
          {
            "tag_name": "native-v1.1.0", "draft": false, "prerelease": false,
            "assets": [
              { "name": "bili-extractor-native-1.1.0-win-x64.zip", "browser_download_url": "https://evil.example/a.zip", "size": 1 },
              { "name": "SHA256SUMS-native.txt", "browser_download_url": "https://evil.example/a.sha", "size": 1 }
            ]
          }
        ]
        """;
        using var http = new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(json)));
        using var client = new GitHubUpdateClient(http);

        Assert.Null(await client.CheckForUpdateAsync(new Version(1, 0, 0)));
    }

    [Fact]
    public async Task Download_RejectsUnexpectedRedirect()
    {
        using var http = new HttpClient(new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("https://evil.example/package.zip");
            return response;
        }));
        using var client = new GitHubUpdateClient(http);
        var directory = NewTempDirectory();

        try
        {
            await Assert.ThrowsAsync<UpdateException>(() =>
                client.DownloadAsync(NewRelease(), directory));
            Assert.Empty(Directory.GetFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Download_RejectsNonHttpsInitialUri()
    {
        var release = NewRelease() with
        {
            Zip = new UpdateAsset(ZipName, new Uri("http://github.com/package.zip"), 0),
        };
        using var http = new HttpClient(new StubHttpMessageHandler(_ =>
            throw new InvalidOperationException("should not request")));
        using var client = new GitHubUpdateClient(http);
        var directory = NewTempDirectory();

        try
        {
            await Assert.ThrowsAsync<UpdateException>(() =>
                client.DownloadAsync(release, directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("native-v1.2.3", true, 1, 2, 3)]
    [InlineData("native-v1.2.3-rc.1", false, 0, 0, 0)]
    [InlineData("v1.2.3", false, 0, 0, 0)]
    public void FormalTagParsing_RejectsPrereleaseAndForeignTags(
        string tag,
        bool expected,
        int major,
        int minor,
        int patch)
    {
        var result = UpdateVersion.TryParseFormalTag(tag, out var version);

        Assert.Equal(expected, result);
        if (expected)
        {
            Assert.Equal(new Version(major, minor, patch), version);
        }
    }

    [Fact]
    public void ShaSumsParsing_SelectsMatchingAsset()
    {
        var text = $"{new string('a', 64)}  other.zip\r\n{new string('b', 64)} *{ZipName}\r\n";

        Assert.Equal(new string('b', 64), GitHubUpdateClient.ParseSha256Sums(text, ZipName));
        Assert.Null(GitHubUpdateClient.ParseSha256Sums(text, "missing.zip"));
    }

    [Fact]
    public async Task UpdateViewModel_CheckFailure_DoesNotPersistLastUpdateCheckUtc()
    {
        var directory = NewTempDirectory();
        try
        {
            var settingsPath = Path.Combine(directory, "settings.json");
            var settingsService = new SettingsService(settingsPath);
            var settings = new AppSettings
            {
                UpdateCheckFrequency = UpdateCheckFrequency.Weekly,
                LastUpdateCheckUtc = null,
            };

            using var http = new HttpClient(new StubHttpMessageHandler(_ =>
                throw new HttpRequestException("offline")));
            using var client = new GitHubUpdateClient(http);
            using var vm = new UpdateViewModel(settings, settingsService, () => { }, client);

            await vm.CheckOnStartupAsync();

            Assert.Null(settings.LastUpdateCheckUtc);
            Assert.False(File.Exists(settingsPath));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task UpdateViewModel_HasUpdateIndicator_IsTrueWhenNewReleaseAvailable()
    {
        var directory = NewTempDirectory();
        try
        {
            var json = """
            [
              {
                "tag_name": "native-v9.9.9",
                "name": "v9.9.9",
                "body": "新功能",
                "draft": false,
                "prerelease": false,
                "assets": [
                  { "name": "bili-extractor-native-9.9.9-win-x64.zip", "browser_download_url": "https://github.com/XueQi-Lu/bili-extractor/releases/download/native-v9.9.9/bili-extractor-native-9.9.9-win-x64.zip", "size": 100 },
                  { "name": "SHA256SUMS-native.txt", "browser_download_url": "https://github.com/XueQi-Lu/bili-extractor/releases/download/native-v9.9.9/SHA256SUMS-native.txt", "size": 64 }
                ]
              }
            ]
            """;
            var settingsService = new SettingsService(Path.Combine(directory, "settings.json"));
            var settings = new AppSettings();
            using var http = new HttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(json)));
            using var client = new GitHubUpdateClient(http);
            using var vm = new UpdateViewModel(settings, settingsService, () => { }, client);

            Assert.False(vm.HasUpdateIndicator);
            await vm.CheckCommand.ExecuteAsync(null);

            Assert.True(vm.IsUpdateAvailable);
            Assert.True(vm.HasUpdateIndicator);
            Assert.Contains("更新", vm.SettingsTooltip);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task CheckForUpdate_UsesETagCacheOn304NotModified()
    {
        var json = """
        [
          {
            "tag_name": "native-v1.3.0",
            "name": "v1.3.0",
            "body": "ETag test",
            "draft": false,
            "prerelease": false,
            "assets": [
              { "name": "bili-extractor-native-1.3.0-win-x64.zip", "browser_download_url": "https://github.com/XueQi-Lu/bili-extractor/releases/download/native-v1.3.0/bili-extractor-native-1.3.0-win-x64.zip", "size": 100 },
              { "name": "SHA256SUMS-native.txt", "browser_download_url": "https://github.com/XueQi-Lu/bili-extractor/releases/download/native-v1.3.0/SHA256SUMS-native.txt", "size": 64 }
            ]
          }
        ]
        """;

        var call = 0;
        string? observedIfNoneMatch = null;
        using var http = new HttpClient(new StubHttpMessageHandler(request =>
        {
            call++;
            if (call == 1)
            {
                var first = StubHttpMessageHandler.Json(json);
                first.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v130-etag\"");
                return first;
            }

            observedIfNoneMatch = request.Headers.IfNoneMatch.ToString();
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        }));
        using var client = new GitHubUpdateClient(http);

        var r1 = await client.CheckForUpdateAsync(new Version(1, 0, 0));
        var r2 = await client.CheckForUpdateAsync(new Version(1, 0, 0));

        Assert.NotNull(r1);
        Assert.NotNull(r2);
        Assert.Equal(r1!.Version, r2!.Version);
        Assert.Equal("\"v130-etag\"", observedIfNoneMatch);
    }

    [Fact]
    public async Task Download_MissingShaEntry_FailsBeforeDownloadingZip()
    {
        var zipRequested = false;
        using var http = new HttpClient(new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("sha"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{new string('a', 64)}  unrelated.zip"),
                };
            }

            zipRequested = true;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes("zip")),
            };
        }));
        using var client = new GitHubUpdateClient(http);
        var directory = NewTempDirectory();
        try
        {
            await Assert.ThrowsAsync<UpdateChecksumException>(() =>
                client.DownloadAsync(NewRelease(), directory));
            Assert.False(zipRequested);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void FormalTagParsing_OverflowVersion_ReturnsFalseWithoutThrowing()
    {
        Assert.False(UpdateVersion.TryParseFormalTag("native-v999999999999999999.0.0", out _));
    }

    private static UpdateRelease NewRelease() => new(
        new Version(1, 1, 0),
        "native-v1.1.0",
        "更新",
        "说明",
        new UpdateAsset(ZipName, new Uri("https://github.com/XueQi-Lu/bili-extractor/releases/download/native-v1.1.0/zip"), 0),
        new UpdateAsset(ShaName, new Uri("https://github.com/XueQi-Lu/bili-extractor/releases/download/native-v1.1.0/sha"), 0));

    private static string NewTempDirectory()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "bili-extractor-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}