# 原生 Windows 便携包实机验收记录

- 验收日期：2026-11-30
- 被测应用提交：`84db0b2`（基于 `d3ca490` 继续；P4/凭证修正在此提交）
- 包版本：`1.0.0`
- 包来源：**本地 `scripts/publish-native.ps1` 构建**；未完成 CI artifact 下载
- 包路径：`artifacts/bili-extractor-native-1.0.0-win-x64.zip`
- ZIP SHA256：`88a1ca9f8fd1996b8c9449d8f79265759128faea6332bbe037e8b98b3fcc4191`
- FFmpeg：`N-129398-gbfce5ca571-20261129`，SHA256 `2b2e9be5267f086cbf3922d2aba9e53c116515d915b4f9f0af395feadedf67de`
- Draft Release（未公开，仅供审核）：`native-v1.0.0-rc.3`，https://github.com/ailciat/bili-extractor/releases/tag/untagged-cece2c8564d5aea31a9a
- 公开 Release / 正式下载链接：**暂无**。正式 `native-v1.0.0` 未创建。
- Draft 构建提交：`f5baee7f35c9058dce91dd1ea20f21a3a58d3b70`；ZIP SHA256：`abee8538b6e798dded1db13f112da795fd34f7de9869e2665dc17c1ebb15a5b6`


## 当前状态同步（2026-11-30）

本文件下方仍是 **84db0b2 / 1.0.0** 的历史实机验收记录，不代表当前分支已重新验收。

- 本阶段开始基线：`d2b5cca`；随后完成第五阶段窗口/生命周期改动。
- 当前构建：Avalonia **12.2.0**，目标 `net8.0`，构建 SDK 为 .NET **10.0.404**。
- 现有 Draft：`native-v1.0.0-rc.3` 指向 `f5baee7`；在 `d2b5cca` 时落后 **5 个提交**，本阶段提交后为 **6 个提交**。窗口改动详见 `docs/native-window-chrome-phase5.md`。
- P2 干净 Windows VM、P3 CI artifact 完整下载对比仍为 **未测试**；本轮没有用新改动重新做登录/1080P/音视频验收。
- Draft Release 未修改、未公开；正式 Release 未创建。

## 测试环境

- Windows 11，OS Build **10.0.26200**，x64，当前用户 `ace`
- **不是全新 Windows VM**：本机安装有 .NET SDK、Node.js 等开发环境
- 应用从 ZIP 解压到 `%TEMP%` 临时目录运行；子进程 `PATH` 仅 `C:\Windows\System32;C:\Windows`
- 下载测试使用 `BILI_NO_PROXY=1` 绕过本机故障代理；该代理会把部分 B 站 CDN 指向 TLS 故障节点
- 未使用旧 Electron 凭据、未修改 Electron 用户数据

## 自动化测试

```text
dotnet build BiliExtractor.sln -c Release   → 0 警告 / 0 错误
dotnet test  BiliExtractor.sln -c Release   → 200 通过 / 0 失败 / 0 跳过

npm run check → 通过
npm test      → 18 通过 / 0 失败
```

自动化覆盖：下载临时文件/原子替换、网络与本地存储错误分类、超时、取消、重定向与 scheme/port、凭证最新记录选择、DPAPI 更新/删除、设置、缩略图缓存等。

## P0 登录态验收

| 项目 | 结果 | 证据/说明 |
|---|---|---|
| 扫码登录 | **通过** | 登录窗口二维码生成、轮询「等待扫码」→ 用户扫码确认，主窗口显示已登录；未记录二维码/Cookie/用户名 |
| `credential.dpapi` 创建 | **通过** | 登录后文件存在，694 B；DPAPI 后端测试覆盖创建/读取 |
| 完全退出后重启 | **通过** | 关闭进程后重启，主窗口仍显示已登录 |
| 主动退出登录 | **通过** | 设置 → 退出登录；`credential.dpapi` 变为不存在，主窗口显示游客模式 |
| 退出后重启 | **通过** | 再次启动仍为游客模式，未恢复旧登录态 |
| 凭证备份/恢复 | **通过** | 测试前备份 `credential.dpapi`（694 B）与 settings（220 B），校验存在/大小/哈希后继续；测试后验证恢复并确认登录可用 |
| 异常覆盖/清空检查 | **通过（自动化）** | `SecureCredentialStore` 多后端加载改选 `SavedAt` 最新；DPAPI 更新/删除、旧后端遮蔽场景均有测试 |
| 安全测试流程 | **通过** | 新增 `scripts/backup-appdata.ps1`：复制后逐文件 SHA256 校验；校验失败立即终止；只有显式 `-RemoveSource` 才删除。本轮未删除应用数据目录 |

> 说明：上一轮误删的原生凭据已通过本次重新扫码恢复；未读取或解密旧 Electron 凭据。

## P1 登录后下载验收（真实 B 站）

来源视频：`BV1dw1gzDErU`（公开视频，时长约 79 秒）

