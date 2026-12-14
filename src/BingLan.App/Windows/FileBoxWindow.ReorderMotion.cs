using BingLan.Core.Models;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace BingLan.App.Windows;

/// <summary>
/// 拖动重排的位移动画：拖动过程中被挤开的图标先滑到新格子（空出落点），
/// 松手重排后再从原来看到的位置滑到最终位置，避免“啪”一下跳过去。
/// </summary>
public sealed partial class FileBoxWindow
{
    private const double ReorderShiftMs = 220;
    private const double ReorderSettleMs = 260;
    private const double ReorderLiftMs = 120;
    private const double ReorderLiftScale = 1.06;
    private const double ReorderPlaceholderOpacity = 0.35;
    private const double ReorderSettleBackAmplitude = 0.12;

    /// <summary>当前预览的排列（用映射 id 串起来），没变就不重算目标。</summary>
    private string _reorderPreviewKey = string.Empty;

    /// <summary>
    /// 让位偏移改成「每帧追一点目标值」而不是「启动一条新动画」：
    /// 指针快速掠过、目标反复变化时不会把动画打断再从头来，也就不会抖。
    /// </summary>
    private sealed class TileOffsetState
    {
        public double X;
        public double Y;
        public double TargetX;
        public double TargetY;
    }

    private readonly Dictionary<FrameworkElement, TileOffsetState> _tileOffsets = new();
    private bool _offsetTickerHooked;
    private long _offsetLastTick;

    /// <summary>偏移追赶的时间常数：越小越快跟手。</summary>
    private const double ReorderOffsetTauSeconds = 0.045;

    /// <summary>正在被拖的磁贴容器，松手后要把放大/投影/压暗都收回去。</summary>
    private readonly List<FrameworkElement> _liftedTiles = new();

    /// <summary>落点落在文件夹磁贴的这些边缘比例内时，按“换位”而不是“拖入”处理。</summary>
    private const double FolderReorderBandRatio = 0.22;

    private sealed record SlotGeometry(int Columns, double CellWidth, double CellHeight)
    {
        public Point PositionOf(int index) => new(
            index % Columns * CellWidth,
            index / Columns * CellHeight);
    }

    private SlotGeometry? ReadSlotGeometry()
    {
        if (FileList.Items.Count == 0
            || FileList.ItemContainerGenerator.ContainerFromIndex(0) is not FrameworkElement first
            || first.ActualHeight <= 0)
        {
            return null;
        }

        var cellHeight = first.ActualHeight;
        if (State.ViewMode == FileBoxViewMode.List
            || VisualTreeHelper.GetParent(first) is not TileGridPanel panel)
        {
            return new SlotGeometry(1, Math.Max(1, FileList.ActualWidth), cellHeight);
        }

        var width = panel.ActualWidth > 0 ? panel.ActualWidth : FileList.ActualWidth;
        var minWidth = panel.MinTileWidth > 0 ? panel.MinTileWidth : 66d;
        var columns = Math.Max(1, (int)Math.Floor(width / minWidth));
        return new SlotGeometry(columns, width / columns, cellHeight);
    }

    private FrameworkElement? TileContainer(FileTile tile) =>
        FileList.ItemContainerGenerator.ContainerFromItem(tile) as FrameworkElement;

