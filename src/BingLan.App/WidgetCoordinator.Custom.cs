using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.App.TopBar;
using BingLan.Core.TopBar;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App;

public partial class WidgetCoordinator
{
    private IReadOnlyList<(Guid BoxId, IReadOnlyList<FileMappingService.GoneMapping> Gone)>? _goneUndo;

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;

        public uint Time;
    }
    private const string TopBarSuppressGameMode = "gameMode";
    private const string TopBarSuppressDesktopIcons = "desktopIcons";
    private readonly OfficialUpdateNotifier _officialUpdateNotifier = new();
    private DispatcherTimer? _officialUpdateTimer;
    private TrayExplorerInstance? _hiddenTrayAttempt;
    private TrayExplorerInstance? _syncedTrayExplorer;
    private readonly HashSet<string> _syncedTrayRegisteredKeys = new(StringComparer.Ordinal);
    private int _cleanDesktopFullHideRetry;
    private bool _desktopIconsTaskbarRevealed;
    private readonly CardLayerScheduler _layerScheduler;
    private readonly FileBoxDragRaiseWatcher _dragRaise;
    private bool _gameModeActive;
    private readonly Dictionary<string, long> _pendingAutoCollect = new(StringComparer.OrdinalIgnoreCase);
    private DispatcherTimer? _pendingAutoCollectTimer;
    private const int AutoCollectMinAgeMs = 180_000;
    private const int AutoCollectIdleMs = 120_000;
    private const int AutoCollectQuietWriteMs = 60_000;
    private static readonly TimeSpan GoneUndoWindow = TimeSpan.FromSeconds(25);
    private DispatcherTimer? _goneUndoTimer;
    private string TaskbarAutoHideMarkerPath =>
        Path.Combine(_store.DataDirectory, "taskbar-autohide-by-icons.flag");
    private long _dragRaiseSuppressLogTick;

    private static void RunSessionEndStep(string step, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            StartupLog.WriteCrash($"WidgetCoordinator.FinalizeSessionEnd.{step}", exception);
        }
    }

    private bool IsTaskbarFullHideBlockingDesktopIconsHide() =>
        // 用户自己勾的「完全隐藏」维持原来的保护；由清爽桌面联动起的全隐藏，
        // 在双击桌面临时看图标期间不算数，否则「显示图标时隐藏顶栏」会失效。
        _state.Taskbar.FullHide
        || (!_temporaryNativeDesktopActive
            && (_taskbarFullHide.IsActive
                || _taskbarFullHide.NeedsRestore
                || (!_interactiveQa && _fullHideRecoveryPending)));

    private bool IsTopBarSuppressedOnlyByDesktopIcons() =>
        !_state.Taskbar.FullHide
        && _topBar.IsSuppressedBy(TopBarSuppressDesktopIcons);

    /// <summary>
    /// “显示桌面图标”（清爽桌面关掉、或用临时切换看原生桌面）时，把 Windows 的任务栏自动隐藏
    /// 临时关掉让任务栏常显；图标重新藏起来后再还回去。任务栏已由冰蓝自己的模式接管时不动。
    /// </summary>
    private void ApplyTaskbarAutoHideForIcons(bool iconsVisible)
    {
        if (_isExiting || _exitRequested)
        {
            return;
        }

        if (iconsVisible && (_state.Taskbar.FullHide
                             || _taskbarFullHide.IsActive
                             || _gameModeActive))
        {
            // 「完全隐藏」接管时这里不插手，免得两边打架。
            return;
        }

        if (_state.Taskbar.Mode == TaskbarMode.SmartHide || _taskbar.ActiveMode == TaskbarMode.SmartHide)
        {
            // 智能隐藏的自动隐藏由任务栏适配器自己维护（它还会防外部接管、自动纠正）。
            // 这一档不去直接改注册表：图标可见性由 RequestedTaskbarMode 退回系统默认来体现。
            return;
        }

        var pendingRestore = TaskbarAutoHideMarkerExists();
        if (iconsVisible == _desktopIconsTaskbarRevealed && !(pendingRestore && !iconsVisible))
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                if (iconsVisible)
                {
                    if (!TaskbarAdapter.IsWindowsAutoHideOn())
                    {
                        // 用户本来就是常显，不接管，退出时也不去改它。
                        return;
                    }

                    if (TaskbarAdapter.SetAutoHidePersisted(false))
                    {
                        _desktopIconsTaskbarRevealed = true;
                        WriteTaskbarAutoHideMarker();
                        StartupLog.Write("显示桌面图标：任务栏改为常显");
                    }
                }
                else if (TaskbarAdapter.SetAutoHidePersisted(true))
                {
                    _desktopIconsTaskbarRevealed = false;
                    ClearTaskbarAutoHideMarker();
                    StartupLog.Write("桌面图标已隐藏：任务栏恢复自动隐藏");
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Debug.WriteLine($"任务栏自动隐藏联动失败：{exception.Message}");
                StartupLog.Write($"任务栏联动失败 {exception.GetType().Name} {exception.Message}");
            }
        });
    }

    /// <summary>退出前把自己改过的任务栏自动隐藏还回去，别把用户设置留在“常显”。</summary>
    private void RestoreDesktopIconsTaskbarAutoHide()
    {
        if (!_desktopIconsTaskbarRevealed && !TaskbarAutoHideMarkerExists())
        {
            return;
        }

        _desktopIconsTaskbarRevealed = false;
        try
        {
            TaskbarAdapter.SetAutoHidePersisted(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"退出时恢复任务栏自动隐藏失败：{exception.Message}");
        }

        ClearTaskbarAutoHideMarker();
    }

    private bool TaskbarAutoHideMarkerExists()
    {
        try
        {
            return File.Exists(TaskbarAutoHideMarkerPath);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }

    private void WriteTaskbarAutoHideMarker()
    {
        try
        {
            File.WriteAllText(TaskbarAutoHideMarkerPath, DateTime.Now.ToString("O"));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"写任务栏标记失败：{exception.Message}");
        }
    }

    private void ClearTaskbarAutoHideMarker()
    {
        try
        {
            if (File.Exists(TaskbarAutoHideMarkerPath))
            {
                File.Delete(TaskbarAutoHideMarkerPath);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"清任务栏标记失败：{exception.Message}");
        }
    }

    private bool DragRaiseSuppressed()
    {
        var peek = _peek.IsActive;
        var gameMode = _gameModeActive;
        var exiting = _isExiting || _exitRequested;
        if (peek || gameMode || exiting)
        {
            // 抑制生效时才记一行（每 3 秒最多一条），用来区分“展开却不置顶”究竟是
            // 预览桌面、免打扰还是退出流程接管了层叠关系。
            var now = Environment.TickCount64;
            if (now - _dragRaiseSuppressLogTick >= 3000)
            {
                _dragRaiseSuppressLogTick = now;
                FileBoxRaiseDiagnostics.Log($"suppress peek={peek} gameMode={gameMode} exiting={exiting}");
            }
        }

        return peek || gameMode || exiting;
    }

    /// <summary>
    /// Lifts a box above everything, including a maximised Explorer, while the pointer is on it or
    /// a file drag is running. The ordinary band is not enough here: cards in that band are
    /// repainted only when the desktop surface is exposed, so a card lifted to the ordinary band
    /// stayed blank in front of a maximised window. The boost is flagged as a raised desktop
    /// position so <see cref="WidgetWindowBase.KeepOnDesktopLayer"/> lets the move through.
    /// </summary>
    private static void RaiseBoxAboveForeground(FileBoxWindow box)
    {
        box.SetForegroundBoost(true);
        box.RaiseAboveDesktop(DockNativeMethods.HwndTopmost, topmost: true);
    }

    /// <summary>调度器落地执行：临时把盒子抬到最前面。</summary>
    private void RaiseBoxAboveForegroundNow(FileBoxWindow box) => RaiseBoxAboveForeground(box);

    /// <summary>
    /// 结束一次临时抬升：先摘掉浮起标记，再交回桌面层。
    /// 调度器的请求入口会把“抬”和“放回”合并成同一拍里的一个结论，
    /// 所以这里不再有一前一后两次 SetWindowPos 互踩。
    /// </summary>
    private void RestoreBoxFromForegroundBoostNow(FileBoxWindow box)
    {
        box.SetForegroundBoost(false);
        _peek.ReturnSingleBox(box);
    }

    /// <summary>
    /// 让顶栏跟随桌面图标：显示 Windows 桌面图标时顶栏让位，图标被清爽桌面隐藏时顶栏回来。
    /// 每次都重新读一次系统里的真实图标状态，避免状态标记与实际不一致时卡住。
    /// </summary>
    private async Task SyncTopBarDesktopIconsAsync()
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled)
        {
            return;
        }

        if (!_state.TopBar.HideWhenDesktopIconsVisible)
        {
            _topBar.SetSuppressed(TopBarSuppressDesktopIcons, false);
            return;
        }

        bool iconsHidden;
        try
        {
            iconsHidden = await _cleanDesktop.AreIconsHiddenNowAsync();
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"读取桌面图标显示状态失败：{exception.Message}");
            return;
        }

        if (_isExiting || _exitRequested || _sessionEndedHandled)
        {
            return;
        }

        _topBar.SetSuppressed(TopBarSuppressDesktopIcons, !iconsHidden);
    }

    /// <summary>
    /// 由“清爽桌面”联动起的全隐藏，在桌面窗口刚切换的那几秒容易读不到稳定的任务栏状态而失败。
    /// 失败后隔几秒再试，最多 4 次；用户自己勾的「完全隐藏」不走这条兜底。
    /// </summary>
    private void ScheduleCleanDesktopFullHideRetry()
    {
        if (_state.Taskbar.FullHide || !_state.CleanDesktopEnabled || _temporaryNativeDesktopActive) return;
        if (_cleanDesktopFullHideRetry >= 4) return;
        _cleanDesktopFullHideRetry++;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(4));
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted) return;
            dispatcher.BeginInvoke(() =>
            {
                if (_isExiting || _exitRequested || _sessionEndedHandled) return;
                if (_state.Taskbar.FullHide || !_state.CleanDesktopEnabled || _temporaryNativeDesktopActive) return;
                if (_taskbarFullHide.IsActive || _isApplyingTaskbar) return;
                _fullHideFailed = false;
                _fullHideProblem = null;
                _ = ApplyTaskbarModeAsync();
            });
        });
    }

    private void EnsureDailyBackup()
    {
        try
        {
            var path = _store.CreateDailyBackup(_state, DateTime.Now);
            if (path is not null)
            {
                StartupLog.Write($"每日备份：{path}");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StartupLog.Write($"每日备份失败：{exception.Message}");
        }
    }

    private void StartOfficialUpdateCheck()
    {
        _ = CheckOfficialUpdateAsync();
        _officialUpdateTimer = new DispatcherTimer(
            TimeSpan.FromHours(12),
            DispatcherPriority.Background,
            (_, _) => _ = CheckOfficialUpdateAsync(),
            System.Windows.Application.Current.Dispatcher);
        _officialUpdateTimer.Start();
    }

    private async Task CheckOfficialUpdateAsync()
    {
        try
        {
            var result = await _officialUpdateNotifier
                .CheckAsync(AppVersion, _store.DataDirectory, CancellationToken.None)
                .ConfigureAwait(true);
            StartupLog.Write($"检查官方版本：最新 {result.LatestTag ?? "未知"}，当前 {AppVersion.ToString(3)}");
            if (result.NotifyTag is not { } tag || _isExiting || _exitRequested)
            {
                return;
            }

            StartupLog.Write($"官方新版可合并：{tag}");
            _balloonClicked = OpenUpdateInstructions;
            _trayIcon.ShowBalloonTip(
                8000,
                $"官方 {tag} 可以合并了",
                "点这里看怎么合并（只提醒，不会自动安装）。",
                TrayTipKind.Info);
        }
        catch (Exception exception)
        {
            StartupLog.Write($"检查官方新版失败：{exception.Message}");
        }
    }

    private void OpenUpdateInstructions()
    {
        var guide = @"D:\BingLanCustom\UPDATE.md";
        if (File.Exists(guide))
        {
            try
            {
                Process.Start(new ProcessStartInfo(guide) { UseShellExecute = true })?.Dispose();
                return;
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException)
            {
                StartupLog.Write($"打开合并说明失败：{exception.Message}");
            }
        }

        OpenSettings("About");
    }

    private void RestoreLatestBackup()
    {
        string? latest;
        try
        {
            latest = _store.ListBackups().FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            latest = null;
        }

        if (latest is null)
        {
            _trayIcon.ShowBalloonTip(2500, "没有备份", "备份目录里还没有任何备份。", TrayTipKind.Info);
            return;
        }

        var when = File.GetLastWriteTime(latest).ToString("yyyy-MM-dd HH:mm");
        var answer = MessageBox.Show(
            $"将恢复到这份备份：\n{Path.GetFileName(latest)}\n（{when}）\n\n当前状态会先自动备份一份，然后冰蓝桌面会重启一次。",
            "恢复上一次备份",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        RestoreBackupAndRestart(latest);
    }

    /// <summary>
    /// Sweeps the mappings whose originals disappeared while this app was not touching them,
    /// keeping what was taken so the box can offer to put it back.
    /// </summary>
    private void ClearGoneFileMappings(IReadOnlyDictionary<Guid, string> gonePaths)
    {
        var entries = new List<(Guid BoxId, IReadOnlyList<FileMappingService.GoneMapping> Gone)>();
        var affected = new List<(FileBoxWindow Window, int Count)>();
        foreach (var window in _windows.OfType<FileBoxWindow>())
        {
            var taken = window.TakeGoneMappings(gonePaths);
            if (taken.Count == 0)
            {
                continue;
            }
            entries.AddRange(taken.Select(entry => (entry.Box.Id, entry.Gone)));
            affected.Add((window, taken.Sum(entry => entry.Gone.Count)));
        }
        if (entries.Count == 0)
        {
            return;
        }
        OfferGoneUndo(entries, affected);
    }

    private void OfferGoneUndo(
        List<(Guid BoxId, IReadOnlyList<FileMappingService.GoneMapping> Gone)> entries,
        List<(FileBoxWindow Window, int Count)> affected)
    {
        _goneUndo = entries;
        if (_goneUndoTimer is null)
        {
            _goneUndoTimer = new DispatcherTimer { Interval = GoneUndoWindow };
            _goneUndoTimer.Tick += (_, _) => ClearGoneUndoOffer();
        }
        _goneUndoTimer.Stop();
        _goneUndoTimer.Start();
        foreach (var (window, count) in affected)
        {
            window.ShowGoneUndo(count, UndoGoneMappings);
        }
    }

    private void ClearGoneUndoOffer()
    {
        _goneUndoTimer?.Stop();
        _goneUndo = null;
        foreach (var window in _windows.OfType<FileBoxWindow>())
        {
            window.HideGoneUndo();
        }
    }

    private void UndoGoneMappings()
    {
        var undo = _goneUndo;
        ClearGoneUndoOffer();
        if (undo is null)
        {
            return;
        }

        var restored = 0;
        foreach (var (boxId, gone) in undo)
        {
            var box = _state.FileBoxes.FirstOrDefault(candidate => candidate.Id == boxId);
            if (box is not null)
            {
                restored += FileMappingService.RestoreGone(box, gone);
            }
        }
        if (restored == 0)
        {
            return;
        }

        ScheduleSave();
        foreach (var window in _windows.OfType<FileBoxWindow>())
        {
            window.RefreshAfterMappingsChanged();
        }
    }

    /// <summary>
    /// A file that kept its folder and only changed its name keeps its box slot, the way a
    /// desktop icon does, instead of being swept away as missing.
    /// </summary>
    private void FollowRenamedFileMappings(string oldPath, string newPath)
    {
        if (_isExiting || string.IsNullOrWhiteSpace(oldPath) || string.IsNullOrWhiteSpace(newPath))
        {
            return;
        }
        if (!File.Exists(newPath) && !Directory.Exists(newPath))
        {
            return;
        }

        var claimed = FileMappingService.ClaimedPaths(_state.FileBoxes);
        if (!claimed.Contains(FileMappingService.NormalizePath(oldPath)))
        {
            return;
        }

        var normalizedNew = FileMappingService.NormalizePath(newPath);
        var takenByAnother = _state.FileBoxes
            .Where(box => !box.IsUnclaimedDesktop)
            .SelectMany(box => box.Items)
            .Any(item => string.Equals(FileMappingService.NormalizePath(item.Path), normalizedNew,
                StringComparison.OrdinalIgnoreCase));
        if (takenByAnother)
        {
            return;
        }

        var changed = FileMappingService.RenamePath(_state.FileBoxes, oldPath, newPath);
        if (changed.Count == 0)
        {
            return;
        }

        ScheduleSave();
        var boxIds = changed.Select(box => box.Id).ToHashSet();
        foreach (var window in _windows.OfType<FileBoxWindow>()
                     .Where(candidate => boxIds.Any(candidate.ContainsBox)))
        {
            window.RefreshAfterMappingsChanged();
        }
    }

    /// <summary>
    /// A file inside a box was rewritten: let the owning window redraw its thumbnail.
    /// Windows that hold none of the paths ignore the call.
    /// </summary>
    private void RefreshFileBoxIconsForPaths(IReadOnlyList<string> paths)
    {
        if (_isExiting || paths.Count == 0)
        {
            return;
        }
        foreach (var window in _windows.OfType<FileBoxWindow>())
        {
            window.RefreshIconsForPaths(paths);
        }
    }

    /// <summary>
    /// 把「刚出现、还在被写、或者人正在用电脑」的条目从这一批里摘出来，记进待归位队列；
    /// 剩下的照旧按类型归位。摘出来的条目照常出现在「等待收纳」里，看得见也点得开。
    /// </summary>
    private PreparedDesktopEntries DeferFreshEntries(PreparedDesktopEntries prepared)
    {
        var idle = IdleMilliseconds();
        var now = Environment.TickCount64;
        var groups = new Dictionary<DesktopGroupCategory, IReadOnlyList<string>>();
        var anyDeferred = false;
        foreach (var (category, paths) in prepared.Entries)
        {
            List<string>? kept = null;
            foreach (var path in paths)
            {
                if (ShouldDeferAutoCollect(path, now, idle))
                {
                    _pendingAutoCollect.TryAdd(path, now);
                    anyDeferred = true;
                    continue;
                }

                _pendingAutoCollect.Remove(path);
                (kept ??= []).Add(path);
            }

            if (kept is { Count: > 0 })
            {
                groups[category] = kept;
            }
        }

        return anyDeferred ? new PreparedDesktopEntries(groups, prepared.TemporarilyHiddenPaths) : prepared;
    }

    /// <summary>这一条现在该不该先留在「等待收纳」里。</summary>
    private bool ShouldDeferAutoCollect(string path, long now, int idleMs)
    {
        // 人已经离开电脑了：这时候收是最不容易打断人的，回来看到的是干净桌面。
        if (idleMs >= AutoCollectIdleMs)
        {
            return false;
        }

        var since = _pendingAutoCollect.TryGetValue(path, out var firstSeen) ? firstSeen : now;
        if (now - since < AutoCollectMinAgeMs)
        {
            return true;
        }

        // 还在被写（下载中、解压中、Office 存盘中）：接着等。
        try
        {
            var lastWrite = File.Exists(path) ? File.GetLastWriteTime(path) : Directory.GetLastWriteTime(path);
            return DateTime.Now - lastWrite < TimeSpan.FromMilliseconds(AutoCollectQuietWriteMs);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private void EnsurePendingAutoCollectTimer()
    {
        if (_pendingAutoCollectTimer is not null)
        {
            return;
        }

        _pendingAutoCollectTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _pendingAutoCollectTimer.Tick += (_, _) => SweepPendingAutoCollect();
        _pendingAutoCollectTimer.Start();
    }

    /// <summary>每半分钟看一眼待归位队列：够了就收，文件没了就丢掉这条记录。</summary>
    private void SweepPendingAutoCollect()
    {
        if (_pendingAutoCollect.Count == 0 || _isExiting)
        {
            return;
        }

        var idle = IdleMilliseconds();
        var now = Environment.TickCount64;
        var ready = new List<string>();
        var gone = new List<string>();
        foreach (var (path, _) in _pendingAutoCollect)
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                gone.Add(path);
                continue;
            }

            if (!ShouldDeferAutoCollect(path, now, idle))
            {
                ready.Add(path);
            }
        }

        foreach (var path in gone)
        {
            _pendingAutoCollect.Remove(path);
        }

        if (ready.Count > 0)
        {
            _ = ImportNewDesktopEntriesGuarded(ready);
        }
    }

    private async Task ImportNewDesktopEntriesGuarded(IReadOnlyList<string> paths)
    {
        try
        {
            await ImportNewDesktopEntries(paths);
        }
        catch (Exception)
        {
            // 这一轮没收成不算错，下一轮定时器或文件事件还会再来。
        }
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>距离上一次键盘/鼠标输入过了多少毫秒。</summary>
    private static int IdleMilliseconds()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info))
        {
            return 0;
        }

        var elapsed = unchecked((uint)Environment.TickCount64 - info.Time);
        return elapsed > int.MaxValue ? int.MaxValue : (int)elapsed;
    }

    private async Task ExitAsync()
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled)
        {
            return;
        }
        _exitRequested = true;
        _sessionEndingPending = false;
        RunTeardownStep("WidgetCoordinator.ExitAsync", "CancelKeepHiddenForReboot", _cleanDesktop.CancelKeepHiddenForReboot);
        try
        {
            var trayClosed = await CloseTrayOverflowAsync();
            if (trayClosed != "closed")
            {
                StartupLog.Write($"退出时托盘面板状态：{trayClosed}");
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            StartupLog.WriteCrash("WidgetCoordinator.ExitAsync.CloseTrayOverflow", exception);
        }
        if (_sessionEndedHandled)
        {
            return;
        }
        _isExiting = true;
        try
        {
            RunTeardownStep("WidgetCoordinator.ExitAsync", "StopSaveTimer", () =>
            {
                _saveTimer.Stop();
            });
            RunTeardownStep("WidgetCoordinator.ExitAsync", "LegacyRootNotice", CloseLegacyRootNoticeWindow);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "SettingsWindow", () =>
            {
                _settingsWindow?.Close();
                _settingsWindow = null;
            });
            RunTeardownStep("WidgetCoordinator.ExitAsync", "MultiScreenHost", () =>
            {
                var canCaptureSecondaryPlacement = !WindowScreenRecovery.IsLayoutTransitioning()
                    && MonitorIdentityResolver.HasMultipleMonitors();
                DisposeMultiScreenHost(capturePlacement: canCaptureSecondaryPlacement);
            });
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Save", SaveNow);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Launcher", () =>
            {
                if (_launcherPanel is { IsClosingOrClosed: false } panel) panel.Close();
            });
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Peek", _peek.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "DesktopIconsWatcher", _desktopIconsWatcher.Dispose);
            RunTeardownStep(
                "WidgetCoordinator.ExitAsync",
                "TaskbarAutoHideRestore",
                RestoreDesktopIconsTaskbarAutoHide);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "DesktopDoubleClick", StopDesktopDoubleClickWatcher);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Hotkeys", _hotkeys.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "MappingWatcher", _mappingWatcher.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "FolderViewWatcher", _folderViewWatcher.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Dock", _dock.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "TaskbarMinimizeFocusGuard", _taskbarMinimizeFocusGuard.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "CornerReveal", _cornerReveal.Dispose);
            DisposeTaskbar();
            RunTeardownStep("WidgetCoordinator.ExitAsync", "CleanDesktop", _cleanDesktop.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Updater", _updater.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "TopBar", _topBar.Dispose);
            foreach (var window in _windows.ToList())
            {
                RunTeardownStep("WidgetCoordinator.ExitAsync", "WidgetWindow", () =>
                {
                    window.CanClose = true;
                    window.Close();
                });
            }
            _windows.Clear();
            RunTeardownStep("WidgetCoordinator.ExitAsync", "TrayIcon", () => _trayIcon.Visible = false);
        }
        finally
        {
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Shutdown", () => System.Windows.Application.Current?.Shutdown());
        }
    }
}
