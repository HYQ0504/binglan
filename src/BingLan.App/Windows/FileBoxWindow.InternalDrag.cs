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

    private sealed class PointerDragState
    {
        public required List<FileTile> Tiles { get; init; }

        public required InternalBoxDragPayload Payload { get; init; }

        public required FrameworkElement Container { get; init; }

        /// <summary>拖起那一刻这一格在 FileList 里的位置（不含跟手位移）。</summary>
        public required Point LayoutOrigin { get; init; }

        /// <summary>按下点相对图标左上角的偏移，跟手时保持不变。</summary>
        public required Point GrabOffset { get; init; }

        public Guid? TargetId { get; set; }

        public bool TargetAfter { get; set; }

        public FileTile? Folder { get; set; }
    }

    private PointerDragState? _pointerDrag;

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
        container.Effect = new DropShadowEffect
        {
            BlurRadius = 18,
            ShadowDepth = 4,
            Direction = 270,
            Opacity = 0.42,
            Color = Colors.Black,
        };
        Panel.SetZIndex(container, 2000);

        _pointerDrag = new PointerDragState
        {
            Tiles = tiles,
            Payload = new InternalBoxDragPayload(State.Id, tiles.Select(item => item.Mapping.Id).ToArray()),
            Container = container,
            LayoutOrigin = slot,
            GrabOffset = ToPoint(Mouse.GetPosition(FileList) - slot),
        };

        _singleClickFileTiles.Remove(source);
        FileReorderIndicator.Visibility = Visibility.Collapsed;
        _isTileOrFileDragActive = true;
        RefreshAutoCollapseTimer();
        NotifyOverlapLayoutChanged();
        DragOutStarted?.Invoke();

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
            ClearReorderPreview();
            if (paths.Count > 0)
            {
                DropPathsIntoFolder(folder, paths, copyInto, drag.Payload);
            }
        }
        else if (commit && drag.TargetId is { } targetId)
        {
            // 跟手那份留在鼠标位置，落位动画从这里滑进格子。
            ReorderMappings(drag.Payload.MappingIds, targetId, drag.TargetAfter);
        }
        else
        {
            if (Math.Abs(dx) > 0.5 || Math.Abs(dy) > 0.5)
            {
                StartTileOffset(drag.Container, dx, dy, PointerDragReturnMs);
            }

            ClearReorderPreview();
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
        ClearReorderPreview();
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

        _isTileOrFileDragActive = false;
        RunSystemDrag(drag.Container, drag.Tiles);
    }

    private void DetachPointerDragHandlers()
    {
        PreviewMouseMove -= OnPointerDragMove;
        PreviewMouseLeftButtonUp -= OnPointerDragUp;
        LostMouseCapture -= OnPointerDragLostCapture;
    }

    private void ResetDraggedAppearance(FrameworkElement container)
    {
        var scale = TileScaleOf(container);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = 1;
        scale.ScaleY = 1;
        container.Effect = null;
    }

    /// <summary>按指针位置找插入点（用格子中心前后半格判定），结果和系统拖拽那条路径保持一致。</summary>
    private (Guid Id, bool After)? ReorderTargetAt(Point pointerInList, PointerDragState drag)
    {
        for (var index = 0; index < FileList.Items.Count; index++)
        {
            if (FileList.Items[index] is not FileTile tile
                || drag.Payload.MappingIds.Contains(tile.Mapping.Id)
                || FileList.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container
                || container.ActualWidth <= 0
                || container.ActualHeight <= 0)
            {
                continue;
            }

            System.Windows.Rect bounds;
            try
            {
                var transform = container.TransformToAncestor(FileList);
                var start = transform.Transform(new Point(0, 0));
                var end = transform.Transform(new Point(container.ActualWidth, container.ActualHeight));
                bounds = new System.Windows.Rect(start, end);
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            if (!bounds.Contains(pointerInList))
            {
                continue;
            }

            var after = State.ViewMode == FileBoxViewMode.List
                ? pointerInList.Y >= bounds.Top + bounds.Height / 2
                : pointerInList.X >= bounds.Left + bounds.Width / 2;
            return (tile.Mapping.Id, after);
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
