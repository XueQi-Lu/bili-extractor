# 原生第十三阶段：架构审查与风险收敛

## 一、模块依赖

```text
BiliExtractor.Core
  └─ 无 Avalonia / Desktop 引用

BiliExtractor.Desktop
  └─ BiliExtractor.Core
     ├─ Views ── DesktopWindowService ── ViewModels
     ├─ App 创建并持有 Session / DownloadEngine / ThumbnailService / MainWindowViewModel
     └─ MainWindowViewModel ── Queue / Parsing / Account 模块

BiliExtractor.Tests
  └─ Core + Desktop（仅测试）
```

未发现 Core 反向依赖 Desktop 或 Avalonia，也没有不必要的双向依赖。

## 二、资源所有权

| 资源 | 所有者 | 释放方 | 结论 |
|---|---|---|---|
| `BiliSession` / `BiliApiClient` | `App` | `MainWindowViewModel.Dispose` | 单一所有者 |
| `DownloadEngine` / 默认下载器 | `App` | `MainWindowViewModel.Dispose` | 队列模块不释放引擎 |
| `ThumbnailService` / HttpClient | `App` | `MainWindowViewModel.Dispose` | 唯一所有者 |
| 缩略图 Bitmap 缓存 | 静态 `ThumbnailImageCache.Shared` | `ThumbnailPathConverter.Dispose`（应用退出） | 只在退出时释放 |
| FFmpeg 子进程 | `FfmpegMuxer` / `ProcessRunner` | 每次调用局部释放，取消时杀掉进程树 | 无长期句柄 |
| 探测 CTS | `ParsedVideoViewModel` | `ProbeOperation` 协调取消/释放 | 旧请求不持锁等待 |

释放顺序：队列 → 解析 → 账号 → 引擎 → 会话 → 缩略图服务。

## 三、发现与处理

### P0

无确认的 P0 问题。

### P1（已修复）

**登录窗口关闭后异步续接仍更新 VM / 重新启动计时器**

- 证据：`LoginWindowViewModel.RefreshQrAsync`、`ManualLoginAsync`、`OnTimerTick` 在等待网络后未检查关闭状态；关闭二维码刷新后仍可能创建/赋值 `Bitmap` 并 `_timer.Start()`；轮询或手动登录成功后仍可能触发 `Completed`。
- 影响：已关闭窗口的 Bitmap 可能泄漏，计时器被重新启动；关闭窗口后仍可能发布登录完成事件。
- 修复：增加窗口级 `CancellationTokenSource`，QR 生成、轮询、手动登录、获取用户、失败清理均传入取消令牌；每个等待点后检查 `_disposed`；关闭时先标记释放再取消并释放图像。
- 测试：`LoginWindowViewModelTests.Dispose_DuringManualLogin_DoesNotRaiseCompleted`，使用门闩控制手动登录中的用户查询，关闭后完成查询，确认不触发 `Completed`。

### P2（已处理）

**未使用的 Avalonia 模板图标**

- `BiliExtractor.Desktop/Assets/avalonia-logo.ico` 未被窗口、XAML 或项目属性引用。
- 已删除图标与空 `AvaloniaResource` 配置，构建通过。

### P2（暂不处理）

1. **登出时本地凭据删除失败不会反馈**
   - `SecureCredentialStore.DeleteAsync` 会吞掉各后端删除异常并记录 `LastError`；`BiliSession.LogoutAsync` 已清空内存凭据，但文件可能残留，下次启动可能自动恢复登录。
   - 处理需要改变凭据后端错误语义或增加重试/提示流程；本轮约束不改凭据格式与数据目录，暂不处理，建议后续单独评估。
2. **`DownloadEngine.Dispose()` 在 UI 线程同步等待异步释放**
   - `MainWindowViewModel.Dispose` 调用同步 `Dispose`；默认 HTTP 下载器与 FFmpeg 取消路径均响应取消，现有退出验证正常。若未来注入不响应取消的下载器，退出可能变慢。本轮无证据表明默认路径会卡死，暂不修改。
3. **`DownloadEngine.Raise` 忽略订阅者异常**
   - 设计上保护下载工作线程，避免 UI 订阅异常中断下载；代价是 UI 侧异常不可见。未引入日志系统，暂不改变。
4. **启动初始化的兜底 `catch`**
   - `MainWindow.OnOpened` 与缩略图加载在失败时保持界面可用，但不记录细节；属于既有 UI 韧性策略，本轮不扩大异常体系。

## 四、关键路径检查结论

- 线程：`DownloadEngine` 在后台更新任务模型，`DownloadQueueViewModel` 通过 `Dispatcher` 切回 UI 后刷新 ViewModel；集合只在 UI 线程修改。
- 取消/重试/清理：队列竞态、终态释放、请求去重已在前序阶段验证；本轮未改动。
- 文件安全：文件名预留、`.part`/`.tmp` 清理、重定向逐跳校验、FFmpeg 输出先写 `.tmp` 再移动，未发现新的高风险路径。
- 工程链路：`dotnet-ci.yml` 覆盖构建、测试、便携包生成与校验；`native-release.yml` 要求同提交 CI 通过、拒绝同名 Release、只创建 Draft。SDK（10.0.404 构建 / net8 目标）、NuGet 版本一致。
- 旧版入口：未发现有效 Web/Electron 引用；历史文档保留历史说明。

## 五、修改文件

- `BiliExtractor.Desktop/ViewModels/LoginWindowViewModel.cs`
- `BiliExtractor.Tests/LoginWindowViewModelTests.cs`（新增）
- `BiliExtractor.Tests/Support/ViewModelTestDoubles.cs`（测试替身扩展）
- `BiliExtractor.Desktop/BiliExtractor.Desktop.csproj`（移除空资源项）
- 删除 `BiliExtractor.Desktop/Assets/avalonia-logo.ico`
- 本报告

## 六、验证

- `dotnet build BiliExtractor.sln -c Release`：0 警告 / 0 错误。
- 登录窗口生命周期测试：通过。
- 实机验证登录窗口打开/关闭、解析、队列、设置入口正常。
- Native CI 结果以 GitHub Actions 实际运行为准。
- 未重复登录完成、1080P、音视频合并和部署流程；未创建 Tag/Release，未修改 Draft。