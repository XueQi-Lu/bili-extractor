# 原生第十五阶段：Windows 应用图标

## 一、图标资源

- 新增 `BiliExtractor.Desktop/Assets/app.ico`：真正的多尺寸 ICO 容器，包含 16、24、32、48、64、128、256 像素。
  - 16–64 使用 32 位 BMP/DIB 条目；128/256 使用 PNG 条目。
  - 图形为 Material 3 蓝色圆角底（`#0B57D0`）+ 现有 UI 的白色链接图标，通过 SkiaSharp 精确渲染同一 `IconLink` 路径。
- 新增 `BiliExtractor.Desktop/Assets/app.png`（256×256）作为 Avalonia 窗口图标资源。
- 未保留或引用旧的 `avalonia-logo.ico`。

## 二、配置

- `BiliExtractor.Desktop.csproj`：
  - `<ApplicationIcon>Assets\app.ico</ApplicationIcon>`，EXE 自身包含图标资源。
  - `AvaloniaResource Include="Assets\app.png"`，图标嵌入程序集，不依赖发布目录外部文件或开发机绝对路径。
- 主窗口、登录窗口、设置窗口均设置 `Icon="/Assets/app.png"`，图标句柄由窗口持有，应用运行期间不释放。

## 三、发布校验

`scripts/verify-native-package.ps1` 新增 EXE 图标检查：

- 使用 `PrivateExtractIcons` 分别提取 16、32、256 像素图标；
- 任一尺寸缺失即拒绝发布包。

便携包生成（自包含文件夹 + ZIP）通过 `dotnet publish` 继承 `ApplicationIcon`；窗口 PNG 作为 Avalonia 资源编入 DLL，不需要额外复制文件。

## 四、实际验证

- Release EXE 图标组：`16, 24, 32, 48, 64, 128, 256`。
- 发布包 EXE 图标组相同；`verify-native-package.ps1` 通过。
- 运行时窗口图标：
  - 主窗口、登录窗口、设置窗口的大/小图标句柄均存在；
  - 三个窗口图标像素哈希一致；
  - 关闭并重启后图标哈希不变。
- 任务栏实际截图显示蓝色链接图标；Alt+Tab 切换器显示同一图标与窗口标题。
- 发布目录启动的 EXE 窗口图标与 Release 构建一致（256×256 像素哈希相同）。
- 未发现空白图标或 Avalonia 默认模板图标。

## 五、范围

- 未修改 B 站 API、下载引擎、登录逻辑或 Material 3 布局。
- 未创建 Tag/Release，未修改 Draft；旧 Git 历史、Tag 与 Release 保留。
- 只执行了图标相关构建、发布、发布包校验和 Windows 实机图标检查，未重复业务验收。