# 交接说明（给“合并专用对话”）

这份文档的用途：让一个**没有任何对话上下文**的会话，能独立完成一次官方版本合并。
开工前读完本文 + `PATCHES.md` + `docs/CUSTOM-INTRUSIONS.md`，不要凭猜测动手。

---

## 1. 这是什么

用户自己维护的「冰蓝桌面」（BingLan，WPF / .NET 10 桌面定制程序）定制分支。做法是：以官方仓库为上游，保留自己几十个提交（拖拽手感、收纳盒、顶栏、Dock、MyFinder 电量、压缩、框选、撤销等），定期把官方新版合进来。

**口径（用户原话）**：「完全保留我自己的，然后添加官方的修复和新增」「和官方冲突的以我的为准」。

## 2. 环境与路径

| 项 | 值 |
| --- | --- |
| 仓库 | `D:\BingLanCustom\repo` |
| 分支 | `custom-v093`（唯一在用的开发分支） |
| 基线 | 已合并官方 `v1.3.0`（2026-12-12）；当前 HEAD 见 `git log -1` |
| 上游 | `https://github.com/keros68/binglan.git`（用户 fork：`https://github.com/HYQ0504/binglan.git`）；**本机直连不通，统一用镜像 `https://ghfast.top/https://github.com/keros68/binglan.git`** |
| 运行目录 | `D:\BingLan`（`BingLan.exe` 在这里） |
| 发布输出 | `D:\BingLanCustom\publish-130`（上一次是 `publish-100`） |
| dotnet | `C:\Program Files\dotnet\dotnet.exe`（10.0.404） |
| git | `D:\tools\git\cmd\git.exe` |
| 配置 | `%LOCALAPPDATA%\BingLanWidgets\widgets.json` |
| 日志 | 同目录 `startup.log` / `crash.log` / `stall.log` |
| 抓帧工具 | `D:\BingLanCustom\tools\cap\bin\Release\net10.0-windows\cap.exe` |
| 屏幕 | 3440×1440，DPI 125%（WPF DIP ×1.25 = 物理像素） |

提交身份统一用：`git -c user.name='HYQ' -c user.email='hyq@local' commit -F <msg文件>`，消息写中文、分点、说明为什么改。

## 3. 三条命令（记这三个就够）

```powershell
# 合并官方新版（自动拉取、合并、解文档冲突、列出代码冲突）
pwsh -NoProfile -File tools\merge-upstream.ps1 -Tag v1.0.0
pwsh -NoProfile -File tools\merge-upstream.ps1 -Tag v1.0.0 -ProbeOnly   # 只探不动仓库

# 编译（16 秒）＋ 发布（4 秒）
dotnet build 'src\BingLan.App\BingLan.App.csproj' -c Release -r win-x64
dotnet publish 'src\BingLan.App\BingLan.App.csproj' -c Release -r win-x64 --self-contained true -o D:\BingLanCustom\publish-100 -v:q

# 部署（停→等退出→覆盖→启动→等日志就绪，约 4 秒）
pwsh -NoProfile -File tools\deploy.ps1 -Source 'D:\BingLanCustom\publish-100'
```

`-r win-x64` 不能省：不带的话原生 Tray 目标会去调 `Tray/native/build.ps1`，本机没有 Visual Studio C++ 工具链，直接报 MSB3073。

`--self-contained true` 同样不能省，`deploy.ps1` 的 `-Source` 也要显式传（它默认还指向 `publish-0914`）。

## 4. 一次合并的完整流程

1. 确认工作区干净（`git status --short` 无输出）、在 `custom-v093`
2. 跑 `merge-upstream.ps1 -Tag vX`
3. 打开 `D:\BingLanCustom\merge-report-vX.txt`，里面有每个代码冲突块和前后十二行
4. 逐块决定：默认保全自研，只把官方真正的新能力/修复吸收进来。改的时候**保持 LF 行尾**（见第 7 节）
5. 编译 → 通过后 publish → 部署
6. 实测（第 5 节清单），通过后提交，并在 `PATCHES.md` 补一行说明这次合了什么、冲突怎么解的
7. 更新 `docs/CUSTOM-INTRUSIONS.md` 里的改动量数字：`git diff --numstat v<新标签> HEAD`

