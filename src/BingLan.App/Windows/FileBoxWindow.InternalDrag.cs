using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

/// <summary>
/// 盒子内部拖拽按「手机桌面整理图标」的观感来做：被拖的图标自己跟着鼠标走（放大 + 投影），
/// 其余图标按落点让位滑动，松手后图标滑进格子。只有拖出盒子（去别的盒子、资源管理器、Dock）
/// 才交回系统拖放，那一段仍然用 Windows 自己的拖影。
/// </summary>
public sealed partial class FileBoxWindow
{
    private const double PointerDragScale = 1.08;
    private const double PointerDragReturnMs = 200;
    private const double PointerDragOutMargin = 6;

    /// <summary>落点判定在格子中线两侧留的死区，避免指针贴着中线时来回翻。</summary>
    private const double PointerDragHysteresis = 7;

    private sealed class PointerDragState
    {
        public required List<FileTile> Tiles { get; init; }

        public required InternalBoxDragPayload Payload { get; init; }

        public required FrameworkElement Container { get; init; }

        /// <summary>拖起那一刻这一格在 FileList 里的位置（不含跟手位移）。</summary>
        public required Point LayoutOrigin { get; init; }

        /// <summary>按下点相对图标左上角的偏移，跟手时保持不变。</summary>
        public required Point GrabOffset { get; init; }

        /// <summary>
        /// 拖起瞬间各格子的矩形。命中判定只用这份快照：邻居让位动画会改 VisualTransform，
        /// 拿实时变换去判定会「动画改命中、命中又触发动画」自己抖起来。
        /// </summary>
        public required List<(Guid Id, Rect Bounds)> SlotRects { get; init; }

        public Guid? TargetId { get; set; }

        public bool TargetAfter { get; set; }

        public FileTile? Folder { get; set; }
    }

    private PointerDragState? _pointerDrag;

    private Border? _dragSurface;

