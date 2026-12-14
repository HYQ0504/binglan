# 自研改动面（合并官方时的必看清单）

基线：`v1.5.1`（2026-12-14 已合并）。下面是 `git diff v1.5.1 HEAD` 的分类结果：改动 110 个文件、+12943 / -638（已排除误提交的 `publish-0914/` 构建产物，那 399 个 dll/exe 不算自研改动）。第二张表的数字按本次合并后重新生成；**用前先按 `git diff --numstat v1.5.1 HEAD` 复核**。官方发新版时，**只有第二张表里的文件可能冲突**。

## 一、独立新增文件（合并零冲突，不用管）

| 文件 | 干什么 |
| --- | --- |
| `Windows/FileBoxWindow.InternalDrag.cs` | 跟手拖拽、锁指针、最近格兜底、拖入文件夹 |
| `Windows/FileBoxWindow.ReorderMotion.cs` | 让位/收尾动画、容器复用复位 |
| `Windows/FileBoxWindow.MarqueeSelect.cs` | 框选多选 |
| `Windows/FileBoxWindow.Compress.cs` | 右键压缩 |
| `Windows/FileBoxWindow.Undo.cs` | 撤销栈 |
| `Windows/FileBoxWindow.Filter.cs` | 盒内就地筛选（Ctrl+F / 放大镜） |
| `Windows/FileBoxWindow.ImageViewer.cs` | 图片条目跳自带看图窗口 |
| `Windows/ImageViewerWindow.cs` | 全屏看图窗口（方向键/滚轮翻页） |
| `Windows/FileBoxWindow.CrossBoxDrag.cs` | 跨盒拖拽：找目标盒、高亮、整条搬移 |
| `Services/FileBoxDragRaiseWatcher.cs` | 拖动时的置顶看护 |
| `Services/FileBoxRaiseDiagnostics.cs` | 置顶诊断日志 |
| `Services/DesktopLayerArbiter.cs` | 桌面层归属仲裁 |
| `Services/CardLayerScheduler.cs` | 卡片层级调度 |
| `Interop/ShellThumbnailProvider.cs` | 系统缩略图（图片磁贴用） |
| `Interop/OpenWithHandlerProvider.cs` | 打开方式处理 |
| `TopBar/MyFinderBatteryCli.cs` | MyFinder 电量数据源 |
| `Windows/TrimmedTextBlock.cs` | 省略号文本 |
| `Core/Desktop/FileDragRules.cs` | 拖放规则 |
| `Core/Services/MissingFileFinder.cs` | 失效映射找回 |

## 二、改在官方文件里的侵入点（会冲突，重点看）

| 文件 | 相对官方的改动量（v1.3.0 口径） | 动了什么 |
| --- | --- | --- |
| `Windows/FileBoxWindow.xaml.cs` | +1354 / -104 | 磁贴命中排除被拖项、重排后复位容器、列表重建、拖入文件夹、关闭时释放光标裁剪、拖出的 `Preferred DropEffect`、缩略图加载（与官方同名方法并存）、列表按筛选词过滤、图片条目跳看图窗口、打开方式二级菜单 |
| `WidgetCoordinator.cs` | +904 / -91 | 外设电量三源选择与回退、顶栏按“桌面图标是否显示”抑制、盒子遮挡调度、Dock 与任务栏联动 |
| `TopBarWindow.xaml.cs` | +420 / -46 | 顶栏模块样式切换、电源入口、外设电量接入、`ITopBarEnvironment` 兼容层 |
| `Windows/InformationWidgetWindow.xaml.cs` | +244 / -13 | 独立卡片字号 15 / 组合卡 19、垂直对齐、天气 fit 参考高度 |
| `Windows/FileBoxWindow.xaml` | +253 / -84 | 磁贴模板（深色悬停提示＋图片预览）、贴边色条、左侧 tab 条、磁贴高度固定 82、标题栏筛选框与放大镜按钮、两行省略文件名 |
| `Services/ScheduledShutdownService.cs` | +167 / -12 | 定时关机（非强制，可取消） |
| `Core/Services/WeatherService.cs` | +165 / -8 | 1–7 天可配预报、空气质量、与官方逐小时合并进同一次请求 |
| `Services/FileMappingWatchService.cs` | +138 / -6 | 映射监听与自动刷新、改名即时回调 |
| `Core/Services/FileMappingService.cs` | +134 / -8 | `Reorder` 等映射操作、`StrCmpLogicalW` 自然排序 |
| `Windows/IceBlueDockWindow.xaml.cs` | +264 / -12 | 托盘唤回兜底、单屏 Dock 判定 |
| `WidgetCoordinator.FileBoxGroups.cs` | +1 / -0 | 组合盒分组、遮挡隐藏（v1.3.0 起主体取官方，仅保留 `ExpectRemoval` 一行） |
| `Windows/WidgetWindowBase.cs` | +89 / -48 | 卡片通用行为（拖窗、层级、锁定位置菜单项） |
| `Taskbar/TaskbarAdapter.cs` | +73 / -4 | 任务栏透明与随图标隐藏 |
| `Core/Models/TopBarState.cs` | +87 / -14 | 顶栏状态字段、外设电量来源、提醒上限 3 |

