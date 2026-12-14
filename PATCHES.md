# 定制移植清单（PATCHES）

冰蓝桌面定制分支 `custom-v093` 的自研内容总账。升级官方版本时对着它走一遍，能少踩大半的坑。

- 基线：官方 `keros68/binglan`
- 本地根提交：`e4363cd`（内容等于官方 v0.9.0）
- 当前：已合并 v1.3.0（上游 v1.0.0 → v1.3.0），分支 `custom-v093`
- 自研提交：52 个（不含两次 upstream import）

改官方共享文件的地方，就是下次升级的冲突点。下面每条都标了关键文件。

---

## 一、顶栏

| 功能 | 关键文件 | 提交 |
| --- | --- | --- |
| 电源按钮：睡眠 / 重启 / 关机 | `TopBarWindow.xaml.cs`、`ScheduledShutdownService.cs`、`SettingsWindow.TopBarEditor.cs`、`TopBarState.cs` | `b00ac96` |
| 关机 / 重启不再二次确认，与睡眠一致 | `TopBarWindow.xaml.cs` | `20eeffa` |
| 电源浮层纳入统一浮层管理，点空白或移开鼠标即关闭 | `TopBarWindow.SystemFlyouts.cs`、`TopBarWindow.xaml.cs` | `2271902` |
| 显示桌面图标时隐藏顶栏（隐藏原因改为集合，避免和游戏模式互相覆盖） | `TopBarHost.cs`、`TopBarState.cs`、`WidgetCoordinator.cs` | `968fa53` |
| 外设电量 MyFinder 数据源（无 BatteryHub 时回退） | `MyFinderBatteryCli.cs` | `248175c` |
| 性能模块可拖动钉宽，数字位数变化不再左右晃 | `TopBarWindow.xaml.cs`、`TopBarState.cs` | `7475376` `da9c54b` |
| 双击桌面临时看图标时顶栏同样让开（原先 `_temporaryNativeDesktopActive` 会提前清掉抑制） | `WidgetCoordinator.cs`、`TopBarVisibilityRules.cs` | `bf9ed84` |

## 二、收纳盒 · 交互与置顶

| 功能 | 关键文件 | 提交 |
| --- | --- | --- |
| **收纳盒内拖框选多个条目** | `FileBoxWindow.MarqueeSelect.cs`（新）、`FileBoxWindow.xaml`、`WidgetWindowBase.cs` | `29db241` |
| 悬停 / 拖动文件时浮到最上层，右键不再下沉 | `FileBoxDragRaiseWatcher.cs`、`FileDragRules.cs`、`ShellSurfaceNativeMethods.cs` | `c3a7b29` `7b59ffb` |
| 拖动置顶修复：工具提示遮挡、快速甩动、右键拖动 | 同上 | `f8a8f63` |
| 展开守顶五连：持续置顶、被压住时再确认、折叠动画、被“保持Z序”吞掉、本拍新增被跳过 | `FileBoxWindow.HoverReveal.cs`、`FileBoxDragRaiseWatcher.cs`、`WidgetWindowBase.cs`、`FileBoxRaiseDiagnostics.cs` | `4ec9f3e` `94f06da` `c0deb61` `2517183` `6d719df` |
| 右键菜单不抢置顶带最上 | `FileBoxWindow.xaml.cs`、`WidgetWindowBase.cs` | `55014fd` |
| 盒子内拖文件到文件夹磁贴即移入（Ctrl 复制），拖出即移出 | `FileBoxWindow.xaml.cs` | `2b7c8a2` `1b9f828` |

## 三、收纳盒 · 外观与文件名

| 功能 | 关键文件 | 提交 |
| --- | --- | --- |
| 文件名按桌面规则两行截断、选中显示全名、盒子自动长高 | `FileBoxWindow.Expansion.cs`、`TrimmedTextBlock.cs`、`FileBoxWindow.xaml` | `600573e` `cf78ab8` |
| 选中长名字：同色衬底、绘制在图标之上、不撑高盒子、不移动排布 | `TrimmedTextBlock.cs`、`FileBoxWindow.xaml` | `f8d119f` `ac6e113` `b00cb00` |
| 磁贴高度不随名字行数与焦点变化 | `FileBoxWindow.xaml`、`TrimmedTextBlock.cs` | `5804c12` |
| 图标排布恢复官方网格（统一行高、左上角起排） | `TileGridPanel.cs` | `e2d6223` |
| 悬停磁贴浮出完整文件名与路径，不改布局 | `FileBoxWindow.xaml` | `9ac3144` |
| 去掉点击 / 选中展开全名，只走悬停提示 | `FileBoxWindow.xaml(.cs)`、`TrimmedTextBlock.cs` | `df3803a` |

## 四、收纳盒 · 右键菜单与文件功能