| 项目 | 结果 | 数据 |
|---|---|---|
| 1080P 及以上列表 | **通过** | 画质下拉包含 `1080P+`、`1080P` |
| 1080P DASH 下载 | **通过** | 选择 `1080P`；MP4 **23,236,250 B** |
| 音视频完整性 | **通过** | `ffmpeg -i`：Video H.264 1078×1920@30fps；Audio AAC 48 kHz stereo；容器时长 **00:01:18.55** |
| 解码/可播放性 | **通过** | `ffmpeg -v error -map 0:v:0 -map 0:a:0 -f null -` → 退出码 **0**，无解码错误 |
| FFmpeg 合并 | **通过** | 任务状态 `Completed`（`FfmpegMuxer` 在非 0 退出时必定抛错），输出为合并后的单 MP4；未单独打印 mux 子进程退出码 |
| 音画同步 | **部分** | 容器/流时长一致且完整解码成功；未做逐帧 A/V drift 测量 |
| 音频提取 | **通过** | M4A **1,392,916 B** |
| 封面提取 | **通过** | JPG **209,898 B** |
| 中文/特殊字符文件名 | **通过** | 中文标题含 `【】`、空格、破折号，最终文件名正常 |
| 取消任务 | **通过** | 最终包 `88a1…`：取消后状态已取消，`.tmp/.part` 均为 0 |
| 下载中关闭程序 | **通过** | 最终包 `88a1…`：进程退出，`.tmp/.part` 为 0，无 ffmpeg 残留 |
| 临时文件清理 | **通过** | 以上场景均为 0 残留 |

> 说明：1080P 的 `ffmpeg -i` 流探测值（1078×1920、78.55s）与解码 exit 0 采集自 `8b836f` 同源码构建包；最终 `84db0b2` / ZIP `88a1…` 包重新下载得到相同的 23,236,250 B MP4，未重复执行流探测命令。

## P2 干净 Windows 环境

| 项目 | 结果 | 原因 |
|---|---|---|
| 全新 Windows 11 x64 VM、无 .NET SDK/Node/Electron | **未测试** | 当前无可用干净 VM；用户确认无法提供 |
| 从最终 ZIP 在干净环境直接启动 | **未测试** | 同上；仅在本机以 Node-free PATH 运行自包含包，不能等同干净系统 |
| 干净环境登录/1080P/取消/重启 | **未测试** | 依赖干净 VM，未伪造结果 |

## P3 CI artifact 验证

| 项目 | 结果 | 说明 |
|---|---|---|
| 下载 `d3ca490` 的 CI artifact ZIP | **未测试** | GitHub artifact 下载吞吐不足：此前 280 秒仅 12/137 MB；本轮仅取得元数据 |
| CI artifact SHA/解压/文件清单 | **未测试** | 未获得完整 ZIP；不能用本地包代替 |
| 本地包与 CI artifact 对比 | **未测试** | 同上 |

Artifact 元数据：ID `15319731206`，名称 `bili-extractor-native-ci-win-x64`，大小 `116,379,761 B`，未过期。  
对应 CI run：https://github.com/ailciat/bili-extractor/actions/runs/46284260584

## P4 下载器公开注入边界

- `HttpStreamDownloader` 公开构造器只接受 `additionalHostRestriction`，内部先执行 `BiliStreamHostGuard.IsAllowed`，因此只能进一步收紧，不能放空白名单。
- HttpClient/Handler 注入改为 internal，仅供测试；生产 Handler 强制 `AllowAutoRedirect=false`。
- scheme/port/host、userinfo、HTTPS 降级、重定向次数测试全部保留；新增公开限制器不能放宽/可收紧测试。
- 测试总数 200。

## 发布包检查

| 检查项 | 结果 |
|---|---|
| EXE 存在且启动 | 通过 |
| FFmpeg 存在并可执行 | 通过 |
| 无 Node.js / Electron / node_modules | 通过 |
| 无 PDB / `.tmp` / `.part` | 通过（0 个） |
| ZIP 解压 | 通过（临时目录运行） |
| SHA256 与 `SHA256SUMS-native.txt` 一致 | 通过（本地包） |

## 失败 / 未测试汇总

1. **P2 干净 Windows VM 全部未测试**：无可用 VM，不能用本机自包含包冒充。
2. **P3 CI artifact 全部未测试**：下载吞吐不足，未取得完整 ZIP；未做本地包/CI artifact 对比。
3. 音画同步仅验证时长一致与完整解码，未做逐帧 drift。
4. FFmpeg mux 子进程退出码未单独记录；由任务 Completed 与后续 decode exit 0 间接验证。
5. 上一轮误删凭据事故已在本次重新登录后恢复；安全备份脚本已加入，后续测试不得绕过备份验证。

## 发布策略

- 保持旧 Electron `v*` Tag 与 Release 不变，未替换正式发行流程。
- 独立原生工作流为 `.github/workflows/native-release.yml`，只响应 `native-v*`，只创建 Draft Release；详见 `docs/native-release.md`。
- 未创建正式 `native-v1.0.0` Tag/Release。`native-v1.0.0-rc.1` 在构建前因 Release 检查字段错误失败，`native-v1.0.0-rc.2` 在包校验后、生成说明时因 FFmpeg 版本捕获方式失败；两者均未创建 Release。`native-v1.0.0-rc.3` run `46288456085` 成功并创建了未公开 Draft（132 秒），尚无公开/正式 Release。
- Draft 自动构建、校验、上传成功不等于 P2/P3 通过；本次只下载了 112 B 的 SHA 文件，未完整下载 116 MB ZIP。只有 P2/P3 等阻塞项真正通过并人工审核后，才可公开 Release。