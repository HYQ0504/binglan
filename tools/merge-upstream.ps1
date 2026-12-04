<#
  合并官方新版：取标签 → 自动解掉文档/版本号类冲突 → 把代码冲突连同
  上下文打印出来，剩下的手改。

  用法：
    pwsh -NoProfile -File tools\merge-upstream.ps1 -Tag v0.9.15
    pwsh -NoProfile -File tools\merge-upstream.ps1 -Tag v0.9.15 -ProbeOnly

  退出码：
    0 = 干净（无冲突，或全部自动解决并已提交）
    2 = 有代码冲突待人工处理，仓库停在合并中
    1 = 前置检查失败 / 合并出错
#>
param(
    [Parameter(Mandatory = $true)][string]$Tag,
    [string]$Branch = 'custom-v093',
    [string]$Upstream = 'https://github.com/keros68/binglan.git',
    [string]$Git = 'D:\tools\git\cmd\git.exe',
    [string]$ReportDir = 'D:\BingLanCustom',
    [int]$ContextLines = 12,
    [switch]$ProbeOnly
)

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $RepoRoot

function Git { param([Parameter(ValueFromRemainingArguments = $true)]$Args) & $Git @Args }
function Fail { param([string]$Msg) Write-Host "× $Msg" -ForegroundColor Red; Pop-Location; exit 1 }

# 只有版本号来回改的文件：冲突时优先取自研，把版本串换成官方
$DocPatterns = @(
    '^README(_en)?\.md$', '^docs/.*\.md$', '^installer/', '^Directory\.Build\.props$'
)

# 脚本改文件时统一写 LF，避免整文件被 CRLF 污染（上次就是这么把 diff 撑到 7000 行的）
function Repair-LineEndings {
    param([string[]]$Paths)
    foreach ($p in $Paths) {
        if (-not (Test-Path -LiteralPath $p)) { continue }
        $bytes = [IO.File]::ReadAllBytes($p)
        if ($bytes -notcontains 13) { continue }
        $out = New-Object System.Collections.Generic.List[byte]($bytes.Length)
        for ($i = 0; $i -lt $bytes.Length; $i++) {
            if ($bytes[$i] -eq 13 -and ($i + 1) -lt $bytes.Length -and $bytes[$i + 1] -eq 10) { continue }
            $out.Add($bytes[$i])
        }
        [IO.File]::WriteAllBytes($p, $out.ToArray())
        Write-Host "  行尾 CRLF→LF: $p" -ForegroundColor DarkGray
    }
}

# 逐块解决单个文件的冲突：两边只差版本号就取官方，其余取自研
function Resolve-VersionOnlyConflicts {
    param([string]$Path)
    $lines = Get-Content -LiteralPath $Path
    $out = New-Object System.Collections.Generic.List[string]
    $i = 0; $blocks = 0; $tookTheirs = 0
    while ($i -lt $lines.Count) {
        if ($lines[$i] -like '<<<<<<< *') {
            $ours = New-Object System.Collections.Generic.List[string]
            $theirs = New-Object System.Collections.Generic.List[string]
            $i++
            while ($i -lt $lines.Count -and $lines[$i] -notmatch '^=======\s*$') { $ours.Add([string]$lines[$i]); $i++ }
            $i++
            while ($i -lt $lines.Count -and $lines[$i] -notmatch '^>>>>>>> ') { $theirs.Add([string]$lines[$i]); $i++ }
            $i++
            $blocks++
            $a = ($ours -join "`n") -replace '\d+\.\d+\.\d+', 'VERSION'
            $b = ($theirs -join "`n") -replace '\d+\.\d+\.\d+', 'VERSION'
            if ($a -eq $b) { foreach ($s in $theirs) { $out.Add($s) }; $tookTheirs++ }
            else { foreach ($s in $ours) { $out.Add($s) } }
        }
        else { $out.Add([string]$lines[$i]); $i++ }
    }
    [IO.File]::WriteAllLines((Resolve-Path -LiteralPath $Path), $out, (New-Object System.Text.UTF8Encoding($false)))
    Repair-LineEndings @($Path)
    return @{ Blocks = $blocks; Theirs = $tookTheirs }
}

# ---------- 前置检查 ----------
$dirty = Git status --porcelain
if ($dirty) { Fail "工作区不干净，先提交或 stash：`n$dirty" }
$current = (Git rev-parse --abbrev-ref HEAD).Trim()
if ($current -ne $Branch) { Fail "当前在 $current，先切到 $Branch" }