    private bool TryBeginPointerDrag(Button source, FileTile tile, List<FileTile> tiles)
    {
        if (_pointerDrag is not null || State.IsCollapsed)
        {
            return false;
        }

        if (TileContainer(tile) is not { } container || TileOriginInList(container) is not { } slot)
        {
            return false;
        }

        var scale = TileScaleOf(container);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = PointerDragScale;
        scale.ScaleY = PointerDragScale;

        // 拖动期间把磁贴整体缓存成一张位图：跟手时只是搬位图，文字/图标不会因为
        // 每帧落在小数像素上而重新抗锯齿（那看着就是「抖」）。


        // 按住状态下模板会把底衬换成「按下」色（偏白的整块卡片），拖起来很难看，
        // 拖动期间钉成悬停色，松手再交还给模板。
        // 按住状态下模板会把底衬换成「按下」色（整块偏白卡片），拖起来难看；
        // 拖起来只要图标本身浮着，底衬和描边都透明掉，松手再交还模板。
        _dragSurface = source.Template.FindName("TileSurface", source) as Border;

        if (_dragSurface is not null)
        {
            _dragSurface.Background = new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF));
            _dragSurface.BorderBrush = Brushes.Transparent;
        }
        // 整体缓存成一张位图：跟手时只是搬位图，图标和文字不会因为每帧落在小数像素上
        // 重新抗锯齿——那种每秒上百次的重新栅格化看着就是「抖」。
        container.CacheMode = new BitmapCache();
        Panel.SetZIndex(container, 2000);

        var movingIds = tiles.Select(item => item.Mapping.Id).ToHashSet();
        var slotRects = new List<(Guid Id, Rect Bounds)>();
        foreach (var item in _items)
        {
            if (movingIds.Contains(item.Mapping.Id)
                || TileContainer(item) is not { } other
                || other.ActualWidth <= 0
                || other.ActualHeight <= 0)
            {
                continue;
            }

            var origin = TileOriginInList(other);
            if (origin is { } bounds)
            {
                slotRects.Add((item.Mapping.Id, new Rect(bounds, new Size(other.ActualWidth, other.ActualHeight))));
            }
        }

        _pointerDrag = new PointerDragState
        {
            Tiles = tiles,
            Payload = new InternalBoxDragPayload(State.Id, tiles.Select(item => item.Mapping.Id).ToArray()),
            Container = container,
            LayoutOrigin = slot,
            GrabOffset = ToPoint(Mouse.GetPosition(FileList) - slot),
            SlotRects = slotRects,
        };

        _singleClickFileTiles.Remove(source);
        FileReorderIndicator.Visibility = Visibility.Collapsed;
        _isTileOrFileDragActive = true;
        RefreshAutoCollapseTimer();
        NotifyOverlapLayoutChanged();
        DragOutStarted?.Invoke();

        CompositionTarget.Rendering += OnPointerFollowTick;
        PreviewMouseMove += OnPointerDragMove;
        PreviewMouseLeftButtonUp += OnPointerDragUp;
        LostMouseCapture += OnPointerDragLostCapture;
        Mouse.Capture(this, CaptureMode.SubTree);
        return true;
    }

    private void OnPointerDragMove(object sender, MouseEventArgs e)
    {
        if (_pointerDrag is not { } drag)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishPointerDrag(commit: false);
            return;
        }

        var screenPoint = e.GetPosition(this);
        if (screenPoint.X < -PointerDragOutMargin
            || screenPoint.Y < -PointerDragOutMargin
            || screenPoint.X > ActualWidth + PointerDragOutMargin
            || screenPoint.Y > ActualHeight + PointerDragOutMargin)
        {
            // 拖出盒子：交给系统拖放，跨盒子/拖到资源管理器都走老路。
            HandOffToSystemDrag();
            e.Handled = true;
            return;
        }

        var pointer = e.GetPosition(FileList);
        FollowPointer(drag, pointer);

        var under = TileAtPoint(screenPoint);
        var folder = ResolveDropFolder(under);
        if (folder is not null
            && !drag.Tiles.Any(item => ReferenceEquals(item, folder))
            && !IsInFolderReorderBandAt(screenPoint, folder))
        {
            drag.Folder = folder;
            drag.TargetId = null;
            HighlightFolderTile(folder);
            ShowFolderDropHint(folder, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
            FileReorderIndicator.Visibility = Visibility.Collapsed;
            ClearReorderPreview();
            e.Handled = true;
            return;
        }

        drag.Folder = null;
        ClearFolderDropHint();
        FileReorderIndicator.Visibility = Visibility.Collapsed;
        var target = ReorderTargetAt(pointer, drag);
        drag.TargetId = target?.Id;
        drag.TargetAfter = target?.After ?? false;
        UpdateReorderPreview(drag.Payload, drag.TargetId, drag.TargetAfter);
        e.Handled = true;
    }

    /// <summary>让被拖的那格跟着鼠标走；面板布局没变，所以位移就是「指针 - 抓取点 - 原格子位置」。</summary>
    private static Point ToPoint(Vector vector) => new(vector.X, vector.Y);

    private static void FollowPointer(PointerDragState drag, Point pointer)
    {
        var translate = TileTranslateOf(drag.Container);
        translate.BeginAnimation(TranslateTransform.XProperty, null);
        translate.BeginAnimation(TranslateTransform.YProperty, null);
        translate.X = pointer.X - drag.GrabOffset.X - drag.LayoutOrigin.X;
        translate.Y = pointer.Y - drag.GrabOffset.Y - drag.LayoutOrigin.Y;
    }

    private void OnPointerDragUp(object sender, MouseButtonEventArgs e)
    {
        if (_pointerDrag is null)
        {
            return;
        }

        FinishPointerDrag(commit: true);
        e.Handled = true;
    }

    private void OnPointerDragLostCapture(object sender, MouseEventArgs e)
    {
        // 被点中的按钮把捕获交给我们时，它的 LostMouseCapture 会冒泡到窗口这里，
        // 那不是我们丢了捕获，只有捕获真的不在本窗口了才算中断。
        if (Mouse.Captured != this && _pointerDrag is not null)
        {
            FinishPointerDrag(commit: false);
        }
    }

    /// <summary>松手：落到文件夹就搬进去，落在某个图标前后就换位，都不是则滑回原格。</summary>
    private void FinishPointerDrag(bool commit)
    {
        if (_pointerDrag is not { } drag)
        {
            return;
        }


        _pointerDrag = null;
        DetachPointerDragHandlers();
        if (Mouse.Captured == this)
        {
            ReleaseMouseCapture();
        }

        ClearFolderDropHint();
        FileReorderIndicator.Visibility = Visibility.Collapsed;
        ResetDraggedAppearance(drag.Container);
        Panel.SetZIndex(drag.Container, 0);

        var translate = TileTranslateOf(drag.Container);
        var dx = translate.X;
        var dy = translate.Y;

        if (commit && drag.Folder is { } folder)
        {
            var paths = drag.Tiles
                .Where(item => !item.IsShellEntry && !item.IsMissing)
                .Select(item => item.Path)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var copyInto = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            ResetTileOffsetsImmediately();
            if (paths.Count > 0)
            {
                DropPathsIntoFolder(folder, paths, copyInto, drag.Payload);
            }
        }
        else if (commit && drag.TargetId is { } targetId)
        {
            // 邻居让位动画停在当前位置，换位后由落位动画从这里接着滑，不用先归位。
            ReorderMappings(drag.Payload.MappingIds, targetId, drag.TargetAfter);
        }
        else
        {
            ResetTileOffsetsImmediately();
            if (Math.Abs(dx) > 0.5 || Math.Abs(dy) > 0.5)
            {
                StartTileOffset(drag.Container, dx, dy, PointerDragReturnMs);
            }
        }

        _isTileOrFileDragActive = false;
        RefreshAutoCollapseTimer();
        RefreshHoverRevealState();
        NotifyOverlapLayoutChanged();
        DragOutEnded?.Invoke();
    }

    private void HandOffToSystemDrag()
    {
        if (_pointerDrag is not { } drag)
        {
            return;
        }

        _pointerDrag = null;
        DetachPointerDragHandlers();
        ClearFolderDropHint();
        FileReorderIndicator.Visibility = Visibility.Collapsed;
        ResetDraggedAppearance(drag.Container);

        var translate = TileTranslateOf(drag.Container);
        translate.BeginAnimation(TranslateTransform.XProperty, null);
        translate.BeginAnimation(TranslateTransform.YProperty, null);
        translate.X = 0;
        translate.Y = 0;
        Panel.SetZIndex(drag.Container, 0);

        if (Mouse.Captured == this)
        {
            ReleaseMouseCapture();
        }

        ResetTileOffsetsImmediately();
        _isTileOrFileDragActive = false;
        RunSystemDrag(drag.Container, drag.Tiles);
    }


    /// <summary>
    /// 每帧按当前鼠标位置校正一次跟手位移。鼠标移动事件是会被合并的，光靠在事件里更新
    /// 偶尔会「一步跳两格」，按帧取位置才跟得稳。
    /// </summary>
    private void OnPointerFollowTick(object? sender, EventArgs e)
    {
        if (_pointerDrag is not { } drag || !IsVisible)
        {
            return;
        }

        FollowPointer(drag, Mouse.GetPosition(FileList));
    }

    private void DetachPointerDragHandlers()
    {
        CompositionTarget.Rendering -= OnPointerFollowTick;
        PreviewMouseMove -= OnPointerDragMove;
        PreviewMouseLeftButtonUp -= OnPointerDragUp;
        LostMouseCapture -= OnPointerDragLostCapture;
    }

    private void ResetDraggedAppearance(FrameworkElement container)
    {
        container.CacheMode = null;
        if (_dragSurface is not null)
        {
            _dragSurface.ClearValue(Border.BackgroundProperty);
            _dragSurface.ClearValue(Border.BorderBrushProperty);
        }

        _dragSurface = null;
        var scale = TileScaleOf(container);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = 1;
        scale.ScaleY = 1;
        container.Effect = null;
    }

    /// <summary>
    /// 按指针位置找插入点。用拖起瞬间的格子快照判定，中线两侧留几个像素死区，
    /// 指针贴着中线抖也不会来回翻。
    /// </summary>
    private (Guid Id, bool After)? ReorderTargetAt(Point pointerInList, PointerDragState drag)
    {
        var vertical = State.ViewMode == FileBoxViewMode.List;
        foreach (var slot in drag.SlotRects)
        {
            if (!slot.Bounds.Contains(pointerInList))
            {
                continue;
            }

            var sameAsBefore = drag.TargetId == slot.Id;
            var after = vertical
                ? pointerInList.Y >= slot.Bounds.Top + slot.Bounds.Height / 2
                : pointerInList.X >= slot.Bounds.Left + slot.Bounds.Width / 2;

            if (sameAsBefore && after != drag.TargetAfter)
            {
                // 还在同一格，只有越过中线超过死区才改判。
                var recenter = vertical
                    ? pointerInList.Y - (slot.Bounds.Top + slot.Bounds.Height / 2)
                    : pointerInList.X - (slot.Bounds.Left + slot.Bounds.Width / 2);
                var decided = after ? recenter > PointerDragHysteresis : recenter < -PointerDragHysteresis;
                if (!decided)
                {
                    return (slot.Id, drag.TargetAfter);
                }
            }

            return (slot.Id, after);
        }

        return null;
    }

    /// <summary>指针是否落在文件夹磁贴的“换位带”（左右/上下边缘），是的话按换位而不是拖进去。</summary>
    private bool IsInFolderReorderBandAt(Point pointInWindow, FileTile folder)
    {
        if (TileContainer(folder) is not { } container
            || container.ActualWidth <= 0
            || container.ActualHeight <= 0)
        {
            return false;
        }

        var point = TranslatePoint(pointInWindow, container);
        var ratio = FolderReorderBandRatio;
        return State.ViewMode == FileBoxViewMode.List
            ? point.Y <= container.ActualHeight * ratio
              || point.Y >= container.ActualHeight * (1 - ratio)
            : point.X <= container.ActualWidth * ratio
              || point.X >= container.ActualWidth * (1 - ratio);
    }
}