| 功能 | 关键文件 | 提交 |
| --- | --- | --- |
| 删掉 5 个不常用开关，补排序子菜单 / 粘贴 / 刷新图标，锁定位置按窗口类型出现 | `FileBoxWindow.xaml.cs`、`WidgetWindowBase.cs`、`WidgetCoordinator.FileBoxGroups.cs` | `b4d4fbf` |
| 新建文件夹，落在桌面并自动收进本盒 | `FileBoxWindow.xaml.cs` | `f97037a` |
| 图片条目缩略图预览 | `ShellThumbnailProvider.cs`（新） | `16cd8c6` |
| 打开方式改二级菜单、列推荐程序、带程序图标 | `OpenWithHandlerProvider.cs`（新）、`FileBoxWindow.xaml(.cs)` | `a53dde6` `61a431c` |
| 按名称排序用 Explorer 同款自然排序；文件改写后自动重绘缩略图 | `FileMappingService.cs`、`LauncherIconCache.cs` | `13dfc70` |
| 失效映射：改名跟随、预期删除登记、外部消失可撤销 | `FileMappingWatchService.cs`、`FileMappingService.cs` | `28b5242` |
| 失效映射找回：按大小 + 修改时间留指纹，只列候选，点选才重连 | `MissingFileFinder.cs`（新）、`FileMappingService.cs`、`FileBoxWindow.xaml(.cs)` | `aa3ac34` |
| 收纳盒 Ctrl+Z 撤销栈 | `FileBoxWindow.Undo.cs`（新）、`FileBoxWindow.Groups.cs` | `65f5b5e` |
| 右键「压缩为 ZIP」：单个 / 多选都能压，落点按 Explorer 习惯，重名自动加 ` (2)` | `FileBoxWindow.Compress.cs`（新）、`FileBoxWindow.xaml(.cs)` | `a1977d8` |
| 拖动换位：拖动时后续图标自动让位滑动，松手落位补间动画；磁贴左右各 22% 为「换位带」 | `FileBoxWindow.ReorderMotion.cs`（新）、`FileBoxWindow.xaml.cs` | `a1977d8` |
| 显示桌面图标时 Windows 任务栏改常显、图标藏起来再还原（含注册表持久化与强杀重启兜底标记） | `WidgetCoordinator.cs`、`TaskbarAdapter.cs` | `52ab0b7` |
| 盒子内拖拽改成「手机桌面」式：图标自己跟手（放大 1.08 + 投影），邻居按落点让位滑动，松手滑进格子；拖出盒子才交回系统拖放 | `FileBoxWindow.InternalDrag.cs`（新）、`FileBoxWindow.xaml.cs` | `3f98620` |
| 拖起手感：放大 1.08 + 投影，换位改成弹性补间 | `FileBoxWindow.ReorderMotion.cs` | `51e9232` |
| 修卡顿抖动：跟手按帧走（`CompositionTarget.Rendering`）、邻居改「追赶」（`ReorderOffsetTauSeconds=0.045`）、拖起时快照格子、7px 死区 | `FileBoxWindow.InternalDrag.cs` | `1790d85` |
| 底衬回透明（不再有白卡片），「放进文件夹」与「换位」两套动作分开：目标放大 1.14 + 蓝光晕 + 底栏提示，被拖缩到 0.80 | `FileBoxWindow.InternalDrag.cs` | `d9bedea` |
| 拖起来重影收口：拖起时隐藏文字与选中框、关 ToolTip、命中判定排除被拖磁贴（否则「对准文件夹」分支永远不触发） | `FileBoxWindow.InternalDrag.cs`、`FileBoxWindow.xaml.cs` | `d54a516` |
| 拖动时名字跟着图标走；拖到桌面上松手直接弹回，绝不放行（盒子里的本来就是桌面上的东西） | `FileBoxWindow.InternalDrag.cs` | `e081cbf` |
| 拖出到资源管理器时写 `Preferred DropEffect=Move`，否则系统按复制处理（曾复制出重复 `微信.lnk`） | `FileBoxWindow.xaml.cs` | `d54a516` |
| 拖动期间指针用 `ClipCursor` 锁在盒子内（每次移动补一次裁剪 + 坐标夹取），拖出交系统拖放那条路已删，贴边时图标整块留在面板里 | `FileBoxWindow.InternalDrag.cs`、`FileBoxWindow.xaml.cs` | `4d10b13` |
| 拖到格子外（左右留白、行尾空白、最前面）按最近一格判落点，原先判成无落点会导致「拖到第一位，第一位不让开」 | `FileBoxWindow.InternalDrag.cs` | `4d10b13` |
| 松手后图标叠图：列表重建时容器被复用，上一条目的平移/放大/投影/压暗跟着容器走，收尾前必须复位 | `FileBoxWindow.ReorderMotion.cs`、`FileBoxWindow.xaml.cs`、`FileBoxWindow.InternalDrag.cs` | `2516e10` |
| 盒内就地筛选：`Ctrl+F` 或标题栏放大镜唤出输入框，只过滤当前页，Esc 退出；筛选期间禁用拖拽 | `FileBoxWindow.Filter.cs`（新）、`FileBoxWindow.xaml(.cs)`、`FileBoxWindow.Expansion.cs`、`FileBoxWindow.Groups.cs` | `fbe30f9` |
| 图片双击进自带看图窗口（全屏、方向键/滚轮翻页、Esc 关闭），单击仍只选中 | `ImageViewerWindow.cs`（新）、`FileBoxWindow.ImageViewer.cs`（新）、`FileBoxWindow.xaml.cs` | `fbe30f9` |
| 跨盒搬移：拖动中压到另一个收纳盒即高亮，松手整条搬过去；顺带取消拖动期间的 `ClipCursor`（锁着就到不了别的盒子） | `FileBoxWindow.CrossBoxDrag.cs`（新）、`FileBoxWindow.InternalDrag.cs` | `fbe30f9` |
| 筛选安全：筛选期间 `CaptureState` 不再把筛选子集写回 `State.Items`（否则折叠/移开鼠标就真删条目，「未归类」随后把桌面文件接管走）；筛选期间 tab 悬停不切页；判重改用模型全量条目 | `FileBoxWindow.xaml.cs`、`FileBoxWindow.Groups.cs` | 本次 |

## 五、桌面层与 z-order

| 功能 | 关键文件 | 提交 |
| --- | --- | --- |
| 抽出 `DesktopLayerArbiter`，层决策与 `SetWindowPos` 统一到一处（行为不变） | `DesktopLayerArbiter.cs`（新）、`WidgetWindowBase.cs`、`NativeMethods.cs` | `56c6c7f` |
| 卡片层请求合并成同一拍，悬停 / 拖拽抬升与放回不再互相踩 | `CardLayerScheduler.cs`（新）、`WidgetCoordinator.cs` | `89b5dd3` |

## 六、配置落盘（不进回收站）

| 功能 | 关键文件 | 提交 |
| --- | --- | --- |
| 保存改为纯内容覆盖，不再产生任何删除动作 | `LocalStateStore.cs` | `538c64e` |
| 修掉 `ReplaceFile` 备份参数把上一版备份丢进回收站 | `LocalStateStore.cs` | `0c534ef` |
| checkpoint 改写与删除改道 | `CleanDesktopAdapter.cs`、`TaskbarAdapter.cs` | `9fdd4ae` |

---

## 七、v0.9.11 合并时的取舍

官方整块重写了下面几处，都已按“以我的为准”处理，**下次升级不要又把官方版本接回来**：

