# 原生第十一阶段：画质探测并发治理

## 一、单结果探测协调

`ParsedVideoViewModel` 为每个解析结果维护独立探测协调器：

- 普通探测（模式切换、空画质补探测）如果已有进行中的探测，直接复用同一个任务，不再重复请求。
- 强制刷新（登录/退出）清除播放信息缓存并取代当前探测，即使当前探测仍在执行。
- 每次探测带递增版本；只有最新版本可以写入画质、音质、提示和错误。
- 旧探测成功、失败或被取消后，只结束自己的任务，不修改当前结果。
- 同一结果同一时刻只有一个有效探测；被取代的请求网络层可能仍在收尾，但其结果不会被采用。
- `IsProbing` 只由最新探测开始/结束控制，旧探测结束不会提前关闭指示器。

## 二、缓存与取消

- 探测直接请求播放信息，成功后仅在版本仍有效时写入结果缓存；强制刷新先清空缓存，确保重新获取。
- 取消与释放使用单次操作对象协调：取消在协调锁外执行，避免取消回调同步续接导致的锁重入。
- 解析结果被新解析清空或解析模块释放时，结果对象 `Dispose` 会取消探测并唤醒等待者；已失效结果不再更新 UI。
- 没有通过忽略异常或延时来规避竞态。

## 三、测试

新增 `ParsedVideoViewModelProbeTests`，全部使用 `TaskCompletionSource` 门闩：

| 测试 | 覆盖 |
|---|---|
| `ConcurrentNormalProbes_AreCoalesced` | 并发普通探测只发一次请求 |
| `Refresh_SupersedesInFlightProbeAndKeepsNewestResult` | 强制刷新取代进行中探测，旧结果不覆盖 |
| `StaleFailure_DoesNotOverrideNewSuccess` | 旧探测失败不覆盖新成功与错误状态 |
| `Refresh_InvalidatesCacheAndFetchesAgain` | 刷新后重新请求播放信息 |
| `Dispose_DuringProbe_StopsUpdates` | 释放期间探测安全结束且不更新结果 |
| `ApplyModeProbe_AndRefresh_OnlyLatestApplies` | 模式探测与登录刷新协作，最终只应用刷新结果 |

探测测试连续 10 轮运行通过；解析、账号与探测相关测试 **16 通过 / 0 失败**。

## 四、仓库收尾

- `.gitignore` 删除旧版 `config.json` / `config.json.*` 规则；旧版本地配置已备份到 `%LOCALAPPDATA%\bili-extractor-legacy-backup` 后移出仓库。
- 原生构建产物、FFmpeg 二进制与发布产物忽略规则保留。
- 文档中的 ViewModel 行数已校准：`MainWindowViewModel` 502、`VideoParsingViewModel` 371、`AccountSessionViewModel` 206、`DownloadQueueViewModel` 442。
- 未发现旧 Web / Electron 的有效入口引用；历史验收文档保留历史说明。

## 五、约束

- 未修改 Material 3 界面、B 站 API、下载引擎、凭据格式和用户数据目录。
- 未创建 Tag 或正式 Release，未修改现有 Draft Release。
- 未执行真实登录完成、1080P 下载、音视频合并和部署流程。