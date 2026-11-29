# 原生版 Release 流程（Draft First）

## 流程边界

| 项目 | Electron 旧版 | .NET 原生版 |
|---|---|---|
| 工作流 | `.github/workflows/build-exe.yml` | `.github/workflows/native-release.yml` |
| Tag 规则 | `v*` | 仅 `native-v*` |
| 发布行为 | 保持原样，不改动 | 始终先创建 **Draft Release** |
| 产物 | 既有 EXE/安装包 | Windows x64 自包含 ZIP + `SHA256SUMS-native.txt` |

两者 Tag 前缀不重叠：`native-v1.0.0-rc.1` 不会触发 Electron 的 `v*` 工作流，旧 Release 不会被覆盖或删除。

## Tag 与版本规则

- Tag 必须匹配 `native-v<major>.<minor>.<patch>`，可带 `-rc.N` 等预发布后缀。
- Tag 的数字基线必须等于 `BiliExtractor.Desktop/BiliExtractor.Desktop.csproj` 的 `<Version>`；预发布后缀写入包版本。
- 首次流程验证已使用 **`native-v1.0.0-rc.3`** 完成，只生成 Draft Release；正式 `native-v1.0.0` Tag/Release 未创建。
- 正式发布必须由人工审核 Draft 后决定，工作流本身不会公开 Release。


## 当前分支、Draft 与构建工具链

- `native-v1.0.0-rc.3` 指向 `f5baee7f35c9058dce91dd1ea20f21a3a58d3b70`。
- 本阶段开始基线为 `d2b5cca`，当时该 Tag 落后 **5 个提交**；本阶段（Avalonia 12 与窗口/队列生命周期）提交后为 **6 个提交**。
- 现有 Draft 的 ZIP/SHA 资产保持不变；**不要修改、覆盖或公开它**。
- 本分支已升级到 Avalonia **12.2.0**；应用目标仍为 **net8.0**，但构建需要 **.NET 10 SDK**（Avalonia 12 analyzer 需要 Roslyn 4.14）。CI 同时安装 .NET 10 SDK 与 .NET 8 运行时。
- 本轮不创建新 Tag、不创建正式 Release，也不重新生成 Draft。

## 工作流步骤

1. 检出 Tag 对应源码，校验 `HEAD` 等于 Tag 指向的提交。
2. 确认同一提交已有成功的 Native .NET CI；没有则拒绝发布。
3. 校验 Tag 基线版本与项目版本一致。
4. 拒绝同 Tag 已存在 Release，避免覆盖或删除旧版本。
5. Release 构建 + 测试，独立下载 FFmpeg。
6. `publish-native.ps1` 构建 Windows x64 自包含包并生成 ZIP/SHA256。
7. `verify-native-package.ps1` 解压并校验：
   - x64 PE：`BiliExtractor.Desktop.exe`、内置 `ffmpeg.exe`
   - 自包含依赖：`hostfxr.dll`、`hostpolicy.dll`、`coreclr.dll`、`clrjit.dll`、`System.Private.CoreLib.dll` 等
   - FFmpeg 可执行
   - EXE 文件版本与 Tag 基线一致
   - ZIP 与 `SHA256SUMS-native.txt` 哈希一致
   - 不存在 PDB、Node.js、Electron、`node_modules`、`.tmp`、`.part`、`.partial`
8. 使用 `docs/release-notes-native-template.md` 生成发布说明，包含：
   - 构建版本
   - 源码提交 SHA
   - ZIP 文件名与 SHA256
   - 内置 FFmpeg 版本
   - 简要变更
9. 只有以上步骤全部成功，才调用 `gh release create --draft --prerelease` 上传 ZIP 与 SHA256 文件。
10. 创建后复核 `isDraft=true` 及两个资产都存在；不自动公开、不覆盖、不删除旧 Release。

## 失败行为

- 构建、测试、校验、生成说明任一步失败：不会执行 Release 创建，因此不会上传不完整产物。
- 同 Tag Release 已存在：工作流直接失败，等待人工处理。
- Draft 创建后复核失败：工作流失败，Draft 仍保持未公开状态，需要人工检查。
- 工作流没有任何自动删除 Release 的步骤。

