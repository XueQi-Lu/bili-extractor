using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;
using BiliExtractor.Desktop.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BiliExtractor.Desktop.ViewModels;

public sealed partial class DownloadQueueViewModel : ObservableObject, IDisposable
{
    private readonly DownloadEngine _engine;
    private readonly Action<string> _setStatus;
    private readonly Action<string> _openFile;
    private readonly Action<string> _openDirectory;
    private readonly Dictionary<string, DownloadTaskViewModel> _taskMap = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _taskKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _activeRequestKeys = new(StringComparer.Ordinal);
    private QueueFilter _queueFilter = QueueFilter.All;
    private bool _disposed;

    public DownloadQueueViewModel(
        DownloadEngine engine,
        Action<string> setStatus,
        Action<string> openFile,
        Action<string> openDirectory)
    {
        _engine = engine;
        _setStatus = setStatus;
        _openFile = openFile;
        _openDirectory = openDirectory;

        Tasks.CollectionChanged += OnTasksChanged;
        _engine.TaskChanged += OnEngineTaskChanged;
    }

    public ObservableCollection<DownloadTaskViewModel> Tasks { get; } = new();

    public ObservableCollection<DownloadTaskViewModel> VisibleTasks { get; } = new();

    public int TaskCount => Tasks.Count;

    public int ActiveTaskCount => Tasks.Count(task => task.IsActive);

    public int CompletedTaskCount => Tasks.Count(task => task.IsCompleted);

    public int FailedTaskCount => Tasks.Count(task => task.IsFailed);

    public int CanceledTaskCount => Tasks.Count(task => task.IsCanceled);

    public bool HasActiveTasks => ActiveTaskCount > 0;

    public bool HasCompletedTasks => CompletedTaskCount > 0;

    public bool HasFailedTasks => FailedTaskCount > 0;

    public bool HasCanceledTasks => CanceledTaskCount > 0;

    public string TaskHeader => $"下载队列 · {Tasks.Count} 个任务";

    public string TaskStatsText => $"共 {TaskCount} · 进行中 {ActiveTaskCount} · 已完成 {CompletedTaskCount} · 失败 {FailedTaskCount} · 已取消 {CanceledTaskCount}";

    public bool HasVisibleTasks => VisibleTasks.Count > 0;

    public bool HasNoVisibleTasks => !HasVisibleTasks;

    public string TaskEmptyTitle => _queueFilter switch
    {
        QueueFilter.Active => "没有进行中的任务",
        QueueFilter.Completed => "没有已完成任务",
        QueueFilter.Failed => "没有失败任务",
        QueueFilter.Canceled => "没有已取消任务",
        _ => "下载队列为空",
    };

    public string TaskEmptyDescription => _queueFilter switch
    {
        QueueFilter.All => "解析后选择分集，点击「加入队列」开始下载。",
        _ => "切换筛选可查看其他任务。",
    };

    public bool IsQueueFilterAll
    {
        get => _queueFilter == QueueFilter.All;
        set
        {
            if (value)
            {
                SetQueueFilter(QueueFilter.All);
            }
        }
    }

    public bool IsQueueFilterActive
    {
        get => _queueFilter == QueueFilter.Active;
        set
        {
            if (value)
            {
                SetQueueFilter(QueueFilter.Active);
            }
        }
    }

    public bool IsQueueFilterCompleted
    {
        get => _queueFilter == QueueFilter.Completed;
        set
        {
            if (value)
            {
                SetQueueFilter(QueueFilter.Completed);
            }
        }
    }

    public bool IsQueueFilterFailed
    {
        get => _queueFilter == QueueFilter.Failed;
        set
        {
            if (value)
            {
                SetQueueFilter(QueueFilter.Failed);
            }
        }
    }

    public bool IsQueueFilterCanceled
    {
        get => _queueFilter == QueueFilter.Canceled;
        set
        {
            if (value)
            {
                SetQueueFilter(QueueFilter.Canceled);
            }
        }
    }