- `TopBarWindow.SystemFlyouts.cs` 官方 461 行电源浮层 —— 整文件回退，保留本地 `TopBarWindow.xaml.cs` 那套
- `TopBarWindow.xaml.cs` 顶栏模块 switch —— 保留本地 `AddModule(...)` 的 Power 分支，删掉官方 `AddPowerModule(panel)` 那支
- `ScheduledShutdownService.cs` —— 整文件保留本地版本；官方拆出的 `ShutdownPrivilegeScope.cs` 一并引入但本文件未切换
- `WidgetCoordinator.FileBoxGroups.cs` 官方 0.9.10 重叠刷新计时器（`_overlapRefreshTimer`）—— **未移植**，已删掉 teardown 里的调用
- `TopBarState.HideWhenDesktopIconsVisible` —— 保留本地默认 `= true` 的一份，删掉官方重复定义

## 八、合并缝合记录（症状 → 修法）

| 症状 | 修法 |
| --- | --- |
| `TopBarState` 重复定义 `HideWhenDesktopIconsVisible` | 删官方那份，保留本地 `= true` |
| `DockItemComposer.IsKnownWindowHostPair` 被降级为 `private`，`DockBackgroundPinMatcher` 调不到 | 改回 `internal static` |
| `FileBoxWindow.xaml` 残 `</Trigger>`，MC3000 | 改回 `</MultiDataTrigger>` |
| `TrayOverflowController` 出现两个 `CloseVisiblePanelAsync()` | 第二个方法体改回 `CloseOwnedPanelCoreAsync(BootstrapFocus?, bool, bool)` 签名 |
| 同一个 switch 里两个 `case TopBarModuleKind.Power`，CS0152 | 删官方那支 |
| `WidgetCoordinator` 用 `TopBarSuppressionReason` 枚举，本地是 `HashSet<string>` | 换成 `IsSuppressedBy(TopBarSuppressDesktopIcons)` 等字符串常量 |
| `TrayOverflowController` 调 `ShellSurfaceService.BeginSilentTrayBootstrapScope()` 不存在 | 该文件差异是纯新增，直接取官方版本 |
| `IceBlueDockWindow` 缺字段 `_quickLinkWatchCts` | 补字段声明 |
| `WidgetCoordinator` 订阅 `SystemEvents.SessionSwitch` 但无 `OnSessionSwitch` | 补官方实现，并在 teardown 里退订 |
| `WidgetCoordinator` 调 `StopOverlapRefreshTimer()` 但整套计时器不在本地 | 删调用 |
| `ScheduledShutdownService` 残留 `EnableShutdownPrivilege` 依赖已搬走的三个常量 | 整文件回退本地版本 |
| **运行时** 打开收纳盒报 `XamlParseException`：`MinTileWidth` 上不能设 `DynamicResourceExtension` | `TileGridPanel.MinTileWidth` 改成依赖属性（取官方实现），`ffdf1ad` |
| **观感** 收纳盒刚展开的一瞬间，图标名称文字发虚约 0.2 秒才变清晰 | 根元素加 `RenderOptions.ClearTypeHint="Enabled"`（动画期间文字被画进带 alpha 的中间层，ClearType 被关退化成灰度抗锯齿）；同时折叠/展开动画期间不再挂 `BitmapCache`（缓存层自身也会把文字重采样一遍），`b14bd84`。**已实测确认现象消失** |

## 九、升级操作手册

```powershell
$git='D:\tools\git\cmd\git.exe'; $dotnet='C:\Program Files\dotnet\dotnet.exe'
cd D:\BingLanCustom\repo

# 1. 查最新 tag（GitHub API 会限流，用 ls-remote）
& $git ls-remote --tags https://github.com/keros68/binglan.git

# 2. 取回
& $git fetch --tags https://github.com/keros68/binglan.git refs/tags/v0.9.X:refs/tags/up-v0.9.X

# 3. 接血缘（只需做一次，机器重装后才要重做）
& $git replace --graft e4363cd 68f830a
& $git merge-base HEAD up-v0.9.X     # 必须等于 68f830a

# 4. 备份 + 合并（本地优先）
& $git branch -f backup/pre-v0.9.X-HEAD
& $git merge --no-ff --no-commit -X ours up-v0.9.X

# 5. 循环编译，只筛 error
& $dotnet build src\BingLan.App\BingLan.App.csproj -c Release -r win-x64 --no-restore -v:q 2>&1 |
  Select-String ': error ' | Sort-Object -Unique

# 6. 编译通过再提交（中文提交信息写文件，避免全角引号被当 pathspec）
& $git -c user.name='HYQ' -c user.email='hyq@local' commit -F D:\BingLanCustom\msg.txt

# 7. 发布 → 部署 → 打包
& $dotnet publish src\BingLan.App\BingLan.App.csproj -c Release -r win-x64 --self-contained true -o D:\BingLanCustom\publish-X -v:q
Get-Process BingLan | Stop-Process -Force; Start-Sleep 3
robocopy D:\BingLanCustom\publish-X D:\BingLan /E /NFL /NDL /NJH /NJS /NP /R:2 /W:1   # 退出码 1/3 正常
Start-Process D:\BingLan\BingLan.exe; Start-Sleep 16
(Get-Item D:\BingLan\BingLan.exe).VersionInfo.ProductVersion
```

## 十、环境坑（两台机器通用）

