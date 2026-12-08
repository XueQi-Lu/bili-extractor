using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.Services;
using BiliExtractor.Desktop.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BiliExtractor.Desktop.ViewModels;

public sealed partial class VideoParsingViewModel : ObservableObject, IDisposable
{
    private const int MaxParseConcurrency = 3;

    private readonly BiliSession _session;
    private readonly IThumbnailService _thumbnailService;
    private readonly Func<ParsedVideoViewModel, Task> _addToQueue;
    private readonly Action<string> _setStatus;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _activeParseCts;
    private int _generation;
    private bool _parseInProgress;
    private bool _suppressSelectionSummary;
    private bool _disposed;

    public VideoParsingViewModel(
        BiliSession session,
        IThumbnailService thumbnailService,
        Func<ParsedVideoViewModel, Task> addToQueue,
        Action<string> setStatus)
    {
        _session = session;
        _thumbnailService = thumbnailService;
        _addToQueue = addToQueue;
        _setStatus = setStatus;

        ParsedItems.CollectionChanged += OnParsedItemsChanged;
    }

    public ObservableCollection<ParsedVideoViewModel> ParsedItems { get; } = new();

    public int ParsedItemCount => ParsedItems.Count;

    public bool HasParsedItems => ParsedItems.Count > 0;

    public bool HasMultipleParsedItems => ParsedItems.Count > 1;

    public bool HasParsedBatchActions => ParsedTotalEpisodeCount > 1;

    public int ParsedSelectedEpisodeCount => ParsedItems.Sum(item => item.SelectedCount);

    public int ParsedTotalEpisodeCount => ParsedItems.Sum(item => item.Episodes.Count);

    public string ParsedSelectionSummary => $"已选 {ParsedSelectedEpisodeCount}/{ParsedTotalEpisodeCount} 集";

    public string ParsedHeader => $"解析结果 · {ParsedItems.Count} 条";

    public bool HasNoParsedItems => ParsedItems.Count == 0;

    public bool IsParsing => _parseInProgress;

    public void CancelParse()
    {
        try
        {
            _activeParseCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已结束的解析无需再次取消
        }
    }

    public async Task ParseAsync(
        string input,
        ExtractMode mode,
        CancellationToken cancellationToken = default)
    {
        if (_disposed || _parseInProgress)
        {
            return;
        }

        var lines = LinkInputNormalizer.Normalize(input, out var truncated);
        if (lines.Count == 0)
        {
            SetStatus("请输入至少一条 B 站链接。");
            return;
        }

        _parseInProgress = true;
        OnPropertyChanged(nameof(IsParsing));
        var parseCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetime.Token);
        _activeParseCts = parseCts;

