using System.Diagnostics;
using System.Windows.Threading;
using BingLan.App.Services;
using BingLan.Core.TopBar;
using BingLan.Core.Models;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private bool HasEnabledTopBarTarget() =>
        _state.TopBar.IsEnabled || _topBar.HasConfiguredTargets();

    /// <summary>顶栏自己的"图标显示时收起"开关（含是否真有顶栏目标）。</summary>
    private bool TopBarHidesForDesktopIcons =>
        HasEnabledTopBarTarget() && _state.TopBar.HideWhenDesktopIconsVisible;

    /// <summary>Dock 独立的"图标显示时收起"开关，默认开启。</summary>
    private bool DockHidesForDesktopIcons =>
        _state.Dock.IsEnabled && _state.Dock.HideWhenDesktopIconsVisible;

    private bool _hideTopBarForDesktopIcons;

    private (bool SuppressTopBar, bool PauseFullHide) DesktopIconsBarPlan =>
        TopBarVisibilityRules.ResolveDesktopIconsBars(
            _hideTopBarForDesktopIcons, _state.Taskbar.FullHide, HasPendingTaskbarFullHideRestore());

    private void SyncTopBarDesktopIconsWatcher()
    {
        if (!_isExiting
            && !_exitRequested
            && (TopBarHidesForDesktopIcons || DockHidesForDesktopIcons))
        {
            _desktopIconsWatcher.Start();
        }
        else
        {
            _desktopIconsWatcher.Stop();
        }
    }

    private void ClearTopBarDesktopIconsSuppression()
    {
        _desktopIconsSyncVersion++;
        _desktopIconsConsecutiveUnknowns = 0;
        SetDesktopIconsHideRequest(false);
        SyncDockDesktopIconsSuppression();
    }

    private void SetDesktopIconsHideRequest(bool requested)
    {
        if (_hideTopBarForDesktopIcons == requested) return;
        _hideTopBarForDesktopIcons = requested;
        SyncDockDesktopIconsSuppression();
        if (DesktopIconsBarPlan.PauseFullHide)
        {
            // Restore through the same gate as a mode change. Keep the top bar until recovery succeeds.
            _fullHideAvailable = false;
            _fullHideRequest++;
            _ = ApplyTaskbarModeAsync();
            return;
        }

        ReconcileDesktopIconsSuppression();
        // A quick toggle can cancel a pending restore before the top bar ever closed.
        SyncTaskbarWithTopBar();
    }

    /// <summary>图标显示时把 Dock 整体收掉（连贴边把手一起），回到清爽桌面立刻恢复。</summary>
    private void SyncDockDesktopIconsSuppression() =>
        _dock.SetDesktopIconsSuppressed(DockHidesForDesktopIcons && _hideTopBarForDesktopIcons);

    private void ReconcileDesktopIconsSuppression()
    {
        SyncDockDesktopIconsSuppression();
        var wasSuppressed = _topBar.IsSuppressed;
        _topBar.SetSuppressed(TopBarSuppressionReason.DesktopIconsVisible, DesktopIconsBarPlan.SuppressTopBar);
        if (_topBar.IsSuppressed != wasSuppressed)
        {
            _dock.Apply();
            RefreshInformationCardVisibility();
            UpdateSamplingMode();
        }
    }

    private async Task SyncTopBarDesktopIconsSuppressionAsync()
    {
        if (_isExiting || _exitRequested)
        {
            return;
        }

        SyncTopBarDesktopIconsWatcher();

        if (!TopBarHidesForDesktopIcons && !DockHidesForDesktopIcons)
        {
            ClearTopBarDesktopIconsSuppression();
            return;
        }

        var version = ++_desktopIconsSyncVersion;
        DesktopIconsVisibility observed;
        try
        {
            observed = await _cleanDesktop.ReadIconsVisibilityNowAsync();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"读取桌面图标可见状态失败：{exception.Message}");
            observed = DesktopIconsVisibility.Unknown;
        }

        if (_isExiting || _exitRequested || version != _desktopIconsSyncVersion)
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher?.HasShutdownStarted == true)
        {
            return;
        }
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            await dispatcher.InvokeAsync(() => ApplyDesktopIconsSuppressionResult(version, observed));
        }
        else
        {
            ApplyDesktopIconsSuppressionResult(version, observed);
        }
    }

    private void ApplyDesktopIconsSuppressionResult(int version, DesktopIconsVisibility observed)
    {
        if (_isExiting || _exitRequested || version != _desktopIconsSyncVersion)
        {
            return;
        }

        _desktopIconsConsecutiveUnknowns = TopBarVisibilityRules.NextConsecutiveUnknownCount(
            observed,
            _desktopIconsConsecutiveUnknowns);
        var requested = TopBarVisibilityRules.ShouldHideForDesktopIcons(
            hideWhenDesktopIconsVisible: TopBarHidesForDesktopIcons || DockHidesForDesktopIcons,
            observedVisibility: observed,
            previouslyRequested: _hideTopBarForDesktopIcons,
            consecutiveUnknownCount: _desktopIconsConsecutiveUnknowns);

        SetDesktopIconsHideRequest(requested);

        if (observed == DesktopIconsVisibility.Unknown && requested)
        {
            _ = RetryUnknownDesktopIconsVisibilityAsync(version);
        }
    }

    private async Task RetryUnknownDesktopIconsVisibilityAsync(int version)
    {
        await Task.Delay(500);
        if (_isExiting || _exitRequested || version != _desktopIconsSyncVersion)
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.HasShutdownStarted && !dispatcher.CheckAccess())
        {
            await dispatcher.InvokeAsync(() =>
            {
                if (!_isExiting && !_exitRequested && version == _desktopIconsSyncVersion)
                {
                    _ = SyncTopBarDesktopIconsSuppressionAsync();
                }
            });
        }
        else
        {
            await SyncTopBarDesktopIconsSuppressionAsync();
        }
    }

    private async Task ToggleTemporaryNativeDesktopAsync(bool cancelInGameMode = false)
    {
        if (_isExiting || _exitRequested || !_state.CleanDesktopEnabled || (cancelInGameMode && IsManualGameMode))
        {
            return;
        }
        await _cleanDesktopGate.WaitAsync();
        try
        {
            if (!_state.CleanDesktopEnabled || _isExiting || (cancelInGameMode && IsManualGameMode))
            {
                return;
            }
            if (!_temporaryNativeDesktopActive)
            {
                if (_peek.IsActive)
                {
                    _peek.End(restoreForeground: false);
                }
                // Only undo what this toggle did: widgets the user hid from the tray stay hidden.
                var hidWidgets = !_desktopHidden;
                _temporaryNativeDesktopActive = true;
                var shellStarted = Stopwatch.GetTimestamp();
                if (!await _cleanDesktop.DisableAsync())
                {
                    _temporaryNativeDesktopActive = false;
                    return;
                }
                // 图标这时已经画出来了，再让组件让开：视觉上是「图标先到、组件后走」，
                // 不会出现桌面先空一下、图标过一会儿才补上的闪动。
                if (hidWidgets)
                {
                    ToggleDesktop();
                }
                _widgetsHiddenByNativeToggle = hidWidgets;
                _nativeToggleVersion = _desktopToggleVersion;
                // 自研：临时看图标时任务栏要常显。先让适配器退出智能隐藏（它退出后才不会再
                // 把自动隐藏纠正回来），再真正把系统自动隐藏关掉。这两步必须按顺序来，但不必
                // 挡在用户看到图标之前——图标这时已经出来了，任务栏档位换到后台继续做。
                _ = ApplyTaskbarForIconsAsync(
                    true,
                    Stopwatch.GetElapsedTime(shellStarted).TotalMilliseconds,
                    "双击桌面看图标");
            }
            else
            {
                if ((await _cleanDesktop.EnableAsync()).Length > 0)
                {
                    // Icons are still visible, so the temporary native state is still true.
                    return;
                }
                _temporaryNativeDesktopActive = false;
                RestoreWidgetsHiddenByNativeToggle();
                // 自研：先把自动隐藏还回去，再回到智能隐藏。
                ApplyTaskbarAutoHideForIcons(false);
                await ApplyTaskbarModeAsync();
                StartupLog.Write("图标收回：任务栏回到智能隐藏");
            }
        }
        finally
        {
            _cleanDesktopGate.Release();
            _ = SyncTopBarDesktopIconsSuppressionAsync();
        }
    }

    /// <summary>
    /// 图标显隐之后的「任务栏配合」：先让适配器退出智能隐藏（退出后才不会再纠正自动隐藏），
    /// 再把系统自动隐藏关掉。两步有严格先后，但不影响用户看到图标，所以放到后台跑。
    /// </summary>
    private async Task ApplyTaskbarForIconsAsync(bool iconsVisible, double iconsMs, string tag)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            if (iconsVisible)
            {
                // 图标和组件先落定，再动任务栏。否则任务栏会抢在图标前面冒出来，
                // 看上去像「任务栏先到、图标迟到」。
                await Task.Delay(120);
                if (!_temporaryNativeDesktopActive)
                {
                    return;
                }
            }
            await ApplyTaskbarModeAsync();
            // 这期间用户可能又双击把图标收回去了，那就别再往「常显」改。
            if (iconsVisible && !_temporaryNativeDesktopActive)
            {
                return;
            }
            ApplyTaskbarAutoHideForIcons(iconsVisible);
            StartupLog.Write(
                $"{tag}：图标 {iconsMs:F0}ms，任务栏(后台) {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}ms");
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"{tag}：任务栏切换失败：{exception.Message}");
        }
    }

    // Shows the widgets only if this toggle hid them and the user has not toggled them since.
    private void RestoreWidgetsHiddenByNativeToggle()
    {
        if (_widgetsHiddenByNativeToggle && _desktopHidden && _desktopToggleVersion == _nativeToggleVersion)
        {
            ToggleDesktop();
        }
        _widgetsHiddenByNativeToggle = false;
        // Dock 不在 _windows 里，组件回来了它得自己再走一遍显示流程。
        if (!_desktopHidden)
        {
            _dock.SetDesktopWidgetsHidden(false);
            _dock.Apply();
        }
        SyncUnclaimedDesktopWindow();
    }

    private bool IsCleanDesktopAvailable() => _cleanDesktopRecovered && !_cleanDesktopRestoreFailed;

    private string SyncDesktopDoubleClickWatcher()
    {
        // Raw mouse input wakes this process on every mouse move; a full-screen game (where the
        // desktop cannot be double-clicked anyway) stops it like the manual game mode does.
        var shouldRun = !_isExiting
            && !_exitRequested
            && !IsManualGameMode
            && !_fullScreenWatcher.IsGameLikeFullScreenInFront
            && _state.DoubleClickDesktopToToggleIcons == true
            && IsCleanDesktopAvailable();
        if (!shouldRun)
        {
            StopDesktopDoubleClickWatcher();
            return string.Empty;
        }

        if (_doubleClickWatcher is { IsRegistered: true })
        {
            return string.Empty;
        }

        StopDesktopDoubleClickWatcher();
        var watcher = new DesktopDoubleClickWatcher(Dispatcher.CurrentDispatcher);
        watcher.DoubleClickDetected += OnDesktopDoubleClickDetected;
        if (!watcher.Start())
        {
            watcher.DoubleClickDetected -= OnDesktopDoubleClickDetected;
            watcher.Dispose();
            return "无法启用桌面空白处双击监听，请稍后再试";
        }

        _doubleClickWatcher = watcher;
        return string.Empty;
    }

    private void StopDesktopDoubleClickWatcher()
    {
        if (_doubleClickWatcher is null)
        {
            return;
        }

        _doubleClickWatcher.DoubleClickDetected -= OnDesktopDoubleClickDetected;
        _doubleClickWatcher.Dispose();
        _doubleClickWatcher = null;
    }

    private string SetDoubleClickDesktopToToggleIcons(bool enabled)
    {
        if (!enabled)
        {
            _state.DoubleClickDesktopToToggleIcons = false;
            StopDesktopDoubleClickWatcher();
            ScheduleSave();
            return string.Empty;
        }

        if (!IsCleanDesktopAvailable())
        {
            return "隐藏桌面图标当前不可用，请先完成上方恢复";
        }

        _state.DoubleClickDesktopToToggleIcons = true;
        var problem = SyncDesktopDoubleClickWatcher();
        if (problem.Length > 0)
        {
            _state.DoubleClickDesktopToToggleIcons = false;
            ScheduleSave();
            return problem;
        }

        ScheduleSave();
        return string.Empty;
    }

    private async void OnDesktopDoubleClickDetected(DesktopDoubleClickEvidence evidence)
    {
        if (_isExiting
            || _exitRequested
            || IsManualGameMode
            || _isHandlingDesktopDoubleClick
            || _state.DoubleClickDesktopToToggleIcons != true
            || !IsCleanDesktopAvailable()
            || _cleanDesktopGate.CurrentCount == 0)
        {
            return;
        }

        _isHandlingDesktopDoubleClick = true;
        var trace = Stopwatch.StartNew();
        try
        {
            if (!await _desktopBlankHitTester.IsDesktopBlankAtAsync(evidence.X, evidence.Y))
            {
                return;
            }
            var blankMs = trace.ElapsedMilliseconds;
            if (_isExiting
                || _exitRequested
                || IsManualGameMode
                || _state.DoubleClickDesktopToToggleIcons != true
                || !IsCleanDesktopAvailable())
            {
                return;
            }

            if (_state.CleanDesktopEnabled)
            {
                // Showing the native desktop also tucks the widgets away so they do not cover the icons.
                await ToggleTemporaryNativeDesktopAsync(cancelInGameMode: true);
                StartupLog.Write($"双击看图标：空点判定 {blankMs}ms，切换 {trace.ElapsedMilliseconds - blankMs}ms");
                return;
            }

            var status = await SetCleanDesktopAsync(true, cancelInGameMode: true);
            if (status.Length > 0)
            {
                _settingsWindow?.RefreshCleanDesktopSettings(status);
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"双击桌面空白处切换桌面图标失败：{exception.Message}");
        }
        finally
        {
            _isHandlingDesktopDoubleClick = false;
        }
    }

    private string CleanDesktopNotice() =>
        _cleanDesktopRestoreFailed
            ? "上次隐藏的桌面图标未能自动恢复。可点“重新恢复”再试。"
            : !_cleanDesktopRecovered
                ? "无法确认隐藏桌面图标前的原状态。可点“重新恢复”显示桌面图标，再开启“隐藏 Windows 桌面图标”。"
                : string.Empty;

    /// <summary>
    /// Whether the desktop icons are hidden while clean desktop is off — the orphaned
    /// leftover of a lost checkpoint, which the settings page offers to restore.
    /// </summary>
    private async Task<bool> CleanDesktopIconsOrphanedAsync() =>
        !_cleanDesktop.IsActive && await _cleanDesktop.AreIconsHiddenNowAsync();

    /// <summary>
    /// Shows the desktop icons again from the settings page: a leftover checkpoint is
    /// honoured first and the icons are shown even without one, so a stuck hidden
    /// desktop is fixed from inside the app instead of the desktop context menu.
    /// </summary>
    private async Task<string> RestoreCleanDesktopIconsAsync()
    {
        await _cleanDesktopGate.WaitAsync();
        try
        {
            if (_isExiting)
            {
                return string.Empty;
            }

            var restored = await _cleanDesktop.RestoreIconsFromSettingsAsync();
            _cleanDesktopRestoreFailed = !restored;
            // The icons are verified visible again, so the state before the mode is
            // known once more; the restore clears an unreadable record's marker.
            _cleanDesktopRecovered = restored
                && CleanDesktopAdapter.IsOriginalStateKnown(CleanDesktopCheckpointPath(_store.DataDirectory));
            _ = SyncDesktopDoubleClickWatcher();
            return restored ? "桌面图标已恢复" : "仍未能恢复，可稍后再试";
        }
        finally
        {
            _cleanDesktopGate.Release();
            _ = SyncTopBarDesktopIconsSuppressionAsync();
        }
    }

    /// <summary>
    /// Turns clean desktop on or off and returns a status line. Before hiding the icons,
    /// the row of place icons (this PC, the Recycle Bin, Downloads and others) is shown so
    /// they stay reachable.
    /// </summary>
    private Task<string> SetCleanDesktopAsync(bool enabled) =>
        SetCleanDesktopAsync(enabled, cancelInGameMode: false);

    private async Task<string> SetCleanDesktopAsync(bool enabled, bool cancelInGameMode)
    {
        // Requests run in order, so a later turn-off always wins over an earlier turn-on.
        await _cleanDesktopGate.WaitAsync();
        try
        {
            if (_isExiting || (cancelInGameMode && IsManualGameMode))
            {
                return string.Empty;
            }

            if (!enabled)
            {
                _temporaryNativeDesktopActive = false;
                RestoreWidgetsHiddenByNativeToggle();
                SetCleanDesktopPreference(false);
                SyncGlobalHotkeys();
                ScheduleSave();
                var iconsRestored = await _cleanDesktop.DisableAsync();
                if (iconsRestored)
                {
                    // 自研：清爽桌面关掉，图标回来了，先让适配器退出智能隐藏再放开自动隐藏。
                    await ApplyTaskbarModeAsync();
                    ApplyTaskbarAutoHideForIcons(true);
                }
                return iconsRestored
                    ? "桌面图标已恢复"
                    : "桌面图标未能恢复，可点“重新恢复”再试";
            }

            // This PC, the Recycle Bin and the other places stay one click away in the row
            // of place icons while the desktop icons are hidden.
            var places = _state.DesktopExperience.GetComponent(DesktopComponentKind.QuickLaunch);
            if (!places.IsVisible)
            {
                places.IsVisible = true;
                ApplyQuickPlaces();
                _settingsWindow?.RefreshDesktopExperience();
            }

            var problem = await _cleanDesktop.EnableAsync();
            _temporaryNativeDesktopActive = false;
            RestoreWidgetsHiddenByNativeToggle();
            SetCleanDesktopPreference(problem.Length == 0);
            SyncGlobalHotkeys();
            // A successful turn-on either recorded visible icons or found them hidden with
            // a known history, so the original state is known again from here on.
            _cleanDesktopRecovered |= problem.Length == 0;
            if (problem.Length == 0)
            {
                // 自研：图标藏起来了，任务栏一并收掉（与「完全隐藏」同一套接管）。
                ApplyTaskbarAutoHideForIcons(false);
                await ApplyTaskbarModeAsync();
            }
            _ = SyncDesktopDoubleClickWatcher();
            ScheduleSave();
            return problem.Length == 0
                ? "桌面图标已隐藏，可从快捷入口打开此电脑、回收站、下载和桌面"
                : problem;
        }
        finally
        {
            _cleanDesktopGate.Release();
            _ = SyncTopBarDesktopIconsSuppressionAsync();
        }
    }
}