- **没有 VS / Windows SDK**：0.9.10 起 `Taskbar/native/build.ps1` 会 `throw`。绕过办法是把官方安装包里的 `BingLan.TaskbarGuard.exe` 放到
  `src\BingLan.App\obj\taskbar-guard\Release\win-x64\`，并把 `LastWriteTime` 设为 **2030-01-01**，靠 MSBuild 增量判断跳过编译。**不要**删 csproj 里的 Target，会连带废掉 `Content Include` 的 `CopyToPublishDirectory`。
- **bundle 传输**：`git bundle create` 会受 replace 影响，导出的包会额外要求 `68f830a`。生成时加 `$env:GIT_NO_REPLACE_OBJECTS='1'` 并显式带上 `refs/tags/up-v0.9.X`，就只依赖根提交 `e4363cd`。replace 不随包走，另一台要自己 `replace --graft`。
- **不要在 .dll 里用 `Select-String -Encoding Unicode` 找字符串**，.NET 元数据是 UTF-8，要 `[Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes(...))`。
- **`-X ours` 只对冲突块生效**，两边都改了同一区域时官方那侧会被整体丢弃 —— 所以每次都要过一遍 `git status`，确认没有把想要的官方新增一起丢掉。
- 配置目录 `%LOCALAPPDATA%\BingLanWidgets` 里任何 Move / Replace / Remove-Item 都会进回收站，所以保存走 `OverwriteBytes` 原地写。

## 十一、明确不做的事

- 官方 0.9.10 重叠刷新计时器（收益低于改动风险）
- 官方 0.9.11 电源浮层重构（已有自研版本并验证过）
- 导出清单、顶栏磁盘空间、规则自动归类、布局按分辨率保存、最近改动面板、开机自检脚本
- 失效映射自动重连（只提示候选，必须点选）

## 十二、桌面天气卡片（独立卡 · 五天预报 · 底部渐隐）

- 数据：`WeatherService` 请求 `forecast_days=6`（今天 + 未来 5 天），`ReadDailyForecast` 按 `daily.time` 逐日解析日期/现象/高低温；空气质量走 `air-quality-api.open-meteo.com` 的 `current.us_aqi`，由天气窗口在刷新成功后单独调 `FetchAirQualityAsync`（6 秒超时、失败返回 null），不占用天气本身的退避时序
- 模型：`InformationSnapshot.cs` 新增 `WeatherDay`，`WeatherSnapshot` 追加 `Daily`、`AirQualityIndex` 尾参（旧调用不必改）
- 布局：独立天气卡 Grid 扩到 6 行，右侧现象下加 `WeatherRangeText`（`27°/14°`），底部新增 `WeatherForecastHost`（UniformGrid 5 列：明天/周一…周四 + 图标 + 高温/低温）；`CalculateWeatherMinHeight(..., includeForecast: true)` 只在独立卡计入预报行、同时不再计明细行
- 底部透明：`FadeBottom` 打开后 `BodySurface.Background` 换成 `CreateFadingBrush`（上实色 → 55% 处 72% alpha → 底部 0），并去掉卡片投影与描边，视觉上融进壁纸
- 外观：Kind=2 `IsVisible=true / FadeBottom=true / BackgroundColor #2F74CC / 0.92 / 白字 / 圆角 18 / 380×200`；独立卡温度取整、隐藏「更新于」与分割线，现象字号压到 15，组合卡保持原样
- 测试：`WeatherOfflineTests` 加「天气五天日程解析」「空气质量等级」、URL 断言改 `forecast_days=6`；`WidgetWindowTests` 两个天气布局用例改测预报行并给桩 JSON 补 6 天；`BingLan.InformationTests` 全绿

## 十三、天气卡片「未来几天」可设置

- 设置页「桌面卡片 → 天气 → 未来几天」下拉：不显示 / 1–7 天，改完即时生效（不必重开卡片）
- 模型：`DesktopComponentState.ForecastDays`（0–7，默认 5），规则常量与 `CoerceForecastDays` 统一夹取
- 请求：`WeatherService.RequestedDays` 默认 6（今天 + 5 天），窗口按设置写成 `天数 + 1`；设置调大而缓存天数不够时会强制补拉一次
- 渲染：`ApplyWeatherForecast` 用设置值 `Take(n)` 并把 `WeatherForecastHost.Columns` 一起改；6 列起字号/图标逐级缩小（7 列时 10/15/9.5），避免「17°/13°」互相顶到；天数为 0 或数据不足时整行收起，`CalculateWeatherMinHeight` 不再预留预报行高
- 测试：`WeatherOfflineTests.ForecastDaysSetting`（默认 5、上限 7、负数归 0、请求天数跟随设置）

## 十四、天气卡三处收尾（2026-12-05）

- 「未来几天」下拉去掉「不显示」：只留 1–7 天，第 0 项 = 1 天（模型仍容忍 0，兼容旧配置）
- 去掉卡片右上角半透明 `↻` 刷新按钮（设计图上没有）：天气仍按 15 分钟与卡片唤起时刷新，右键菜单刷新不受影响
- 空气质量接口失败后 1.2 秒重试一次：原来失败要等下一轮整点刷新，大半天没有「空气优」
- 测试：新增 `SettingsWindowTests.ForecastDaysSelectorListsOneToSeven`（下拉 7 项、存 3 天停在第 3 项、选第 7 项写回 7）

## 十五、备份与官方新版提醒（2026-12-05）

- 每日自动备份：`LocalStateStore.CreateDailyBackup`，一天最多一份（`widgets-daily-日期-时间.json`），走自动备份轮转（上限 15 份），开机时触发；手动备份不受影响
- 托盘新增「恢复上一次备份…」：取最新一份、二次确认后恢复并重启（恢复前会先把当前状态自动备份一份）
- 官方新版提醒：`OfficialUpdateNotifier` 查 GitHub tags（10 秒超时、带 UA），比当前版本新且该 tag 没提醒过 → 托盘气泡「官方 vX 可以合并了」，点击打开 `D:\BingLanCustom\UPDATE.md`；只提醒不下载不安装，每 12 小时最多查一次
- 规则抽在 `OfficialUpdateRules`（tag 解析、按版本号取最大、去重提醒），离线可测
- 测试：`BackupAndUpdateTests` 两条（每日备份一天一份、tag 解析与提醒判定）
- 修：`update.ps1` 部署后核窗时窗口名取了第 6 段（应为第 5 段），导致 10 个窗口名字全空、误判「关键窗口缺失」；真实部署时已复现并修正

## 十六、收纳盒拖入后自动归位（2026-12-05）

- 收纳盒「排序」本来就是一次性命令（手动/名称/类型/修改时间），拖进来的新文件永远落在末尾。现在每个盒子记住自己最后一次选的排序方式（`FileBoxState.ArrangementMode`），并新增开关「拖入后自动归位（按上面的方式）」（`FileBoxState.AutoArrange`，默认关）
- 打开后：拖入、粘贴、从别的盒子挪过来的文件会直接落到自己类型的位置——图片挨图片、文档挨文档、压缩包挨压缩包，不用再手动点一次排序
- 打开开关的当下会顺手把盒子里已有的文件整理一遍
- 右键「排序」四项都带勾，显示当前是哪种方式；菜单是每个窗口只建一次，所以每次展开子菜单都重新读一遍盒子的状态，勾不会过期
- 排序方式与开关都写进 `widgets.json`，重启后保持
- 修：菜单在基类构造里就建好了，那时 `State` 还是 null，第一天读它直接空引用、整个程序起不来（部署时被 `update.ps1` 的启动检查抓到并自动回滚）；改成取状态时先判空
- 测试：`FileBoxArrangeTests.AutoArrangeSortsOnlyWhenEnabled`（默认不动原顺序、手动模式不重排、按类型后 jpg→pdf→zip 且 Order 重新连号）