    private Point? TileOriginInList(FrameworkElement container)
    {
        try
        {
            var origin = container.TransformToAncestor(FileList).Transform(new Point(0, 0));
            // 拖起时容器带着 1.06 的居中缩放，左上角会往外偏一点，这里折算回格子位置。
            if (container.RenderTransform is TransformGroup group
                && group.Children.Count > 1
                && group.Children[0] is ScaleTransform scale
                && container.ActualWidth > 0
                && container.ActualHeight > 0)
            {
                origin = new Point(
                    origin.X + (scale.ScaleX - 1) * container.ActualWidth / 2,
                    origin.Y + (scale.ScaleY - 1) * container.ActualHeight / 2);
            }

            return origin;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private Dictionary<Guid, Point> CaptureTileOrigins()
    {
        var origins = new Dictionary<Guid, Point>();
        foreach (var tile in _items)
        {
            if (TileContainer(tile) is { } container
                && container.ActualWidth > 0
                && TileOriginInList(container) is { } origin)
            {
                origins[tile.Mapping.Id] = origin;
            }
        }

        return origins;
    }

    /// <summary>重排落地后的补齐动画：新容器从“拖完那一瞬间看到的位置”滑到最终格子。</summary>
    private void AnimateReorderSettle(Dictionary<Guid, Point>? before)
    {
        if (before is null || before.Count == 0)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                FileList.UpdateLayout();
                // 容器是复用的：上一条目留下的位移/放大/投影/压暗要在这里一次性清掉，
                // 否则新条目会顶着别人的偏移画在原格外面，收尾后就是两个图标叠在一起。
                ResetRecycledTileTransforms();
                foreach (var tile in _items)
                {
                    if (!before.TryGetValue(tile.Mapping.Id, out var from)
                        || TileContainer(tile) is not { } container
                        || TileOriginInList(container) is not { } now)
                    {
                        continue;
                    }

                    var dx = from.X - now.X;
                    var dy = from.Y - now.Y;
                    if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5)
                    {
                        continue;
                    }

                    StartTileOffset(container, dx, dy, ReorderSettleMs, springy: true);
                }
            }),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>按当前拖拽落点把被挤开的图标滑到目标格子，空出插入位。</summary>
    private void UpdateReorderPreview(InternalBoxDragPayload payload, Guid? targetId, bool after)
    {
        var order = _items.Select(tile => tile.Mapping.Id).ToList();
        var moving = payload.MappingIds.Where(order.Contains).ToList();
        if (moving.Count == 0 || moving.Count >= order.Count)
        {
            ClearReorderPreview();
            return;
        }

        var movingSet = moving.ToHashSet();
        var remaining = order.Where(id => !movingSet.Contains(id)).ToList();
        var insertAt = targetId is { } anchor && remaining.IndexOf(anchor) is var anchorIndex && anchorIndex >= 0
            ? after ? anchorIndex + 1 : anchorIndex
            : remaining.Count;
        var newOrder = new List<Guid>(remaining);
        newOrder.InsertRange(Math.Clamp(insertAt, 0, remaining.Count), moving);

        var key = string.Join(',', newOrder);
        if (string.Equals(key, _reorderPreviewKey, StringComparison.Ordinal))
        {
            return;
        }

        _reorderPreviewKey = key;
        if (ReadSlotGeometry() is not { } slots)
        {
            return;
        }

        foreach (var tile in _items)
        {
            var id = tile.Mapping.Id;
            if (movingSet.Contains(id))
            {
                continue;
            }

            var oldIndex = order.IndexOf(id);
            var newIndex = newOrder.IndexOf(id);
            if (oldIndex < 0 || newIndex < 0)
            {
                continue;
            }

            if (TileContainer(tile) is not { } container)
            {
                continue;
            }

            var from = slots.PositionOf(oldIndex);
            var to = slots.PositionOf(newIndex);
            SetTileOffsetTarget(container, to.X - from.X, to.Y - from.Y);
        }
    }

    /// <summary>重建容器后把所有复用的容器复位：位移归零、缩放回 1、去掉投影与压暗。</summary>
    private void ResetRecycledTileTransforms()
    {
        foreach (var tile in _items)
        {
            if (TileContainer(tile) is not { } container)
            {
                continue;
            }

            var scale = TileScaleOf(container);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1;
            scale.ScaleY = 1;

            var translate = TileTranslateOf(container);
            translate.BeginAnimation(TranslateTransform.XProperty, null);
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            translate.X = 0;
            translate.Y = 0;

            container.Effect = null;
            if (container.Opacity < 1)
            {
                container.Opacity = 1;
            }
        }
    }

    /// <summary>把预览位移全部收回去（拖出盒子、松手、取消时调用）。</summary>
    private void ClearReorderPreview()
    {
        _reorderPreviewKey = string.Empty;
        foreach (var tile in _items)
        {
            if (TileContainer(tile) is { } container)
            {
                SetTileOffsetTarget(container, 0, 0);
            }
        }
    }

    /// <summary>把让位偏移立刻归零并停掉追赶（换位重排、交给系统拖放之前用）。</summary>
    private void ResetTileOffsetsImmediately()
    {
        _tileOffsets.Clear();
        StopOffsetTicker();
        foreach (var tile in _items)
        {
            if (TileContainer(tile) is not { } container)
            {
                continue;
            }

            var translate = TileTranslateOf(container);
            translate.BeginAnimation(TranslateTransform.XProperty, null);
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            if (Math.Abs(translate.X) > 0.01 || Math.Abs(translate.Y) > 0.01)
            {
                translate.X = 0;
                translate.Y = 0;
            }
        }
    }

