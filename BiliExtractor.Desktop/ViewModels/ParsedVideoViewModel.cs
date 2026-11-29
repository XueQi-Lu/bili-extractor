using System.Collections.ObjectModel;
using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BiliExtractor.Desktop.ViewModels;

public sealed partial class ParsedVideoViewModel : ObservableObject
{
    private readonly BiliSession _session;
    private readonly IThumbnailService _thumbnailService;
    private readonly Func<ParsedVideoViewModel, Task> _addToQueue;
    private readonly Dictionary<long, PlaybackInfo> _playbackCache = new();
    private bool _suppressSelectionNotifications;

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
            Episodes[0].IsSelected = true;
        }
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
                160,
                90,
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

    public async Task ProbeQualitiesAsync(CancellationToken cancellationToken = default)
    {
        if (Mode == ExtractMode.Cover || Episodes.Count == 0)
        {
            return;
        }

        IsProbing = true;
        ErrorMessage = null;
        Notice = null;

        try
        {
            var target = Episodes.FirstOrDefault(episode => episode.IsSelected) ?? Episodes[0];
            var playback = await GetPlaybackAsync(target.Episode, cancellationToken);
            ApplyPlayback(playback);
        }
        catch (BiliException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"读取画质失败：{ex.Message}";
        }
        finally
        {
            IsProbing = false;
        }
    }

    public async Task RefreshQualitiesAsync(CancellationToken cancellationToken = default)
    {
        _playbackCache.Clear();
        await ProbeQualitiesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DownloadRequest>> BuildRequestsAsync(
        ExtractMode mode,
        string downloadDirectory,
        CancellationToken cancellationToken = default)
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

        var requests = new List<DownloadRequest>(selected.Count);

        foreach (var episode in selected)
        {
            var playback = await GetPlaybackAsync(episode, cancellationToken);

            if (mode == ExtractMode.Audio)
            {
                requests.Add(DownloadRequestFactory.FromAudio(
                    Metadata,
                    episode,
                    playback,
                    SelectedAudio?.Id,
                    downloadDirectory));
                continue;
            }

            var requestedQualityId = SelectedQuality?.Id ?? playback.DefaultQualityId;
            var quality = playback.VideoQualities.FirstOrDefault(option => option.Id == requestedQualityId)
                ?? playback.VideoQualities.FirstOrDefault(option => option.IsDefault)
                ?? playback.VideoQualities.FirstOrDefault()
                ?? throw new BiliException(BiliErrorKind.Unsupported, "当前分集没有可下载的清晰度。");

            if (quality.StreamMode == StreamMode.Dash)
            {
                requests.Add(DownloadRequestFactory.FromPlayback(
                    Metadata,
                    episode,
                    playback,
                    quality.Id,
                    audioId: null,
                    downloadDirectory));
            }
            else if (quality.Id == playback.DefaultQualityId && playback.MergedVideoUrls.Count > 0)
            {
                requests.Add(DownloadRequestFactory.FromPlayback(
                    Metadata,
                    episode,
                    playback,
                    quality.Id,
                    audioId: null,
                    downloadDirectory));
            }
            else
            {
                var url = await _session.Api.GetMergedVideoUrlAsync(Link, episode, quality.Id, cancellationToken);
                requests.Add(DownloadRequest.Video(
                    Metadata.Title,
                    quality.Label,
                    url,
                    episode,
                    downloadDirectory));
            }
        }

        return requests;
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
        if (_playbackCache.TryGetValue(episode.Cid, out var cached))
        {
            return cached;
        }

        var playback = await _session.Api.ProbePlaybackAsync(Link, episode, cancellationToken);
        _playbackCache[episode.Cid] = playback;
        return playback;
    }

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
}