using System.Windows;
using System.Windows.Media;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class FileBoxWindow
{
    private bool ExpandsUpward => State.ExpandUpward && !IsEdgeDocked;

    /// <summary>展开态可以单独用一档更实的玻璃浓度，折叠条仍然保持自己那档。</summary>
    protected override double? SurfaceBackgroundOpacityOverride
    {
        get
        {
            var state = State;
            if (state is null || state.IsCollapsed)
            {
                return null;
            }
            return state.ExpandedBackgroundOpacity;
        }
    }

    internal double? ExpandedBackgroundOpacity => State?.ExpandedBackgroundOpacity;

    internal void SetExpandedBackgroundOpacity(double? value)
    {
        if (State is null || State.ExpandedBackgroundOpacity == value)
        {
            return;
        }

        State.ExpandedBackgroundOpacity = value;
        RefreshSurfaceAppearance();
        SyncGroupSharedProperties();
        NotifyStateChanged();
    }

    /// <summary>
    /// 字体/字重改完以后，把当前这份外观推给组里其它盒，并强制重排一次标题。
    /// 只靠 CaptureState 的事后同步，切标签时会被别的标签的旧外观盖回去，
    /// 表现就是「勾了粗体没变化」。
    /// </summary>
    internal void PropagateTitleTypographyToTabs()
    {
        var source = WidgetAppearance;
        foreach (var tab in Tabs)
        {
            if (ReferenceEquals(tab.Appearance, source))
            {
                continue;
            }

            tab.Appearance.TitleFontFamily = source.TitleFontFamily;
            tab.Appearance.TitleFontBold = source.TitleFontBold;
            tab.Appearance.TitleFontItalic = source.TitleFontItalic;
        }

        SetWidgetTitleFontBold(source.TitleFontBold);
    }

    public void SetExpandUpward(bool enabled)
    {
        if (State.ExpandUpward == enabled)
        {
            return;
        }

        if (_foldAnimator.IsAnimating)
        {
            SetCollapsed(State.IsCollapsed);
        }
        State.ExpandUpward = enabled;
        RefreshExpansionLayout();
        SyncGroupSharedProperties();
        NotifyStateChanged();
    }

    private void RefreshExpansionLayout()
    {
        var upward = ExpandsUpward;
        BoxLayout.RowDefinitions[0].Height = upward ? new GridLength(1, GridUnitType.Star) : new GridLength(TitleBarHeight);
        BoxLayout.RowDefinitions[1].Height = upward ? new GridLength(TitleBarHeight) : new GridLength(1, GridUnitType.Star);
        System.Windows.Controls.Grid.SetRow(TitleBarSurface, upward ? 1 : 0);
        System.Windows.Controls.Grid.SetRow(ExpandedBodyHost, upward ? 0 : 1);
        TitleDivider.VerticalAlignment = upward ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        UnclaimedTitleHitStrip.Height = TitleBarHeight;
        UnclaimedTitleHitStrip.VerticalAlignment = upward ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        RefreshCollapseButton();
        RefreshSurfaceAppearance();
    }

    private void RefreshCollapseButton()
    {
        CollapseButton.Content = State.IsCollapsed == ExpandsUpward ? "\uE70E" : "\uE70D";
        CollapseButton.ToolTip = State.IsCollapsed ? "展开文件收纳盒" : "折叠成标题条";
    }

    private void CaptureCollapsedExpansionPlacement()
    {
        if (ExpandsUpward && _foldAnimator.IsAnimating)
        {
            State.Placement.Top += Math.Max(0d, State.Placement.Height - TitleBarHeight);
            if (CurrentExpansionBounds() is { } bounds)
            {
                WindowScreenRecovery.RememberLayout(this, State.Placement,
                    FileBoxExpansionRules.ResolveUpwardCollapsedBounds(bounds, VisualTreeHelper.GetDpi(this).DpiScaleY, TitleBarHeight));
            }
        }
    }

    private UIElement[] FoldBodyElements() =>
        [ExpandedBodyHost, TitleDivider];

    /// <summary>
    /// Folds the box up to its title bar, or unfolds it to the height it had. A folded box
    /// keeps its width and can still be dragged; only its height is fixed.
    /// </summary>
    internal void SetCollapsed(bool collapsed, bool animate = false)
    {
        var wasCollapsed = State.IsCollapsed;
        var wasAnimating = _foldAnimator.IsAnimating;
        var upward = ExpandsUpward;
        var startingBounds = CurrentExpansionBounds();
        var startingTop = Top;
        var startingHeight = Height;
        if (collapsed && !State.IsCollapsed)
        {
            if (!_expandedHeightTemporarilyClamped || State.ExpandedHeight <= 0)
            {
                State.ExpandedHeight = Height;
            }
            _expandedHeightTemporarilyClamped = false;
        }
        if (collapsed)
        {
            _pinnedOpenForSession = false;
            if (HasActiveFilter)
            {
                ResetFilter();
                ReloadItems();
            }
        }
        else
        {
            _suppressHoverExpandUntilLeave = false;
            TouchOverlapRecency();
        }
        State.IsCollapsed = collapsed;
        RefreshExpansionLayout();
        AddButton.Visibility = collapsed || IsUnclaimedDesktop ? Visibility.Collapsed : Visibility.Visible;
        SortButton.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        FilterButton.Visibility = collapsed || IsUnclaimedDesktop ? Visibility.Collapsed : Visibility.Visible;
        if (collapsed || IsUnclaimedDesktop)
        {
            FilterChip.Visibility = Visibility.Collapsed;
        }
        CollapsedSummaryText.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        RefreshPinOpenButton();
        RefreshCollapsedSummary();
        SyncGroupSharedProperties();

        var bodyElements = FoldBodyElements();
        if (collapsed)
        {
            TabStripHost.Visibility = Visibility.Collapsed;
            FileBoxMotionOverlay.Children.Clear();
            void CommitCollapsedLayout()
            {
                foreach (var element in bodyElements)
                {
                    element.Visibility = Visibility.Collapsed;
                }
                MinHeight = TitleBarHeight;
                MaxHeight = TitleBarHeight;
                Height = TitleBarHeight;
                if (upward && (!wasCollapsed || wasAnimating))
                {
                    if (startingBounds is { } bounds)
                    {
                        UpdateEdgeDockPosition(FileBoxExpansionRules.ResolveUpwardCollapsedBounds(
                            bounds, VisualTreeHelper.GetDpi(this).DpiScaleY, TitleBarHeight));
                    }
                    else
                    {
                        Top = startingTop + Math.Max(0d, startingHeight - TitleBarHeight);
                    }
                }
                NotifyOverlapLayoutChanged();
            }

            if (animate && IsLoaded && CardMotionAnimator.IsAnimationEnabled)
            {
                _foldAnimator.BeginCollapse(TitleBarHeight, bodyElements, CommitCollapsedLayout, upward);
            }
            else
            {
                _foldAnimator.Snap();
                CommitCollapsedLayout();
            }
        }
        else
        {
            foreach (var element in bodyElements)
            {
                element.Visibility = Visibility.Visible;
            }
            MaxHeight = double.PositiveInfinity;
            MinHeight = DefaultMinHeight;
            var desiredHeight = Math.Max(DefaultMinHeight, State.ExpandedHeight > 0 ? State.ExpandedHeight : 306d);
            var upwardBounds = upward && startingBounds is { } bounds && ExpansionWorkArea(bounds) is { } work
                ? FileBoxExpansionRules.ResolveUpwardExpandedBounds(
                    bounds, work, desiredHeight, VisualTreeHelper.GetDpi(this).DpiScaleY)
                : (PixelRect?)null;
            var clampedHeight = upwardBounds is { } target
                ? target.Height / VisualTreeHelper.GetDpi(this).DpiScaleY
                : upward ? desiredHeight : ClampExpandedHeightToWorkArea(desiredHeight);
            _expandedHeightTemporarilyClamped = clampedHeight < desiredHeight - 0.5d;
            Height = clampedHeight;
            if (upwardBounds is { } expandedBounds)
            {
                UpdateEdgeDockPosition(expandedBounds);
            }
            else if (upward)
            {
                Top = startingTop + startingHeight - clampedHeight;
            }
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Loaded, EnsureFullyOnScreen);

            if (animate && IsLoaded && CardMotionAnimator.IsAnimationEnabled)
            {
                _foldAnimator.BeginExpand(TitleBarHeight, Height, bodyElements, upward);
            }
            else
            {
                _foldAnimator.Snap();
            }

            // 开机早期没取到图标的磁贴，展开时再补取一次，不必等重启。
            var withoutIcon = _items.Where(tile => tile.Icon is null && !tile.IsMissing).ToArray();
            if (withoutIcon.Length > 0)
            {
                _ = ProbeTilesAsync(withoutIcon, loadMissingIcons: true);
            }
        }
        RefreshTabStripLayout();
        RefreshAutoCollapseTimer();
        RefreshHoverExpandTimer();
        RefreshHoverRevealState();
        RefreshUnclaimedHighlights();
        NotifyOverlapLayoutChanged();
    }

    internal PixelRect? CurrentExpansionBounds() =>
        IsLoaded && WindowHandle is var handle && handle != 0 && DockNativeMethods.GetWindowRect(handle, out var native)
            ? new PixelRect(native.Left, native.Top, native.Right, native.Bottom)
            : null;

    private static PixelRect? ExpansionWorkArea(PixelRect bounds)
    {
        var monitors = BingLan.App.Dock.MonitorCatalog.GetAll();
        var centerX = (bounds.Left + bounds.Right) / 2;
        var centerY = (bounds.Top + bounds.Bottom) / 2;
        var monitor = monitors.FirstOrDefault(candidate =>
                centerX >= candidate.Bounds.Left && centerX < candidate.Bounds.Right
                && centerY >= candidate.Bounds.Top && centerY < candidate.Bounds.Bottom)
            ?? monitors.FirstOrDefault(candidate => candidate.IsPrimary)
            ?? monitors.FirstOrDefault();
        return monitor is not null && monitor.WorkingArea.HasArea
            ? TaskbarEdgeGuard.AvoidNativeTaskbar(monitor.WorkingArea, monitor.Bounds)
            : null;
    }

    private double ClampExpandedHeightToWorkArea(double desiredHeight)
    {
        if (CurrentExpansionBounds() is not { } bounds || ExpansionWorkArea(bounds) is not { } work)
        {
            return desiredHeight;
        }

        var scaleY = VisualTreeHelper.GetDpi(this).DpiScaleY;
        if (scaleY <= 0d)
        {
            return desiredHeight;
        }

        var availableDip = (work.Bottom - bounds.Top) / scaleY;
        if (availableDip >= DefaultMinHeight && desiredHeight > availableDip)
        {
            return Math.Max(DefaultMinHeight, Math.Floor(availableDip));
        }

        return desiredHeight;
    }
}
