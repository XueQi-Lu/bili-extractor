# 原生第十阶段：主 ViewModel 职责拆分

## 一、拆分结果

| 模块 | 职责 |
|---|---|
| `VideoParsingViewModel` | 解析请求、解析结果集合、选择与反选、解析状态/错误、画质刷新、单结果加入队列回调、解析结果缩略图释放 |
| `AccountSessionViewModel` | 会话初始化、登录、退出、账号状态文本、登录/退出并发保护、会话变化后触发画质刷新 |
| `DownloadQueueViewModel`（第八阶段） | 任务集合、筛选、统计、清理、重试插入、引擎事件与请求去重 |
| `MainWindowViewModel` | 输入与模式、下载目录、主题、窗口服务、队列提交、模块协调与生命周期 |

XAML 绑定名保持不变：主 ViewModel 通过代理属性与命令实例继续暴露 `ParsedItems`、`ParsedHeader`、`SelectAllParsedCommand`、`LoginCommand`、`LogoutCommand`、队列属性/命令等。界面文件未改。

## 二、代码行数

| 文件 | 拆分前 | 拆分后 |
|---|---:|---:|
| `MainWindowViewModel.cs` | 686 | 502 |
| `VideoParsingViewModel.cs` | — | 349 |
| `AccountSessionViewModel.cs` | — | 206 |
| `DownloadQueueViewModel.cs` | 442 | 442 |

主 ViewModel 减少 184 行；新增模块承担了对应职责，拆分为职责边界而非单纯压缩行数。

## 三、生命周期与异步处理

- 解析：`_parseInProgress` 阻止连续解析；解析代次 + `ParsedItems.Contains` 防止旧刷新覆盖新结果；`_lifetime` 在释放时取消，等待点之后检查 `_disposed`/代次。
- 账号：登录与退出共用 `_operationInProgress`，命令 `CanExecute` 同步禁用；初始化、登录、退出在等待后检查 `_disposed`，窗口关闭后不再发布状态。
- 入队：主 ViewModel `_lifetime` 传入 `BuildRequestsAsync`，关闭后取消；释放后不再访问队列引擎。
- 事件：队列、解析、账号模块各自订阅并在 `Dispose` 中解除；主 ViewModel 只订阅模块的 `PropertyChanged` 并在释放时解除。
- 依赖所有权：主 ViewModel 拥有 `DownloadEngine`、`BiliSession`、缩略图服务；模块只使用，不释放。释放顺序为队列 → 解析 → 账号 → 引擎 → 会话 → 缩略图服务。

## 四、验证

- `dotnet build BiliExtractor.sln -c Release`：0 警告 / 0 错误。
- 新增针对性测试：
  - `VideoParsingViewModelTests`：解析结果与选择、重复链接、连续解析忽略第二个请求、解析中释放不发布结果。
  - `AccountSessionViewModelTests`：凭据恢复、游客初始化、登录成功刷新、连续登录只执行一次、登录中释放不发布状态、退出恢复游客并删除凭据。
- 相关 ViewModel/筛选测试：**24 通过 / 0 失败**。
- 实机验证：解析两条结果、全选/全不选/反选、加入队列、清除记录、折叠/分割条、登录窗口与设置窗口入口均正常。
- 未改下载引擎、B 站 API、凭据/设置格式和 Material 3 界面。

## 五、边界

- 本轮未执行真实登录完成、1080P 下载、音视频合并或部署流程。
- 未创建 Tag 或正式 Release，未修改现有 Draft Release。