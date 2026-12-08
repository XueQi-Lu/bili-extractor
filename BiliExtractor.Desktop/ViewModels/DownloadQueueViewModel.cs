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
    private readonly object _pendingTasksLock = new();
    private readonly Dictionary<string, DownloadTaskItem> _pendingTasks = new(StringComparer.Ordinal);
    private bool _flushScheduled;
    private int _batchDepth;
    private bool _summaryDirty;
    private QueueFilter _queueFilter = QueueFilter.All;
    private string _queueLiveSummaryText = string.Empty;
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

    public string QueueLiveSummaryText => _queueLiveSummaryText;

    public bool HasQueueLiveSummary => !string.IsNullOrWhiteSpace(_queueLiveSummaryText);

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

        BeginBatch();
        try
        {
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
        }
        finally
        {
            EndBatch();
        }

        return (added, skipped);
    }

    private bool CanCancelAll() => HasActiveTasks;

    [RelayCommand(CanExecute = nameof(CanCancelAll))]
    private void CancelAll()
    {
        var count = _engine.CancelAll();
        _setStatus(count > 0 ? $"已取消 {count} 个任务。" : "当前没有进行中的任务。");
    }

    private bool CanRetryAllFailed() => HasFailedTasks;

    [RelayCommand(CanExecute = nameof(CanRetryAllFailed))]
    private void RetryAllFailed()
    {
        var failedTasks = Tasks.Where(task => task.IsFailed).ToList();
        if (failedTasks.Count == 0)
        {
            _setStatus("当前没有可重试的失败任务。");
            return;
        }

        var retried = 0;
        BeginBatch();
        try
        {
            foreach (var failed in failedTasks)
            {
                var newTask = _engine.Retry(failed.Id);
                if (newTask is null)
                {
                    continue;
                }

                ReplaceRetriedTask(failed, newTask);
                retried++;
            }
        }
        finally
        {
            EndBatch();
        }

        _setStatus(retried > 0
            ? $"已重新加入 {retried} 个失败任务。"
            : "当前没有可重试的失败任务。");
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
            _openDirectory,
            RemoveSingleTask);

    private void RemoveSingleTask(DownloadTaskViewModel task)
    {
        if (!task.IsFinished)
        {
            return;
        }

        BeginBatch();
        try
        {
            _taskMap.Remove(task.Id);
            _engine.RemoveFinished(task.Id);
            if (_taskKeys.Remove(task.Id, out var key))
            {
                _activeRequestKeys.Remove(key);
            }

            Tasks.Remove(task);
        }
        finally
        {
            EndBatch();
        }

        _setStatus("已移除该任务记录，下载文件未删除。");
    }

    private void OnTaskRetryStarted(DownloadTaskViewModel oldViewModel, DownloadTaskItem newTask)
    {
        BeginBatch();
        try
        {
            ReplaceRetriedTask(oldViewModel, newTask);
        }
        finally
        {
            EndBatch();
        }

        _setStatus("任务已重新加入下载队列。");
    }

    private void ReplaceRetriedTask(DownloadTaskViewModel oldViewModel, DownloadTaskItem newTask)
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
    }

    private int RemoveTaskRecords(Func<DownloadTaskViewModel, bool> predicate)
    {
        var removed = Tasks.Where(predicate).ToList();
        if (removed.Count == 0)
        {
            return 0;
        }

        BeginBatch();
        try
        {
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
        }
        finally
        {
            EndBatch();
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
            return;
        }

        var shouldPost = false;
        lock (_pendingTasksLock)
        {
            if (_disposed)
            {
                return;
            }

            _pendingTasks[e.Task.Id] = e.Task;
            if (!_flushScheduled)
            {
                _flushScheduled = true;
                shouldPost = true;
            }
        }

        if (shouldPost)
        {
            Dispatcher.UIThread.Post(FlushPendingTasks);
        }
    }

    private void FlushPendingTasks()
    {
        List<DownloadTaskItem> batch;
        lock (_pendingTasksLock)
        {
            _flushScheduled = false;
            if (_disposed || _pendingTasks.Count == 0)
            {
                _pendingTasks.Clear();
                return;
            }

            batch = new List<DownloadTaskItem>(_pendingTasks.Values);
            _pendingTasks.Clear();
        }

        BeginBatch();
        try
        {
            foreach (var task in batch)
            {
                RefreshTask(task);
            }
        }
        finally
        {
            EndBatch();
        }
    }

    private void RefreshTask(DownloadTaskItem task)
    {
        if (_disposed || !_taskMap.TryGetValue(task.Id, out var viewModel))
        {
            return;
        }

        BeginBatch();
        try
        {
            viewModel.Refresh();
        }
        finally
        {
            EndBatch();
        }

        UpdateLiveSummary();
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

        RequestSummaryRefresh();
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

        RequestSummaryRefresh();
    }

    private void BeginBatch() => _batchDepth++;

    private void EndBatch()
    {
        if (_batchDepth > 0)
        {
            _batchDepth--;
        }

        if (_batchDepth == 0 && _summaryDirty)
        {
            _summaryDirty = false;
            RefreshQueueSummary();
        }
    }

    private void RequestSummaryRefresh()
    {
        if (_batchDepth > 0)
        {
            _summaryDirty = true;
            return;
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

        CancelAllCommand.NotifyCanExecuteChanged();
        RetryAllFailedCommand.NotifyCanExecuteChanged();
        ClearCompletedCommand.NotifyCanExecuteChanged();
        ClearFailedCommand.NotifyCanExecuteChanged();
        ClearCanceledCommand.NotifyCanExecuteChanged();
        UpdateLiveSummary();
        RefreshVisibleTasks();
    }

    private void UpdateLiveSummary()
    {
        var totalSpeed = 0d;
        var totalDownloaded = 0L;
        var totalExpected = 0L;
        var hasActive = false;

        foreach (var task in Tasks)
        {
            if (!task.IsActive)
            {
                continue;
            }

            hasActive = true;
            if (task.Item.SpeedBytesPerSecond > 0)
            {
                totalSpeed += task.Item.SpeedBytesPerSecond;
            }

            if (task.Item.TotalBytes > 0)
            {
                totalDownloaded += Math.Min(task.Item.DownloadedBytes, task.Item.TotalBytes);
                totalExpected += task.Item.TotalBytes;
            }
        }

        string next;
        if (!hasActive || (totalSpeed <= 0 && totalExpected <= 0))
        {
            next = string.Empty;
        }
        else
        {
            var speedPart = totalSpeed > 0 ? FormatSpeed(totalSpeed) : string.Empty;
            var progressPart = totalExpected > 0
                ? $"总进度 {Math.Clamp(totalDownloaded * 100d / totalExpected, 0, 100):0}%"
                : string.Empty;

            next = string.IsNullOrEmpty(speedPart)
                ? progressPart
                : string.IsNullOrEmpty(progressPart)
                    ? speedPart
                    : $"{speedPart} · {progressPart}";
        }

        if (!string.Equals(_queueLiveSummaryText, next, StringComparison.Ordinal))
        {
            _queueLiveSummaryText = next;
            OnPropertyChanged(nameof(QueueLiveSummaryText));
            OnPropertyChanged(nameof(HasQueueLiveSummary));
        }
    }

    private static string FormatSpeed(double bytesPerSecond) => bytesPerSecond switch
    {
        < 1024 => $"{bytesPerSecond:0} B/s",
        < 1024 * 1024 => $"{bytesPerSecond / 1024d:0.0} KB/s",
        _ => $"{bytesPerSecond / 1024d / 1024d:0.0} MB/s",
    };

    private void RefreshVisibleTasks()
    {
        var visible = Tasks.Where(MatchesFilter).ToList();
        var visibleSet = new HashSet<DownloadTaskViewModel>(visible);

        for (var i = VisibleTasks.Count - 1; i >= 0; i--)
        {
            if (!visibleSet.Contains(VisibleTasks[i]))
            {
                VisibleTasks.RemoveAt(i);
            }
        }

        for (var targetIndex = 0; targetIndex < visible.Count; targetIndex++)
        {
            var desired = visible[targetIndex];
            if (targetIndex < VisibleTasks.Count && ReferenceEquals(VisibleTasks[targetIndex], desired))
            {
                continue;
            }

            var currentIndex = VisibleTasks.IndexOf(desired);
            if (currentIndex >= 0)
            {
                VisibleTasks.Move(currentIndex, targetIndex);
            }
            else
            {
                VisibleTasks.Insert(targetIndex, desired);
            }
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
        lock (_pendingTasksLock)
        {
            _pendingTasks.Clear();
            _flushScheduled = false;
        }
    }
}