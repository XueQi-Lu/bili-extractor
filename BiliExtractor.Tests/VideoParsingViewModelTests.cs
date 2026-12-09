using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.Models;
using BiliExtractor.Desktop.Services;
using BiliExtractor.Desktop.Utilities;
using BiliExtractor.Desktop.ViewModels;
using BiliExtractor.Tests.Support;

namespace BiliExtractor.Tests;

public class VideoParsingViewModelTests
{
    [Fact]
    public async Task ReparseWhileProbeRunning_CancelsOldAndKeepsNewResults()
    {
        using var session = NewSession(out var api);
        var probeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.ResolveHandler = (link, _) => Task.FromResult(NewMetadata(link, link.Bvid == "BV1GJ411x7h7" ? 101 : 202));
        api.ProbeHandler = async (_, episode, cancellationToken) =>
        {
            if (episode.Cid != 101)
            {
                return Playback("new");
            }

            probeStarted.TrySetResult();
            using var registration = cancellationToken.Register(() => probeCanceled.TrySetResult());
            await oldGate.Task;
            return Playback("old");
        };
        var statuses = new List<string>();
        using var parsing = NewParsing(session, statuses);

        await parsing.ParseAsync("BV1GJ411x7h7", ExtractMode.Cover);
        var oldItem = Assert.Single(parsing.ParsedItems);
        oldItem.Mode = ExtractMode.Video;
        var oldProbe = oldItem.ProbeQualitiesAsync();
        await probeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await parsing.ParseAsync("BV1dw1gzDErU", ExtractMode.Video);

        await probeCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var newItem = Assert.Single(parsing.ParsedItems);
        Assert.NotSame(oldItem, newItem);
        Assert.Equal("new", newItem.SelectedQuality?.Label);

        oldGate.SetResult();
        await oldProbe.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(oldItem.SelectedQuality);
        Assert.Null(oldItem.ErrorMessage);
        Assert.Null(oldItem.Notice);
        Assert.False(oldItem.IsProbing);
        Assert.Equal(2, api.ProbeCount);
    }

    [Fact]
    public async Task Dispose_WhileProbeRunning_CancelsWithoutRetainedTask()
    {
        using var session = NewSession(out var api);
        var probeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.ResolveHandler = (link, _) => Task.FromResult(NewMetadata(link, 101));
        api.ProbeHandler = async (_, _, cancellationToken) =>
        {
            probeStarted.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return Playback("late");
            }
            catch (OperationCanceledException)
            {
                probeCanceled.TrySetResult();
                throw;
            }
        };
        using var parsing = NewParsing(session, new List<string>());
        await parsing.ParseAsync("BV1GJ411x7h7", ExtractMode.Cover);
        var item = Assert.Single(parsing.ParsedItems);
        item.Mode = ExtractMode.Video;

        var probe = item.ProbeQualitiesAsync();
        await probeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        parsing.Dispose();
        await probeCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await probe.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(item.SelectedQuality);
        Assert.Null(item.ErrorMessage);
        Assert.False(item.IsProbing);