其余零散小改动（`CleanDesktopAdapter`、`LauncherIconCache`、`TopBarHost`、`ShellLauncher`、`TrayOverflowController`、`IceBlueDockWindow`、`DockWindowPreview*`、`CardMotionAnimator`、`SettingsWindow`、`DockItemComposer`、`DockPreviewRules`、`DiagnosticReportBuilder`、`LocalStateStore`、`RedirectionGuardRelaunchRules`、`EntryPoint`、`NativeMethods`、`FileBoxWindow.Groups/HoverReveal`、`WidgetCoordinator.MultiScreen`）每处都在 50 行以内。随时用 `git diff --numstat v<tag> HEAD` 重新生成准确数字。

## 三、合并流程（照做，别临场发挥）

```powershell
pwsh -NoProfile -File tools\merge-upstream.ps1 -Tag v1.3.0 -Upstream 'https://ghfast.top/https://github.com/keros68/binglan.git'
```

脚本会：拉标签（本机直连 GitHub 不通，必须带 `-Upstream` 走 ghfast 镜像）→ 合并 → 文档/版本号类冲突自动解（取自研、换版本串）→ 把代码冲突连同上下文打进 `D:\BingLanCustom\merge-report-v1.3.0.txt`，只留代码冲突给人工。只想看看有多少冲突就加 `-ProbeOnly`，试完自动 `merge --abort`。

改完之后：

```powershell
dotnet build 'src\BingLan.App\BingLan.App.csproj' -c Release -r win-x64   # 热编译约 16 秒
dotnet publish 'src\BingLan.App\BingLan.App.csproj' -c Release -r win-x64 --self-contained true -o D:\BingLanCustom\publish-130 -v:q
```

`-r win-x64` 必须带，否则原生 Tray 目标的输出路径对不上，会去调 `build.ps1` 然后因为缺 Visual Studio C++ 工具链报错。

## 四、已知的坑

- **上游取不到**：本机直连 `github.com` 全部超时（DNS 落到 20.6.7.17，不通）。所有 fetch / merge 都走镜像：`-Upstream 'https://ghfast.top/https://github.com/keros68/binglan.git'`。
- **官方会删自研依赖的类**：v1.3.0 把 `BatteryHubCli`、`MyFinderBatteryCacheReader`、`Core/TopBar/MyFinderCacheParser` 连同 `PeripheralBatterySnapshot.IsCachedSource` 一起删了（改成只支持 Windows 原生）。合并时必须从 HEAD 取回这几个文件，并把 `PeripheralBatterySnapshot` 用回自研形状，否则外设电量的三源选择与 MyFinder 回退全废。

- **行尾**：仓库主体是 LF，但官方部分文件（`TopBarWindow.TrayPanel.cs`、`FileBoxWindow.Expansion.cs`、`Core/Models/InformationSnapshot.cs`）是 CRLF。改这些文件要跟官方保持一致，否则整篇 diff。用 `Set-Content` / `[IO.File]::WriteAllLines` 改文件会写成 CRLF，一次就把 diff 撑到七千行（上次就是这样）。改仓库文件统一用 `[IO.File]::WriteAllText($p, $text, (New-Object System.Text.UTF8Encoding($false)))`，文本里用 `` `n ``。
- **XAML 手写**：重写模板段时容易漏闭合标签，编译报 `MC3000` 后面紧跟行号，照着补。
- **自动化验证**：盒子左侧 `x≈1160–1230` 是 tab 条热区，指针路过会切页；豆包窗口常驻挡住 `x≳1490`，只能操作左 2–3 列；盒子 header 是拖窗热区。
- **改盒子位置**：`Placement.Left/Top`（DIP）与所有 `DisplayLayouts[]`（物理像素）都要改，且同一 `GroupId` 的每个 tab 都要改，否则被写回。
- **验证别只看静态帧**：拖拽至少测一次“末位拖到首位”，那是容器复用最狠的情形。
