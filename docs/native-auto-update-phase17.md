# 原生第十七阶段：应用内自动更新

## 一、更新检查

- `GitHubUpdateClient` 通过 GitHub Releases API 查询正式 Release，不解析网页。
- 只接受 `native-v<major>.<minor>.<patch>` 且 `draft=false`、`prerelease=false` 的版本；带 `-rc` 等后缀的 Tag、Draft 和 Pre-release 全部忽略。
- 选择版本最高的正式 Release，并只接受同时包含以下资产的版本：
  - `bili-extractor-native-<版本>-win-x64.zip`
  - `SHA256SUMS-native.txt`
- 当前版本来自桌面程序集版本；检查失败抛出可读的 `UpdateException`，启动时后台检查失败只更新设置页状态，不阻断应用。
- 设置页支持每天、每周、从不检查；最近检查时间写入设置，启动时只有到期才请求。手动检查始终可用。

## 二、下载与校验

- ZIP 与 SHA256 文件下载到 `%TEMP%\BiliExtractorUpdate\<版本>`，不覆盖现有程序。
- 下载使用响应头和流式读取报告进度，支持取消；取消或失败会删除 `.part`/临时 ZIP，可重新下载。
- 下载完成后从 `SHA256SUMS-native.txt` 读取对应 ZIP 的 SHA256，重新计算并比较；失败删除包并提示。只有通过的包才会显示「立即重启更新」。

## 三、独立更新器

- 新增 `BiliExtractor.Updater` 项目，发布为自包含单文件，位于便携包 `updater/BiliExtractor.Updater.exe`。
- 主程序把更新器复制到临时目录，传入主进程 PID、ZIP、SHA、目标目录、备份目录和启动程序后退出。
- 更新器等待主程序退出，重新校验 ZIP SHA，解压到临时目录并检查必要文件。
- 只备份“新包会覆盖的旧程序文件”，不删除程序目录中用户自行添加的文件；用户设置、下载目录和凭据位于用户数据目录，更新器不读取或修改。
- 替换使用逐文件备份 + 清单；复制失败自动回滚。新程序启动失败时再次回滚并启动旧版本。失败信息写入临时日志并在需要时弹窗提示。

## 四、界面

设置窗口新增 Material 3 卡片「软件更新」：

- 当前版本与最新版本
- 检查频率（每天 / 每周 / 从不）
- 检查更新、下载更新、取消下载、立即重启更新
- 下载进度、更新状态、更新说明

启动后后台检查沿用同一状态机；不需要额外导航页面。

## 五、发布流程

- `publish-native.ps1` 在发布目录生成 `updater/BiliExtractor.Updater.exe`，并随 ZIP 一起打包。
- `verify-native-package.ps1` 增加更新器存在性、x64 PE 检查，以及主程序 16/32/256 图标检查。
- `dotnet-ci.yml` 独立构建增加 Updater 项目。
- `native-release.yml` 仍只创建 Draft，不自动公开；正式 Tag（无预发布后缀）的 Draft 不带 `--prerelease`，预发布 Tag 仍标记 Pre-release。Draft 与 Pre-release 不会被更新客户端发现。

## 六、测试

新增测试使用本地模拟 GitHub 响应、内存 HTTP Handler 和临时目录：

- 正式版本解析与版本比较；预发布/Draft/外来 Tag 过滤；最高正式版本选择
- GitHub API 5xx、网络异常
- SHA256 正确下载、错误校验删除临时文件
- 下载取消不留包；网络失败后重新下载成功
- 安装器 SHA 错误不修改目标；成功替换只改包内文件、保留用户文件与本地凭据文件
- 复制失败自动回滚；成功后手动回滚恢复旧文件
- 更新检查频率设置持久化

实际执行：更新相关测试 **16 项**通过（含 SettingsService 更新字段）；完整 CI 见提交后的 GitHub Actions 结果。由于仓库当前只有未公开 Draft、没有正式 Release，未对线上正式包执行真实下载安装；下载/校验/替换/回滚均由模拟 Release 与临时目录测试覆盖。

## 七、边界

- 未修改 B 站 API、下载引擎、登录逻辑、Material 3 视觉方向。
- 不自动创建 Tag 或正式 Release，不修改现有 Draft。
- 更新器不触碰用户数据目录；未校验的 ZIP 不会被执行或替换。
- 旧 Git 历史、Tag 与 Release 保留。