## 本地验证

```powershell
./scripts/verify-native-package.ps1 `
  -Version 1.0.0 `
  -ZipPath artifacts/bili-extractor-native-1.0.0-win-x64.zip `
  -ShaFile artifacts/SHA256SUMS-native.txt
```

已用本地 1.0.0 包验证通过：223 个文件、217 个 DLL，EXE 版本 `1.0.0.0`，FFmpeg `N-129398-gbfce5ca571-20261129`。

随后以 `1.0.0-rc.1` 在独立临时输出目录完成一次本地候选打包验证：

- ZIP：`bili-extractor-native-1.0.0-rc.1-win-x64.zip`
- SHA256：`0c14ca51584ba7ec99359a59460914881bf9a93830fef25b611df58ec6b8aa32`
- EXE ProductVersion：`1.0.0-rc.1+d8c6ecb6558c9bff3ad023c37b50dbd16ec951aa`
- 223 个文件、217 个 DLL；校验通过

该包只是本地流程彩排，不是 CI artifact，也不是 Draft Release，不能替代 P2/P3 验收。

## 尚未关闭的验收项

- **P2 干净 Windows VM 仍未测试**：不能用本机（安装有 SDK/Node）替代。
- **P3 CI artifact 完整下载/对比仍未测试**：此前下载吞吐不足，不重复低吞吐尝试；CI artifact 不等于本地包验收。
- 上述项目即使 Draft Release 自动流程成功，也不能标记为通过。

## 流程验证记录

- 2026-11-30：`native-v1.0.0-rc.1` 触发 run `46287707176`，在「确认同名 Release 尚不存在」步骤失败；原因是 `gh release list --json` 不支持 `url` 字段。该次运行在构建前停止，未创建 Release，也未上传产物。
- 2026-11-30：`native-v1.0.0-rc.2` 触发 run `46288016391`，构建与包校验通过，但在「生成发布说明」读取 FFmpeg 版本时，`Select-Object -First 1` 提前关闭输出管线使退出码判定失败；仍未创建 Release、未上传产物。修正为完整读取 `-version` 输出后取首行，使用 `native-v1.0.0-rc.3` 重试。
- 2026-11-30：`native-v1.0.0-rc.3` 触发 run `46288456085`，成功完成构建、包校验、说明生成与 Draft 上传（耗时 132 秒）。`rc.1`/`rc.2` 两次失败均发生在创建 Release 之前，未留下 Release 或上传产物。

## Draft Release 结果

- Tag：`native-v1.0.0-rc.3`
- Draft URL：https://github.com/ailciat/bili-extractor/releases/tag/untagged-cece2c8564d5aea31a9a
- 源码提交：`f5baee7f35c9058dce91dd1ea20f21a3a58d3b70`
- Workflow run：https://github.com/ailciat/bili-extractor/actions/runs/46288456085
- ZIP：`bili-extractor-native-1.0.0-rc.3-win-x64.zip`，`116,587,454 B`（约 111.2 MiB）
- ZIP SHA256：`abee8538b6e798dded1db13f112da795fd34f7de9869e2665dc17c1ebb15a5b6`
- GitHub 资产 digest：`sha256:abee8538...15a5b6`，与说明/SHA 文件一致
- `SHA256SUMS-native.txt`：已下载核对，112 B
- `isDraft=true`、`isPrerelease=true`、`publishedAt=null`：未公开
- 同 Tag Release 列表仅此 Draft；未创建正式 `native-v1.0.0`

说明：本次只下载并核对 112 B 的 SHA 文件；没有完整下载 116 MB ZIP，因此 P3 的“完整下载/本地包对比”仍未测试。

## 人工发布决策

人工审核 Draft 时至少确认：

- ZIP 与 SHA256 可从 Draft 下载并校验一致。
- 在干净 Windows x64 环境从 ZIP 启动、完成约定的关键路径。
- 对照 `docs/native-windows-smoke-test.md` 复核未测试项和阻塞项。
- 确认后才手动公开 Release；不是由本工作流自动完成。