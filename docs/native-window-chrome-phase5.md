# 原生 Avalonia 第五阶段：Avalonia 12 与完整自绘窗口

## 一、版本升级与兼容性结论

- Avalonia 从 **11.3.23** 升级到稳定版 **12.2.0**（`Avalonia`、`Avalonia.Desktop`、`Avalonia.Themes.Fluent`、`Avalonia.Fonts.Inter`）。
- 应用目标框架保持 **`net8.0`**，运行时不要求 .NET 10。
- **构建工具链要求 .NET 10 SDK（10.0.404）**：Avalonia 12 的 XAML 生成器与 analyzer 依赖 Roslyn 4.14，而 .NET 8 SDK 8.0.428 自带 Roslyn 4.11，会在生成阶段失败。`global.json` 与两个 Native 工作流已改为安装/使用 10.0.404，CI 同时安装 .NET 8 运行时用于测试。
- 评估结论：升级可行，未破坏既有解析、下载、登录与设置逻辑；未回退到 11.3 的 `BorderOnly` 方案。

## 二、窗口实现

主窗口、登录窗口、设置窗口均改为：

```xml
WindowDecorations="None"
ExtendClientAreaToDecorationsHint="True"
ExtendClientAreaTitleBarHeightHint="44"
Background="Transparent"
TransparencyLevelHint="Transparent"
TransparencyBackgroundFallback="{DynamicResource AppBackgroundBrush}"
```

- 透明 `Window` 内放自绘 `Border` 外壳：普通状态外边距 8px、圆角 12px、投影；最大化时边距与圆角归零。
- 44px 自绘标题栏；拖动、双击最大化/还原、按钮命中与缩放命中交给 Avalonia 12 原生 `WindowDecorationProperties.ElementRole`：
  - `TitleBar`、`MinimizeButton`、`MaximizeButton`、`CloseButton`
  - `ResizeN/S/E/W/NE/NW/SE/SW` 覆盖四周与四角
- `WindowChrome.cs` 不再手动处理标题栏拖动/双击，只保留窗口按钮点击与最大化/还原图标、提示、可访问名称同步。
- 登录/设置窗口为固定尺寸模态窗口，统一 8px 外边距、12px 圆角、44px 标题栏，仅保留关闭按钮。

## 三、实机窗口行为

测试环境：Windows 11 `10.0.26200`，x64。

| 行为 | 结果 | 证据 |
|---|---|---|
| 标题栏拖动 | 通过 | 窗口位置 `80,60` → `168,104` |
| 双击标题栏最大化/还原 | 通过 | `IsZoomed` 正确切换 |
| 最大化/还原按钮 | 通过 | 图标、提示、状态同步 |
| 最小化按钮 | 通过 | `IsIconic=True`，任务栏可恢复 |
| 自定义关闭按钮 | 通过 | 进程正常退出 |
| 四边/四角缩放命中 | 通过（命中） | `HTCAPTION` 标题栏；`HTMAXBUTTON(9)` 最大化；`10/11/12/15/13/14/16/17` 对应左/右/上/下/TL/TR/BL/BR |
| 实际拖动缩放 | 通过（右边缘） | 宽度 `1280` → `1180` |
| 任务栏显示 | 通过 | `WS_EX_APPWINDOW=true`、`WS_EX_TOOLWINDOW=false` |
| Alt+F4 / 系统关闭 | 通过 | `WM_SYSCOMMAND SC_CLOSE` 正常关闭 |
| DWM 圆角 | 不适用 | `WindowDecorations=None` 下 `DWMWA_WINDOW_CORNER_PREFERENCE=0`；圆角与阴影由自绘外壳提供 |
| Snap Layouts | **部分（实际观察）** | 最大化按钮命中已返回 `HTMAXBUTTON(9)`，悬停出现“最大化”提示；但截图中未观察到 Windows 11 Snap 飞窗。未用 P/Invoke 强制模拟，避免破坏原生点击/拖动 |

Snap 证据见 [12-snap-hover.png](screenshots/native-phase5/12-snap-hover.png)：可见最大化提示，无 Snap 弹层。

## 四、主窗口布局

- 默认 **1280×860**，最小 **1000×700**；设置默认值与已保存尺寸同步。
- 工作区行高：输入区 `Auto`、结果区 `*`、分割条 `Auto`、队列 `0.5*`（`MinHeight=190`）。此前队列为 `0.75*`，本阶段改为结果优先。
- 队列仍可拖动 `GridSplitter` 调整高度，也可折叠为仅标题/统计底栏；折叠时行高 `Auto`，展开恢复 `0.5*`。
- 1000×700 下进度、按钮、筛选、统计均完整可见，不裁切。
- 窗口位置恢复：保存位置在窗口显示后校验是否与任一屏幕相交（至少 120×80 可见）；有效位置精确恢复（如 `200,150`），无效位置（如 `5000,5000`）回退居中（`640,266`），修复多显示器拔插/缩放变化导致的窗口落到屏幕外。

