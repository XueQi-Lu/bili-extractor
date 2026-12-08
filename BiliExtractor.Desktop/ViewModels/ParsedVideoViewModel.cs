using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BiliExtractor.Desktop.ViewModels;

public sealed partial class ParsedVideoViewModel : ObservableObject, IDisposable
{
    private const int MaxEpisodeResolveConcurrency = 3;
    private static readonly TimeSpan PlaybackCacheTtl = TimeSpan.FromMinutes(20);

    private readonly BiliSession _session;
    private readonly IThumbnailService _thumbnailService;
    private readonly Func<ParsedVideoViewModel, Task> _addToQueue;
    private readonly ConcurrentDictionary<long, CachedPlayback> _playbackCache = new();
    private readonly object _probeGate = new();
    private ProbeOperation? _probeOperation;
    private TaskCompletionSource? _probeCompletion;
    private Task? _activeProbe;
    private int _probeVersion;
    private bool _suppressSelectionNotifications;
    private bool _disposed;

    public ParsedVideoViewModel(
        BiliSession session,
        BiliLink link,
        VideoMetadata metadata,
        IThumbnailService thumbnailService,
        Func<ParsedVideoViewModel, Task> addToQueue)
    {
        _session = session;
        _thumbnailService = thumbnailService;
        _addToQueue = addToQueue;
        Link = link;
        Metadata = metadata;

        foreach (var episode in metadata.Episodes)
        {
            Episodes.Add(new ParsedEpisodeViewModel(episode, OnEpisodeSelectionChanged));
        }

        if (Episodes.Count > 0)
        {
            var initial = SelectInitialEpisode(link, Episodes);
            initial.IsSelected = true;
        }
    }

    private static ParsedEpisodeViewModel SelectInitialEpisode(
        BiliLink link,
        IReadOnlyList<ParsedEpisodeViewModel> episodes)
    {
        if (link.Kind == LinkKind.BangumiEpisode && link.EpisodeId is long episodeId && episodeId > 0)
        {
            var byEpisodeId = episodes.FirstOrDefault(item => item.Episode.EpisodeId == episodeId);
            if (byEpisodeId is not null)
            {
                return byEpisodeId;
            }
        }

        if (link.Kind == LinkKind.Video
            && !string.IsNullOrWhiteSpace(link.Bvid)
            && episodes.Any(item => !string.Equals(item.Episode.Bvid, link.Bvid, StringComparison.OrdinalIgnoreCase)))
        {
            var byBvid = episodes.FirstOrDefault(item =>
                string.Equals(item.Episode.Bvid, link.Bvid, StringComparison.OrdinalIgnoreCase));
            if (byBvid is not null)
            {
                return byBvid;
            }
        }

        if (link.Page is int page && page > 0)
        {
            var byIndex = episodes.FirstOrDefault(item => item.Episode.Index == page);
            if (byIndex is not null)
            {
                return byIndex;
            }

            if (page <= episodes.Count)
            {
                return episodes[page - 1];
            }
        }

        return episodes[0];
    }

    public BiliLink Link { get; }

    public VideoMetadata Metadata { get; }

    public ObservableCollection<ParsedEpisodeViewModel> Episodes { get; } = new();

    public ObservableCollection<QualityOption> VideoQualities { get; } = new();

    public ObservableCollection<AudioQualityOption> AudioQualities { get; } = new();

    [ObservableProperty]
    private QualityOption? _selectedQuality;

    [ObservableProperty]
    private AudioQualityOption? _selectedAudio;

    [ObservableProperty]
    private bool _isProbing;

    [ObservableProperty]
    private bool _isAdding;

    [ObservableProperty]
    private ExtractMode _mode = ExtractMode.Video;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _notice;

    [ObservableProperty]
    private string? _coverThumbnailPath;

