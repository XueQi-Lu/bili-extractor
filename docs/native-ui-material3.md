# 原生 Avalonia UI 改版记录（Google Design / Material 3）

## 范围

本轮只修改展示层：

- 主题资源与 Material 3 控件样式
- 主窗口、登录窗口、设置窗口 XAML
- 轻量矢量图标资源
- 账号状态展示 Converter（只缩短屏幕文字，ToolTip 保留完整登录状态）
- 为关键控件补充 UI Automation ID，便于真实运行验收

未修改下载器、凭据、登录服务、设置持久化或既有业务命令。

## 设计规范

| 项目 | 浅色 | 深色 |
|---|---|---|
| 主背景 | `#F8F9FA` | `#131314` |
| 卡片 | `#FFFFFF` | `#1E1F22` |
| 主色 | `#0B57D0` | `#A8C7FA` |
| 主色容器 | `#D3E3FD` | `#0842A0` |
| 主文字 | `#202124` | `#E3E3E3` |
| 次级文字 | `#5F6368` | `#9AA0A6` |
| 边框 | `#DADCE0` | `#444746` |
| 次级背景 | `#F1F3F4` | `#2A2C30` |

- 字体：Inter + Microsoft YaHei UI / Noto Sans SC fallback，不引入大字体包。
- 圆角：控件 8、内层面板 12、卡片 16、徽章 pill。
- 页面间距 24，卡片间距 16。
- 卡片使用背景层次区分，避免重边框和阴影。
- 图标为本地矢量 `PathIcon`，统一 20/16/28px 规格；未使用 Emoji。
- 所有界面颜色通过 `DynamicResource` 引用，二维码白底单独使用主题资源。

## 真实运行截图

运行环境：Windows 11 `10.0.26200`，x64，2560×1440 桌面；以下为客户区真实截图。

| 状态 | 截图 |
|---|---|
| 主窗口浅色 | [01-main-light.png](screenshots/native/01-main-light.png) |
| 主窗口深色 | [02-main-dark.png](screenshots/native/02-main-dark.png) |
| 解析结果 | [03-main-parsed-light.png](screenshots/native/03-main-parsed-light.png) |
| 下载任务 | [04-main-queue-light.png](screenshots/native/04-main-queue-light.png) |
| 登录窗口（浅色） | [05-login-light-expired.png](screenshots/native/05-login-light-expired.png) |
| 设置窗口（浅色） | [06-settings-light.png](screenshots/native/06-settings-light.png) |

补充检查：

| 状态 | 截图 |
|---|---|
| 主窗口紧凑尺寸 1024×700 | [07-main-compact-1024x700.png](screenshots/native/07-main-compact-1024x700.png) |
| 设置窗口深色 | [08-settings-dark.png](screenshots/native/08-settings-dark.png) |
| 登录窗口深色 | [09-login-dark-expired.png](screenshots/native/09-login-dark-expired.png) |
| 输入框键盘焦点 | [10-state-focus-input.png](screenshots/native/10-state-focus-input.png) |
| 主按钮 Hover | [11-state-hover.png](screenshots/native/11-state-hover.png) |
| 主按钮键盘焦点（深色） | [12-state-focus-button-dark.png](screenshots/native/12-state-focus-button-dark.png) |

说明：登录窗口截图在二维码自然过期（约 180 秒）后拍摄，状态为“二维码已过期，请刷新”，避免把可登录二维码留在交付物中。主窗口账号区只显示“已登录”，完整状态保留在 ToolTip。

## 第二阶段精修（2026-11-30）

本轮只处理实际发现的问题，不推翻既有设计：

| 问题 | 修改 | 实测证据 |
|---|---|---|
| 顶部模式切换受左右宽度影响，中心偏左 | 顶栏改为 `*,Auto,*` 等宽星列，模式组全窗居中 | 模式中心与窗口中心偏差 **0.5px**；见 01、02 |
| 顶部右侧按钮高度不一致 | 文字按钮最小高度 32→36；登录 pill、主题、设置统一 36 | UIA：登录 100×36、主题 89×36、设置 36×36 |
| 清晰度下拉过窄，与说明文字不齐 | 列宽改为 `Auto,200,*`，ComboBox 拉伸，实宽 180px | UIA：ComboBox **180×38**；见 03 |
| 分集标题过长可能横向溢出 | CheckBox 内容改为可省略 TextBlock，保留 ToolTip | 03；紧凑宽度 07 |
| Fluent 默认键盘焦点为黑色外框，与主题不一致 | 移除默认 FocusAdorner；统一主色焦点框，主按钮使用 OnPrimary 内框 | Tab 后焦点落在 ParseButton；见 12 |
| ComboBox / TextBox 缺少明确 Hover、Focus 差异 | 增加 pointerover、pressed、focus 边框，焦点加粗 | 代码与实机检查；10、11 |
| 登录卡片长错误/长状态可能撑破固定高度 | 两张登录卡片内部加入滚动边界，文本继续 Wrap | 05、09；内容仍完整显示 |
| 按钮禁用态不一致 | 所有 Button 统一 disabled 透明度；主按钮保留 0.5 | 样式检查，未增加额外动画 |

保持不变的约束：

- 主色仍为浅色 `#0B57D0` / 深色 `#A8C7FA`，未引入新色板。
- 图标仍为同一套本地矢量 `PathIcon`，未混用 Emoji 或第二套图标。
- 未引入 UI 框架、动画或新的最小窗口尺寸；1024×700 仍通过。
- 未修改业务逻辑、下载器、凭据、登录服务或设置持久化。

## 验收结果

| 检查 | 结果 | 证据 |
|---|---|---|
| 主窗口浅色/深色 | 通过 | 01、02 |
| 解析结果空/非空 | 通过 | 01、03 |
| 分集列表与清晰度控件 | 通过 | 03 |
| 下载任务与完成状态 | 通过 | 04；真实封面下载 205.0 KB |
| 登录窗口与过期状态 | 通过 | 05、09 |
| 设置窗口浅色/深色 | 通过 | 06、08 |
| 窗口尺寸变化 | 通过 | 07；1024×700 下标题换行、面板自适应 |
| 长标题 | 通过 | 03、07；解析/任务标题换行，分集标题省略 |
| 长路径 | 通过（样式检查） | 路径使用 `TextTrimming` 与 ToolTip；截图路径长度有限 |
| 主题切换 | 通过 | 主窗口、设置窗口、登录窗口均有浅/深色实机截图 |
| 焦点/Hover | 通过 | 10、11、12；输入框、主按钮焦点与 Hover 均可见 |
| 顶栏视觉平衡 | 通过 | 模式中心偏差 0.5px；顶部按钮统一 36px |
| 清晰度控件对齐 | 通过 | ComboBox 实宽 180px，与标签/说明同一行 |
| 登录卡片边界 | 通过 | 内部滚动 + 文本换行；浅/深色截图通过 |
| 构建 | 通过 | `dotnet build BiliExtractor.sln -c Release`：0 警告 / 0 错误 |

本轮未重复登录、1080P 下载、音频、封面完整性等此前已通过的业务测试；队列截图使用的是真实公开视频的封面任务。P2 干净 Windows VM、P3 CI artifact 完整下载对比仍为未完成状态。

## 后续

- 未创建正式 Release，未修改现有 Draft Release。
- 如需触发 CI 或推送分支，按既定流程另行授权。
后续交互与工作流优化见 [native-workflow-phase3.md](native-workflow-phase3.md)。