## 五、下载队列取消生命周期

- 队列筛选新增 **已取消**；统计增加取消数；空态区分“没有已取消任务”。
- 新增 **清理已取消**（与清理已完成/失败并列）：
  - 仅移除已结束任务记录，不触碰进行中/等待中的任务。
  - 移除记录时调用 `DownloadEngine.RemoveFinished(taskId)`。任务状态结束与 Worker 停止访问 `WorkItem` 是两件事：排队中的已取消项由清理立即释放 `DownloadRequest`/CTS，Worker 之后取到会直接跳过；仍在处理的项延迟到 Worker 收尾后再释放，避免竞态。
  - 已取消/失败任务在清理前始终保留重试入口。
  - 清理只删队列记录，**不删除任何已下载文件**；提示文案明确“下载文件未删除”。
- 取消状态来自真实下载取消，不再把取消显示为失败。

截图：[10-queue-canceled.png](screenshots/native-phase5/10-queue-canceled.png)、[11-queue-canceled-cleared.png](screenshots/native-phase5/11-queue-canceled-cleared.png)。

## 六、真实运行截图

| 状态 | 截图 |
|---|---|
| 主窗口浅色 | [01-main-light.png](screenshots/native-phase5/01-main-light.png) |
| 主窗口深色 | [02-main-dark.png](screenshots/native-phase5/02-main-dark.png) |
| 多条解析结果 | [03-main-results.png](screenshots/native-phase5/03-main-results.png) |
| 多任务下载队列 | [04-main-queue.png](screenshots/native-phase5/04-main-queue.png) |
| 队列折叠 | [05-queue-collapsed.png](screenshots/native-phase5/05-queue-collapsed.png) |
| 1000×700 紧凑窗口 | [06-main-1000x700.png](screenshots/native-phase5/06-main-1000x700.png) |
| 登录窗口（二维码已过期） | [07-login-light-expired.png](screenshots/native-phase5/07-login-light-expired.png) |
| 设置窗口浅色 | [08-settings-light.png](screenshots/native-phase5/08-settings-light.png) |
| 设置窗口深色 | [09-settings-dark.png](screenshots/native-phase5/09-settings-dark.png) |
| 已取消筛选 | [10-queue-canceled.png](screenshots/native-phase5/10-queue-canceled.png) |
| 清理已取消后 | [11-queue-canceled-cleared.png](screenshots/native-phase5/11-queue-canceled-cleared.png) |
| Snap 悬停实际观察 | [12-snap-hover.png](screenshots/native-phase5/12-snap-hover.png) |
| 部分选择（1/2） | [13-main-results-partial.png](screenshots/native-phase5/13-main-results-partial.png) |

截图只截取应用窗口区域，未使用全屏遮罩；登录二维码自然过期后截图，避免留下可登录二维码。

## 七、构建、测试与 CI

- `dotnet build BiliExtractor.sln -c Release`（SDK 10.0.404）：**0 警告 / 0 错误**。
- `dotnet test BiliExtractor.sln -c Release`：**218 通过 / 0 失败 / 0 跳过**。
- 新增/受影响测试覆盖：队列已取消筛选、`RemoveFinished` 仅移除终态且不动进行中任务、ViewModel 错误与打开文件/目录。
- Native .NET CI：见本轮交付回报；工作流安装 `10.0.404` 与 `8.0.x`。
- 未创建正式 Release、未创建新 Tag、未修改或公开现有 Draft，未改动旧 Electron Release。

## 八、已知限制

1. **Snap Layouts**：最大化按钮命中已是 `HTMAXBUTTON`，但实测悬停未出现 Snap 飞窗；未做强制模拟。其余窗口按钮、拖动、双击、缩放、任务栏、Alt+F4 正常。
2. **构建 SDK**：目标仍是 net8，但必须用 .NET 10 SDK 构建；只装 .NET 8 SDK 的环境会在 XAML 生成阶段失败。
3. **圆角/阴影**：`WindowDecorations=None` 下系统 DWM 圆角不生效，由自绘外壳实现；旧版 Windows 的透明窗口与阴影表现可能不同。
4. 登录/设置窗口为固定尺寸，仅提供关闭；标题栏不提供最大化/最小化。
5. 本轮未重复登录、1080P、音视频合并等既有业务验收；P2 干净 Windows VM、P3 CI artifact 完整下载对比仍未执行。