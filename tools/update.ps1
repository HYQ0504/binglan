<#
  冰蓝定制版 · 一键合并官方最新版

  用法（日常只有一个）：
    pwsh -NoProfile -File tools\update.ps1

  其它开关：
    -Check      只看官方最新版和本地差多少，不动仓库
    -NoBuild    不合并不编译，只做合并（调试用）
    -Deploy     合并并编译后再发布、部署、重启、验证（上线那一步，需要人在场）
    -DeployOnly 不合并，直接把当前代码发布并部署上线（自己改完想立刻用）
    -Tag v0.9.15  指定版本，默认自动取最新

  默认只到「合并 + 编译 + 报告」，不动正在运行的桌面。

  冲突口径（定制版约定）：文档/版本号只差版本串取官方，代码冲突一律取自研；
  官方独有新增（非冲突）自动并入。每处取自研的冲突连同「官方这段原本写什么」
  一起写进 merge-report-<tag>.txt，事后能复查有没有漏掉官方修复。

  任何一步失败：回到合并前提交，恢复暂存的改动，退出码 2。
  退出码：0 成功 / 3 已是最新 / 2 失败已回滚 / 1 前置检查不过
#>
param(
    [string]$Tag = '',
    [string]$Repo = 'D:\BingLanCustom\repo',
    [string]$Branch = 'custom-v093',
    [string]$Upstream = 'https://github.com/keros68/binglan.git',
    [string]$Git = 'D:\tools\git\cmd\git.exe',
    [string]$Dotnet = 'C:\Program Files\dotnet\dotnet.exe',
    [string]$WorkDir = 'D:\BingLanCustom',
    [string]$PublishDir = 'D:\BingLanCustom\publish-0914',
    [string]$InstallDir = 'D:\BingLan',
    [string]$WidgetsRoot = (Join-Path $env:LOCALAPPDATA 'BingLanWidgets'),
    [switch]$Check,
    [switch]$NoBuild,
    [switch]$NoTest,
    [switch]$TestsOnly,
    [switch]$Deploy,
    [switch]$DeployOnly,
    [switch]$SimulateFailure
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$env:GIT_TERMINAL_PROMPT = '0'

$LogDir = Join-Path $WorkDir 'update-log'
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
$LogFile = Join-Path $LogDir ("update-{0}.log" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
$StateFile = Join-Path $WorkDir 'last-update.json'
$step = 0

function Say {
    param([string]$Text, [string]$Color = 'Gray')
    Write-Host $Text -ForegroundColor $Color
    Add-Content -LiteralPath $LogFile -Value $Text -Encoding utf8 -ErrorAction SilentlyContinue
}
function Step { param([string]$Text) $script:step++; Say ''; Say ("[{0}] {1}" -f $script:step, $Text) 'Cyan' }
function Die  { param([string]$Text) throw $Text }

function Git {
    param([Parameter(ValueFromRemainingArguments = $true)]$Args)
    $out = & $Git @Args 2>&1
    [pscustomobject]@{ Out = (($out | ForEach-Object { "$_" }) -join "`n").Trim(); Code = $LASTEXITCODE }
}
function GitOk {
    param([Parameter(ValueFromRemainingArguments = $true)]$Args)
    $r = Git @Args
    if ($r.Code -ne 0) { Die "git $($Args -join ' ') 失败：$($r.Out)" }
    $r.Out
}

# 文档 / 版本号类冲突的判定范围
$DocPatterns = @('^README(_en)?\.md$', '^docs/.*\.md$', '^installer/', '^Directory\.Build\.props$', '^CHANGELOG\.md$')

function Test-DocPath { param([string]$Path) @($DocPatterns | Where-Object { $Path -match $_ }).Count -gt 0 }

# 编译并跑信息组件测试；不过就抛异常，由外层回滚
function Invoke-InformationTests {
    $tproj = Join-Path $Repo 'tests\BingLan.InformationTests\BingLan.InformationTests.csproj'
    $tBuild = & $Dotnet build $tproj -c Release -r win-x64 -v:q 2>&1
    if ($LASTEXITCODE -ne 0) {
        ($tBuild | ForEach-Object { "$_" }) -split "`n" | Where-Object { $_ -match ': error' } |
            Select-Object -First 6 | ForEach-Object { Say "  $_" 'Red' }
        Die '测试工程编译不过'
    }
    $texe = Join-Path $Repo 'tests\BingLan.InformationTests\bin\Release\net10.0-windows\win-x64\BingLan.InformationTests.exe'
    $tOut = & $texe 2>&1
    if ($LASTEXITCODE -ne 0) {
        ($tOut | ForEach-Object { "$_" }) -split "`n" | Where-Object { $_ -match '^失败|^FAIL' } |
            Select-Object -First 10 | ForEach-Object { Say "  $_" 'Red' }
        Die '测试没过（行为被合并改坏了）'
    }
    Say ("√ 测试全绿（{0} 行输出）" -f @($tOut).Count) 'Green'
}

# 发布 → 部署 → 写回配色 → 启动 → 核窗；失败由外层 catch 还原桌面
function Invoke-Deploy {
    Step '发布并部署'
    $widgets = Join-Path $WidgetsRoot 'widgets.json'
    $script:deployWidgets = $widgets
    $script:deployWidgetsBak = Join-Path $WidgetsRoot 'widgets.json.bak-autoupdate'
    if (Test-Path -LiteralPath $widgets) { Copy-Item -LiteralPath $widgets -Destination $script:deployWidgetsBak -Force }
    $prevPublish = Join-Path $WorkDir 'rollback-publish'
    $script:deployPrevPublish = $prevPublish
    if (Test-Path -LiteralPath $prevPublish) { Remove-Item -LiteralPath $prevPublish -Recurse -Force }
    if (Test-Path -LiteralPath $PublishDir) {
        & robocopy $PublishDir $prevPublish /E /NFL /NDL /NJH /NJS /NP /R:1 /W:1 | Out-Null
    }
    $script:deployStarted = $true

    $p = & $Dotnet publish (Join-Path $Repo 'src\BingLan.App\BingLan.App.csproj') -c Release -r win-x64 --self-contained true -o $PublishDir -v:q 2>&1
    if ($LASTEXITCODE -ne 0) { Die '发布失败' }
    Say '√ 发布完成' 'Green'

    if ($SimulateFailure) {
        # 仅演练：先把新版覆盖进目标目录再人为失败，验证 catch 里的还原是否真的生效。
        # 不调 deploy.ps1，避免停掉正在运行的那一份。
        & robocopy $PublishDir $InstallDir /E /NFL /NDL /NJH /NJS /NP /R:1 /W:1 | Out-Null
        Say '  演练：已把新版覆盖进目标目录，现在模拟失败' 'Yellow'
        Die '演练：模拟「已覆盖但启动/验证失败」'
    }

    & pwsh -NoProfile -File (Join-Path $WorkDir 'repo\tools\deploy.ps1') -Source $PublishDir -Target $InstallDir 2>&1 |
        ForEach-Object { Say "  $_" 'DarkGray' }
    if ($LASTEXITCODE -ne 0) { Die "deploy.ps1 返回 $LASTEXITCODE" }

    # 启动后全局样式会覆盖卡片配色，按定制外观写回
    Stop-Process -Name BingLan -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 6
    if (Test-Path -LiteralPath $widgets) {
        $j = Get-Content -LiteralPath $widgets -Raw -Encoding UTF8 | ConvertFrom-Json
        $w = $j.DesktopExperience.Components | Where-Object { $_.Kind -eq 2 }
        if ($w) {
            $w.Appearance.BackgroundColor = '#2F74CC'; $w.Appearance.BackgroundOpacity = 0.92
            $w.Appearance.HeaderColor = '#FFFFFF'; $w.Appearance.TextColor = '#FFFFFF'
            $j | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $widgets -Encoding UTF8
        }
    }
    Start-Process (Join-Path $InstallDir 'BingLan.exe')
    $deadline = (Get-Date).AddSeconds(45)
    while ((Get-Date) -lt $deadline -and -not (Get-Process BingLan -ErrorAction SilentlyContinue)) {
        Start-Sleep -Milliseconds 400
    }
    Start-Sleep -Seconds 6
    $proc = Get-Process BingLan -ErrorAction SilentlyContinue
    if (-not $proc) { Die '启动后 45 秒没等到进程' }

    $capExe = Join-Path $WorkDir 'tools\cap\bin\Release\net10.0-windows\cap.exe'
    if (Test-Path -LiteralPath $capExe) {
        $rects = @(& $capExe rects $proc.Id 2>$null)
        # 每行格式：pid|类名|矩形|尺寸|窗口名 —— 名字是第 5 段（下标 4）
        $names = @($rects | ForEach-Object { ($_ -split '\|')[4] })
        Say ("  窗口 {0} 个：{1}" -f $rects.Count, ($names -join ' / ')) 'DarkGray'
        if (-not ($names -match '天气') -or -not ($names -match '顶部信息条') -or -not ($names -match '冰蓝 Dock')) {
            Die '关键窗口缺失（天气 / 顶栏 / Dock）'
        }
        $shot = Join-Path $WorkDir ("update-check-{0}.png" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
        & $capExe pw $shot '天气' 0 | Out-Null
        if ((Test-Path -LiteralPath $shot) -and (Get-Item -LiteralPath $shot).Length -lt 3000) {
            Die '天气卡截图几乎空白'
        }
        Say "  天气卡截图：$shot" 'DarkGray'
    }
    Say '√ 部署并验证通过' 'Green'
}

# 逐块裁决一个冲突文件；返回取自研的位置和官方原样内容，供报告用
function Resolve-ConflictFile {
    param([string]$Path, [bool]$DocMode)
    $lines = Get-Content -LiteralPath $Path
    $out = New-Object System.Collections.Generic.List[string]
    $kept = New-Object System.Collections.Generic.List[object]
    $i = 0; $blocks = 0; $tookTheirs = 0
    while ($i -lt $lines.Count) {
        if ($lines[$i] -like '<<<<<<< *') {
            $header = $i
            $ours = New-Object System.Collections.Generic.List[string]
            $theirs = New-Object System.Collections.Generic.List[string]
            $i++
            while ($i -lt $lines.Count -and $lines[$i] -notmatch '^=======\s*$') { $ours.Add([string]$lines[$i]); $i++ }
            $i++
            while ($i -lt $lines.Count -and $lines[$i] -notmatch '^>>>>>>> ') { $theirs.Add([string]$lines[$i]); $i++ }
            $i++
            $blocks++
            if ($DocMode) {
                $a = ($ours -join "`n") -replace '\d+\.\d+\.\d+', 'VER'
                $b = ($theirs -join "`n") -replace '\d+\.\d+\.\d+', 'VER'
                if ($a -eq $b) { foreach ($s in $theirs) { $out.Add($s) }; $tookTheirs++; continue }
            }
            foreach ($s in $ours) { $out.Add($s) }
            $kept.Add([pscustomobject]@{ Line = $out.Count; Official = ($theirs -join "`n") })
        }
        else { $out.Add([string]$lines[$i]); $i++ }
    }
    [IO.File]::WriteAllLines((Resolve-Path -LiteralPath $Path), $out, (New-Object System.Text.UTF8Encoding($false)))
    [pscustomobject]@{ Blocks = $blocks; Theirs = $tookTheirs; Kept = $kept }
}

$preMergeSha = $null
$didStash = $false
$pushed = $false

Push-Location $Repo
try {
    if (-not (Test-Path -LiteralPath (Join-Path $Repo '.git'))) { Die "找不到仓库：$Repo" }
    if (-not (Test-Path -LiteralPath $Git)) { Die "找不到 git：$Git" }
    $pushed = $true

    if ($TestsOnly) {
        Step '只跑测试（不动仓库）'
        Invoke-InformationTests
        exit 0
    }

    if ($DeployOnly) {
        Step '只发布并部署当前代码（不合并）'
        Invoke-Deploy
        exit 0
    }

    # ---------------- 1. 官方最新版 ----------------
    Step "检查官方最新版"
    $ls = Git ls-remote --tags --refs $Upstream
    if ($ls.Code -ne 0) { Die "连不上官方仓库（网络？）：$($ls.Out -split "`n" | Select-Object -First 1)" }
    $remoteTags = @($ls.Out -split "`n" |
        ForEach-Object { ($_ -split "`t")[-1] } |
        Where-Object { $_ -match '^refs/tags/v\d+(\.\d+){1,3}$' } |
        ForEach-Object { $_ -replace '^refs/tags/', '' } |
        Sort-Object -Unique)
    if ($remoteTags.Count -eq 0) { Die '没读到任何官方 tag' }

    $sorted = @($remoteTags | Sort-Object { [version]($_ -replace '^v', '') })
    $target = if ($Tag) { $Tag } else { $sorted[-1] }
    if ($sorted -notcontains $target) { Die "官方没有 $target 这个版本" }
    Say ("  官方最新：{0}（共 {1} 个版本）" -f $sorted[-1], $sorted.Count)

    # 本地没有该 tag 就拉下来
    if ((Git rev-parse -q --verify "refs/tags/$target").Code -ne 0) {
        Say "  本地缺 $target，拉取中…" 'DarkGray'
        GitOk fetch $Upstream "refs/tags/$target`:refs/tags/$target" --force | Out-Null
    }

    if ((Git merge-base --is-ancestor $target HEAD).Code -eq 0) {
        Say ''
        Say ("√ 已是最新（{0} 已在当前分支里），不用合并。" -f $target) 'Green'
        Say ("  当前提交 {0}" -f (Git rev-parse --short HEAD).Out)
        exit 3
    }

    # 领先本地多少个版本
    $localMax = (Git describe --tags --abbrev=0).Out
    $localVer = if ($localMax -match '^v([\d.]+)$') { [version]$Matches[1] } else { [version]'0.0.0' }
    $ahead = @($sorted | Where-Object { [version]($_ -replace '^v', '') -gt $localVer })
    if ($ahead.Count -gt 1) {
        Say ("  本地停在 {0}，要跨 {1} 个版本（{2} → {3}）" -f $localMax, $ahead.Count, $ahead[0], $ahead[-1])
    }

    if ($Check) {
        Say ''
        Say ("（-Check：只检查。目标 {0}，未改动仓库）" -f $target) 'DarkGray'
        exit 0
    }

    # ---------------- 2. 仓库状态 ----------------
    Step "检查仓库状态"
    $branchNow = (Git rev-parse --abbrev-ref HEAD).Out
    if ($branchNow -ne $Branch) { Die "当前在 $branchNow，不是 $Branch" }
    $preMergeSha = (Git rev-parse HEAD).Out
    Say ("  分支 {0}  提交 {1}" -f $Branch, $preMergeSha.Substring(0, 7))

    $dirty = @((Git status --porcelain).Out -split "`n" | Where-Object { $_.Trim() })
    if ($dirty.Count -gt 0) {
        Say ("  有 {0} 处未提交改动，先自动暂存，合并完再放回去" -f $dirty.Count) 'Yellow'
        GitOk stash push -m "一键更新自动暂存 $(Get-Date -Format 'MM-dd HH:mm')" | Out-Null
        $didStash = $true
    }

    # ---------------- 3. 合并 ----------------
    Step ("合并官方 {0}" -f $target)
    $m = Git -c user.name='HYQ' -c user.email='hyq@local' merge --no-ff --no-commit $target
    if ((Git rev-parse -q --verify MERGE_HEAD).Code -ne 0) {
        if ((Git merge-base --is-ancestor $target HEAD).Code -eq 0) {
            Say '√ 已经包含该版本，没有新内容。' 'Green'; exit 3
        }
        Die "git merge 没进入合并状态：$($m.Out)"
    }

    $conflicts = @((Git diff --name-only --diff-filter=U).Out -split "`n" | Where-Object { $_.Trim() })
    $report = New-Object System.Collections.Generic.List[string]
    $report.Add("一键合并 $target（基准 $($preMergeSha.Substring(0,7))）  $(Get-Date -Format 'yyyy-MM-dd HH:mm')")
    $mineCount = 0

    # 官方这一版到底改了什么 —— 决定「值不值得上线」，也用来核有没有丢掉官方修复
    $officialCommits = @((Git log --no-merges --pretty=format:'%h %s' "$preMergeSha..$target").Out -split "`n" |
            Where-Object { $_.Trim() })
    $officialFiles = @((Git diff --name-only "$preMergeSha...$target").Out -split "`n" |
            Where-Object { $_.Trim() })
    $report.Add('')
    $report.Add("■ 官方这一版改了什么（$target，相对合并前 $($preMergeSha.Substring(0,7))）")
    $report.Add(("  {0} 个提交 / {1} 个文件" -f $officialCommits.Count, $officialFiles.Count))
    foreach ($c in ($officialCommits | Select-Object -First 40)) { $report.Add("  · $c") }
    if ($officialCommits.Count -gt 40) { $report.Add("  … 其余 $($officialCommits.Count - 40) 个见 git log") }
    if ($officialFiles.Count -gt 0) {
        $report.Add('')
        $report.Add('  涉及文件：')
        foreach ($f in $officialFiles) { $report.Add("    $f") }
    }
    if ($officialCommits.Count -gt 0) {
        Say ("  官方这版：{0} 个提交 / {1} 个文件" -f $officialCommits.Count, $officialFiles.Count) 'DarkGray'
        foreach ($c in ($officialCommits | Select-Object -First 4)) { Say "    · $c" 'DarkGray' }
    }

    if ($conflicts.Count -eq 0) {
        Say '  没有冲突' 'Green'
    }
    else {
        Say ("  {0} 个冲突文件" -f $conflicts.Count) 'Yellow'
        foreach ($f in $conflicts) {
            $isDoc = Test-DocPath $f
            $r = Resolve-ConflictFile -Path $f -DocMode $isDoc
            GitOk add -- $f | Out-Null
            $kind = if ($isDoc) { '文档' } else { '代码' }
            Say ("    {0} [{1}] 块 {2} ／ 取自研 {3} ／ 取官方 {4}" -f $f, $kind, $r.Blocks, $r.Kept.Count, $r.Theirs) 'DarkGray'
            if ($r.Kept.Count -gt 0) {
                $mineCount += $r.Kept.Count
                $report.Add('')
                $report.Add("■ $f  取自研 $($r.Kept.Count) 处")
                foreach ($k in $r.Kept) {
                    $report.Add("  -- 合并后第 $($k.Line) 行附近，官方原本是：")
                    ($k.Official -split "`n" | Select-Object -First 10) | ForEach-Object { $report.Add("     $_") }
                }
            }
        }
    }

    $added = @((Git diff --cached --name-only --diff-filter=A).Out -split "`n" | Where-Object { $_.Trim() })
    if ($added.Count -gt 0) { Say ("  官方新增文件 {0} 个，已自动并入" -f $added.Count) 'DarkGray' }

    GitOk -c user.name='HYQ' -c user.email='hyq@local' commit -m "合并官方 $target（一键更新）" | Out-Null
    $mergeSha = (Git rev-parse --short HEAD).Out
    Say ("√ 合并完成 {0}" -f $mergeSha) 'Green'

    $reportPath = Join-Path $WorkDir ("merge-report-{0}.txt" -f $target)
    if ($mineCount -eq 0) { Say '  冲突全部落在文档/版本号，代码零人工' 'Green' }
    [IO.File]::WriteAllLines($reportPath, $report, (New-Object System.Text.UTF8Encoding($false)))
    Say ("  报告（官方改了什么 + 取自研 {0} 处）：{1}" -f $mineCount, $reportPath) 'DarkGray'

    # ---------------- 4. 编译 ----------------
    if (-not $NoBuild) {
        Step '编译（Release / win-x64）'
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $b = & $Dotnet build (Join-Path $Repo 'src\BingLan.App\BingLan.App.csproj') -c Release -r win-x64 -v:q 2>&1
        if ($LASTEXITCODE -ne 0) {
            ($b | ForEach-Object { "$_" }) -split "`n" | Where-Object { $_ -match ': error|错误 CS|错误 MSB' } |
                Select-Object -First 8 | ForEach-Object { Say "  $_" 'Red' }
            Die ("编译失败（{0:0.0}s）" -f $sw.Elapsed.TotalSeconds)
        }
        Say ("√ 编译通过（{0:0.0}s）" -f $sw.Elapsed.TotalSeconds) 'Green'
    }

    # ---------------- 4b. 测试门禁 ----------------
    if (-not $NoTest) {
        Step '跑信息组件测试'
        Invoke-InformationTests
    }

    # ---------------- 5. 部署（可选） ----------------
    if ($Deploy) { Invoke-Deploy }

    # ---------------- 6. 收尾 ----------------
    Step '收尾'
    if ($didStash) {
        $pop = Git stash pop
        if ($pop.Code -eq 0) { Say '  合并前的未提交改动已放回' 'DarkGray' }
        else { Say '  未提交改动放回有冲突，仍留在 stash：git stash list' 'Yellow' }
    }
    [pscustomobject]@{
        Time = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
        Tag = $target
        PreMerge = $preMergeSha
        Merge = $mergeSha
        TakenMine = $mineCount
        Deployed = [bool]$Deploy
    } | ConvertTo-Json | Set-Content -LiteralPath $StateFile -Encoding utf8

    Say ''
    if ($mineCount -gt 0) {
        Say ("√ 完成：{0} 已合并（{1}），代码冲突取自研 {2} 处 —— 报告在 merge-report-{0}.txt" -f $target, $mergeSha, $mineCount) 'Yellow'
    }
    else {
        Say ("√ 完成：{0} 已合并（{1}），代码无冲突。" -f $target, $mergeSha) 'Green'
    }
    Say ("  日志 {0}" -f $LogFile) 'DarkGray'
    exit 0
}
catch {
    $msg = if ($_.Exception) { $_.Exception.Message } else { "$_" }
    Say ''
    Say ("× 失败：{0}" -f $msg) 'Red'

    # 桌面已经被动过：先把它还原成更新前的样子，再回滚代码
    if ($script:deployStarted) {
        Step '还原桌面（部署已开始）'
        try {
            if (Get-Process BingLan -ErrorAction SilentlyContinue) {
                Stop-Process -Name BingLan -Force -ErrorAction SilentlyContinue
                Start-Sleep -Seconds 5
            }
            if ($script:deployPrevPublish -and (Test-Path -LiteralPath $script:deployPrevPublish)) {
                & robocopy $script:deployPrevPublish $InstallDir /E /NFL /NDL /NJH /NJS /NP /R:1 /W:1 | Out-Null
                # 新版多出来的文件要清掉，否则还原后目录是「旧版 + 新版残留」；
                # 只删「新发布里有、旧发布里没有」的，运行目录自己产生的文件（日志/配置）不动。
                if (Test-Path -LiteralPath $PublishDir) {
                    $oldFiles = @{}
                    Get-ChildItem -LiteralPath $script:deployPrevPublish -Recurse -File | ForEach-Object {
                        $oldFiles[$_.FullName.Substring($script:deployPrevPublish.Length).TrimStart('\')] = $true
                    }
                    Get-ChildItem -LiteralPath $PublishDir -Recurse -File | ForEach-Object {
                        $rel = $_.FullName.Substring($PublishDir.Length).TrimStart('\')
                        if (-not $oldFiles.ContainsKey($rel)) {
                            $victim = Join-Path $InstallDir $rel
                            if (Test-Path -LiteralPath $victim) { Remove-Item -LiteralPath $victim -Force -ErrorAction SilentlyContinue }
                        }
                    }
                }
                if ($LASTEXITCODE -ge 8) { Say '  × 覆盖旧版失败（文件被占用？）' 'Red' }
                else { Say '  运行目录已还原成更新前那版' 'DarkGray' }
            }
            if ($script:deployWidgetsBak -and (Test-Path -LiteralPath $script:deployWidgetsBak)) {
                Copy-Item -LiteralPath $script:deployWidgetsBak -Destination $script:deployWidgets -Force
                Say '  widgets.json 已还原' 'DarkGray'
            }
            if (Test-Path -LiteralPath (Join-Path $InstallDir 'BingLan.exe')) {
                Start-Process (Join-Path $InstallDir 'BingLan.exe')
                Say '  旧版本已重新启动' 'DarkGray'
            }
        }
        catch {
            Say ("× 还原桌面失败：{0}" -f $_.Exception.Message) 'Red'
            Say ("  手动救：从 {0} 覆盖回 {1}" -f $script:deployPrevPublish, $InstallDir) 'Yellow'
        }
    }

    if ($preMergeSha) {
        Step '回滚到合并前'
        try {
            if ((Git rev-parse -q --verify MERGE_HEAD).Code -eq 0) { Git merge --abort | Out-Null }
            Git reset --hard $preMergeSha | Out-Null
            Say ("  代码已回到 {0}" -f $preMergeSha.Substring(0, 7)) 'DarkGray'
            if ($didStash) {
                if ((Git stash list).Out -match '一键更新自动暂存') {
                    if ((Git stash pop).Code -eq 0) { Say '  暂存的改动已放回' 'DarkGray' }
                    else { Say '  暂存改动放回冲突，仍在 stash 里' 'Yellow' }
                }
            }
            if ($script:deployStarted) { Say '√ 桌面和仓库都已回到更新前' 'Green' }
            else { Say '√ 仓库已恢复原状（运行中的桌面没被动过）' 'Green' }
        }
        catch {
            Say ("× 回滚出错：{0}" -f $_.Exception.Message) 'Red'
            Say ("  手动救：cd {0} ; git reset --hard {1}" -f $Repo, $preMergeSha) 'Yellow'
        }
    }
    exit 2
}
finally {
    if ($pushed) { Pop-Location }
}