    /// <summary>丢弃追赶状态但不改画面上已有的偏移（落位动画要从当前位置接手）。</summary>
    private void ClearTileOffsetTracking()
    {
        _tileOffsets.Clear();
        StopOffsetTicker();
    }

    private void SetTileOffsetTarget(FrameworkElement container, double targetX, double targetY)
    {
        if (!_tileOffsets.TryGetValue(container, out var state))
        {
            var translate = TileTranslateOf(container);
            state = new TileOffsetState { X = translate.X, Y = translate.Y };
            _tileOffsets[container] = state;
        }

        state.TargetX = targetX;
        state.TargetY = targetY;
        StartOffsetTicker();
    }

    private void StartOffsetTicker()
    {
        if (_offsetTickerHooked)
        {
            return;
        }

        _offsetTickerHooked = true;
        _offsetLastTick = System.Diagnostics.Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnOffsetTick;
    }

    private void StopOffsetTicker()
    {
        if (!_offsetTickerHooked)
        {
            return;
        }

        _offsetTickerHooked = false;
        CompositionTarget.Rendering -= OnOffsetTick;
    }

    private void OnOffsetTick(object? sender, EventArgs e)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var elapsed = (now - _offsetLastTick) / (double)System.Diagnostics.Stopwatch.Frequency;
        _offsetLastTick = now;
        if (elapsed <= 0 || elapsed > 0.5)
        {
            return;
        }

        // 时间常数式追赶：和帧率解耦，帧率掉下来也不会忽然跳一大步。
        var alpha = 1 - Math.Exp(-elapsed / ReorderOffsetTauSeconds);
        if (alpha > 0.55)
        {
            alpha = 0.55;
        }

        List<FrameworkElement>? settled = null;
        foreach (var pair in _tileOffsets)
        {
            var state = pair.Value;
            state.X += (state.TargetX - state.X) * alpha;
            state.Y += (state.TargetY - state.Y) * alpha;
            var arrived = Math.Abs(state.TargetX - state.X) < 0.3 && Math.Abs(state.TargetY - state.Y) < 0.3;
            if (arrived)
            {
                state.X = state.TargetX;
                state.Y = state.TargetY;
            }

            var translate = TileTranslateOf(pair.Key);
            if (Math.Abs(translate.X - state.X) > 0.01 || Math.Abs(translate.Y - state.Y) > 0.01)
            {
                translate.BeginAnimation(TranslateTransform.XProperty, null);
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.X = state.X;
                translate.Y = state.Y;
            }

            if (arrived)
            {
                (settled ??= new List<FrameworkElement>()).Add(pair.Key);
            }
        }

        if (settled is null)
        {
            return;
        }

        foreach (var key in settled)
        {
            _tileOffsets.Remove(key);
        }