        var probeCount = api.ProbeCount;
        await item.ProbeQualitiesAsync();
        Assert.Equal(probeCount, api.ProbeCount);
    }

    [Fact]
    public async Task Parse_CreatesResultsAndSelectionCommandsUpdateSummary()
    {
        using var session = NewSession(out var api);
        api.ResolveHandler = (link, _) => Task.FromResult(NewMetadata(link));
        var statuses = new List<string>();
        using var parsing = NewParsing(session, statuses);

        await parsing.ParseAsync("BV1GJ411x7h7\nBV1dw1gzDErU", ExtractMode.Cover);

        Assert.Equal(2, parsing.ParsedItems.Count);
        Assert.Equal("已选 2/2 集", parsing.ParsedSelectionSummary);

        parsing.SelectNoneParsedCommand.Execute(null);
        Assert.Equal("已选 0/2 集", parsing.ParsedSelectionSummary);

        parsing.SelectAllParsedCommand.Execute(null);
        Assert.Equal("已选 2/2 集", parsing.ParsedSelectionSummary);
        Assert.Equal("解析完成，共 2 条。", statuses[^1]);
    }

    [Fact]
    public async Task Parse_DuplicateLinks_AreDeduplicated()
    {
        using var session = NewSession(out var api);
        api.ResolveHandler = (link, _) => Task.FromResult(NewMetadata(link));
        using var parsing = NewParsing(session, new List<string>());

        await parsing.ParseAsync("BV1GJ411x7h7\nBV1GJ411x7h7", ExtractMode.Cover);

        Assert.Single(parsing.ParsedItems);
    }

    [Fact]
    public async Task ConcurrentParse_SecondRequestIsIgnored()
    {
        using var session = NewSession(out var api);
        var resolveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.ResolveHandler = async (link, cancellationToken) =>
        {
            resolveStarted.TrySetResult();
            await resolveGate.Task.WaitAsync(cancellationToken);
            return NewMetadata(link);
        };
        var statuses = new List<string>();
        using var parsing = NewParsing(session, statuses);

        var first = parsing.ParseAsync("BV1GJ411x7h7", ExtractMode.Cover);
        await resolveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await parsing.ParseAsync("BV1dw1gzDErU", ExtractMode.Cover);
        Assert.Empty(parsing.ParsedItems);

        resolveGate.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(parsing.ParsedItems);
        Assert.Equal("解析完成，共 1 条。", statuses[^1]);
        Assert.DoesNotContain(statuses, status => status.Contains("2 条"));
    }

    [Fact]
    public async Task Dispose_DuringParse_StopsResultUpdates()
    {
        using var session = NewSession(out var api);
        var resolveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.ResolveHandler = async (link, cancellationToken) =>
        {
            resolveStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return NewMetadata(link);
        };
        var statuses = new List<string>();
        var parsing = NewParsing(session, statuses);

        var parse = parsing.ParseAsync("BV1GJ411x7h7", ExtractMode.Cover);
        await resolveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        parsing.Dispose();
        await parse.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(parsing.ParsedItems);
        Assert.DoesNotContain(statuses, status => status.Contains("解析完成"));
    }

    [Fact]
    public async Task Parse_MultipleLinks_RunsConcurrentlyAndPreservesInputOrder()
    {
        using var session = NewSession(out var api);
        var entered = 0;
        var twoConcurrent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.ResolveHandler = async (link, cancellationToken) =>
        {
            if (Interlocked.Increment(ref entered) >= 2)
            {
                twoConcurrent.TrySetResult();
            }

            await twoConcurrent.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            return NewMetadata(link);
        };
        using var parsing = NewParsing(session, new List<string>());

        await parsing.ParseAsync("BV1GJ411x7h7\nBV1dw1gzDErU\nBV1xx411c7mD", ExtractMode.Cover);

        Assert.Equal(
            new[] { "BV1GJ411x7h7", "BV1dw1gzDErU", "BV1xx411c7mD" },
            parsing.ParsedItems.Select(item => item.Metadata.Bvid).ToArray());
    }

    [Fact]
    public void LinkInputNormalizer_SplitsSpaceSeparatedLinks_ButPreservesShareText()
    {
        var items = LinkInputNormalizer.Normalize(
            "BV1GJ411x7h7 BV1dw1gzDErU\n【精彩视频】 https://b23.tv/abc123",
            out var truncated);

        Assert.False(truncated);
        Assert.Equal(
            new[] { "BV1GJ411x7h7", "BV1dw1gzDErU", "【精彩视频】 https://b23.tv/abc123" },
            items);
    }

    [Fact]
    public void ParsedVideoViewModel_PreselectsMatchingPageFromLink()
    {
        using var session = NewSession(out _);
        var link = new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7", Page = 2 };
        var metadata = new VideoMetadata
        {
            Bvid = "BV1GJ411x7h7",
            Title = "多分集视频",
            Episodes = new[]
            {
                new EpisodeItem { Index = 1, Cid = 101, Title = "P1" },
                new EpisodeItem { Index = 2, Cid = 202, Title = "P2" },
                new EpisodeItem { Index = 3, Cid = 303, Title = "P3" },
            },
        };

        using var vm = new ParsedVideoViewModel(
            session,
            link,
            metadata,
            new StubThumbnailService(),
            _ => Task.CompletedTask);

        Assert.False(vm.Episodes[0].IsSelected);
        Assert.True(vm.Episodes[1].IsSelected);
        Assert.False(vm.Episodes[2].IsSelected);
    }

    [Fact]
    public async Task CancelParse_StopsActiveParseAndReportsCanceled()
    {
        using var session = NewSession(out var api);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.ResolveHandler = async (link, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return NewMetadata(link);
        };
        var statuses = new List<string>();
        using var parsing = NewParsing(session, statuses);

        var parseTask = parsing.ParseAsync("BV1GJ411x7h7", ExtractMode.Cover);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(parsing.IsParsing);

        parsing.CancelParse();
        await parseTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(parsing.IsParsing);
        Assert.Empty(parsing.ParsedItems);
        Assert.Equal("已取消解析。", statuses[^1]);
    }

    [Fact]
    public async Task MainWindowViewModel_AddAllSelectedToQueue_EnqueuesAllSelectedVideos()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bili-extractor-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var session = NewSession(out var api);
            api.ResolveHandler = (link, _) => Task.FromResult(new VideoMetadata
            {
                Bvid = link.Bvid ?? string.Empty,
                Title = $"标题 {link.Bvid}",
                CoverUrl = $"https://i0.hdslb.com/{link.Bvid}.jpg",
                Episodes = new[] { new EpisodeItem { Index = 1, Cid = 101, Title = "P1" } },
            });

            var settingsService = new SettingsService(Path.Combine(directory, "settings.json"));
            var settings = new AppSettings { DownloadDirectory = directory, Mode = ExtractMode.Cover };
            var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = new ImmediateDownloader(),
                Muxer = new FakeMuxer(),
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });
            using var main = new MainWindowViewModel(
                session,
                engine,
                settingsService,
                settings,
                new StubThumbnailService());

            main.AppendDroppedLinks(new[] { "BV1GJ411x7h7", "BV1dw1gzDErU", "BV1GJ411x7h7" });
            await main.ParseCommand.ExecuteAsync(null);
            Assert.Equal(2, main.ParsedItems.Count);
            Assert.True(main.CanAddAllSelectedToQueue);

            await main.AddAllSelectedToQueueCommand.ExecuteAsync(null);

            Assert.Equal(2, main.Tasks.Count);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task MainWindowViewModel_PasteAndParse_ReadsClipboardAndParses()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bili-extractor-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var session = NewSession(out var api);
            api.ResolveHandler = (link, _) => Task.FromResult(NewMetadata(link));

            var settingsService = new SettingsService(Path.Combine(directory, "settings.json"));
            var settings = new AppSettings { DownloadDirectory = directory, Mode = ExtractMode.Cover };
            var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = new ImmediateDownloader(),
                Muxer = new FakeMuxer(),
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });
            using var main = new MainWindowViewModel(
                session,
                engine,
                settingsService,
                settings,
                new StubThumbnailService());

            var windowService = new ClipboardStubWindowService("  https://www.bilibili.com/video/BV1GJ411x7h7  ");
            main.AttachWindowService(windowService);

            await main.PasteAndParseCommand.ExecuteAsync(null);

            Assert.Equal("https://www.bilibili.com/video/BV1GJ411x7h7", main.InputText);
            Assert.Single(main.ParsedItems);

            windowService.ClipboardText = "   ";
            await main.PasteAndParseCommand.ExecuteAsync(null);
            Assert.Equal("剪贴板为空，请先复制 B 站链接。", main.StatusMessage);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void MainWindowViewModel_AuthorAndDisclaimer_AreExposedAndOpenRepositoryUsesExpectedUrl()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bili-extractor-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var session = NewSession(out _);
            var settingsService = new SettingsService(Path.Combine(directory, "settings.json"));
            var settings = new AppSettings { DownloadDirectory = directory, Mode = ExtractMode.Video };
            var engine = new DownloadEngine(new DownloadEngineOptions
            {
                DownloadDirectory = directory,
                Downloader = new ImmediateDownloader(),
                Muxer = new FakeMuxer(),
                MaxRetries = 0,
                RetryDelay = TimeSpan.Zero,
            });
            using var main = new MainWindowViewModel(
                session,
                engine,
                settingsService,
                settings,
                new StubThumbnailService());

            var windowService = new ClipboardStubWindowService(null);
            main.AttachWindowService(windowService);

            Assert.Contains("XueQi-Lu", main.AuthorSummaryText);
            Assert.Contains("MIT", main.AuthorDetailText);
            Assert.Contains("1. 本工具仅供个人学习与技术研究", main.DisclaimerText);
            Assert.Contains("6. 本项目为独立开发", main.DisclaimerText);

            main.OpenRepositoryCommand.Execute(null);
            Assert.Equal("https://github.com/XueQi-Lu/bili-extractor", windowService.OpenedUrl);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private sealed class ClipboardStubWindowService(string? clipboardText) : IDesktopWindowService
    {
        public string? ClipboardText { get; set; } = clipboardText;

        public string? OpenedUrl { get; private set; }

        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);

        public Task<string?> ReadClipboardTextAsync() => Task.FromResult(ClipboardText);

        public Task<LoginResult?> ShowLoginAsync(BiliSession session) => Task.FromResult<LoginResult?>(null);

        public Task ShowSettingsAsync(MainWindowViewModel viewModel) => Task.CompletedTask;

        public void OpenFolder(string path) { }

        public void OpenFile(string path) { }

        public bool TryOpenFile(string path, out string? error)
        {
            error = null;
            return true;
        }

        public bool TryOpenDirectory(string path, out string? error)
        {
            error = null;
            return true;
        }

        public void OpenUrl(string url) => OpenedUrl = url;

        public void ShutdownForUpdate() { }
    }

    private static BiliSession NewSession(out StubBiliApiClient api)
    {
        api = new StubBiliApiClient();
        return new BiliSession(api, new InMemoryCredentialStore());
    }

    private static VideoParsingViewModel NewParsing(BiliSession session, List<string> statuses)
        => new(
            session,
            new StubThumbnailService(),
            _ => Task.CompletedTask,
            statuses.Add);

    private static VideoMetadata NewMetadata(BiliLink link)
        => NewMetadata(link, (int)(link.Aid ?? 1));

    private static VideoMetadata NewMetadata(BiliLink link, int cid) => new()
    {
        Bvid = link.Bvid ?? string.Empty,
        Title = $"标题 {link.Bvid}",
        Episodes = new[]
        {
            new EpisodeItem
            {
                Index = 1,
                Cid = cid,
                Bvid = link.Bvid ?? string.Empty,
                Title = "P1",
            },
        },
    };

    private static PlaybackInfo Playback(string label) => new()
    {
        VideoQualities = new[]
        {
            new QualityOption
            {
                Id = 80,
                Label = label,
                IsDefault = true,
            },
        },
        AudioQualities = new[]
        {
            new AudioQualityOption
            {
                Id = 30280,
                Label = "192K",
                IsDefault = true,
            },
        },
        DefaultQualityId = 80,
    };
}