## 哔哩提取器 原生版 v{{VERSION}}（Draft 候选）

> 这是一个 **Draft Release（未公开）**，仅供人工审核，尚未作为正式版本发布。  
> 请勿把此 Draft 当作正式下载版本；旧 Electron `v*` Release 不受影响。

### 构建信息

- 构建版本：`v{{VERSION}}`
- 源码提交：`{{SOURCE_SHA}}`
- 发布包：`{{ZIP_NAME}}`
- ZIP SHA256：`{{ZIP_SHA256}}`
- 内置 FFmpeg：`{{FFMPEG_VERSION}}`
- 发布状态：{{DRAFT_STATE}}

### 简要变更

{{CHANGES}}

### 安装与校验（Windows x64 便携版）

1. 解压 `{{ZIP_NAME}}` 到任意目录。
2. 运行 `BiliExtractor.Desktop.exe`；无需安装 .NET 运行时或 Node.js。
3. 使用 PowerShell 校验下载包：

```powershell
Get-FileHash .\{{ZIP_NAME}} -Algorithm SHA256
```

结果应与本页的 ZIP SHA256 完全一致。

### 发布前自动校验结果

- [x] Tag 源码 SHA 与检出提交一致
- [x] 同提交 Native .NET CI 已通过
- [x] 项目版本与 Tag 基线一致
- [x] Windows x64 EXE 与内置 FFmpeg 存在
- [x] FFmpeg 可执行，自包含 .NET 依赖齐全
- [x] ZIP 与 `SHA256SUMS-native.txt` 一致
- [x] 不包含 PDB、Node.js、Electron、`node_modules` 或临时文件
- [x] Release 以 Draft 创建，未自动覆盖旧 Release

### 仍需人工审核的项目

- [ ] 在干净 Windows x64 环境解压并启动（当前仍未测试，不能用本机开发环境替代）
- [ ] 完整下载并核对 CI artifact / 本地包（当前仍未测试）
- [ ] 按 `docs/native-windows-smoke-test.md` 复核关键路径
- [ ] 确认全部阻塞项通过后，再由人工决定是否公开此 Draft

旧 Electron 版本仍保留原有 `v*` Tag 与 Release，请按名称区分下载。