合并提交信息模板：写清「合了哪个版本 / 带进来什么 / 冲突怎么取舍 / 哪些自研原样保留」。

## 5. 验证清单（每次合并后至少跑一遍）

- 收纳盒能正常渲染：16 项「文件夹」、13 项「文档 文件」，图标和名字不叠、不重
- 拖拽回归：把某页**末位条目拖到第一位**（容器复用最狠的情形），落位后 +150ms 和 +1.5s 各抓一帧，确认没有两个图标叠在一格、没有重名
- 图片页悬停出大图预览，提示是深色底板 + 完整名称 + 路径
- 顶栏在「桌面图标隐藏」时正常显示，双击桌面显示图标后整条消失
- 盒子位置和两页顺序没被改乱（测试拖动前记下顺序，测完写回去）

抓帧：

```powershell
$cap='D:\BingLanCustom\tools\cap\bin\Release\net10.0-windows\cap.exe'
& $cap move 1300 155          # 指针放到盒子标题栏，展开
& $cap shot out.png 1151 124 631 472
```

## 6. 用户的硬性偏好（不能自作主张改掉）

- **不允许把收纳盒里的任何东西拖进桌面**（他会认为那是复制污染），拖动期间指针锁在盒子内
- 拖动时**必须显示图标名称**；底衬必须**透明**，不要白卡片
- 「拖入文件夹」与「换位」两套动作必须视觉可分
- 已明确拒绝过的需求：导出清单、顶栏磁盘空间、规则自动归类、布局按分辨率保存、最近改动面板、开机自检脚本
- 只认实拍/量跑的结果，反感「应该好了」；长任务他会追问耗时，会喊停
- 测试期间改动过的盒子位置、条目顺序、页面顺序，**收尾必须原样写回**

## 7. 已知的坑（都踩过）

- **行尾**：仓库是 LF。用 `Set-Content` / `[IO.File]::WriteAllLines` 写文件会变成 CRLF，一次就能把 diff 撑到七千行。统一用 `[IO.File]::WriteAllText($p, $text, (New-Object System.Text.UTF8Encoding($false)))`，换行用 `` `n ``。
- **XAML 手写**：重写模板段容易漏闭合标签，报 `MC3000` 并把行号指给你。
- **自动化操作**：盒子左侧 `x≈1160–1230` 是 tab 条热区，指针路过就切页；盒子标题栏是拖窗热区；豆包窗口常驻挡住 `x≳1490`，只能操作左 2–3 列。
- **改盒子位置**：`Placement.Left/Top`（DIP）与所有 `DisplayLayouts[]`（物理像素）都改，同一 `GroupId` 的每个 tab 都要改，否则被写回。
- **进程占用**：运行中 `robocopy` 覆盖会 exit 11，必须先停进程并等它真退出（`deploy.ps1` 已处理）。
- **强杀不恢复桌面图标**，需要 `BingLan.exe --restore-taskbar` 才恢复任务栏。
- **改配置**：必须「停进程 → 等 5–6 秒 → 改 → 立刻启动」，运行中改会被覆盖。
- **框架依赖发布 = 假死**：`publish` 漏了 `--self-contained true`，`BingLan.exe` 一启动就弹「缺少 .NET 运行时」对话框等人点，进程在跑但不写 `startup.log`，`deploy.ps1` 只能干等到超时（很像启动慢）。判据：`Responding=True`、CPU 极低、`$p.Modules` 里只有 `BingLan.exe` 没有 `BingLan.dll`、窗口类 `#32770` 标题就是 `BingLan.exe`。用 `dotnet BingLan.dll` 又能跑起来，别因此误判 apphost。
- **测试二进制有两套**：`bin\Release\net10.0\`（旧、不带 RID）和 `bin\Release\net10.0\win-x64\`（新），跑测试必须显式走 win-x64，否则跑的是旧二进制。

## 8. 边界

- 合并对话只做合并与验证，不顺手开发新功能；发现值得做的东西，记下来交给开发对话
- 不动 `docs/`、`README` 里自研的功能说明（那是给用户看的）
- 拿不准冲突取舍时，先按“保全自研”处理，把官方意图写进提交信息，让用户决定要不要改成官方行为
