using System.Collections.ObjectModel;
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
    private readonly CancellationTokenSource _lifetime = new();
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
        Parsing = new VideoParsingViewModel(
            session,
            thumbnailService,
            AddToQueueAsync,
            message => StatusMessage = message);
        Account = new AccountSessionViewModel(
            session,
            ShowLoginAsync,
            () => Parsing.RefreshQualitiesAsync(),
            message => StatusMessage = message);
        Update = new UpdateViewModel(
            _settings,
            _settingsService,
            () => WindowService?.ShutdownForUpdate());

        Queue.PropertyChanged += OnQueuePropertyChanged;
        Parsing.PropertyChanged += OnParsingPropertyChanged;
        Account.PropertyChanged += OnAccountPropertyChanged;
    }

    public DownloadQueueViewModel Queue { get; }

    public VideoParsingViewModel Parsing { get; }

    public AccountSessionViewModel Account { get; }

    public UpdateViewModel Update { get; }

    public ObservableCollection<ParsedVideoViewModel> ParsedItems => Parsing.ParsedItems;

    public ObservableCollection<DownloadTaskViewModel> Tasks => Queue.Tasks;

    public ObservableCollection<DownloadTaskViewModel> VisibleTasks => Queue.VisibleTasks;

    public IDesktopWindowService? WindowService { get; private set; }

    public string BatchHint => $"每行一个链接，最多 {LinkInputNormalizer.MaxItems} 条，自动去重";

    public string RepositoryUrl => "https://github.com/XueQi-Lu/bili-extractor";

    public string AuthorSummaryText => "作者：XueQi-Lu · MIT License";

    public string AuthorDetailText => "作者 / 维护者：XueQi-Lu（原项目 ailciat） · 开源协议：MIT License";

    public string DisclaimerText =>
        "1. 本工具仅供个人学习与技术研究，不得用于商业牟利或违法活动。\n"
        + "2. 下载内容的著作权归原作者及哔哩哔哩平台所有；本工具不托管、不分发第三方内容。\n"
        + "3. 请遵守《中华人民共和国著作权法》、B 站用户协议及所在地法律法规。\n"
        + "4. 扫码登录与高频请求可能触发平台风控，相关风险由使用者自行承担。\n"
        + "5. 软件按“原样”提供，不对下载失败、数据丢失或设备损坏承担担保责任。\n"
        + "6. 本项目为独立开发，与哔哩哔哩官方无关联、授权或背书。";

    [ObservableProperty]
    private string _inputText = string.Empty;

    [ObservableProperty]
    private string _downloadDirectory;

    [ObservableProperty]
    private ExtractMode _selectedMode;

    [ObservableProperty]
    private string _statusMessage = "粘贴 B 站链接，选择模式后点击「解析链接」。";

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

    public bool IsSystemTheme
    {
        get => _settings.Theme == AppTheme.System;
        set
        {
            if (value)
            {
                SetTheme(AppTheme.System);
            }
        }
    }

    public bool IsCodecAuto
    {
        get => _settings.PreferredVideoCodec == VideoCodecPreference.Auto;
        set
        {
            if (value)
            {
                SetPreferredVideoCodec(VideoCodecPreference.Auto);
            }
        }
    }

    public bool IsCodecAvc
    {
        get => _settings.PreferredVideoCodec == VideoCodecPreference.Avc;
        set
        {
            if (value)
            {
                SetPreferredVideoCodec(VideoCodecPreference.Avc);
            }
        }
    }

    public bool IsCodecHevc
    {
        get => _settings.PreferredVideoCodec == VideoCodecPreference.Hevc;
        set
        {
            if (value)
            {
                SetPreferredVideoCodec(VideoCodecPreference.Hevc);
            }
        }
    }

    public bool IsCodecAv1
    {
        get => _settings.PreferredVideoCodec == VideoCodecPreference.Av1;
        set
        {
            if (value)
            {
                SetPreferredVideoCodec(VideoCodecPreference.Av1);
            }
        }
    }

    public int ParsedItemCount => Parsing.ParsedItemCount;

    public bool HasParsedItems => Parsing.HasParsedItems;

    public bool HasMultipleParsedItems => Parsing.HasMultipleParsedItems;

    public bool HasParsedBatchActions => Parsing.HasParsedBatchActions;

    public int ParsedSelectedEpisodeCount => Parsing.ParsedSelectedEpisodeCount;

    public int ParsedTotalEpisodeCount => Parsing.ParsedTotalEpisodeCount;

    public string ParsedSelectionSummary => Parsing.ParsedSelectionSummary;

    public string ParsedHeader => Parsing.ParsedHeader;

    public bool HasNoParsedItems => Parsing.HasNoParsedItems;

    public bool IsParsing => Parsing.IsParsing;

    public bool CanAddAllSelectedToQueue
        => !IsBusy
            && HasParsedItems
            && (SelectedMode == ExtractMode.Cover || ParsedSelectedEpisodeCount > 0);

    public string AddAllSelectedButtonText
    {
        get
        {
            if (SelectedMode == ExtractMode.Cover)
            {
                return ParsedItemCount > 1 ? $"全部加入队列 ({ParsedItemCount})" : "全部加入队列";
            }

            var count = ParsedSelectedEpisodeCount;
            return count > 0 ? $"全部加入队列 ({count})" : "全部加入队列";
        }
    }

    public IRelayCommand SelectAllParsedCommand => Parsing.SelectAllParsedCommand;

    public IRelayCommand SelectNoneParsedCommand => Parsing.SelectNoneParsedCommand;

    public IRelayCommand SelectInvertParsedCommand => Parsing.SelectInvertParsedCommand;

    public bool IsLoggedIn => Account.IsLoggedIn;

    public string LoginStatusText => Account.LoginStatusText;

    public IAsyncRelayCommand LoginCommand => Account.LoginCommand;

    public IAsyncRelayCommand LogoutCommand => Account.LogoutCommand;

    public int TaskCount => Queue.TaskCount;

    public int ActiveTaskCount => Queue.ActiveTaskCount;

    public int CompletedTaskCount => Queue.CompletedTaskCount;

    public int FailedTaskCount => Queue.FailedTaskCount;

    public int CanceledTaskCount => Queue.CanceledTaskCount;

    public bool HasActiveTasks => Queue.HasActiveTasks;

    public bool HasCompletedTasks => Queue.HasCompletedTasks;

    public bool HasFailedTasks => Queue.HasFailedTasks;

    public bool HasCanceledTasks => Queue.HasCanceledTasks;

    public string TaskHeader => Queue.TaskHeader;

    public string TaskStatsText => Queue.TaskStatsText;

    public string QueueLiveSummaryText => Queue.QueueLiveSummaryText;

    public bool HasQueueLiveSummary => Queue.HasQueueLiveSummary;

    public bool NeedsCloseConfirmation => Queue.HasActiveTasks || Update.IsDownloading;

    public string CloseConfirmationMessage
        => Update.IsDownloading && Queue.HasActiveTasks
            ? $"当前有 {Queue.ActiveTaskCount} 个下载任务和软件更新正在进行，退出将中断它们。确定要关闭吗？"
            : Update.IsDownloading
                ? "正在下载软件更新，退出将中断本次更新下载。确定要关闭吗？"
                : $"当前有 {Queue.ActiveTaskCount} 个下载任务正在进行，退出将取消当前下载。确定要关闭吗？";

    public bool HasVisibleTasks => Queue.HasVisibleTasks;

    public bool HasNoVisibleTasks => Queue.HasNoVisibleTasks;

    public string TaskEmptyTitle => Queue.TaskEmptyTitle;

    public string TaskEmptyDescription => Queue.TaskEmptyDescription;

    public IRelayCommand CancelAllCommand => Queue.CancelAllCommand;

    public IRelayCommand RetryAllFailedCommand => Queue.RetryAllFailedCommand;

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

    public Task InitializeAsync() => Account.InitializeAsync();

    public Task RunStartupUpdateCheckAsync() => Update.CheckOnStartupAsync();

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

    [RelayCommand]
    private void OpenRepository() => WindowService?.OpenUrl(RepositoryUrl);

    [RelayCommand]
    private async Task OpenAboutAsync()
    {
        if (WindowService is not null)
        {
            await WindowService.ShowAboutAsync(
                Update.CurrentVersionText,
                AuthorDetailText,
                RepositoryUrl,
                DisclaimerText);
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
        OnPropertyChanged(nameof(IsSystemTheme));
    }

    private void SetPreferredVideoCodec(VideoCodecPreference codec)
    {
        if (_settings.PreferredVideoCodec == codec)
        {
            return;
        }

        _settings.PreferredVideoCodec = codec;
        _settingsService.Save(_settings);

        OnPropertyChanged(nameof(IsCodecAuto));
        OnPropertyChanged(nameof(IsCodecAvc));
        OnPropertyChanged(nameof(IsCodecHevc));
        OnPropertyChanged(nameof(IsCodecAv1));
    }

    [RelayCommand]
    private void OpenLogDirectory()
    {
        if (WindowService is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(AppLogger.LogDirectory);
            WindowService.OpenFolder(AppLogger.LogDirectory);
        }
        catch (Exception ex)
        {
            StatusMessage = $"无法打开日志目录：{ex.Message}";
        }
    }

    private bool CanParse() => !IsBusy && !IsParsing;

    [RelayCommand(CanExecute = nameof(CanParse))]
    private async Task ParseAsync()
    {
        if (IsBusy || _disposed)
        {
            return;
        }

        IsBusy = true;

        try
        {
            await Parsing.ParseAsync(InputText, SelectedMode, _lifetime.Token);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanParse))]
    private async Task PasteAndParseAsync()
    {
        if (IsBusy || _disposed)
        {
            return;
        }

        if (WindowService is null)
        {
            StatusMessage = "剪贴板服务暂不可用。";
            return;
        }

        var clipboardText = await WindowService.ReadClipboardTextAsync();
        var trimmed = clipboardText?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            StatusMessage = "剪贴板为空，请先复制 B 站链接。";
            return;
        }

        InputText = trimmed;
        await ParseAsync();
    }

    private bool CanCancelParse() => IsParsing;

    [RelayCommand(CanExecute = nameof(CanCancelParse))]
    private void CancelParse()
    {
        Parsing.CancelParse();
    }

    [RelayCommand(CanExecute = nameof(CanAddAllSelectedToQueue))]
    private async Task AddAllSelectedToQueueAsync()
    {
        if (_disposed || IsBusy)
        {
            return;
        }

        var targets = SelectedMode == ExtractMode.Cover
            ? ParsedItems.ToList()
            : ParsedItems.Where(item => item.SelectedCount > 0).ToList();

        if (targets.Count == 0)
        {
            StatusMessage = "请先选择至少一个视频或分集。";
            return;
        }

        IsBusy = true;
        try
        {
            var allRequests = new List<DownloadRequest>();
            var failedVideos = 0;
            string? firstError = null;

            foreach (var parsed in targets)
            {
                if (_disposed)
                {
                    return;
                }

                try
                {
                    var requests = await parsed.BuildRequestsAsync(
                        SelectedMode,
                        DownloadDirectory,
                        _lifetime.Token,
                        _settings.PreferredVideoCodec);
                    allRequests.AddRange(requests);
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
                {
                    return;
                }
                catch (BiliException ex)
                {
                    parsed.ErrorMessage = ex.Message;
                    failedVideos++;
                    firstError ??= ex.Message;
                }
                catch (Exception ex)
                {
                    failedVideos++;
                    firstError ??= ex.Message;
                }
            }

            if (_disposed)
            {
                return;
            }

            var (added, skipped) = allRequests.Count > 0
                ? Queue.AddRequests(allRequests)
                : (0, 0);

            if (failedVideos > 0)
            {
                StatusMessage = added > 0
                    ? $"已加入 {added} 个任务（跳过 {skipped} 个重复），另有 {failedVideos} 条获取地址失败：{firstError}"
                    : $"加入队列失败（{failedVideos} 条失败）：{firstError}";
            }
            else
            {
                StatusMessage = skipped > 0
                    ? $"已加入 {added} 个任务，跳过 {skipped} 个重复任务。"
                    : added > 0
                        ? $"已将 {added} 个任务加入下载队列。"
                        : "没有可加入的任务。";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public int AppendDroppedLinks(IEnumerable<string> rawEntries)
    {
        var existing = LinkInputNormalizer.Normalize(InputText, out _);
        var combined = string.Join(Environment.NewLine, existing.Concat(rawEntries));
        var normalized = LinkInputNormalizer.Normalize(combined, out var truncated);
        var addedCount = Math.Max(0, normalized.Count - existing.Count);

        if (normalized.Count > 0)
        {
            InputText = string.Join(Environment.NewLine, normalized);
            StatusMessage = addedCount > 0
                ? truncated
                    ? $"已拖入 {addedCount} 条链接（已达上限 {LinkInputNormalizer.MaxItems} 条）。"
                    : $"已拖入 {addedCount} 条链接，点击「解析链接」或按 Ctrl+Enter 开始解析。"
                : "拖入的链接已在输入框中。";
        }

        return addedCount;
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
        if (_disposed)
        {
            return;
        }

        if (IsBusy)
        {
            StatusMessage = "正在处理其他任务，请稍候。";
            return;
        }

        IsBusy = true;

        try
        {
            var requests = await parsed.BuildRequestsAsync(
                SelectedMode,
                DownloadDirectory,
                _lifetime.Token,
                _settings.PreferredVideoCodec);

            if (_disposed)
            {
                return;
            }

            var (added, skipped) = Queue.AddRequests(requests);

            StatusMessage = skipped > 0
                ? $"已加入 {added} 个任务，跳过 {skipped} 个重复任务。"
                : added > 0
                    ? $"已加入 {added} 个下载任务。"
                    : "没有可加入的任务。";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // 窗口关闭时取消入队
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

    private Task<LoginResult?> ShowLoginAsync(BiliSession session)
        => WindowService is null
            ? Task.FromResult<LoginResult?>(null)
            : WindowService.ShowLoginAsync(session);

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

    private void OnQueuePropertyChanged(object? sender, PropertyChangedEventArgs e)
        => OnPropertyChanged(e.PropertyName);

    private void OnParsingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(e.PropertyName);

        if (e.PropertyName is nameof(VideoParsingViewModel.HasParsedItems)
            or nameof(VideoParsingViewModel.ParsedItemCount)
            or nameof(VideoParsingViewModel.ParsedSelectedEpisodeCount)
            or nameof(VideoParsingViewModel.IsParsing))
        {
            NotifyBatchActionsChanged();
        }
    }

    private void OnAccountPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => OnPropertyChanged(e.PropertyName);

    partial void OnIsBusyChanged(bool value) => NotifyBatchActionsChanged();

    private void NotifyBatchActionsChanged()
    {
        OnPropertyChanged(nameof(CanAddAllSelectedToQueue));
        OnPropertyChanged(nameof(AddAllSelectedButtonText));
        ParseCommand.NotifyCanExecuteChanged();
        PasteAndParseCommand.NotifyCanExecuteChanged();
        CancelParseCommand.NotifyCanExecuteChanged();
        AddAllSelectedToQueueCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedModeChanged(ExtractMode value)
    {
        OnPropertyChanged(nameof(IsVideoMode));
        OnPropertyChanged(nameof(IsAudioMode));
        OnPropertyChanged(nameof(IsCoverMode));
        NotifyBatchActionsChanged();

        Parsing.ApplyMode(value);

        _settings.Mode = value;
        _settingsService.Save(_settings);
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
        _lifetime.Cancel();

        Queue.PropertyChanged -= OnQueuePropertyChanged;
        Queue.Dispose();

        Parsing.PropertyChanged -= OnParsingPropertyChanged;
        Parsing.Dispose();

        Account.PropertyChanged -= OnAccountPropertyChanged;
        Account.Dispose();
        Update.Dispose();

        _lifetime.Dispose();
        _engine.Dispose();
        _session.Dispose();

        if (_thumbnailService is IDisposable thumbnailService)
        {
            thumbnailService.Dispose();
        }
    }
}