# ---------- 取标签 ----------
Write-Host "→ 拉取 $Tag" -ForegroundColor Cyan
Git fetch $Upstream "refs/tags/$Tag`:refs/tags/$Tag" --force 2>&1 | Out-Host
if ($LASTEXITCODE -ne 0) { Fail "拉取 $Tag 失败（标签不存在？网络？）" }
$tagCommit = (Git rev-parse "$Tag^{commit}").Trim()
Write-Host "  $Tag = $tagCommit" -ForegroundColor DarkGray

# ---------- 合并 ----------
Write-Host "→ 合并 $Tag" -ForegroundColor Cyan
Git -c user.name='HYQ' -c user.email='hyq@local' merge --no-ff --no-commit $Tag 2>&1 | Out-Host
$mergeExit = $LASTEXITCODE

$mergeHead = Git rev-parse -q --verify MERGE_HEAD 2>$null
if (-not $mergeHead) {
    Write-Host "√ 已经包含 $Tag，没有可合并的内容" -ForegroundColor Green
    Pop-Location; exit 0
}

$conflicts = @(Git diff --name-only --diff-filter=U | Where-Object { $_ })
if ($conflicts.Count -eq 0) {
    if ($mergeExit -ne 0) { Fail "合并命令失败但无冲突，请人工检查" }
    Repair-LineEndings @(Git diff --name-only --cached)
    Git -c user.name='HYQ' -c user.email='hyq@local' commit -m "合并官方 $Tag" | Out-Host
    Write-Host "√ 无冲突，已提交" -ForegroundColor Green
    Pop-Location; exit 0
}

Write-Host "→ $($conflicts.Count) 个冲突文件" -ForegroundColor Yellow

# ---------- 文档/版本号类：自动解决 ----------
$docConflicts = @($conflicts | Where-Object { $p = $_; @($DocPatterns | Where-Object { $p -match $_ }).Count -gt 0 })
foreach ($f in $docConflicts) {
    $r = Resolve-VersionOnlyConflicts -Path $f
    Git add -- $f
    Write-Host ("  自动: {0}  块={1} 取官方={2}" -f $f, $r.Blocks, $r.Theirs) -ForegroundColor DarkGray
}

# ---------- 代码冲突：列出来 ----------
$codeConflicts = @($conflicts | Where-Object { $docConflicts -notcontains $_ })
if ($codeConflicts.Count -eq 0) {
    Repair-LineEndings @(Git diff --name-only --cached)
    Git -c user.name='HYQ' -c user.email='hyq@local' commit -m "合并官方 $Tag`n`n文档与版本号冲突自动解析，代码无冲突。" | Out-Host
    Write-Host "√ 只剩文档冲突，已自动解决并提交" -ForegroundColor Green
    Pop-Location; exit 0
}

$reportPath = Join-Path $ReportDir ("merge-report-{0}.txt" -f $Tag)
$report = New-Object System.Collections.Generic.List[string]
$report.Add("合并 $Tag ($tagCommit) — 代码冲突 $($codeConflicts.Count) 个文件")

foreach ($f in $codeConflicts) {
    $lines = Get-Content -LiteralPath $f
    $idx = @()
    for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -like '<<<<<<< *') { $idx += $i } }
    Write-Host ("`n■ {0}  冲突块 {1}" -f $f, $idx.Count) -ForegroundColor Yellow
    $report.Add("")
    $report.Add("■ $f  冲突块 $($idx.Count)")

    foreach ($s in $idx) {
        $from = [Math]::Max(0, $s - $ContextLines)
        $to = [Math]::Min($lines.Count - 1, $s + $ContextLines)
        $snippet = $lines[$from..$to]
        $report.Add(("  --- 第 {0} 行 ---" -f ($s + 1)))
        $report.AddRange([string[]]$snippet)
        Write-Host ("  第 {0} 行" -f ($s + 1)) -ForegroundColor DarkGray
        $snippet | Select-Object -First ([Math]::Min(6, $snippet.Count)) | ForEach-Object { Write-Host "    $_" }
        Write-Host "    …"
    }
}

[IO.File]::WriteAllLines($reportPath, $report, (New-Object System.Text.UTF8Encoding($false)))
Repair-LineEndings $codeConflicts

if ($ProbeOnly) {
    Git merge --abort 2>&1 | Out-Host
    Write-Host "`n（-ProbeOnly：已撤销合并，仓库回到 $Tag 合并前）" -ForegroundColor DarkGray
    Pop-Location
    exit 0
}

Write-Host "`n待处理：$($codeConflicts.Count) 个文件，报告写到 $reportPath" -ForegroundColor Yellow
Write-Host "改完记得：dotnet build -c Release -r win-x64 → publish → 部署 → 实测" -ForegroundColor DarkGray
Write-Host "放弃这次合并：git merge --abort" -ForegroundColor DarkGray
Pop-Location
exit 2
