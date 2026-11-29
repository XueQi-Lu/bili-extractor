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
| 输入框键盘焦点 | [10-state-focus.png](screenshots/native/10-state-focus.png) |
| 主按钮 Hover | [11-state-hover.png](screenshots/native/11-state-hover.png) |

说明：登录窗口截图在二维码自然过期（约 180 秒）后拍摄，状态为“二维码已过期，请刷新”，避免把可登录二维码留在交付物中。主窗口账号区只显示“已登录”，完整状态保留在 ToolTip。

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
| 长标题 | 通过 | 03、07；紧凑宽度下解析标题与任务标题换行 |
| 长路径 | 通过（样式检查） | 路径使用 `TextTrimming` 与 ToolTip；截图路径长度有限 |
| 主题切换 | 通过 | 主窗口、设置窗口、登录窗口均有浅/深色实机截图 |
| 焦点/Hover | 通过 | 10、11；输入框蓝色焦点边框、主按钮 Hover 加深 |
| 构建 | 通过 | `dotnet build BiliExtractor.sln -c Release`：0 警告 / 0 错误 |

本轮未重复登录、1080P 下载、音频、封面完整性等此前已通过的业务测试；队列截图使用的是真实公开视频的封面任务。P2 干净 Windows VM、P3 CI artifact 完整下载对比仍为未完成状态。

## 后续

- 未创建正式 Release，未修改现有 Draft Release。
- 如需触发 CI 或推送分支，按既定流程另行授权。