## 十七、右键图标先选中（2026-12-05）

- 原来在收纳盒里右键一个没选中的图标，只弹菜单、图标不亮，看不出"我点的是它"；现在右键时先把该图标选中（边框高亮），再弹菜单，跟资源管理器一致
- 右键点在已经多选的图标上，保持原多选并弹批量菜单，不会被拆成单个
- 代码：`FileBoxWindow.FileTile_PreviewMouseRightButtonDown` 里先补选中再取 `SelectedTiles()`

## 十八、压缩后新包直接放进本盒并选中（2026-12-05）

- 原来右键「压缩为 ZIP」只在源目录生成文件，收纳盒要等整理才刷新；由于没有盒收 `.zip`，新包会被归到「未归类」，等于"刚做出来的东西消失了"
- 现在压缩成功后：新包立刻加入**当前盒**（`AddMappingsAsync`，同时从别的盒里摘掉，不复制文件），自动选中并滚动到它，状态栏提示「已压缩为"xx.zip"，已放进本盒」
- 若当前盒开着筛选、把 zip 筛掉了，状态栏会说明「当前筛选看不到它，清掉筛选即可」，不会假装已显示
- 代码：`FileBoxWindow.Compress.cs`，新增 `FocusCompressedArchive`

## 十九、组合盒左侧竖排标签加强（2026-12-05）

- 问题：组合盒左边那条竖排标签是 12px、透明度 0.72、常态不加粗，一竖列浅灰小字，几个盒的名字基本认不出来（用户截图标红）
- 现在：字号 12→14、行高 15→18、常态 SemiBold（当前项 Bold）、透明度 0.72→0.95；每个标签左侧加一条 3px 盒色书脊，当前项整块加对应的淡色底（同一组合内按顺序取色，不会出现两条同色）
- 高度是按最挤的一个组合（5 个盒、其中两个 4 字名）算过的：`ExpandedHeight 370.4` 减上下边距后刚好放得下，不出现滚动；标签上下内边距 6→3、外间距 4→2、`ScrollViewer` 上下边距 8→4，把这几个像素让给了字号
- 代码：`FileBoxWindow.xaml` 的 `FileBoxTabTemplate`（去掉原来右侧那条 2.5px 指示条，改成左侧书脊 + 当前项底色）；`FileBoxWindow.Groups.cs` 的 `FileBoxTabItem` 新增 `AccentBrush`/`AccentSoftBrush`
- 备注：合并态"看不出里面有几个盒、都叫啥"是另一件事（折叠条上的「共 5 页」），本次没动

## 二十、展开态独立玻璃浓度 / 天气底色不再被部署覆盖 / 字体样式勾选同步（2026-12-05）

- **天气卡片每次改完功能都变回蓝底**：`tools/update.ps1` 在部署后会把 `widgets.json` 里 `Kind=2`（天气）的外观强写成 `#2F74CC/0.92/#FFFFFF` 再重启一次，等于每次部署都抹掉用户自己调的透明。已删掉这段，只在程序没起来时补一次启动，不再改配置
- **收纳盒展开态单独一档浓度**：`FileBoxState` 新增 `ExpandedBackgroundOpacity`（null=跟随），`WidgetWindowBase` 加 `SurfaceBackgroundOpacityOverride` 钩子，`FileBoxWindow` 折叠时返回 null、展开时返回该值；`RefreshExpansionLayout` 里重算底色，`FileBoxGroupRules` 把它一起同步给同组各盒
- 设置面板「玻璃浓度」下方新增「展开时玻璃浓度」滑杆 +「跟随上面的浓度」按钮，只在收纳盒上出现。折叠条走「玻璃浓度」，展开体走这一档，互不影响
- **字体样式勾选对不上**：面板只在创建时读一次外观，组合盒切换分页后勾选框还停在上一页的值，勾一下等于把「已经是粗体」再设一遍，看着就像没反应。现在面板订阅窗口的 `WidgetChanged`，外观变了就同步勾选框；勾选时把字重/字体一起推给组里每个盒（`PropagateTitleTypographyToTabs`），切分页不会再被旧外观盖回去
- 代码：`tools/update.ps1`、`Core/Models/WidgetState.cs`、`Core/Models/FileBoxGroupRules.cs`、`Windows/WidgetWindowBase.cs`、`Windows/FileBoxWindow.Expansion.cs`、`Windows/WidgetAppearancePanel.xaml(.cs)`

## 二十一、v1.0.0 合并（2026-12-09）

基线 v0.9.14（`ad78ef1`）→ 官方 v1.0.0（`7aa4774`），差异 184 文件、约 3.4 万行新增，是历次升级里最大的一次。备份分支 `backup/pre-100-20261209`。冲突 17 文件 / 32 块，报告留在 `D:\BingLanCustom\merge-report-v1.0.0.txt`。

### 官方带来的新能力（已吸收）

- 专注/计时助手 FocusAssistant、媒体与歌词卡（Lyrics + SMTC）、外设电量卡（Windows 原生数据源 + SMTC 读法）
- 任务栏 XAML 常驻与 StuckRects3 保护、文件收纳盒文件夹栈、待办导出、本机文件搜索
- 设置页改为标签页 / 模块中心、单实例唤醒、电源动作两步确认

### 冲突取舍（以自研为准的部分）