        if (_tileOffsets.Count == 0)
        {
            StopOffsetTicker();
        }
    }

    /// <summary>
    /// 容器统一用「缩放 + 平移」一组变换：缩放负责拖起时放大，平移负责让位/落位滑动。
    /// </summary>
    private static TransformGroup EnsureTileTransform(FrameworkElement container)
    {
        if (container.RenderTransform is TransformGroup existing
            && existing.Children.Count > 1
            && existing.Children[0] is ScaleTransform
            && existing.Children[1] is TranslateTransform)
        {
            return existing;
        }

        double x = 0;
        double y = 0;
        if (container.RenderTransform is TranslateTransform moved)
        {
            x = moved.X;
            y = moved.Y;
        }
        else if (container.RenderTransform is TransformGroup legacy)
        {
            foreach (var child in legacy.Children)
            {
                if (child is TranslateTransform inner)
                {
                    x = inner.X;
                    y = inner.Y;
                    break;
                }
            }
        }

        var group = new TransformGroup();
        group.Children.Add(new ScaleTransform(1, 1));
        group.Children.Add(new TranslateTransform(x, y));
        container.RenderTransformOrigin = new Point(0.5, 0.5);
        container.RenderTransform = group;
        return group;
    }

    private static TranslateTransform TileTranslateOf(FrameworkElement container) =>
        (TranslateTransform)EnsureTileTransform(container).Children[1];

    private static ScaleTransform TileScaleOf(FrameworkElement container) =>
        (ScaleTransform)EnsureTileTransform(container).Children[0];

    /// <summary>给磁贴容器套一个位移并滑到目标偏移；动画结束后清掉，避免影响后续布局判断。</summary>
    private static void StartTileOffset(
        FrameworkElement container,
        double dx,
        double dy,
        double milliseconds,
        bool springy = false)
    {
        var transform = TileTranslateOf(container);
        transform.BeginAnimation(TranslateTransform.XProperty, null);
        transform.BeginAnimation(TranslateTransform.YProperty, null);
        EasingFunctionBase ease = springy
            ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = ReorderSettleBackAmplitude }
            : new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        transform.BeginAnimation(
            TranslateTransform.XProperty,
            new DoubleAnimation(dx, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        var vertical = new DoubleAnimation(dy, 0, duration)
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop,
        };
        vertical.Completed += (_, _) =>
        {
            // 动画走完把偏移归零，容器回到面板给的位置，后续快照才准。
            if (container.RenderTransform is TransformGroup group
                && group.Children.Count > 1
                && group.Children[1] is TranslateTransform finished)
            {
                finished.BeginAnimation(TranslateTransform.XProperty, null);
                finished.BeginAnimation(TranslateTransform.YProperty, null);
                finished.X = 0;
                finished.Y = 0;
            }
        };
        transform.BeginAnimation(TranslateTransform.YProperty, vertical);
    }

    /// <summary>
    /// 拖起来的观感：被拖的磁贴先放大并加投影（系统的拖影就是按这一刻的样子抓的），
    /// 等拖影飞出去以后再把原位那一份压暗，当成“空位占位”。
    /// </summary>
    private void BeginTileDragLift(IEnumerable<FileTile> tiles)
    {
        EndTileDragLift();
        foreach (var tile in tiles)
        {
            if (TileContainer(tile) is not { } container)
            {
                continue;
            }

            var scale = TileScaleOf(container);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = ReorderLiftScale;
            scale.ScaleY = ReorderLiftScale;
            container.Effect = new DropShadowEffect
            {
                BlurRadius = 16,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = 0.38,
                Color = Colors.Black,
            };
            _liftedTiles.Add(container);
        }

        if (_liftedTiles.Count > 0)
        {
            // 拖影在 DoDragDrop 一开始就抓好了，抓完再把原位压暗，否则拖影也会跟着变淡。
            Dispatcher.BeginInvoke(new Action(DimLiftedTiles), DispatcherPriority.Background);
        }
    }

    private void DimLiftedTiles()
    {
        foreach (var container in _liftedTiles)
        {
            container.BeginAnimation(
                OpacityProperty,
                new DoubleAnimation(ReorderPlaceholderOpacity, TimeSpan.FromMilliseconds(ReorderLiftMs))
                {
                    FillBehavior = FillBehavior.HoldEnd,
                });
        }
    }

    /// <summary>松手/取消：放大、投影、压暗一起收回原样。</summary>
    private void EndTileDragLift()
    {
        if (_liftedTiles.Count == 0)
        {
            return;
        }

        foreach (var container in _liftedTiles)
        {
            var element = container;
            var scale = TileScaleOf(element);
            var duration = TimeSpan.FromMilliseconds(ReorderLiftMs);
            element.BeginAnimation(
                OpacityProperty,
                new DoubleAnimation(1, duration) { FillBehavior = FillBehavior.Stop });
            var settle = new DoubleAnimation(1, duration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            };
            settle.Completed += (_, _) =>
            {
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                scale.ScaleX = 1;
                scale.ScaleY = 1;
                element.Effect = null;
            };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, settle);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, settle.Clone());
        }

        _liftedTiles.Clear();
    }

    /// <summary>光标是否落在文件夹磁贴的“换位带”（左右/上下边缘）上。</summary>
    private bool IsInFolderReorderBand(System.Windows.DragEventArgs e, FileTile folder)
    {
        if (TileContainer(folder) is not { } container
            || container.ActualWidth <= 0
            || container.ActualHeight <= 0)
        {
            return false;
        }

        var position = e.GetPosition(container);
        var ratio = FolderReorderBandRatio;
        return State.ViewMode == FileBoxViewMode.List
            ? position.Y <= container.ActualHeight * ratio
              || position.Y >= container.ActualHeight * (1 - ratio)
            : position.X <= container.ActualWidth * ratio
              || position.X >= container.ActualWidth * (1 - ratio);
    }
}
