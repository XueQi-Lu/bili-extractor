# 原生第十二阶段：解析结果清理生命周期

## 一、显式释放顺序

`VideoParsingViewModel` 不再通过 `ObservableCollection.Clear()` 的 `Reset` 事件获取旧结果：

1. 解析开始前对 `ParsedItems` 取快照。
2. 解绑旧结果的 `PropertyChanged` 订阅。
3. 释放旧结果缩略图引用。
4. 逐个调用 `ParsedVideoViewModel.Dispose()`，取消仍在执行的画质探测。
5. 全部释放完成后清空集合，并继续解析新内容。

窗口释放走同一套 `DisposeResults`：先解除集合与事件订阅，再释放缩略图、取消探测；解析模块不释放集合之外的共享依赖。

集合变化事件只负责新结果的订阅和汇总属性通知，不再承担释放职责，避免与显式清理重复释放。

## 二、结果对象释放

- `ParsedVideoViewModel.Dispose()` 使用 `_disposed` 守卫，可安全重复调用。
- 释放会递增探测版本、取消当前探测并唤醒等待者；之后新的探测请求直接返回，不再访问 API。
- 旧探测完成、失败或取消后不会更新画质、音质、错误或提示状态。

## 三、新增测试

`VideoParsingViewModelTests`：

- `ReparseWhileProbeRunning_CancelsOldAndKeepsNewResults`：探测进行中重新解析，旧结果收到取消信号，旧状态不变，新结果正常显示。
- `Dispose_WhileProbeRunning_CancelsWithoutRetainedTask`：解析模块释放时取消探测，之后对旧结果发起探测不会产生新请求。

`ParsedVideoViewModelProbeTests`：

- `Dispose_CanBeCalledTwice`：释放幂等，无异常或状态副作用。

两组测试连续 10 轮通过；相关测试 **13 通过 / 0 失败**。

## 四、结构检查

- 结果集合的清空与释放仅由解析模块显式路径负责；生产代码不存在单条移除或替换路径。
- 缩略图释放先于探测取消，符合“解绑 → 释放缩略图 → Dispose → 清空”的顺序。
- 未发现重复释放：集合事件不再调用结果 `Dispose`。
- 未拆分新的 ViewModel，未修改界面、B 站 API、下载引擎、凭据/设置格式。

## 五、边界

- 未重测登录、下载、1080P、音视频合并和部署。
- 未创建 Tag 或正式 Release，未修改现有 Draft Release。