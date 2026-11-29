using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;
using BiliExtractor.Core.Services;
using BiliExtractor.Desktop.Models;
using BiliExtractor.Desktop.Services;
using BiliExtractor.Desktop.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BiliExtractor.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly BiliSession _session;
    private readonly DownloadEngine _engine;
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private readonly IThumbnailService _thumbnailService;
    private bool _disposed;

    public MainWindowViewModel(
        BiliSession session,
        DownloadEngine engine,
        SettingsService settingsService,
        AppSettings settings,
        IThumbnailService thumbnailService)
    {
        _session = session;
        _engine = engine;
        _settingsService = settingsService;
        _settings = settings;
        _thumbnailService = thumbnailService;

        _downloadDirectory = settings.DownloadDirectory;
        _selectedMode = settings.Mode;

        Queue = new DownloadQueueViewModel(
            engine,
            message => StatusMessage = message,
            OpenTaskFile,
            OpenTaskDirectory);
        Queue.PropertyChanged += OnQueuePropertyChanged;

        ParsedItems.CollectionChanged += OnParsedItemsChanged;
    }

    public DownloadQueueViewModel Queue { get; }

    public ObservableCollection<ParsedVideoViewModel> ParsedItems { get; } = new();

    public ObservableCollection<DownloadTaskViewModel> Tasks => Queue.Tasks;

    public ObservableCollection<DownloadTaskViewModel> VisibleTasks => Queue.VisibleTasks;

    public IDesktopWindowService? WindowService { get; private set; }

    public string BatchHint => $"每行一个链接，最多 {LinkInputNormalizer.MaxItems} 条，自动去重";

    [ObservableProperty]
    private string _inputText = string.Empty;

    [ObservableProperty]
    private string _downloadDirectory;

    [ObservableProperty]
    private ExtractMode _selectedMode;

    [ObservableProperty]
    private string _statusMessage = "粘贴 B 站链接，选择模式后点击「解析链接」。";

    [ObservableProperty]
    private string _loginStatusText = "游客模式";

    [ObservableProperty]
    private bool _isLoggedIn;

    [ObservableProperty]
    private bool _isBusy;

    public bool IsVideoMode
    {
        get => SelectedMode == ExtractMode.Video;
        set
        {
            if (value)
            {
                SelectedMode = ExtractMode.Video;
            }
        }
    }

    public bool IsAudioMode
    {
        get => SelectedMode == ExtractMode.Audio;
        set
        {
            if (value)
            {
                SelectedMode = ExtractMode.Audio;
            }
        }
    }

    public bool IsCoverMode
    {
        get => SelectedMode == ExtractMode.Cover;
        set
        {
            if (value)
            {
                SelectedMode = ExtractMode.Cover;
            }
        }
    }

    public bool IsLightTheme
    {
        get => _settings.Theme == AppTheme.Light;
        set
        {
            if (value)
            {
                SetTheme(AppTheme.Light);
            }
        }
    }

    public bool IsDarkTheme
    {
        get => _settings.Theme == AppTheme.Dark;
        set
        {
            if (value)
            {
                SetTheme(AppTheme.Dark);
            }
        }
    }

    public int ParsedItemCount => ParsedItems.Count;

    public bool HasParsedItems => ParsedItems.Count > 0;

    public bool HasMultipleParsedItems => ParsedItems.Count > 1;

    public bool HasParsedBatchActions => ParsedTotalEpisodeCount > 1;

    public int ParsedSelectedEpisodeCount => ParsedItems.Sum(item => item.SelectedCount);

    public int ParsedTotalEpisodeCount => ParsedItems.Sum(item => item.Episodes.Count);

    public string ParsedSelectionSummary => $"已选 {ParsedSelectedEpisodeCount}/{ParsedTotalEpisodeCount} 集";

    public int TaskCount => Queue.TaskCount;

    public int ActiveTaskCount => Queue.ActiveTaskCount;

    public int CompletedTaskCount => Queue.CompletedTaskCount;

    public int FailedTaskCount => Queue.FailedTaskCount;

    public int CanceledTaskCount => Queue.CanceledTaskCount;

    public bool HasActiveTasks => Queue.HasActiveTasks;

    public bool HasCompletedTasks => Queue.HasCompletedTasks;

    public bool HasFailedTasks => Queue.HasFailedTasks;

    public bool HasCanceledTasks => Queue.HasCanceledTasks;

    public string ParsedHeader => $"解析结果 · {ParsedItems.Count} 条";

    public bool HasNoParsedItems => ParsedItems.Count == 0;

    public string TaskHeader => Queue.TaskHeader;

    public string TaskStatsText => Queue.TaskStatsText;

    public bool HasVisibleTasks => Queue.HasVisibleTasks;

    public bool HasNoVisibleTasks => Queue.HasNoVisibleTasks;

    public string TaskEmptyTitle => Queue.TaskEmptyTitle;

    public string TaskEmptyDescription => Queue.TaskEmptyDescription;

    public IRelayCommand CancelAllCommand => Queue.CancelAllCommand;

    public IRelayCommand ClearCompletedCommand => Queue.ClearCompletedCommand;

    public IRelayCommand ClearFailedCommand => Queue.ClearFailedCommand;

    public IRelayCommand ClearCanceledCommand => Queue.ClearCanceledCommand;

    public bool IsQueueFilterAll
    {
        get => Queue.IsQueueFilterAll;
        set => Queue.IsQueueFilterAll = value;
    }

    public bool IsQueueFilterActive
    {
        get => Queue.IsQueueFilterActive;
        set => Queue.IsQueueFilterActive = value;
    }

    public bool IsQueueFilterCompleted
    {
        get => Queue.IsQueueFilterCompleted;
        set => Queue.IsQueueFilterCompleted = value;
    }

    public bool IsQueueFilterFailed
    {
        get => Queue.IsQueueFilterFailed;
        set => Queue.IsQueueFilterFailed = value;
    }

    public bool IsQueueFilterCanceled
    {
        get => Queue.IsQueueFilterCanceled;
        set => Queue.IsQueueFilterCanceled = value;
    }

    public void AttachWindowService(IDesktopWindowService windowService) => WindowService = windowService;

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

    private void NotifyParsedSelectionChanged()
    {
        OnPropertyChanged(nameof(ParsedSelectedEpisodeCount));
        OnPropertyChanged(nameof(ParsedTotalEpisodeCount));
        OnPropertyChanged(nameof(ParsedSelectionSummary));
    }

    public async Task InitializeAsync()
    {
        try
        {
            if (!await _session.RestoreAsync())
            {
                return;
            }

            var user = await _session.GetCurrentUserAsync();
            if (user is null)
            {
                await _session.LogoutAsync();
                return;
            }

            IsLoggedIn = true;
            LoginStatusText = $"已登录 · {user.Name}";
        }
        catch (BiliException ex)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        SetTheme(IsDarkTheme ? AppTheme.Light : AppTheme.Dark);
    }

    [RelayCommand]
    private async Task OpenSettingsAsync()
    {
        if (WindowService is not null)
        {
            await WindowService.ShowSettingsAsync(this);
        }
    }

    private void SetTheme(AppTheme theme)
    {
        if (_settings.Theme == theme)
        {
            return;
        }

        _settings.Theme = theme;
        _settingsService.Save(_settings);
        ThemeService.Apply(theme);

        OnPropertyChanged(nameof(IsLightTheme));
        OnPropertyChanged(nameof(IsDarkTheme));
    }

    [RelayCommand]
    private async Task ParseAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var lines = LinkInputNormalizer.Normalize(InputText, out var truncated);
        if (lines.Count == 0)
        {
            StatusMessage = "请输入至少一条 B 站链接。";
            return;
        }

        IsBusy = true;
        ReleaseParsedThumbnails(ParsedItems);
        UnsubscribeParsedItems(ParsedItems);
        ParsedItems.Clear();

        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var succeeded = 0;
        var failed = 0;
        string? firstError = null;

        try
        {
            for (var index = 0; index < lines.Count; index++)
            {
                StatusMessage = $"正在解析 {index + 1}/{lines.Count} …";

                try
                {
                    var link = await _session.ParseLinkAsync(lines[index]);
                    if (!keys.Add(LinkKey(link)))
                    {
                        continue;
                    }

                    var metadata = await _session.Api.ResolveAsync(link);
                    var item = new ParsedVideoViewModel(_session, link, metadata, _thumbnailService, AddToQueueAsync)
                    {
                        Mode = SelectedMode,
                    };

                    ParsedItems.Add(item);
                    _ = item.LoadCoverThumbnailAsync();

                    if (SelectedMode != ExtractMode.Cover)
                    {
                        StatusMessage = $"正在读取画质 {index + 1}/{lines.Count} …";
                        await item.ProbeQualitiesAsync();
                    }

                    succeeded++;
                }
                catch (Exception ex)
                {
                    failed++;
                    firstError ??= ex.Message;
                }
            }

            var truncatedHint = truncated ? $"（超过 {LinkInputNormalizer.MaxItems} 条的部分已忽略）" : string.Empty;
            StatusMessage = failed == 0
                ? $"解析完成，共 {succeeded} 条{truncatedHint}。"
                : $"成功 {succeeded} 条，失败 {failed} 条：{firstError}{truncatedHint}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ClearInput()
    {
        InputText = string.Empty;
        StatusMessage = "已清空输入。";
    }

    [RelayCommand]
    private async Task ChooseFolderAsync()
    {
        if (WindowService is null)
        {
            return;
        }

        var folder = await WindowService.PickFolderAsync();
        if (!string.IsNullOrWhiteSpace(folder))
        {
            DownloadDirectory = folder;
            StatusMessage = $"保存目录已设为：{folder}";
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (WindowService is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(DownloadDirectory);
            WindowService.OpenFolder(DownloadDirectory);
        }
        catch (Exception ex)
        {
            StatusMessage = $"无法打开保存目录：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task LoginAsync()
    {
        if (WindowService is null)
        {
            return;
        }

        LoginResult? result;
        try
        {
            result = await WindowService.ShowLoginAsync(_session);
        }
        catch (Exception ex)
        {
            StatusMessage = $"打开登录窗口失败：{ex.Message}";
            return;
        }

        if (result is not { Succeeded: true })
        {
            return;
        }

        IsLoggedIn = true;
        LoginStatusText = string.IsNullOrWhiteSpace(result.User?.Name)
            ? "已登录"
            : $"已登录 · {result.User!.Name}";
        StatusMessage = "登录成功，正在刷新画质选项…";
        await RefreshParsedQualitiesAsync();
        StatusMessage = "登录成功，画质选项已刷新。";
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        await _session.LogoutAsync();
        IsLoggedIn = false;
        LoginStatusText = "游客模式";
        StatusMessage = "已退出登录，正在恢复游客画质…";
        await RefreshParsedQualitiesAsync();
        StatusMessage = "已退出登录。";
    }

    public void SaveWindowState(double width, double height, double x, double y, bool maximized)
    {
        _settings.WindowWidth = width;
        _settings.WindowHeight = height;
        _settings.IsMaximized = maximized;

        if (!maximized)
        {
            _settings.WindowX = x;
            _settings.WindowY = y;
        }

        _settingsService.Save(_settings);
    }

    private async Task AddToQueueAsync(ParsedVideoViewModel parsed)
    {
        if (IsBusy)
        {
            StatusMessage = "正在处理其他任务，请稍候。";
            return;
        }

        IsBusy = true;

        try
        {
            var requests = await parsed.BuildRequestsAsync(SelectedMode, DownloadDirectory);
            var (added, skipped) = Queue.AddRequests(requests);

            StatusMessage = skipped > 0
                ? $"已加入 {added} 个任务，跳过 {skipped} 个重复任务。"
                : added > 0
                    ? $"已加入 {added} 个下载任务。"
                    : "没有可加入的任务。";
        }
        catch (BiliException ex)
        {
            parsed.ErrorMessage = ex.Message;
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            StatusMessage = $"加入下载队列失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OpenTaskFile(string path)
    {
        if (WindowService is null)
        {
            StatusMessage = "窗口服务不可用，无法打开文件。";
            return;
        }

        StatusMessage = WindowService.TryOpenFile(path, out var error)
            ? "已在资源管理器中定位文件。"
            : error ?? "无法打开文件。";
    }

    private void OpenTaskDirectory(string path)
    {
        if (WindowService is null)
        {
            StatusMessage = "窗口服务不可用，无法打开目录。";
            return;
        }

        StatusMessage = WindowService.TryOpenDirectory(path, out var error)
            ? "已打开下载目录。"
            : error ?? "无法打开下载目录。";
    }

    private async Task RefreshParsedQualitiesAsync()
    {
        foreach (var item in ParsedItems.ToList())
        {
            try
            {
                await item.RefreshQualitiesAsync();
            }
            catch (BiliException ex)
            {
                item.ErrorMessage = ex.Message;
            }
        }
    }

    private static void ReleaseParsedThumbnails(IEnumerable<ParsedVideoViewModel> items)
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

    private void OnQueuePropertyChanged(object? sender, PropertyChangedEventArgs e)
        => OnPropertyChanged(e.PropertyName);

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

    private void UnsubscribeParsedItems(IEnumerable<ParsedVideoViewModel> items)
    {
        foreach (var item in items)
        {
            item.PropertyChanged -= OnParsedItemPropertyChanged;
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

    partial void OnSelectedModeChanged(ExtractMode value)
    {
        OnPropertyChanged(nameof(IsVideoMode));
        OnPropertyChanged(nameof(IsAudioMode));
        OnPropertyChanged(nameof(IsCoverMode));

        foreach (var item in ParsedItems)
        {
            item.Mode = value;
        }

        _settings.Mode = value;
        _settingsService.Save(_settings);

        if (value != ExtractMode.Cover)
        {
            foreach (var item in ParsedItems.Where(
                parsed => parsed.VideoQualities.Count == 0 && parsed.AudioQualities.Count == 0 && !parsed.IsProbing))
            {
                _ = item.ProbeQualitiesAsync();
            }
        }
    }

    partial void OnDownloadDirectoryChanged(string value)
    {
        _settings.DownloadDirectory = value;
        _settingsService.Save(_settings);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Queue.PropertyChanged -= OnQueuePropertyChanged;
        Queue.Dispose();
        UnsubscribeParsedItems(ParsedItems);

        ReleaseParsedThumbnails(ParsedItems);
        _engine.Dispose();
        _session.Dispose();

        if (_thumbnailService is IDisposable thumbnailService)
        {
            thumbnailService.Dispose();
        }
    }
}