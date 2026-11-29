# 原生 Avalonia 第三阶段：交互与工作流优化

## 范围

本阶段在不改变主窗口结构、不重做视觉系统的前提下，补充解析选择、队列管理、错误恢复和文件操作。未创建正式 Release，未修改 Draft Release。

## 修改文件

### Core

- `BiliExtractor.Core/Models/DownloadTaskItem.cs`
  - 增加 `ErrorKind`，保留底层错误类型供 UI 生成摘要。
  - 状态文案统一为：等待中、正在下载、正在合并、已完成、已取消、失败。
- `BiliExtractor.Core/Downloading/DownloadEngine.cs`
  - 成功/取消时清空错误信息，失败时保留 `BiliException.Kind`。
  - 目标文件名与已有目录冲突时视为占用，选择下一个安全文件名。
- `BiliExtractor.Core/Downloading/HttpStreamDownloader.cs`
  - 临时文件删除增加短重试，降低 Windows 文件锁导致 `.tmp` 残留的概率。

### Desktop

- `ViewModels/MainWindowViewModel.cs`
  - 跨解析结果全选/全不选/反选与已选集合统计。
  - 队列总数/进行中/已完成/失败统计。
  - 全部/下载中/已完成/失败筛选，筛选只影响展示。
  - 全部取消、清理已完成、清理失败。
  - 活跃任务请求键去重，防止重复点击创建相同任务。
  - 打开文件/目录的反馈；重试后状态反馈。
- `ViewModels/DownloadTaskViewModel.cs`
  - 错误摘要 + 原始技术信息 ToolTip；登录失效提示。
  - 打开文件、打开目录 Command；文件不存在时仍给出反馈。
  - 重试防重入，只有失败状态可重试。
- `ViewModels/ParsedVideoViewModel.cs`
  - 全选/全不选/反选公开方法；单分集时隐藏无意义批量控件；元信息补充总时长。
- `Models/QueueFilter.cs`、`ViewModels/DownloadQueueFilter.cs`
  - 队列筛选模型与可测试的匹配规则。
- `Services/DesktopWindowService.cs`
  - `TryOpenFile` / `TryOpenDirectory`，检查路径和系统异常，不崩溃。
- `Views/MainWindow.axaml`、`App.axaml`
  - 解析选择工具栏、队列统计/筛选/批量操作、任务错误摘要、打开文件/目录按钮。

### Tests

- `DownloadTaskViewModelTests.cs`：错误摘要、登录提示、打开文件/目录路径。
- `DownloadQueueFilterTests.cs`：状态到筛选的映射。
- `DownloadEngineTests.cs`：错误种类保留、目录路径冲突处理。
- `DownloadTaskItemTests.cs`：状态文案随本阶段统一。

## 已完成能力

| 能力 | 结果 |
|---|---|
| 多解析结果选择 | 全选/全不选/反选、已选数量实时更新 |
| 单结果/单分集 | 隐藏无意义的跨结果/分集批量控件 |
| 队列统计 | 总数、进行中、已完成、失败 |
| 队列筛选 | 全部、下载中、已完成、失败；不影响后台任务 |
| 任务操作 | 取消、重试、打开文件、打开目录 |
| 批量操作 | 全部取消、清理已完成、清理失败 |
| 清理行为 | 只移除任务记录，不删除已下载文件 |
| 错误表达 | 网络、超时、存储、合并、登录/权限等友好摘要；原始信息保留在 ToolTip |
| 失败恢复 | 失败任务可重试；重试防重复点击；登录失效显示重新登录提示 |
| 文件操作 | 文件/目录不存在给出提示，不崩溃；路径来自任务安全路径 |
| 重复任务 | 同一活跃请求被跳过并反馈 |
| 界面适配 | 1024×700 下筛选/批量工具栏可换行，任务标题不挤压操作 |
| 主题 | 深色下队列工具栏、筛选、状态与错误样式通过实机截图检查 |

## 新增测试与结果

```text
dotnet test BiliExtractor.sln -c Release --no-restore \
  --filter "FullyQualifiedName~DownloadTaskItemTests|...|FullyQualifiedName~HttpStreamDownloaderTests"

通过: 59 / 失败: 0 / 跳过: 0
```

新增 6 个测试方法（其中筛选为参数化用例），覆盖错误摘要、登录提示、打开文件/目录 Command、筛选映射、错误种类、目录冲突。

## 真实运行截图

运行环境：Windows 11 `10.0.26200`，x64，2560×1440；应用客户区 1264×821（窗口 1280×860）。

| 场景 | 截图 |
|---|---|
| 两条解析结果，全选 | [01-multi-results-selected.png](screenshots/native-phase3/01-multi-results-selected.png) |
| 部分选择（已选 1/2） | [02-multi-results-partial.png](screenshots/native-phase3/02-multi-results-partial.png) |
| 多任务：下载中 + 已完成 | [03-queue-mixed.png](screenshots/native-phase3/03-queue-mixed.png) |
| 已完成筛选 | [04-filter-completed.png](screenshots/native-phase3/04-filter-completed.png) |
| 下载中筛选 | [05-filter-active.png](screenshots/native-phase3/05-filter-active.png) |
| 清理已完成记录 | [06-batch-clear.png](screenshots/native-phase3/06-batch-clear.png) |
| 打开文件 | [07-open-file.png](screenshots/native-phase3/07-open-file.png) |
| 打开目录 | [08-open-directory.png](screenshots/native-phase3/08-open-directory.png) |
| 失败任务与错误摘要 | [09-failed-task.png](screenshots/native-phase3/09-failed-task.png) |
| 失败筛选 | [10-filter-failed.png](screenshots/native-phase3/10-filter-failed.png) |
| 失败任务重试反馈 | [11-failed-retry.png](screenshots/native-phase3/11-failed-retry.png) |
| 1024×700 紧凑队列 | [12-compact-queue.png](screenshots/native-phase3/12-compact-queue.png) |
| 深色队列 | [13-dark-queue.png](screenshots/native-phase3/13-dark-queue.png) |

### 验证说明

- 解析使用两个公开视频，真实获取标题、封面、UP 主、时长与清晰度。
- 队列中通过封面任务与视频任务形成 4 个混合状态任务；截图时视频任务仍在下载。
- 失败场景通过把下载目录指向一般文件触发真实保存失败；测试后已用 SHA 校验备份还原 settings，删除阻塞文件。
- 清理完成后，已下载的视频/封面文件仍保留；清理只移除 UI 记录。
- 取消测试在实际运行中等待取消清理后正常关闭，最终 `.tmp/.part` 为 **0**。
- 失败控制路径测试产生的临时文件已清理。

## 暂未实现

| 项目 | 原因 |
|---|---|
| 暂停/继续 | 下载器没有安全暂停协议，不能伪装成暂停 |
| 查看详情 | `VideoMetadata` 没有描述等额外详情数据；标题、UP 主、集数、时长已展示 |
| 剩余时间 | 当前速度样本不足以可靠估算 ETA，未显示猜测值 |
| 队列筛选持久化 | 本阶段未要求，重启后回到“全部” |

## 已知问题

- 打开文件/目录依赖系统 shell；系统关联异常时只反馈文本，不会导致应用崩溃。
- 测试截图中包含本机下载路径，属于验收环境信息。
- 深色主题只补充了队列/筛选/任务状态的实际截图；登录、设置窗口沿用上一阶段已通过的深色验收。
- 未创建正式 Release，未修改现有 Draft Release。
第四阶段产品布局与无边框窗口见 [native-window-chrome-phase4.md](native-window-chrome-phase4.md)。
