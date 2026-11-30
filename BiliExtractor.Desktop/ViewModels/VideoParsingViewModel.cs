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
    private readonly BiliSession _session;
    private readonly IThumbnailService _thumbnailService;
    private readonly Func<ParsedVideoViewModel, Task> _addToQueue;
    private readonly Action<string> _setStatus;
    private readonly CancellationTokenSource _lifetime = new();
    private int _generation;
    private bool _parseInProgress;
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

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetime.Token);
            var token = linked.Token;
            var generation = Interlocked.Increment(ref _generation);

            ClearResults();

            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var succeeded = 0;
            var failed = 0;
            string? firstError = null;

            for (var index = 0; index < lines.Count; index++)
            {
                if (IsStale(generation, token))
                {
                    return;
                }

                SetStatus($"正在解析 {index + 1}/{lines.Count} …");

                try
                {
                    var link = await _session.ParseLinkAsync(lines[index], token);
                    if (IsStale(generation, token))
                    {
                        return;
                    }

                    if (!keys.Add(LinkKey(link)))
                    {
                        continue;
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

                    ParsedItems.Add(item);
                    _ = item.LoadCoverThumbnailAsync(token);

                    if (mode != ExtractMode.Cover)
                    {
                        SetStatus($"正在读取画质 {index + 1}/{lines.Count} …");
                        await item.ProbeQualitiesAsync(token);
                    }

                    succeeded++;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    failed++;
                    firstError ??= ex.Message;
                }
            }

            if (IsStale(generation, token))
            {
                return;
            }

            var truncatedHint = truncated ? $"（超过 {LinkInputNormalizer.MaxItems} 条的部分已忽略）" : string.Empty;
            SetStatus(failed == 0
                ? $"解析完成，共 {succeeded} 条{truncatedHint}。"
                : $"成功 {succeeded} 条，失败 {failed} 条：{firstError}{truncatedHint}");
        }
        finally
        {
            _parseInProgress = false;
        }
    }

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
        foreach (var item in ParsedItems)
        {
            action(item);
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
        if (e.PropertyName is nameof(ParsedVideoViewModel.SelectedCount)
            or nameof(ParsedVideoViewModel.SelectionSummary))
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