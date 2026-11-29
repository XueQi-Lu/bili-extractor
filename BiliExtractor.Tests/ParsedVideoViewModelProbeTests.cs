using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.ViewModels;
using BiliExtractor.Tests.Support;

namespace BiliExtractor.Tests;

public class ParsedVideoViewModelProbeTests
{
    [Fact]
    public async Task ConcurrentNormalProbes_AreCoalesced()
    {
        using var session = NewSession(out var api);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.ProbeHandler = async (_, _, cancellationToken) =>
        {
            started.TrySetResult();
            await gate.Task.WaitAsync(cancellationToken);
            return Playback("720P");
        };
        using var item = NewItem(session);

        var first = item.ProbeQualitiesAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = item.ProbeQualitiesAsync();

        Assert.False(second.IsCompleted);
        Assert.Equal(1, api.ProbeCount);

        gate.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("720P", item.SelectedQuality?.Label);
    }

    [Fact]
    public async Task Refresh_SupersedesInFlightProbeAndKeepsNewestResult()
    {
        using var session = NewSession(out var api);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = 0;
        api.ProbeHandler = async (_, _, _) =>
        {
            if (Interlocked.Increment(ref call) == 1)
            {
                firstStarted.TrySetResult();
                await firstGate.Task;
                return Playback("old");
            }

            secondStarted.TrySetResult();
            await secondGate.Task;
            return Playback("new");
        };
        using var item = NewItem(session);

        var normal = item.ProbeQualitiesAsync();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var refresh = item.RefreshQualitiesAsync();
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, api.ProbeCount);

        // 旧探测先返回，但已被新请求取代，不能覆盖。
        firstGate.SetResult();
        secondGate.SetResult();
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        await normal.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("new", item.SelectedQuality?.Label);
        Assert.Equal(2, api.ProbeCount);
    }

    [Fact]
    public async Task StaleFailure_DoesNotOverrideNewSuccess()
    {
        using var session = NewSession(out var api);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = 0;
        api.ProbeHandler = async (_, _, _) =>
        {
            if (Interlocked.Increment(ref call) == 1)
            {
                firstStarted.TrySetResult();
                await firstGate.Task;
                throw new BiliException(BiliErrorKind.Network, "旧探测失败");
            }

            secondStarted.TrySetResult();
            await secondGate.Task;
            return Playback("new");
        };
        using var item = NewItem(session);

        var normal = item.ProbeQualitiesAsync();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var refresh = item.RefreshQualitiesAsync();
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        secondGate.SetResult();
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));

        firstGate.SetResult();
        await normal.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("new", item.SelectedQuality?.Label);
        Assert.Null(item.ErrorMessage);
    }

    [Fact]
    public async Task Refresh_InvalidatesCacheAndFetchesAgain()
    {
        using var session = NewSession(out var api);
        var call = 0;
        api.ProbeHandler = (_, _, _) =>
        {
            var index = Interlocked.Increment(ref call);
            return Task.FromResult(Playback(index == 1 ? "first" : "second"));
        };
        using var item = NewItem(session);

        await item.ProbeQualitiesAsync();
        Assert.Equal("first", item.SelectedQuality?.Label);

        await item.RefreshQualitiesAsync();

        Assert.Equal(2, api.ProbeCount);
        Assert.Equal("second", item.SelectedQuality?.Label);
    }

    [Fact]
    public async Task Dispose_DuringProbe_StopsUpdates()
    {
        using var session = NewSession(out var api);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.ProbeHandler = async (_, _, cancellationToken) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return Playback("late");
        };
        var item = NewItem(session);

        var probe = item.ProbeQualitiesAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        item.Dispose();
        await probe.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(item.SelectedQuality);
        Assert.Null(item.ErrorMessage);
        Assert.False(item.IsProbing);
    }

    [Fact]
    public async Task ApplyModeProbe_AndRefresh_OnlyLatestApplies()
    {
        using var session = NewSession(out var api);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = 0;
        api.ProbeHandler = async (_, _, _) =>
        {
            if (Interlocked.Increment(ref call) == 1)
            {
                firstStarted.TrySetResult();
                await firstGate.Task;
                return Playback("mode");
            }

            secondStarted.TrySetResult();
            await secondGate.Task;
            return Playback("login");
        };
        using var item = NewItem(session);
        using var parsing = new VideoParsingViewModel(
            session,
            new StubThumbnailService(),
            _ => Task.CompletedTask,
            _ => { });

        parsing.ParsedItems.Add(item);
        parsing.ApplyMode(ExtractMode.Video);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var refresh = parsing.RefreshQualitiesAsync();
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        firstGate.SetResult();
        secondGate.SetResult();
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("login", item.SelectedQuality?.Label);
        Assert.Equal(2, api.ProbeCount);
    }

    [Fact]
    public void Dispose_CanBeCalledTwice()
    {
        using var session = NewSession(out _);
        var item = NewItem(session);

        item.Dispose();
        item.Dispose();

        Assert.False(item.IsProbing);
        Assert.Null(item.SelectedQuality);
        Assert.Null(item.ErrorMessage);
    }

    private static BiliSession NewSession(out StubBiliApiClient api)
    {
        api = new StubBiliApiClient();
        return new BiliSession(api, new InMemoryCredentialStore());
    }

    private static ParsedVideoViewModel NewItem(BiliSession session)
    {
        var link = new BiliLink
        {
            Kind = LinkKind.Video,
            Bvid = "BV1GJ411x7h7",
            Aid = 1,
        };
        var metadata = new VideoMetadata
        {
            Aid = 1,
            Bvid = link.Bvid,
            Title = "测试视频",
            Episodes = new[]
            {
                new EpisodeItem
                {
                    Index = 1,
                    Cid = 1,
                    Aid = 1,
                    Bvid = link.Bvid,
                    Title = "P1",
                },
            },
        };

        return new ParsedVideoViewModel(
            session,
            link,
            metadata,
            new StubThumbnailService(),
            _ => Task.CompletedTask);
    }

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