- `TopBarState`：枚举 Power + Lyrics 并存，`Power` 默认仍 `= true`；`DefaultRightOrder` 只留自研那份 Power（PeripheralBattery 之后、Network 之前），删掉官方追加在末尾的重复项
- `WidgetCoordinator`：外设电量段整体换官方新结构（`PeripheralBatterySource` 枚举、Windows 读法、MyFinder 缓存读法），但保留自研回退——选了 BatteryHub 却没配路径时自动退 `MyFinderCache`；保留 `EnsureDailyBackup` / `StartOfficialUpdateCheck`；会话结束走官方 `RunTeardownStep` 全套
- `TopBarHost`：自研 `_suppressReasons`（多原因抑制）与官方 `_sessionLocked` 并存，关闭流程用官方 `TeardownIsolation.RunStep`
- `SettingsWindow`：整文件取官方版（2941 行 vs 自研 4369 行，官方把页面结构整个换了），再手工把自研唯一的改动——天气「未来几天」下拉（1~7 天）——插回 `WeatherTopLineRow` 之后，并在 `.xaml.cs` 重新注入加载/保存/事件三处；官方新增的异步诊断接口改回自研同步签名（`SettingsMaintenance` 里那两个可空 Func 在自研分支已删）
- `TopBarWindow.xaml.cs`：保留自研 `case Power`（通用 `AddModule` 实现），只追加官方 `case Lyrics`；删掉官方 `AddPowerModule` 死代码；三处浮层管理都同时含 power 与 lyrics
- `FileBoxWindow`：文件名仍用自研 `TrimmedTextBlock`（两行截断）、保留撤销按钮 + 自动整理的 StackPanel，tooltip 用官方「仅整理当前盒」新文案；`TakeGoneMappings` 加官方按 tab 过滤
- `InformationWidgetWindow`：官方 `ApplyWeatherFit/ApplyWeatherTypography` 排版管线 + 自研垂直对齐与「独立卡片字号 15 / 组合卡 19」规则，天气最小高度与 fit 参考高度都传 `includeForecast`
- `LocalStateStore`：自研 `OverwriteBytes`（原地重写，不留删除重建痕迹）与官方备份预加载机制并存
- 三个测试套件：注册列表取并集，自研的每日备份 / 官方版本提醒用例保留，官方新用例全量追加

### 编译后的功能性缺口（官方调用点与自研分支脱节，逐个补）

| 症状 | 修法 |
| --- | --- |
| `DockPreviewRules.IsUsableThumbnailSourceSize` 缺 `dpiScale` | 补默认参数与 DPI 缩放逻辑，调用处传 `_currentDpiScale` |
| `FileMappingWatchService` 官方新增 `renamed`/`modified` 两个 Action，旧调用点编译不过 | 两参改可选，内部用空 lambda 兜底 |
| Steam 主程序 / steamwebhelper 同目录归属规则失效 | `SameApp` 补回 `IsKnownWindowHostPair`；`DockItemComposer.Compose` 补回 `MatchesLauncherStub` |
| 每日备份在固定日期测试里失败 | `WriteBackup` 加可选 `stampNow`，日备份用传入的 `now` 而不是 `DateTime.Now` |
| 天气卡上下留白超限（顶 9.6 / 底 4） | `CalculateWeatherFit` 的 `referenceHeight` 也要传 `includeForecast`；预报行高度改成精确模型（日期行 + 2×3px 内距 + 18px 图标 + 11.5px 温度行） |
| 三处断言与自研定制冲突 | 按「保全自研」改测试：顶栏隐藏默认 `true`、电源默认开启、`DefaultRightOrder` 里 Power 紧跟 PeripheralBattery、提醒上限用 `MaximumAttentionApps`（自研 **3**，官方 8）、收纳盒排序期望改为显式顺序（自研用 `StrCmpLogicalW`，中文排在拉丁字母后） |

### 部署踩坑（新增，务必记住）

- **发布必须自包含**：`dotnet publish ... --self-contained true`。若用框架依赖（`--self-contained false`），`BingLan.exe` 双击会弹一个「缺少 .NET 运行时」的对话框（窗口类 `#32770`、标题就是 `BingLan.exe`），进程不退出、不写 startup.log，`deploy.ps1` 只能干等到 45 秒超时——现象很像「进程在跑但没就绪」。`dotnet BingLan.dll` 能跑，会让人误判成 apphost 慢
- 判断方法：`Get-Process BingLan | Select Responding` 为 True 且 CPU 极低、`$p.Modules` 里只有 `BingLan.exe` 没有 `BingLan.dll`，基本就是这个对话框在等人点
---

## 二十二、v1.3.0 合并（2026-12-12）

上游 `v1.3.0`（`7115adc`）。本机直连 GitHub 不通，全部走镜像 `https://ghfast.top/https://github.com/keros68/binglan.git`。合并前留了备份分支 `backup/pre-130-20261212`（= `c97cfee`）。

### 官方这一版带来什么

- Dock 控制中心：`DockControlCenterPanel` + `Pages`/`Audio` 分片，磁贴含 Wi-Fi、免打扰、麦克风、音量、亮度、定时关机等
- 常驻启动器 `ResidentLauncherWindow`（分类视图、图标缓存 `ResidentLauncherCatalog/Icons`）
- 卡片瓦片 `TileCards/`：`TimeTileView` / `WeatherTileView` / `PerformanceTileView`
- 收纳盒文件夹视图与回收站：`FileBoxWindow.FolderView/RecycleBin/Sections`，配套 `FolderViewWatchService`
- 卸载残留图钉清理 `DockUninstalledPin`、顶栏 `AppMenu`、音量/亮度/无线 Interop、FocusAssistant 扩展、SingleInstance 激活
- 天气改成一次请求同时取当前 + 逐小时 + 3 天日预报

### 冲突取舍（16 个代码文件，32 块）

