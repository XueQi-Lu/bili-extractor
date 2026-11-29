# 提炼 · B 站视频 / 音频 / 封面提取（原生版）

[![Native .NET CI](https://github.com/ailciat/bili-extractor/actions/workflows/dotnet-ci.yml/badge.svg)](https://github.com/ailciat/bili-extractor/actions/workflows/dotnet-ci.yml)
[![Electron CI](https://github.com/ailciat/bili-extractor/actions/workflows/ci.yml/badge.svg)](https://github.com/ailciat/bili-extractor/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-1976d2.svg)](LICENSE)

本仓库现在以 **.NET 原生版** 为主：Avalonia 12 + .NET 8 目标 + Google / Material 3 界面。粘贴 B 站链接，选好画质，把视频 / 音频 / 封面保存到本机；支持批量处理与扫码登录。文件只落在自己的硬盘上。

- 项目地址：<https://github.com/ailciat/bili-extractor>
- 本阶段原生版版本：见 `BiliExtractor.Desktop/BiliExtractor.Desktop.csproj`
- 现有原生 Draft：`native-v1.0.0-rc.3`（Tag 指向 `f5baee7`，未公开；不要当作正式发布）

> 旧的 Electron 版本仍保留原有 `v*` Tag 与 Release；本 README 的原生版运行方式、凭据和路径与旧版不同，请按版本区分。

## 快速开始（Windows x64）

原生便携包名称：

```text
bili-extractor-native-<版本>-win-x64.zip
```

从 Releases 下载对应 ZIP，解压后直接运行：

```text
BiliExtractor.Desktop.exe
```

- 无需安装 Node.js、Electron 或 .NET 运行时；包内自带 .NET 运行时与 FFmpeg。
- 首次运行若 SmartScreen 提示，选择「更多信息 → 仍要运行」。
- 原生版默认下载目录：`C:\Users\<用户名>\Videos\BiliExtractor`，可在设置中修改。
- 原生版没有旧 Electron 的 `config.json`、`启动.bat`、`server.js` 依赖。

### 从源码运行（开发）

构建原生版需要 **.NET 10 SDK**（Avalonia 12 的 XAML 生成器需要 Roslyn 4.14）；应用目标仍是 **net8.0**，发布包使用 .NET 8 自包含运行时。

```bash
dotnet restore BiliExtractor.sln
dotnet build BiliExtractor.sln -c Release
dotnet run --project BiliExtractor.Desktop
```

Windows x64 便携包：

```powershell
./scripts/fetch-ffmpeg.ps1
./scripts/publish-native.ps1
```

生成 `artifacts/bili-extractor-native-<版本>-win-x64.zip` 与 `SHA256SUMS-native.txt`。

## 功能

| 功能 | 说明 |
| --- | --- |
| 三种提取 | 视频 MP4 / 音频 M4A / 封面原图 JPG，顶部模式切换 |
| 批量处理 | 每行一条，最多 30 条，自动去重 |
| 分集多选 | 多 P 视频显示分集面板；单视频使用结果级选择 |
| 扫码登录 | B 站 App 扫码，解锁 1080P / 1080P60 / 4K（受账号与视频权限限制） |
| 链接识别 | BV 号、av 号、完整链接、`b23.tv` 短链、番剧 `ep` / `ss` |
| 画质探测 | 只列出真实可下载的档位 |
| 音频音质 | 访客 64K / 132K / 192K；杜比与 Hi-Res 受账号权限限制 |
| 任务管理 | 最多 3 并发、失败重试、取消、完成/失败/取消筛选、清理记录 |
| 窗口 | 自绘 Material 3 标题栏，支持拖动、双击最大化、四边/四角缩放、队列拖动/折叠 |
| 错误恢复 | 网络、存储、合并、登录/权限等用户可读摘要；原始详情保留在 ToolTip |

支持的链接：

```text
https://www.bilibili.com/video/BV1GJ411x7h7
https://www.bilibili.com/video/av80433022
BV1GJ411x7h7
https://b23.tv/xxxxxxx
https://www.bilibili.com/bangumi/play/ep123456
```

## 登录、凭据与画质

未登录为访客，最高 720P（B 站服务端限制）；登录后显示账号实际可用的更高档位。

- 点击右上角账号状态，用 B 站手机客户端扫码确认。
- 无法扫码时可在登录窗口手动填写 `SESSDATA` / 完整 Cookie。
- 原生版 Windows 优先使用 **DPAPI**，文件为  
  `%LOCALAPPDATA%\BiliExtractor\credential.dpapi`。
- 非 Windows 或系统安全存储不可用时，使用 **AES-256-GCM** 加密文件  
  `%LOCALAPPDATA%\BiliExtractor\credential.aes`。
- 不读取、不迁移、不解密旧 Electron 的 `config.json`。
- 设置保存在 `%LOCALAPPDATA%\BiliExtractor\settings.json`。

> 720P 及以下通常是可直接下载的合并流；更高画质为 DASH 分离流，由内置 FFmpeg 无损封装为 MP4。

## 文件与命名

原生版默认下载目录：

```text
C:\Users\<用户名>\Videos\BiliExtractor
```

命名规则：

```text
视频标题 [清晰度].mp4
视频标题 - P2 分集名 [清晰度].mp4
视频标题 [192K 高品质].m4a
视频标题 - 封面.jpg
```

清晰度标注为**实际下载到的档位**；重名自动加 `(1)`、`(2)`，并发下载不会互相覆盖。清理队列记录不会删除已完成文件。

## 原生项目结构

```text
bili-extractor/
├── BiliExtractor.Core/       # 链接解析、B 站 API/WBI、登录、下载引擎、FFmpeg、凭据
├── BiliExtractor.Desktop/    # Avalonia 12 原生桌面 UI、MVVM、主题、窗口
├── BiliExtractor.Tests/      # 核心与桌面展示层测试
├── scripts/
│   ├── fetch-ffmpeg.ps1
│   ├── publish-native.ps1
│   └── verify-native-package.ps1
├── tools/ffmpeg/              # 独立 FFmpeg 二进制
├── docs/                      # 原生验收、Release、UI 文档与截图
├── artifacts/                 # 本地构建输出（不入库）
├── global.json                # .NET 10 SDK 构建固定版本
├── Directory.Packages.props   # 集中 NuGet 版本
└── BiliExtractor.sln
```

原生 CI：`.github/workflows/dotnet-ci.yml`  
原生 Draft Release：`.github/workflows/native-release.yml`  
Electron 旧流程：`.github/workflows/ci.yml`、`build-exe.yml`（保持原样）

## 旧 Electron 版本

旧版仍可从原有 `v*` Release 获取，使用 Node/Electron 结构：

- 旧包名：`bili-extractor-v<版本>-win32-x64.zip`
- 旧凭据：`config.json`（AES-256-GCM）
- 旧启动脚本：`启动.bat` / `start.sh`
- 旧项目入口：`server.js`、`public/`、`electron/`

新旧版本不要混用安装目录、凭据或发布说明。

## 安全说明

- 下载器只允许 HTTPS（端口 443）/ HTTP（端口 80）的 B 站及 CDN 域名。
- 每跳重定向都会重新校验协议、端口、主机与用户信息，不允许 HTTPS 降级。
- 下载使用同目录临时文件与原子替换；取消/失败会清理 `.part` / `.tmp`。
- 原生凭据优先使用系统安全存储，不记录 SESSDATA/Cookie。
- 应用不监听本地端口；不存在旧 Electron 的本地 HTTP 服务入口。

## 常见问题

**提示「触发风控」或下载变慢**：B 站对高频请求有限制。隔几分钟再试，登录后通常改善；并发上限为 3。

**某些视频解析失败**：付费课程、充电专属、地区限制内容无法获取；已删除内容会提示不可用。

**下载中断**：重新下载即可，临时文件会自动清理。

**清理已完成记录会删文件吗**：不会。清理仅移除任务记录，文件保留在下载目录。

**为什么构建需要 .NET 10 SDK**：Avalonia 12.2 的 XAML analyzer 需要 Roslyn 4.14；应用仍发布为 net8.0 自包含包。运行应用的用户不需要安装 SDK。

## 免责声明

使用本工具即表示你已阅读并同意以下条款：

1. **用途限制**：仅供个人学习与技术研究。不得用于商业用途、批量牟利，或任何违反法律法规的活动。
2. **版权归属**：所下载的视频、音频、封面等内容，著作权归原作者及哔哩哔哩平台所有。本工具不托管、不分发任何第三方内容。
3. **使用规范**：请在下载后 24 小时内自行删除；不得二次传播、公开分发或用于任何侵权目的。
4. **账号风险**：扫码登录与高频请求可能触发平台风控，导致账号受限或功能异常，相关风险由使用者自行承担。
5. **无担保**：软件按「原样」提供，不保证在任何环境下均可用，不对数据丢失、设备损坏或下载失败等后果负责。
6. **无关联**：本项目为独立开发，与哔哩哔哩官方无任何关联、授权或背书。
7. **法律合规**：使用者须遵守《中华人民共和国著作权法》及 B 站用户协议。因使用本工具产生的一切争议、损失与法律责任，由使用者自行承担。

## 许可证

[MIT](LICENSE) © 2026 ailciat