# 哔哩提取器（原生版）

[![Native .NET CI](https://github.com/XueQi-Lu/bili-extractor/actions/workflows/dotnet-ci.yml/badge.svg)](https://github.com/XueQi-Lu/bili-extractor/actions/workflows/dotnet-ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-1976d2.svg)](LICENSE)

哔哩提取器是一个 Windows 桌面工具：粘贴 B 站链接，将视频、音频或封面保存到本机。当前仓库只包含 **Avalonia 12 + .NET 8 原生桌面版**，不依赖浏览器或本地 Web 服务。

- 当前正式版本：**v1.1.1**
- 下载：[GitHub Releases](https://github.com/XueQi-Lu/bili-extractor/releases)
- 平台：Windows 10 / 11 x64
- 旧 Web / Electron 版本已停止维护；历史 `v2.x` Release 与 Tag 保留

## 下载与安装

1. 从 Releases 下载 `bili-extractor-native-<版本>-win-x64.zip`。
2. 解压到任意目录，运行 `BiliExtractor.Desktop.exe`。
3. 首次运行若出现 SmartScreen 提示，选择“更多信息 → 仍要运行”。

发布包已自带 .NET 运行时与 FFmpeg，无需额外安装。应用为便携版，程序文件不会写入用户设置、登录凭据或下载文件。

默认下载目录：

```text
C:\Users\<用户名>\Videos\BiliExtractor
```

可在设置中修改。升级会保留设置、登录凭据和已下载文件。

## 使用

1. 选择顶部模式：视频 MP4、音频 M4A 或封面 JPG。
2. 粘贴一条或多条 B 站链接，点击“解析链接”。
3. 选择解析结果或分集，点击“加入队列”。
4. 在下载队列中查看进度；失败任务可重试，取消不会删除已完成的文件。

支持的链接：

```text
https://www.bilibili.com/video/BV1GJ411x7h7
https://www.bilibili.com/video/av80433022
BV1GJ411x7h7
https://b23.tv/xxxxxxx
https://www.bilibili.com/bangumi/play/ep123456
```

## 功能

| 功能 | 说明 |
| --- | --- |
| 三种提取 | 视频 MP4、音频 M4A、封面原图 JPG |
| 批量解析 | 每行一条，最多 30 条，自动去重 |
| 分集选择 | 多 P 视频显示分集面板，支持多选 |
| 扫码登录 | B 站手机客户端扫码；也可手动填写 SESSDATA / Cookie |
| 画质与音质 | 只显示账号实际可用的档位；访客最高 720P |
| 下载队列 | 最多 3 并发、失败重试、取消、筛选与记录清理 |
| 音视频合并 | 内置独立 FFmpeg，将 DASH 流封装为 MP4 |
| 自动更新 | 校验 SHA256 后由独立更新器替换；启动确认失败自动回滚 |
| 桌面体验 | Material 3 自绘窗口、多尺寸图标、窗口状态恢复 |
| 错误提示 | 网络、存储、合并和权限问题提供可读摘要 |

未登录时受平台限制，最高 720P；登录后会显示账号实际可用的 1080P、1080P60 或 4K 档位。高画质通常为 DASH 分离流，由内置 FFmpeg 无损封装。

## 登录与本地数据

- 设置：`%LOCALAPPDATA%\BiliExtractor\settings.json`
- 登录凭据（Windows）：`%LOCALAPPDATA%\BiliExtractor\credential.dpapi`
- 无系统安全存储时的回退：`%LOCALAPPDATA%\BiliExtractor\credential.aes`
- 默认下载目录：`C:\Users\<用户名>\Videos\BiliExtractor`

Windows 优先使用 DPAPI 保护登录凭据；应用不会在日志中记录 SESSDATA 或 Cookie。清理队列记录只移除任务记录，不会删除下载目录中的文件。

## 自动更新

应用在“设置 → 软件更新”中检查、下载并安装新版本。

- 只识别正式公开的 `native-v*` Release；Draft 与 Pre-release 会被忽略。
- 更新包必须来自 GitHub HTTPS 地址，并通过 `SHA256SUMS-native.txt` 校验。
- 更新器等待主程序退出后替换程序文件；新版本完成启动健康确认才算成功。
- 启动失败或确认超时会恢复旧版本，不修改用户设置、凭据和下载文件。

## 从源码构建

构建需要 **.NET 10 SDK**（Avalonia 12 的 XAML 生成器需要 Roslyn 4.14）；应用目标框架仍是 `net8.0`，发布包使用 .NET 8 自包含运行时。

```bash
dotnet restore BiliExtractor.sln
dotnet build BiliExtractor.sln -c Release
dotnet run --project BiliExtractor.Desktop
```

生成 Windows x64 便携包：

```powershell
./scripts/fetch-ffmpeg.ps1
./scripts/publish-native.ps1
./scripts/verify-native-package.ps1
```

输出位于 `artifacts/`：

```text
bili-extractor-native-<版本>-win-x64.zip
SHA256SUMS-native.txt
```

`tools/ffmpeg/` 与 `artifacts/` 为本地生成内容，不进入源码仓库。

## 项目结构

```text
bili-extractor/
├── BiliExtractor.Core/       # 链接解析、B 站 API/WBI、登录、下载引擎、FFmpeg、凭据
├── BiliExtractor.Desktop/    # Avalonia 桌面 UI、MVVM、主题、窗口
├── BiliExtractor.Updater/    # 独立更新器：替换、启动确认与回滚
├── BiliExtractor.Tests/      # 核心、桌面和更新逻辑测试
├── scripts/                  # FFmpeg 获取、发布、包校验、数据备份
├── docs/                     # 验收、发布与 UI 文档
├── .github/workflows/
│   ├── dotnet-ci.yml         # 构建、测试与便携包校验
│   └── native-release.yml    # native-v* Tag 的 Draft Release
├── global.json               # .NET SDK 版本
├── Directory.Packages.props  # 集中 NuGet 版本
└── BiliExtractor.sln
```

## CI 与发布

- `dotnet-ci.yml`：构建、测试、获取 FFmpeg、生成并校验 Windows x64 便携包。
- `native-release.yml`：只响应 `native-v*` Tag，先创建 **Draft Release**，由维护者审核后公开。
- 正式 Tag（无 `-rc` 等后缀）公开后可被自动更新发现；预发布版本不会进入正式更新通道。
- 历史 Electron Release 与 Tag 不删除、不覆盖。

## 安全说明

- 下载只允许 HTTPS / HTTP 的 B 站及 CDN 域名；每一跳重定向都会重新校验。
- 下载使用同目录临时文件与原子替换，取消或失败会清理 `.part` / `.tmp`。
- 登录凭据优先使用系统安全存储，不在日志中输出敏感信息。
- 应用不监听本地端口，不启动本地 Web 服务。
- 更新包必须通过 SHA256 校验；未验证的包不会执行。

## 常见问题

**提示触发风控或下载变慢**  
B 站对高频请求有限制。稍后重试，登录后通常会改善；并发上限为 3。

**某些视频无法解析**  
付费课程、充电专属、地区限制或已删除内容无法获取。

**下载中断**  
重新加入队列即可，旧的临时文件会自动清理。

**清理记录会删除文件吗**  
不会。只清理任务记录，下载文件保留。

**为什么构建需要 .NET 10 SDK**  
Avalonia 12.2 的 XAML analyzer 需要 Roslyn 4.14；运行应用的用户不需要安装 SDK。

## 免责声明

1. 本工具仅供个人学习与技术研究，不得用于商业牟利或违法活动。
2. 下载内容的著作权归原作者及哔哩哔哩平台所有；本工具不托管、不分发第三方内容。
3. 请遵守《中华人民共和国著作权法》、B 站用户协议及所在地法律法规。
4. 扫码登录与高频请求可能触发平台风控，相关风险由使用者自行承担。
5. 软件按“原样”提供，不对下载失败、数据丢失或设备损坏承担担保责任。
6. 本项目为独立开发，与哔哩哔哩官方无关联、授权或背书。

## 许可证

[MIT](LICENSE) © 2026 ailciat