    public (int Added, int Skipped) AddRequests(IReadOnlyList<DownloadRequest> requests)
    {
        var added = 0;
        var skipped = 0;

        foreach (var request in requests)
        {
            var requestKey = RequestKey(request);
            if (!_activeRequestKeys.Add(requestKey))
            {
                skipped++;
                continue;
            }

            try
            {
                var task = _engine.Enqueue(request);
                var taskViewModel = CreateTaskViewModel(task);
                _taskMap[task.Id] = taskViewModel;
                _taskKeys[task.Id] = requestKey;
                Tasks.Insert(0, taskViewModel);
                taskViewModel.Refresh();
                if (task.IsFinished)
                {
                    _activeRequestKeys.Remove(requestKey);
                }

                added++;
            }
            catch
            {
                _activeRequestKeys.Remove(requestKey);
                throw;
            }
        }

        return (added, skipped);
    }

    [RelayCommand]
    private void CancelAll()
    {
        var count = _engine.CancelAll();
        _setStatus(count > 0 ? $"已取消 {count} 个任务。" : "当前没有进行中的任务。");
    }

    private bool CanClearCompleted() => HasCompletedTasks;

    [RelayCommand(CanExecute = nameof(CanClearCompleted))]
    private void ClearCompleted()
    {
        var removed = RemoveTaskRecords(task => task.IsCompleted);
        _setStatus(removed > 0
            ? $"已清理 {removed} 条完成任务记录，下载文件未删除。"
            : "没有可清理的已完成任务。");
    }

    private bool CanClearFailed() => HasFailedTasks;

    [RelayCommand(CanExecute = nameof(CanClearFailed))]
    private void ClearFailed()
    {
        var removed = RemoveTaskRecords(task => task.IsFailed);
        _setStatus(removed > 0
            ? $"已清理 {removed} 条失败任务记录，下载文件未删除。"
            : "没有可清理的失败任务。");
    }

    private bool CanClearCanceled() => HasCanceledTasks;

    [RelayCommand(CanExecute = nameof(CanClearCanceled))]
    private void ClearCanceled()
    {
        var removed = RemoveTaskRecords(task => task.IsCanceled);
        _setStatus(removed > 0
            ? $"已清理 {removed} 条已取消任务记录，下载文件未删除。"
            : "没有可清理的已取消任务。");
    }

    private DownloadTaskViewModel CreateTaskViewModel(DownloadTaskItem task)
        => new(
            task,
            _engine,
            OnTaskRetryStarted,
            _openFile,
            _openDirectory);

    private void OnTaskRetryStarted(DownloadTaskViewModel oldViewModel, DownloadTaskItem newTask)
    {
        var index = Tasks.IndexOf(oldViewModel);

        _taskMap.Remove(oldViewModel.Id);
        if (_taskKeys.Remove(oldViewModel.Id, out var oldKey))
        {
            _activeRequestKeys.Remove(oldKey);
        }

        if (index >= 0)
        {
            Tasks.RemoveAt(index);
        }

        var newViewModel = CreateTaskViewModel(newTask);
        _taskMap[newTask.Id] = newViewModel;
        var newKey = TaskKey(newTask);
        _taskKeys[newTask.Id] = newKey;
        _activeRequestKeys.Add(newKey);

        if (index >= 0 && index <= Tasks.Count)
        {
            Tasks.Insert(index, newViewModel);
        }
        else
        {
            Tasks.Insert(0, newViewModel);
        }

        newViewModel.Refresh();
        if (newTask.IsFinished)
        {
            _activeRequestKeys.Remove(newKey);
        }

        _setStatus("失败任务已重新加入下载队列。");
    }

    private int RemoveTaskRecords(Func<DownloadTaskViewModel, bool> predicate)
    {
        var removed = Tasks.Where(predicate).ToList();

        foreach (var task in removed)
        {
            _taskMap.Remove(task.Id);
            _engine.RemoveFinished(task.Id);
            if (_taskKeys.Remove(task.Id, out var key))
            {
                _activeRequestKeys.Remove(key);
            }

            Tasks.Remove(task);
        }

        return removed.Count;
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

    private void OnTasksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (DownloadTaskViewModel item in e.OldItems)
            {
                item.PropertyChanged -= OnTaskPropertyChanged;
            }
        }

