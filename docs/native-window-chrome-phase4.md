# 原生 Avalonia 第四阶段：产品布局与无边框窗口

> 历史记录：第五阶段已升级到 Avalonia 12.2，并改用 `WindowDecorations="None"` + `WindowDecorationProperties.ElementRole`；本文的 11.3 `BorderOnly` 方案仅代表第四阶段，现状见 [native-window-chrome-phase5.md](native-window-chrome-phase5.md)。

## 一、版本与实现方式

项目保持 Avalonia **11.3.23**。本版本尚未提供新版文档中的 `WindowDecorations`、`WindowDecorationProperties.ElementRole`，因此使用 11.3 官方等价机制：

```xml
SystemDecorations="BorderOnly"
ExtendClientAreaToDecorationsHint="True"
ExtendClientAreaChromeHints="NoChrome"
ExtendClientAreaTitleBarHeightHint="44"
```

`BorderOnly` 保留 Windows 原生边框、阴影和四边/四角缩放；`NoChrome` 去掉系统标题栏；自定义 44px 标题栏由应用绘制。标题栏拖动与双击最大化由代码补足，因为 11.3 没有 `ElementRole` 的原生标题栏标记。

## 二、主窗口布局

- 自绘标题栏：品牌图标/名称、居中的视频/音频/封面模式、账户/主题/设置、最小化/最大化还原/关闭。
- 输入区：标题、说明、紧凑多行输入框、解析/清空、状态、保存路径、选择/打开目录。
- 解析结果：主内容区，大卡片内独立滚动；结果行包含结果级复选框、16:9 封面、标题、UP 主、时长、类型/集数、清晰度/音质、加入队列。
- 单视频：不显示分集列表，用结果级复选框选择。
- 多分集：显示分集面板和逐集复选框；结果级复选框支持全选/部分状态。
- 全选/全不选/反选和已选数量只在总数超过 1 集时显示。
- 下载队列：底部工作区，默认约占 30%，通过 `GridSplitter` 调整高度；可折叠为仅统计/标题的底栏。
- 队列提供全部/下载中/已完成/失败筛选、全部取消、清理完成/失败；任务操作包括取消、重试、打开文件/目录。
- 窗口默认 1280×860，最小 1000×700；结果与队列各自滚动。

## 三、实际窗口行为验证

测试环境：Windows 11 `10.0.26200`，x64。

| 行为 | 结果 | 证据 |
|---|---|---|
| 标题栏拖动 | 通过 | 窗口位置 `80,60` → `168,104` |
| 双击标题栏最大化 | 通过 | `IsZoomed=True` |
| 双击标题栏还原 | 通过 | 再次双击恢复 Normal |
| 最大化/还原按钮 | 通过 | 按钮点击后状态正确切换 |
| 最小化按钮 | 通过 | `IsIconic=True`，可恢复 |
| 关闭按钮 | 通过 | 自定义关闭按钮退出进程 |
| 右边缘缩放 | 通过 | 宽度 `1280` → `1180` |
| 四边/四角命中 | 通过 | `HTLEFT 10 / HTRIGHT 11 / HTTOP 12 / HTBOTTOM 15 / TL 13 / TR 14 / BL 16 / BR 17` |
| DWM 圆角 | 通过 | `DWMWA_WINDOW_CORNER_PREFERENCE = 2`（圆角） |
| 任务栏显示 | 通过 | `WS_EX_APPWINDOW=true`、`WS_EX_TOOLWINDOW=false` |
| Alt+F4/系统关闭 | 通过 | `WM_SYSCOMMAND SC_CLOSE` 正常关闭 |
| 队列分割条 | 通过 | 队列顶边 Y `651` → `591` |
| 队列折叠 | 通过 | 仅保留标题、统计与展开按钮 |
| Snap Layouts | **不可用（版本限制）** | 11.3 无 `ElementRole`，自绘最大化按钮 `WM_NCHITTEST = HTCLIENT(1)`，无法触发 Windows 11 Snap 飞窗 |

## 四、真实运行截图

| 状态 | 截图 |
|---|---|
| 主窗口浅色 | [01-main-light.png](screenshots/native-phase4/01-main-light.png) |
| 多条解析结果 | [02-main-results.png](screenshots/native-phase4/02-main-results.png) |
| 部分选择（1/2） | [03-main-results-partial.png](screenshots/native-phase4/03-main-results-partial.png) |
| 多任务下载队列 | [04-main-queue.png](screenshots/native-phase4/04-main-queue.png) |
| 队列折叠 | [05-queue-collapsed.png](screenshots/native-phase4/05-queue-collapsed.png) |
| 1000×700 紧凑窗口 | [06-main-1000x700.png](screenshots/native-phase4/06-main-1000x700.png) |
| 主窗口深色 | [07-main-dark.png](screenshots/native-phase4/07-main-dark.png) |
| 设置窗口深色 | [08-settings-dark.png](screenshots/native-phase4/08-settings-dark.png) |
| 登录窗口（二维码已过期） | [09-login-light-expired.png](screenshots/native-phase4/09-login-light-expired.png) |
| 设置窗口浅色 | [10-settings-light.png](screenshots/native-phase4/10-settings-light.png) |

额外说明：登录二维码在自然过期后截图，避免留下可登录二维码。窗口截图以客户区为主；圆角/阴影通过 DWM 与整窗实机检查确认。

## 五、修改文件

- `Views/MainWindow.axaml` / `.axaml.cs`：新布局、自绘标题栏、队列表头/折叠、GridSplitter。
- `Views/LoginWindow.axaml` / `.axaml.cs`：统一自绘标题栏与关闭按钮。
- `Views/SettingsWindow.axaml` / `.axaml.cs`：统一自绘标题栏，保留设置分组。
- `Views/WindowChrome.cs`：标题栏拖动、双击最大化、窗口按钮、状态图标/可访问名称同步。
- `App.axaml`、`Styles/Icons.axaml`：标题栏按钮、窗口图标和圆角/线条样式。
- `ViewModels/ParsedVideoViewModel.cs`：结果级三态选择、单视频/多分集布局标志。
- `ViewModels/MainWindowViewModel.cs`：批量选择栏可见性。
- 新增 `docs/screenshots/native-phase4/`。

## 六、构建与 CI

- `dotnet build BiliExtractor.sln -c Release`：0 警告 / 0 错误。
- Native .NET CI：见本轮交付回报。
- 未建立 Tag、未修改 Draft Release、未创建正式 Release。

## 七、已知限制

1. **Snap Layouts 不可用**：Avalonia 11.3.23 缺少自绘标题栏按钮的原生 ElementRole/命中测试集成；最大化按钮可正常点击，但悬停不会出现 Windows 11 Snap 飞窗。未用 P/Invoke 强行模拟，避免破坏原生点击/拖动。
2. 标题栏拖动/双击由应用实现；系统原生标题栏已移除。
3. 圆角与系统阴影依赖 Windows 11 DWM；旧版 Windows 的圆角表现可能不同。
4. 登录/设置窗口为固定尺寸，标题栏只提供关闭；这是模态对话框的简化选择。
5. 已知失败缓存清理测试产生的临时文件已清理；本轮不重复登录、下载、1080P 等业务验收。