        try
        {
            var token = parseCts.Token;
            var generation = Interlocked.Increment(ref _generation);

            ClearResults();

            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var keysLock = new object();
            var completedCount = 0;
            var results = new ParseLineOutcome[lines.Count];

            SetStatus($"正在解析 1/{lines.Count} …");

            using var gate = new SemaphoreSlim(Math.Min(MaxParseConcurrency, lines.Count));
            var workers = new Task[lines.Count];

            for (var index = 0; index < lines.Count; index++)
            {
                var lineIndex = index;
                var rawLine = lines[index];
                workers[index] = ParseSingleLineAsync(
                    lineIndex,
                    rawLine,
                    lines.Count,
                    mode,
                    generation,
                    keys,
                    keysLock,
                    gate,
                    results,
                    () => Interlocked.Increment(ref completedCount),
                    token);
            }

            await Task.WhenAll(workers);

            if (IsStale(generation, token))
            {
                DisposeOutcomeItems(results);
                if (!_disposed && !_lifetime.IsCancellationRequested && token.IsCancellationRequested)
                {
                    SetStatus("已取消解析。");
                }

                return;
            }

            var succeeded = 0;
            var failed = 0;
            string? firstError = null;

            foreach (var outcome in results)
            {
                if (outcome.Item is not null)
                {
                    ParsedItems.Add(outcome.Item);
                    _ = outcome.Item.LoadCoverThumbnailAsync(token);
                    succeeded++;
                }
                else if (outcome.ErrorMessage is not null)
                {
                    failed++;
                    firstError ??= outcome.ErrorMessage;
                }
            }

            var truncatedHint = truncated ? $"（超过 {LinkInputNormalizer.MaxItems} 条的部分已忽略）" : string.Empty;
            SetStatus(failed == 0
                ? $"解析完成，共 {succeeded} 条{truncatedHint}。"
                : $"成功 {succeeded} 条，失败 {failed} 条：{firstError}{truncatedHint}");
        }
        finally
        {
            if (ReferenceEquals(_activeParseCts, parseCts))
            {
                _activeParseCts = null;
            }

            parseCts.Dispose();
            _parseInProgress = false;
            OnPropertyChanged(nameof(IsParsing));
        }
    }

    private async Task ParseSingleLineAsync(
        int index,
        string rawLine,
        int total,
        ExtractMode mode,
        int generation,
        HashSet<string> keys,
        object keysLock,
        SemaphoreSlim gate,
        ParseLineOutcome[] results,
        Func<int> incrementCompleted,
        CancellationToken token)
    {
        try
        {
            await gate.WaitAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }

        try
        {
            if (IsStale(generation, token))
            {
                return;
            }

            var link = await _session.ParseLinkAsync(rawLine, token);
            if (IsStale(generation, token))
            {
                return;
            }

            bool added;
            lock (keysLock)
            {
                added = keys.Add(LinkKey(link));
            }

            if (!added)
            {
                var doneDup = incrementCompleted();
                if (!IsStale(generation, token) && doneDup < total)
                {
                    SetStatus($"正在解析 {doneDup + 1}/{total} …");
                }

                return;
            }

            var metadata = await _session.Api.ResolveAsync(link, token);
            if (IsStale(generation, token))
            {
                return;
            }

            var item = new ParsedVideoViewModel(
                _session,
                link,
                metadata,
                _thumbnailService,
                _addToQueue)
            {
                Mode = mode,
            };

            if (mode != ExtractMode.Cover)
            {
                await item.ProbeQualitiesAsync(token);
            }

            if (IsStale(generation, token))
            {
                item.Dispose();
                return;
            }

            results[index] = new ParseLineOutcome(item, null);
            var done = incrementCompleted();
            if (!IsStale(generation, token) && done < total)
            {
                SetStatus($"正在解析 {done + 1}/{total} …");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 取消时安静退出
        }
        catch (Exception ex)
        {
            results[index] = new ParseLineOutcome(null, ex.Message);
            var done = incrementCompleted();
            if (!IsStale(generation, token) && done < total)
            {
                SetStatus($"正在解析 {done + 1}/{total} …");
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private static void DisposeOutcomeItems(ParseLineOutcome[] outcomes)
    {
        foreach (var outcome in outcomes)
        {
            outcome.Item?.Dispose();
        }
    }

    private readonly record struct ParseLineOutcome(ParsedVideoViewModel? Item, string? ErrorMessage);

    public async Task RefreshQualitiesAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetime.Token);
        var token = linked.Token;

        foreach (var item in ParsedItems.ToList())
        {
            if (_disposed || token.IsCancellationRequested || !ParsedItems.Contains(item))
            {
                return;
            }

            try
            {
                await item.RefreshQualitiesAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (BiliException ex)
            {
                item.ErrorMessage = ex.Message;
            }
        }
    }

    public void ApplyMode(ExtractMode mode)
    {
        if (_disposed)
        {
            return;
        }

        foreach (var item in ParsedItems)
        {
            item.Mode = mode;
        }

        if (mode == ExtractMode.Cover)
        {
            return;
        }

        foreach (var item in ParsedItems.Where(
            parsed => parsed.VideoQualities.Count == 0 && parsed.AudioQualities.Count == 0 && !parsed.IsProbing))
        {
            _ = item.ProbeQualitiesAsync(_lifetime.Token);
        }
    }

    [RelayCommand]
    private void SelectAllParsed()
        => ApplyParsedSelection(item => item.SelectAllEpisodes());

    [RelayCommand]
    private void SelectNoneParsed()
        => ApplyParsedSelection(item => item.SelectNoneEpisodes());

    [RelayCommand]
    private void SelectInvertParsed()
        => ApplyParsedSelection(item => item.SelectInvertEpisodes());

    private void ApplyParsedSelection(Action<ParsedVideoViewModel> action)
    {
        _suppressSelectionSummary = true;
        try
        {
            foreach (var item in ParsedItems)
            {
                action(item);
            }
        }
        finally
        {
            _suppressSelectionSummary = false;
        }

        NotifyParsedSelectionChanged();
    }

    private void OnParsedItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (ParsedVideoViewModel item in e.OldItems)
            {
                item.PropertyChanged -= OnParsedItemPropertyChanged;
            }
        }

        if (e.NewItems is not null)
        {
            foreach (ParsedVideoViewModel item in e.NewItems)
            {
                item.PropertyChanged += OnParsedItemPropertyChanged;
            }
        }

        OnPropertyChanged(nameof(ParsedItemCount));
        OnPropertyChanged(nameof(HasParsedItems));
        OnPropertyChanged(nameof(HasMultipleParsedItems));
        OnPropertyChanged(nameof(HasParsedBatchActions));
        OnPropertyChanged(nameof(ParsedHeader));
        OnPropertyChanged(nameof(HasNoParsedItems));
        NotifyParsedSelectionChanged();
    }

    private void OnParsedItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_suppressSelectionSummary && e.PropertyName == nameof(ParsedVideoViewModel.SelectedCount))
        {
            NotifyParsedSelectionChanged();
        }
    }

    private void NotifyParsedSelectionChanged()
    {
        OnPropertyChanged(nameof(ParsedSelectedEpisodeCount));
        OnPropertyChanged(nameof(ParsedTotalEpisodeCount));
        OnPropertyChanged(nameof(ParsedSelectionSummary));
    }

    private void ClearResults()
    {
        var previous = ParsedItems.ToList();
        DisposeResults(previous);
        ParsedItems.Clear();
    }

    private void DisposeResults(IReadOnlyCollection<ParsedVideoViewModel> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        UnsubscribeItems(items);
        ReleaseThumbnails(items);
        foreach (var item in items)
        {
            item.Dispose();
        }
    }

    private void UnsubscribeItems(IEnumerable<ParsedVideoViewModel> items)
    {
        foreach (var item in items)
        {
            item.PropertyChanged -= OnParsedItemPropertyChanged;
        }
    }

    private void ReleaseThumbnails(IEnumerable<ParsedVideoViewModel> items)
    {
        var paths = items
            .Select(item => item.CoverThumbnailPath)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToArray();

        if (paths.Length > 0)
        {
            ThumbnailImageCache.Shared.Release(paths);
        }
    }

    private bool IsStale(int generation, CancellationToken token)
        => _disposed
            || token.IsCancellationRequested
            || generation != Volatile.Read(ref _generation);

    private void SetStatus(string message)
    {
        if (!_disposed)
        {
            _setStatus(message);
        }
    }

    private static string LinkKey(BiliLink link) => link.Kind switch
    {
        LinkKind.Video => link.Bvid ?? (link.Aid is > 0 ? $"av{link.Aid}" : "video"),
        LinkKind.BangumiEpisode => $"ep{link.EpisodeId}",
        LinkKind.BangumiSeason => $"ss{link.SeasonId}",
        LinkKind.ShortLink => $"short{link.ShortCode}",
        _ => link.Source ?? Guid.NewGuid().ToString("N"),
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        ParsedItems.CollectionChanged -= OnParsedItemsChanged;

        var items = ParsedItems.ToList();
        DisposeResults(items);

        _lifetime.Dispose();
    }
}