    public async Task LoadCoverThumbnailAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(Metadata.CoverUrl))
        {
            return;
        }

        try
        {
            CoverThumbnailPath = await _thumbnailService.GetThumbnailAsync(
                Metadata.CoverUrl,
                256,
                144,
                cancellationToken);
        }
        catch (Exception)
        {
            // 缩略图失败不影响解析结果
        }
    }

    public string Title => string.IsNullOrWhiteSpace(Metadata.Title) ? "未命名视频" : Metadata.Title;

    public string InfoText
    {
        get
        {
            var duration = Metadata.Duration > TimeSpan.Zero
                ? $" · {TimeText.Format(Metadata.Duration)}"
                : string.Empty;
            return $"{Metadata.OwnerName} · {(Metadata.IsBangumi ? "番剧" : "视频")} · {Metadata.PageCount} 集{duration}";
        }
    }

    public int SelectedCount => Episodes.Count(episode => episode.IsSelected);

    public TimeSpan SelectedDuration =>
        Episodes.Where(episode => episode.IsSelected).Aggregate(TimeSpan.Zero, (sum, episode) => sum + episode.Episode.Duration);

    public string SelectionSummary => $"已选 {SelectedCount} 集 · 合计 {TimeText.Format(SelectedDuration)}";

    public string AddButtonText => Mode == ExtractMode.Cover ? "下载封面" : $"加入队列（{SelectedCount}）";

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool HasNotice => !string.IsNullOrWhiteSpace(Notice);

    public bool ShowEpisodes => Mode != ExtractMode.Cover;

    public bool ShowEpisodePanel => Mode != ExtractMode.Cover && Episodes.Count > 1;

    public bool ShowResultSelection => Mode != ExtractMode.Cover;

    public bool ShowEpisodeBatchActions => Episodes.Count > 1;

    public bool? ResultSelectionState
    {
        get
        {
            if (SelectedCount == 0)
            {
                return false;
            }

            return SelectedCount == Episodes.Count ? true : null;
        }
        set
        {
            BulkSelect(_ => value == true);
        }
    }

    public bool ShowVideoQuality => Mode == ExtractMode.Video;

    public bool ShowAudioQuality => Mode == ExtractMode.Audio;

    public Task ProbeQualitiesAsync(CancellationToken cancellationToken = default)
        => RequestProbeAsync(forceRefresh: false, cancellationToken);

    public Task RefreshQualitiesAsync(CancellationToken cancellationToken = default)
        => RequestProbeAsync(forceRefresh: true, cancellationToken);

    private Task RequestProbeAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        TaskCompletionSource completion;
        ProbeOperation operation;
        ProbeOperation? previous;
        int version;

        lock (_probeGate)
        {
            if (_disposed)
            {
                return Task.CompletedTask;
            }

            if (Mode == ExtractMode.Cover || Episodes.Count == 0)
            {
                if (forceRefresh)
                {
                    _playbackCache.Clear();
                }

                return Task.CompletedTask;
            }

            if (!forceRefresh && _activeProbe is { IsCompleted: false })
            {
                return _activeProbe;
            }

            if (forceRefresh)
            {
                _playbackCache.Clear();
            }

            previous = _probeOperation;
            operation = new ProbeOperation(cancellationToken);
            version = ++_probeVersion;
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _probeOperation = operation;
            _probeCompletion = completion;
            _activeProbe = completion.Task;

            IsProbing = true;
            ErrorMessage = null;
            Notice = null;
        }

        previous?.TryCancel();
        _ = RunProbeAsync(version, operation, completion);
        return completion.Task;
    }

    private async Task RunProbeAsync(
        int version,
        ProbeOperation operation,
        TaskCompletionSource completion)
    {
        try
        {
            var target = Episodes.FirstOrDefault(episode => episode.IsSelected) ?? Episodes[0];
            var playback = await _session.Api.ProbePlaybackAsync(Link, target.Episode, operation.Token);

            if (!IsCurrentProbe(version, operation))
            {
                return;
            }

            _playbackCache[target.Episode.Cid] = new CachedPlayback(playback, DateTimeOffset.UtcNow);
            ApplyPlayback(playback);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            // 新探测或释放取代了当前探测
        }
        catch (BiliException ex)
        {
            if (IsCurrentProbe(version, operation))
            {
                ErrorMessage = ex.Message;
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentProbe(version, operation))
            {
                ErrorMessage = $"读取画质失败：{ex.Message}";
            }
        }
        finally
        {
            FinishProbe(version, operation, completion);
        }
    }

    private bool IsCurrentProbe(int version, ProbeOperation operation)
    {
        lock (_probeGate)
        {
            return !_disposed
                && version == _probeVersion
                && ReferenceEquals(_probeOperation, operation);
        }
    }

    private void FinishProbe(
        int version,
        ProbeOperation operation,
        TaskCompletionSource completion)
    {
        bool current;
        lock (_probeGate)
        {
            current = !_disposed
                && version == _probeVersion
                && ReferenceEquals(_probeOperation, operation);

            if (current)
            {
                _probeOperation = null;
                _probeCompletion = null;
                _activeProbe = null;
                IsProbing = false;
            }
        }

        operation.Dispose();
        completion.TrySetResult();
    }

    public async Task<IReadOnlyList<DownloadRequest>> BuildRequestsAsync(
        ExtractMode mode,
        string downloadDirectory,
        CancellationToken cancellationToken = default,
        VideoCodecPreference codecPreference = VideoCodecPreference.Auto)
    {
        if (mode == ExtractMode.Cover)
        {
            return new[] { DownloadRequestFactory.FromCover(Metadata, downloadDirectory) };
        }

        var selected = Episodes
            .Where(episode => episode.IsSelected)
            .Select(episode => episode.Episode)
            .ToList();

        if (selected.Count == 0)
        {
            throw new BiliException(BiliErrorKind.Unsupported, "请至少选择一集。");
        }

        var selectedQualityId = SelectedQuality?.Id;
        var selectedAudioId = SelectedAudio?.Id;

        if (selected.Count == 1)
        {
            var single = await BuildEpisodeRequestAsync(
                selected[0],
                mode,
                downloadDirectory,
                selectedQualityId,
                selectedAudioId,
                codecPreference,
                cancellationToken);
            return new[] { single };
        }

        var ordered = new DownloadRequest[selected.Count];
        using var gate = new SemaphoreSlim(Math.Min(MaxEpisodeResolveConcurrency, selected.Count));
        var tasks = new Task[selected.Count];

        for (var index = 0; index < selected.Count; index++)
        {
            var episodeIndex = index;
            var episode = selected[index];
            tasks[index] = Task.Run(async () =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    ordered[episodeIndex] = await BuildEpisodeRequestAsync(
                        episode,
                        mode,
                        downloadDirectory,
                        selectedQualityId,
                        selectedAudioId,
                        codecPreference,
                        cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    gate.Release();
                }
            }, cancellationToken);
        }

        await Task.WhenAll(tasks);
        return ordered;
    }

    private async Task<DownloadRequest> BuildEpisodeRequestAsync(
        EpisodeItem episode,
        ExtractMode mode,
        string downloadDirectory,
        int? selectedQualityId,
        int? selectedAudioId,
        VideoCodecPreference codecPreference,
        CancellationToken cancellationToken)
    {
        var playback = await GetPlaybackAsync(episode, cancellationToken).ConfigureAwait(false);

        if (mode == ExtractMode.Audio)
        {
            return DownloadRequestFactory.FromAudio(
                Metadata,
                episode,
                playback,
                selectedAudioId,
                downloadDirectory);
        }

        var requestedQualityId = selectedQualityId ?? playback.DefaultQualityId;
        var quality = playback.VideoQualities.FirstOrDefault(option => option.Id == requestedQualityId)
            ?? playback.VideoQualities.FirstOrDefault(option => option.IsDefault)
            ?? playback.VideoQualities.FirstOrDefault()
            ?? throw new BiliException(BiliErrorKind.Unsupported, "当前分集没有可下载的清晰度。");

        if (quality.StreamMode == StreamMode.Dash)
        {
            return DownloadRequestFactory.FromPlayback(
                Metadata,
                episode,
                playback,
                quality.Id,
                audioId: null,
                downloadDirectory,
                codecPreference);
        }

        if (quality.Id == playback.DefaultQualityId && playback.MergedVideoUrls.Count > 0)
        {
            return DownloadRequestFactory.FromPlayback(
                Metadata,
                episode,
                playback,
                quality.Id,
                audioId: null,
                downloadDirectory);
        }

        var url = await _session.Api
            .GetMergedVideoUrlAsync(Link, episode, quality.Id, cancellationToken)
            .ConfigureAwait(false);
        return DownloadRequest.Video(
            Metadata.Title,
            quality.Label,
            url,
            episode,
            downloadDirectory);
    }

    public void SelectAllEpisodes() => BulkSelect(_ => true);

    public void SelectNoneEpisodes() => BulkSelect(_ => false);

    public void SelectInvertEpisodes() => BulkSelect(episode => !episode.IsSelected);

    [RelayCommand]
    private void SelectAll() => SelectAllEpisodes();

    [RelayCommand]
    private void SelectNone() => SelectNoneEpisodes();

    [RelayCommand]
    private void SelectInvert() => SelectInvertEpisodes();

    private void BulkSelect(Func<ParsedEpisodeViewModel, bool> selector)
    {
        _suppressSelectionNotifications = true;

        try
        {
            foreach (var episode in Episodes)
            {
                episode.IsSelected = selector(episode);
            }
        }
        finally
        {
            _suppressSelectionNotifications = false;
        }

        OnEpisodeSelectionChanged();
    }

    [RelayCommand(CanExecute = nameof(CanAddToQueue))]
    private async Task AddToQueueAsync()
    {
        IsAdding = true;
        AddToQueueCommand.NotifyCanExecuteChanged();

        try
        {
            await _addToQueue(this);
        }
        finally
        {
            IsAdding = false;
            AddToQueueCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanAddToQueue()
        => !IsAdding && (Mode == ExtractMode.Cover || SelectedCount > 0);

    private void OnEpisodeSelectionChanged()
    {
        if (_suppressSelectionNotifications)
        {
            return;
        }

        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedDuration));
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(ResultSelectionState));
        OnPropertyChanged(nameof(AddButtonText));
        AddToQueueCommand.NotifyCanExecuteChanged();
    }

    private async Task<PlaybackInfo> GetPlaybackAsync(EpisodeItem episode, CancellationToken cancellationToken)
    {
        if (_playbackCache.TryGetValue(episode.Cid, out var cached)
            && DateTimeOffset.UtcNow - cached.CachedAt < PlaybackCacheTtl)
        {
            return cached.Playback;
        }

        var playback = await _session.Api.ProbePlaybackAsync(Link, episode, cancellationToken).ConfigureAwait(false);
        _playbackCache[episode.Cid] = new CachedPlayback(playback, DateTimeOffset.UtcNow);
        return playback;
    }

    private sealed record CachedPlayback(PlaybackInfo Playback, DateTimeOffset CachedAt);

    private void ApplyPlayback(PlaybackInfo playback)
    {
        var previousQuality = SelectedQuality?.Id;
        var previousAudio = SelectedAudio?.Id;

        VideoQualities.Clear();
        foreach (var quality in playback.VideoQualities)
        {
            VideoQualities.Add(quality);
        }

        AudioQualities.Clear();
        foreach (var audio in playback.AudioQualities)
        {
            AudioQualities.Add(audio);
        }

        SelectedQuality = VideoQualities.FirstOrDefault(option => option.Id == previousQuality)
            ?? VideoQualities.FirstOrDefault(option => option.IsDefault)
            ?? VideoQualities.FirstOrDefault();

        SelectedAudio = AudioQualities.FirstOrDefault(option => option.Id == previousAudio)
            ?? AudioQualities.FirstOrDefault(option => option.IsDefault)
            ?? AudioQualities.FirstOrDefault();

        Notice = playback.Notice;
    }

    partial void OnModeChanged(ExtractMode value)
    {
        OnPropertyChanged(nameof(ShowEpisodes));
        OnPropertyChanged(nameof(ShowEpisodePanel));
        OnPropertyChanged(nameof(ShowResultSelection));
        OnPropertyChanged(nameof(ShowVideoQuality));
        OnPropertyChanged(nameof(ShowAudioQuality));
        OnPropertyChanged(nameof(AddButtonText));
        AddToQueueCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsAddingChanged(bool value) => AddToQueueCommand.NotifyCanExecuteChanged();

    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    partial void OnNoticeChanged(string? value) => OnPropertyChanged(nameof(HasNotice));

    public void Dispose()
    {
        TaskCompletionSource? completion;
        ProbeOperation? operation;

        lock (_probeGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _probeVersion++;
            operation = _probeOperation;
            completion = _probeCompletion;
            _probeOperation = null;
            _probeCompletion = null;
            _activeProbe = null;
        }

        operation?.TryCancel();
        IsProbing = false;
        completion?.TrySetResult();
    }

    private sealed class ProbeOperation
    {
        private readonly object _gate = new();
        private readonly CancellationTokenSource _cts;
        private bool _disposed;
        private bool _canceled;
        private int _cancelInProgress;

        public ProbeOperation(CancellationToken cancellationToken)
        {
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        public CancellationToken Token => _cts.Token;

        public bool IsCancellationRequested => _cts.IsCancellationRequested;

        public bool TryCancel()
        {
            lock (_gate)
            {
                if (_disposed || _canceled)
                {
                    return false;
                }

                _canceled = true;
                _cancelInProgress++;
            }

            try
            {
                _cts.Cancel();
                return true;
            }
            finally
            {
                bool dispose;
                lock (_gate)
                {
                    _cancelInProgress--;
                    dispose = _disposed && _cancelInProgress == 0;
                }

                if (dispose)
                {
                    _cts.Dispose();
                }
            }
        }

        public void Dispose()
        {
            bool dispose;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                dispose = _cancelInProgress == 0;
            }

            if (dispose)
            {
                _cts.Dispose();
            }
        }
    }
}