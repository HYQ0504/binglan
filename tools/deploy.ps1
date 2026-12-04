<#
  部署：停进程 → 等真退出 → 覆盖 → 启动 → 等日志就绪。

  用法：
    pwsh -NoProfile -File tools\deploy.ps1
    pwsh -NoProfile -File tools\deploy.ps1 -Source 'D:\BingLanCustom\publish-0914'
#>
param(
    [string]$Source = 'D:\BingLanCustom\publish-0914',
    [string]$Target = 'D:\BingLan',
    [string]$LogPath = (Join-Path $env:LOCALAPPDATA 'BingLanWidgets\startup.log'),
    [int]$StopTimeoutSec = 20,
    [int]$ReadyTimeoutSec = 45
)

$ErrorActionPreference = 'Stop'
$sw = [Diagnostics.Stopwatch]::StartNew()

if (-not (Test-Path -LiteralPath (Join-Path $Source 'BingLan.exe'))) {
    Write-Host "× 源目录没有 BingLan.exe：$Source" -ForegroundColor Red; exit 1
}

# ---------- 停 ----------
$proc = Get-Process BingLan -ErrorAction SilentlyContinue
if ($proc) {
    Write-Host "→ 结束进程 $($proc.Id -join ',')" -ForegroundColor Cyan
    $proc | Stop-Process -Force
    $deadline = (Get-Date).AddSeconds($StopTimeoutSec)
    while ((Get-Date) -lt $deadline -and (Get-Process BingLan -ErrorAction SilentlyContinue)) {
        Start-Sleep -Milliseconds 250
    }
    if (Get-Process BingLan -ErrorAction SilentlyContinue) {
        Write-Host "× 进程没能在 $StopTimeoutSec 秒内退出" -ForegroundColor Red; exit 1
    }
    Write-Host ("  已退出（{0:0.0}s）" -f $sw.Elapsed.TotalSeconds) -ForegroundColor DarkGray
}

# 文件句柄释放通常还要一两秒，短轮询确认可写
Start-Sleep -Milliseconds 1200

# ---------- 覆盖 ----------
Write-Host "→ 覆盖 $Target" -ForegroundColor Cyan
& robocopy $Source $Target /E /NFL /NDL /NJH /NJS /NP /R:2 /W:1 | Out-Null
$rc = $LASTEXITCODE
if ($rc -ge 8) { Write-Host "× robocopy 失败 code=$rc（文件被占用？先确认进程已退出）" -ForegroundColor Red; exit 1 }
Write-Host ("  覆盖完成 code=$rc（{0:0.0}s）" -f $sw.Elapsed.TotalSeconds) -ForegroundColor DarkGray

# ---------- 启动 ----------
Write-Host "→ 启动" -ForegroundColor Cyan
$before = 0
if (Test-Path -LiteralPath $LogPath) { $before = (Get-Item -LiteralPath $LogPath).Length }
Start-Process (Join-Path $Target 'BingLan.exe')

# ---------- 等就绪 ----------
$deadline = (Get-Date).AddSeconds($ReadyTimeoutSec)
$ready = $false
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 400
    if (-not (Test-Path -LiteralPath $LogPath)) { continue }
    $fs = [IO.File]::Open($LogPath, 'Open', 'Read', 'ReadWrite')
    try {
        $fs.Seek([Math]::Min($before, $fs.Length), 'Begin') | Out-Null
        $reader = New-Object IO.StreamReader($fs)
        $tail = $reader.ReadToEnd()
    }
    finally { $fs.Dispose() }
    if ($tail -match '任务栏随桌面图标联动已应用|任务栏模式已应用') { $ready = $true; break }
}

$pid2 = (Get-Process BingLan -ErrorAction SilentlyContinue).Id
if (-not $pid2) { Write-Host "× 启动后进程不存在，查 crash.log" -ForegroundColor Red; exit 1 }
if (-not $ready) { Write-Host "! 进程在跑（PID $pid2）但 $ReadyTimeoutSec 秒内没等到就绪日志，自己看一眼" -ForegroundColor Yellow }
else { Write-Host ("√ 就绪（{0:0.0}s，PID {1}）" -f $sw.Elapsed.TotalSeconds, $pid2) -ForegroundColor Green }

"--- startup.log 尾 3 行 ---"
Get-Content -LiteralPath $LogPath -Tail 3
$sw.Stop()
exit 0