| 文件 | 取舍 |
| --- | --- |
| `Services/FileMappingWatchService.cs` | 自研 `ExpectedRemovalLifetime` / `ModifiedDelay` 与官方 `MaxPendingRenames` 并存；保留官方 `TakeRenames`/`RecordRename` 队列，重写 `RequestRename` = 记录队列 + 派发器上回调自研 `_renamed`（即时保住盒子槽位） |
| `WidgetCoordinator.cs` | 构造里两套 watcher 并存；`TopBarEnvironment` 三字段合一；外设电量保留自研三源选择与 MyFinder 回退；`Dispose` 整块取官方 `RunTeardownStep` |
| `WidgetCoordinator.FileBoxGroups.cs` / `.MultiScreen.cs` | 官方新增块整体取官方（含折叠期遮挡延后刷新），仅保留自研 `ExpectRemoval` 一行 |
| `Windows/FileBoxWindow.xaml(.cs)` | 文件名两行省略、打开方式二级菜单、压缩为 ZIP 保留；吸收官方分区显示 / 悬停切换标签 / 文件夹视图菜单；官方重复的 `OpenWith_Click`、`IsOnDockMonitor` 去重；`CaptureState` 写回条件合并为 `!HasActiveFilter && !IsFolderView` |
| `Windows/IceBlueDockWindow.xaml.cs` | 单击唤回改为「官方托盘面板优先 → 自研直点托盘兜底」，两处都记 `Dock.Wake` 诊断 |
| `Windows/CardMotionAnimator.cs` | 保留自研 2 倍超采样 + ClearType 缓存，官方 1 倍缓存会回归「名称先糊一下」 |
| `Windows/DockWindowPreviewController.cs` | 取官方 `LiveWindows` 新签名 |
| `Windows/WidgetWindowBase.cs` | 自研「锁定位置」菜单项 + 官方新建菜单项并存 |
| `Core/Models/TopBarState.cs` | Power 默认 `true`、`BatteryHubExecutablePath` + `PeripheralBatterySource` 保留，`LayoutSignature` 同时含 `pw=` 与官方 AppMenu 位 |
| `Core/Services/WeatherService.cs` | URL 合并：可配天数 + 官方逐小时；`ParseForecast` 同时填 `Hours` 与 `Days`；自研空气质量与 `ReadDailyForecast` 保留 |
| `Core/Models/InformationSnapshot.cs` | git 静默产生两份 `WeatherDay`，删官方那份，统一自研形状（`DateOnly` + 可空温度）；`WeatherTileView` 跟着适配 |
| 测试三个 `Program.cs` | 以官方为基做并集；自研独有的托盘热键用例因官方删除 `IsSharedHotkeyOwnerAmbiguous` 一并退休 |

### 官方删掉但自研必须留的

v1.3.0 把外设电量收窄成「只支持 Windows 原生」，删了 `TopBar/BatteryHubCli.cs`、`TopBar/MyFinderBatteryCacheReader.cs`、`Core/TopBar/MyFinderCacheParser.cs`，并从 `PeripheralBatterySnapshot` 里拿掉了 `IsCachedSource`/`IsCachedReading`/`NotConfigured`，`PeripheralBatteryService` 也去掉了 `isCachedSource` 参数和 `Parse`。

处理：三个文件从 `HEAD` 取回，`PeripheralBatterySnapshot` 与 `PeripheralBatteryService` 一律用自研形状（超集，官方代码不受影响）。不这么做，顶栏「数据源」三选一和「没配 BatteryHub 就退回本机缓存」的回退会全部失效——注意这跟外设硬件无关，只是顶栏读电量的路径；走 2.4G 接收器的键鼠本来就只有 BatteryHub/MyFinder 能读到。

### 编译期暴露的坑（本轮新增）

- `TopBarState.PeripheralBatterySource` 枚举被官方版本带走，需要从 HEAD 贴回
- `NativeMethods.OpenAsInfo` / `SHOpenWithDialog` 两侧各一份，留官方带 `MarshalAs` 的那份，自研只留常量
- `ITopBarEnvironment` 缺官方 `ReadPowerCapabilities` / `RunPowerActionAsync`，补默认实现
- `FileBoxWindow.EdgeDockToggled` 事件、菜单里的 `hoverExpand/hideWhenIdle/edgeDock/hoverSwitch` 声明被合并吃掉，按官方补回

### 验证与部署

- `dotnet build src\BingLan.App\BingLan.App.csproj -c Release -r win-x64` 通过
- Dock / Information / Smoke 三套测试全绿（Dock 109 条、Smoke 193 条）
- 自包含发布到 `D:\BingLanCustom\publish-130`，`deploy.ps1` 覆盖 `D:\BingLan` 并启动，`startup.log` 记到 `[1.3.0+…]`
- 顶栏实测读到 `Wireless keyboard 89%`、`Logitech G502 X PLUS 88%`（走 BatteryHub）；Dock 常驻启动器可打开，分类视图正常

### 文档与行尾

- `CUSTOM-INTRUSIONS.md` 基线改 v1.3.0，数字重算为 103 文件、+13038 / -1357（不含误提交的 `publish-0914/`）
- 官方这几个文件是 CRLF：`TopBarWindow.TrayPanel.cs`、`FileBoxWindow.Expansion.cs`、`Core/Models/InformationSnapshot.cs`；其余是 LF。改写时按原文件行尾写，否则整篇 diff

---

## 二十三、v1.5.1 合并（2026-12-14）

上游从 `v1.3.0` 连跳 `v1.3.1` / `v1.3.2` / `v1.4.0` / `v1.4.1` / `v1.5.0` / `v1.5.1`，直接合到 `v1.5.1`（merge-base `7115adc`，原 HEAD `2a5a58b`）。备份：分支 `backup-before-1.5.1`、标签 `pre-merge-1.5.1`。

### 官方这一版的主要变化

- 顶栏电源 Flyout + 二次确认状态机（`TopBarWindow.SystemFlyouts.Power.cs`、`PowerConfirmStateMachine`）
- 晴雪天气布局、计时卡片、作者同款布局、在线安装包
- 频谱不透明度 / 彩虹 / 免打扰暂停；外设电量收窄为「只读 Windows 原生」
- 大类全部拆成 partial 分部文件（`WidgetCoordinator.*`、`FileBoxWindow.*`、`SettingsWindow.*`、`IceBlueDockWindow.*`、`TopBarWindow.*`），主文件只剩骨架

### 文件取舍表

