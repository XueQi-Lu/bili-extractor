using System.Collections.ObjectModel;
using Avalonia.Threading;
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
    private readonly Dictionary<string, DownloadTaskViewModel> _taskMap = new(StringComparer.Ordinal);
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

        ParsedItems.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ParsedItemCount));
            OnPropertyChanged(nameof(HasParsedItems));
            OnPropertyChanged(nameof(ParsedHeader));
            OnPropertyChanged(nameof(HasNoParsedItems));
        };
        Tasks.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(TaskCount));
            OnPropertyChanged(nameof(HasTasks));
            OnPropertyChanged(nameof(TaskHeader));
            OnPropertyChanged(nameof(HasNoTasks));
        };

        _engine.TaskChanged += OnEngineTaskChanged;
    }

    public ObservableCollection<ParsedVideoViewModel> ParsedItems { get; } = new();

    public ObservableCollection<DownloadTaskViewModel> Tasks { get; } = new();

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

    public bool IsLoggedOut => !IsLoggedIn;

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

    public string ThemeButtonText => IsDarkTheme ? "浅色模式" : "深色模式";

    public int ParsedItemCount => ParsedItems.Count;

    public bool HasParsedItems => ParsedItems.Count > 0;

    public int TaskCount => Tasks.Count;

    public bool HasTasks => Tasks.Count > 0;

    public string ParsedHeader => $"解析结果 · {ParsedItems.Count} 条";

    public bool HasNoParsedItems => ParsedItems.Count == 0;

    public string TaskHeader => $"下载队列 · {Tasks.Count} 个任务";

    public bool HasNoTasks => Tasks.Count == 0;

    public void AttachWindowService(IDesktopWindowService windowService) => WindowService = windowService;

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
        OnPropertyChanged(nameof(ThemeButtonText));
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
    private void CancelAll()
    {
        var count = _engine.CancelAll();
        StatusMessage = count > 0 ? $"已取消 {count} 个任务。" : "当前没有进行中的任务。";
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
            var added = 0;

            foreach (var request in requests)
            {
                var task = _engine.Enqueue(request);
                var taskViewModel = CreateTaskViewModel(task);
                _taskMap[task.Id] = taskViewModel;
                Tasks.Insert(0, taskViewModel);
                taskViewModel.Refresh();
                added++;
            }

            StatusMessage = added > 0 ? $"已加入 {added} 个下载任务。" : "没有可加入的任务。";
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

    private DownloadTaskViewModel CreateTaskViewModel(DownloadTaskItem task)
        => new(
            task,
            _engine,
            OnTaskRetryStarted,
            path => WindowService?.OpenFile(path));

    private void OnTaskRetryStarted(DownloadTaskViewModel oldViewModel, DownloadTaskItem newTask)
    {
        var index = Tasks.IndexOf(oldViewModel);

        _taskMap.Remove(oldViewModel.Id);
        if (index >= 0)
        {
            Tasks.RemoveAt(index);
        }

        var newViewModel = CreateTaskViewModel(newTask);
        _taskMap[newTask.Id] = newViewModel;

        if (index >= 0 && index <= Tasks.Count)
        {
            Tasks.Insert(index, newViewModel);
        }
        else
        {
            Tasks.Insert(0, newViewModel);
        }

        newViewModel.Refresh();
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

    private void OnEngineTaskChanged(object? sender, DownloadTaskChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            RefreshTask(e.Task);
        }
        else
        {
            Dispatcher.UIThread.Post(() => RefreshTask(e.Task));
        }
    }

    private void RefreshTask(DownloadTaskItem task)
    {
        if (_taskMap.TryGetValue(task.Id, out var viewModel))
        {
            viewModel.Refresh();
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

    partial void OnIsLoggedInChanged(bool value) => OnPropertyChanged(nameof(IsLoggedOut));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _engine.TaskChanged -= OnEngineTaskChanged;
        ReleaseParsedThumbnails(ParsedItems);
        _engine.Dispose();
        _session.Dispose();

        if (_thumbnailService is IDisposable thumbnailService)
        {
            thumbnailService.Dispose();
        }
    }
}