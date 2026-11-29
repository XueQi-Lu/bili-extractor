# 原生 Windows 便携包实机验收记录

- 验收日期：2026-11-30
- 被测代码：`ad59643`（基于 `8ad7bff` 继续）
- 包版本：`1.0.0`
- 包路径：`artifacts/bili-extractor-native-1.0.0-win-x64.zip`
- ZIP SHA256：`eb7869abd8a6461c5428bb0ba2c4c279702e1d1974d7ef46873b88a4b6e309b8`
- FFmpeg：`N-129398-gbfce5ca571-20261129`，SHA256 `2b2e9be5267f086cbf3922d2aba9e53c116515d915b4f9f0af395feadedf67de`
- 公开 Release / 下载链接：**暂无**。未创建 Tag，未上传正式 Release；上述为本地构建包。

## 测试环境

- Windows 11，OS Build **10.0.26200**，x64，当前用户 `ace`
- **不是全新 Windows VM**：本机已安装 Node.js、.NET SDK 等开发环境
- 应用测试时使用最终 ZIP 解压到 `%TEMP%` 临时目录，子进程 `PATH` 仅包含 `C:\Windows\System32;C:\Windows`
- 本机系统代理会将部分 B 站 CDN 指向 TLS 故障节点；下载测试使用环境变量 `BILI_NO_PROXY=1` 直连可用节点
- 包内无 Node.js / Electron / `node_modules`，不依赖外部 .NET 运行时

## 自动化测试

```text
dotnet build BiliExtractor.sln -c Release
→ 0 警告 / 0 错误

dotnet test BiliExtractor.sln -c Release
→ 196 通过 / 0 失败 / 0 跳过
```

覆盖内容：下载临时文件与原子替换、失败/取消清理、原目标保护、网络/超时/本地存储分类、scheme/port 校验、重定向域名/协议/端口/循环、设置服务、缩略图缓存等。

Node/Electron 兼容检查（本地执行）：

```text
npm run check → 全部通过
npm test      → 18 通过 / 0 失败
```

最近一次远端 Native .NET CI：`8ad7bff`，success，1m48s  
https://github.com/ailciat/bili-extractor/actions/runs/46281825053  
（`ad59643` 尚未推送，暂无该提交的远端 CI 结果。）

## 人工实机测试

| # | 项目 | 结果 | 说明 |
|---|---|---|---|
| 1 | 首次启动 / 配置目录 / 默认下载目录 | **通过** | 主窗口出现；`%LOCALAPPDATA%\BiliExtractor\settings.json` 与默认下载目录创建成功。最终包启动再次通过 |
| 2 | 游客解析与下载 | **通过** | 公开视频解析成功；最终包下载封面 651,508 B |
| 3 | 游客视频 / 音频 / 封面完整下载 | **通过** | MP4 51,973,319 B；M4A 5,408,198 B；JPG 651,508 B |
| 4 | 中文标题 / 特殊字符 | **通过** | 含 `【】`、空格、`-` 的中文文件名正常落地 |
| 5 | 超长文件名 / 超长路径 | **部分** | 超长下载路径的 UI 截断与 Tooltip 已验证；未单独构造超长标题文件名 |
| 6 | 扫码登录 | **部分** | 登录窗、二维码图片、轮询「等待扫码…」正常；未实际扫码确认 |
| 7 | 登录状态保存 / 重启恢复 | **未测试（阻塞）** | 原生 `credential.dpapi` 在首次启动隔离测试中被误删，详见「失败与问题」 |
| 8 | 登录后 1080P 以上画质 | **未测试（阻塞）** | 无可用登录态；不能在本次声称通过 |
| 9 | DASH 分离下载 + FFmpeg 合并（1080P） | **未测试（阻塞）** | 无登录态，UI 不提供该清晰度 |
| 10 | DASH 合并（引擎层，480P 真实流） | **通过（自动化辅助）** | 真实 HEVC 视频 + AAC 音频，11,273,576 B；使用包内 FFmpeg |
| 11 | 音频提取 / 封面提取 | **通过** | 见第 3 项 |
| 12 | 取消任务与临时文件清理 | **通过** | 最终包实际取消：状态「已取消」，`.tmp/.part` 均为 0 |
| 13 | 下载中关闭程序 | **通过** | 进程退出，`.tmp/.part` 均为 0，无 ffmpeg 残留 |
| 14 | 网络断开 / 下载失败 | **未测试** | 本轮故障代理仍成功下载，未能稳定重现；仅有单元测试覆盖 |
| 15 | 重启后无残留任务 / 资源占用 | **部分** | 设置持久化与进程退出正常；登录态恢复因凭据丢失未测 |
| 16 | 打开文件 / 打开保存目录 | **未测试** | 未对 Explorer 打开结果做视觉确认 |
| 17 | 多视频连续解析 / 缩略图内存 | **通过（人工观察）** | 一次解析 5 条；重复解析后 WorkingSet 192.6→206.2 MB，5 张缩略图正常；缓存上限为内存 64 项 / 磁盘 256 文件 |
| 18 | 无 .NET SDK 的全新 Windows 启动 | **未测试** | 当前机器装有 SDK，仅验证自包含包在无 Node PATH 下启动；不能等同干净系统 |