| 文件 | 取舍 |
| --- | --- |
| `WidgetCoordinator.cs`、`FileBoxWindow.xaml.cs`、`SettingsWindow.xaml.cs`、`IceBlueDockWindow.xaml.cs`、`TopBarWindow.xaml.cs` | 一律取官方主文件（`--theirs`），官方新拆的 58 个分部文件用 `git show v1.5.1:<path>` 补齐；自研成员整体抽到 5 个新的 `*.Custom.cs`（见下），不去碰官方骨架 |
| `WidgetCoordinator.Custom.cs` | 33 方法 + 21 字段；手工补 `using System.Diagnostics/System.Runtime.InteropServices/System.Windows`、`_goneUndo` 字段与 `LastInputInfo` 结构体 |
| `FileBoxWindow.Custom.cs` | 42 方法 + 8 字段；补 `using System.IO`、`System.Diagnostics`，手工补 `ExpectRemoval` 属性与 `TakeGoneMappings`/`RemoveGoneMappings`（`RemoveGoneMappings` 官方 `FileBoxWindow.Loading.cs` 已有，重复定义删一份） |
| `TopBarWindow.Custom.cs` | 20 方法 + 12 字段；删掉已无人调用的自研电源卡片块（`BuildPowerCard`/`CreatePowerActionRow`/`RunPowerActionAsync(Func<Task<bool>>,string)`/`ClosePowerFlyout`，约 115 行）与重复字段 `_powerFlyout`，电源界面统一走官方 |
| `IceBlueDockWindow.Custom.cs` | 8 方法 + 3 字段；补 `using System.Windows.Media.Animation`；新增 `TryInvokeTrayByAttentionPidsAsync` 承接原 `TrayReader.TryInvokeUniqueByProcessIdsAsync` |
| `SettingsWindow.Custom.cs` | 1 方法；补 `using System.Windows.Controls` |
| `TopBar/TopBarHost.cs` | 官方改成 `SetSuppressed(string, bool)` + `IsSuppressedBy(string)`、删 `SuppressionReasons`；在文件内加枚举重载与 `ReasonKey()` 映射（`GameMode→"gameMode"`、`DesktopIconsVisible→"desktopIcons"`），并新增 `SuppressionReasons` 反推属性，自研 4 个调用点零改动 |
| `Windows/TopBarWindow.SystemFlyouts.cs` | 整文件取官方 v1.5.1。我们旧版是「v1.3.0 减掉电源块」，对该文件只有删除无新增 |
| `Windows/SettingsWindow.ComponentEditor.cs` | 自研「预报天数 1–7」的读写代码贴回官方文件（加载侧 `Math.Clamp(CoerceForecastDays(...), 1, MaximumForecastDays) - 1`、提交侧 `SelectedIndex + 1`） |
| `Windows/SettingsMaintenance.cs` | 官方删了 `BuildDiagnosticSummaryAsync`，自研两个诊断按钮还在用，补回 `public Func<Task<string>>? BuildDiagnosticSummaryAsync { get; init; }` |
| `Windows/WidgetCoordinator.DesktopIcons.cs` | 官方双击事件改 `Action<DesktopDoubleClickEvidence>`，回调改收 `evidence`，内部改用 `evidence.X/Y` |
| `Dock/WindowCommandService.cs`、`Services/{FileBoxDragRaiseWatcher,HiddenWindowWaker,NativeTaskbarProbe}.cs`、`Taskbar/TaskbarFullHideController.cs` | `DockNativeMethods.{ShowWindowAsync,IsWindowVisible,GetWindowThreadProcessId,EnumWindows,IsIconic}` 全部改到 `NativeMethods.*` |
| `README.md`、`README_en.md`、`docs/USER-GUIDE.md` | 三处冲突一律取 ours（官方新特性文字尚未补入） |

### 测试怎么对齐的

- **DockTests**：自研提交 `838dd2f` 把 `DockItem.IsRunning` 改成「有窗口或托盘图标」语义（白点只代表能唤回），与官方断言相反。保留自研代码、改测试断言（`TestDockBackgroundRunning`、`TestSeparateRunningPins` 等 4 组），并在用例里注明「定制版规则」
- **UiScaleTests**：统一刻度扫描抓到 8 处自研越界，按刻度改正：`DockMinimizeFlight` 圆角 18→16、`ImageViewerWindow` 标题 14→15、`FileBoxWindow.xaml` 字体 14→15 / 圆角 9→8 / 字体 10→11、`TopBarWindow.Custom.cs` 时钟 30→24 / 日历日号 12.5→13 / 农历 9.5→11 / 图标字 16→15
- **InformationTests**：① 天气 URL 断言改完整 `daily=` 串（官方形状 + 自研 `forecast_days`）；② 预报天数下拉原先抽漏，靠回填 `SettingsWindow.ComponentEditor.cs` 修好

### 编译期暴露的坑

- `_extract_custom.py` 用「标识符是否出现过（含调用处）」判重会漏抽，必须只认声明行，且遍历 `class_name*.cs` 时要排除 `*.Custom.cs` 自身，否则第二次生成必为 0 条
- 多行签名（返回类型换行）与多行字段仍会漏，`TakeGoneMappings`、`TaskbarAutoHideMarkerPath`、`DropDebugLogPath` 三个是手工补的
- `_dedupe.py` 按名字删重复方法会改坏表达式体成员，慎用

### 验证与部署

- `dotnet build src\BingLan.App\BingLan.App.csproj -c Release -r win-x64` → 0 个错误
- SmokeTests 203/203、InformationTests 76/76、NoteTests 8/8、DockTests 115/115 全通过
- UiSmokeTests 141 通过 / 8 失败；用 `git worktree` 起了 HEAD 基线（`2a5a58b`）对照，基线是 129 通过 / 11 失败 → 本轮修好 5 条，官方另新增 9 条用例。唯一新暴露的「磨砂卡片底图跟随位置并可退回半透明」已查明是本机 Windows「透明效果」关闭导致 `WallpaperFrostService.TransparencyEnabled()=False`（诊断打印 `transparency=False` 恒定），属环境限制，代码无回归；其余 7 条基线就有
- 自包含发布到 `D:\BingLanCustom\publish-151`（252 个文件 / 148 MB），`deploy.ps1` 覆盖 `D:\BingLan` 并启动，`startup.log` 记到 `[1.5.1+2a5a58b…]`，3 秒就绪

### 部署时踩的坑

- 第一次部署报「进程没能在 20 秒内退出」：旧实例被 `BingLan.TaskbarGuard` 拉了起来，`deploy.ps1` 只杀 `BingLan` 进程。处理：`Get-Process BingLan* | Stop-Process -Force` 一次性连 guard 一起杀，等 4 秒确认无重生再跑脚本