        if (e.NewItems is not null)
        {
            foreach (DownloadTaskViewModel item in e.NewItems)
            {
                item.PropertyChanged += OnTaskPropertyChanged;
            }
        }

        RefreshQueueSummary();
    }

    private void OnTaskPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(DownloadTaskViewModel.IsActive)
            or nameof(DownloadTaskViewModel.IsFinished)
            or nameof(DownloadTaskViewModel.IsCompleted)
            or nameof(DownloadTaskViewModel.IsFailed)
            or nameof(DownloadTaskViewModel.IsCanceled)))
        {
            return;
        }

        if (sender is DownloadTaskViewModel task && task.IsFinished
            && _taskKeys.Remove(task.Id, out var key))
        {
            _activeRequestKeys.Remove(key);
        }

        RefreshQueueSummary();
    }

    private void SetQueueFilter(QueueFilter filter)
    {
        if (_queueFilter == filter)
        {
            return;
        }

        _queueFilter = filter;
        OnPropertyChanged(nameof(IsQueueFilterAll));
        OnPropertyChanged(nameof(IsQueueFilterActive));
        OnPropertyChanged(nameof(IsQueueFilterCompleted));
        OnPropertyChanged(nameof(IsQueueFilterFailed));
        OnPropertyChanged(nameof(IsQueueFilterCanceled));
        OnPropertyChanged(nameof(TaskEmptyTitle));
        OnPropertyChanged(nameof(TaskEmptyDescription));
        RefreshVisibleTasks();
    }

    private void RefreshQueueSummary()
    {
        OnPropertyChanged(nameof(TaskCount));
        OnPropertyChanged(nameof(TaskHeader));
        OnPropertyChanged(nameof(ActiveTaskCount));
        OnPropertyChanged(nameof(CompletedTaskCount));
        OnPropertyChanged(nameof(FailedTaskCount));
        OnPropertyChanged(nameof(CanceledTaskCount));
        OnPropertyChanged(nameof(HasActiveTasks));
        OnPropertyChanged(nameof(HasCompletedTasks));
        OnPropertyChanged(nameof(HasFailedTasks));
        OnPropertyChanged(nameof(HasCanceledTasks));
        OnPropertyChanged(nameof(TaskStatsText));

        ClearCompletedCommand.NotifyCanExecuteChanged();
        ClearFailedCommand.NotifyCanExecuteChanged();
        ClearCanceledCommand.NotifyCanExecuteChanged();
        RefreshVisibleTasks();
    }

    private void RefreshVisibleTasks()
    {
        var visible = Tasks.Where(MatchesFilter).ToList();
        VisibleTasks.Clear();
        foreach (var task in visible)
        {
            VisibleTasks.Add(task);
        }

        OnPropertyChanged(nameof(HasVisibleTasks));
        OnPropertyChanged(nameof(HasNoVisibleTasks));
        OnPropertyChanged(nameof(TaskEmptyTitle));
        OnPropertyChanged(nameof(TaskEmptyDescription));
    }

    private bool MatchesFilter(DownloadTaskViewModel task)
        => DownloadQueueFilter.Matches(task.Item, _queueFilter);

    private static string RequestKey(DownloadRequest request)
    {
        var quality = request.Mode == ExtractMode.Audio
            ? request.AudioLabel ?? request.QualityLabel
            : request.QualityLabel;

        return $"{request.Mode}|{request.Episode?.Cid}|{request.Title}|{quality}|{request.CoverUrl}";
    }

    private static string TaskKey(DownloadTaskItem task)
        => $"{task.Mode}|{task.Episode?.Cid}|{task.Title}|{task.QualityLabel}|{task.CoverUrl}";

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _engine.TaskChanged -= OnEngineTaskChanged;
        Tasks.CollectionChanged -= OnTasksChanged;
        foreach (var task in Tasks)
        {
            task.PropertyChanged -= OnTaskPropertyChanged;
        }

        _taskMap.Clear();
        _taskKeys.Clear();
        _activeRequestKeys.Clear();
    }
}