## 发布包检查

| 检查项 | 结果 |
|---|---|
| 主程序 EXE 存在且启动 | 通过（`BiliExtractor.Desktop.exe`） |
| FFmpeg 存在并可执行 | 通过（`tools/ffmpeg/win-x64/ffmpeg.exe`） |
| 无 Node.js / Electron / node_modules | 通过 |
| 无 PDB | 通过（0 个） |
| 无 `.tmp` / `.part` | 通过（0 个） |
| ZIP 可解压 | 通过（解压到临时目录运行） |
| SHA256 与 `SHA256SUMS-native.txt` 一致 | 通过（本地包） |
| CI artifact ZIP 本体验证 | **未测试**：GitHub artifact 下载吞吐不足，280 秒仅下载 12/137 MB，测试改用本地同分支构建包 |

## 失败与问题

### F1（严重）原生登录凭据被误删

- 现象：首次启动隔离脚本的条件写成了 `Test-Path $path -and ...`，PowerShell 未按预期执行备份；随后删除 `%LOCALAPPDATA%\BiliExtractor`，其中的 `credential.dpapi` 丢失。
- 复查：本机用户目录、临时备份目录均未找到 `credential.dpapi`；无可用恢复副本。
- 影响：登录保存/恢复、登出、登录后高画质与 1080P DASH 实机验收全部阻塞。
- 复现步骤：备份条件失效 → 删除原应用数据目录 → 启动应用生成新设置；备份未建立。
- 修复/后续：不改动旧 Electron 加密凭据、不静默解密；需用户重新扫码登录。测试流程应使用正确条件并先校验备份存在再删除。

### F2（中）CI artifact 下载未完成

- 现象：通过 `gh run download` / authenticated curl 下载 `bili-extractor-native-ci-win-x64` 均极慢或超时（280 秒 12/137 MB）。
- 影响：实机验收使用本地 `publish-native.ps1` 构建包，而非 CI ZIP 本体。
- 证据：GitHub artifact 存在且未过期（ID `15316151809`，137,663,465 B）。

### F3（低）网络中断未能实机重现

- 尝试使用故障系统代理触发 CDN TLS 失败，但本次 CDN 分配到了可用节点，下载成功。
- 网络/超时/读取中断路径目前由 `HttpStreamDownloaderTests` 的可控 Handler/Stream 覆盖，不能标记为实机通过。

## 发布策略

- 未替换旧 Electron 正式发行流程；`v*` Tag 与既有 Release 保持不动。
- 未创建 `native-v1.0.0` Tag、未发布 GitHub Release。
- 只有完成登录/1080P DASH/干净 Windows 启动等阻塞项并通过验收后，才应使用 `native-v*` Tag 发布原生版。
- Release 工作流已准备：原生资产命名区分、SHA256、以及“同 SHA 的 Native .NET CI 必须成功”门禁；尚未激活。