using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.ViewModels;
using BiliExtractor.Tests.Support;

namespace BiliExtractor.Tests;

public class VideoParsingViewModelTests
{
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

    private static VideoMetadata NewMetadata(BiliLink link) => new()
    {
        Bvid = link.Bvid ?? string.Empty,
        Title = $"标题 {link.Bvid}",
        Episodes = new[]
        {
            new EpisodeItem
            {
                Index = 1,
                Cid = link.Aid ?? 1,
                Bvid = link.Bvid ?? string.Empty,
                Title = "P1",
            },
        },
    };
}