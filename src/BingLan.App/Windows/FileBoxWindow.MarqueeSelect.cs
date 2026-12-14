using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace BingLan.App.Windows;

/// <summary>
/// 在收纳盒的文件区域里按住左键拖出矩形，框选范围内的多个条目。行为对齐资源管理器：
/// 只有起手处落在空白才算框选，与矩形相交（哪怕只压住一个角）的条目都会被选中；
/// 框选期间按住 Ctrl 是叠加到原有选择，不按 Ctrl 则替换；只是点一下空白等于清空选择。
/// 文件区域按下不再拖动整个盒子——盒子改从标题栏或边框拖，否则框选永远起不来。
/// </summary>
public partial class FileBoxWindow
{
    // 小于这个位移视为点击空白，而不是框选，免得不小心抖一下就清空。
    private const double MarqueeThresholdDip = 4d;

    private Point? _marqueeOrigin;
    private HashSet<Guid>? _marqueeBaseIds;
    private List<(Guid Id, Rect Bounds)>? _marqueeBounds;
    private bool _marqueeActive;

    /// <summary>框选起点在文件区域时不拖动窗口，事件继续下传。</summary>
    public override bool CanStartDragAt(Point point) =>
        !IsPointInsideFileArea(point) && base.CanStartDragAt(point);

    private void FileBoxWindow_MarqueePointerDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left
            || e.ClickCount != 1
            || State.IsCollapsed
            || IsInsideFileTileButton(e.OriginalSource as DependencyObject)
            || IsInsideScrollBar(e.OriginalSource as DependencyObject)
            || !IsPointInsideFileArea(e.GetPosition(this)))
        {
            return;
        }

        var control = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        _marqueeBaseIds = control ? [.. _selectedIds] : null;
        if (!control)
        {
            // 空白起手就等于放弃旧选择，和资源管理器一致；拖动起来再实时替换。
            ClearSelection();
        }
        _marqueeOrigin = e.GetPosition(FileMarqueeOverlay);
        _marqueeBounds = null;
        _marqueeActive = false;
        FileListScrollViewer.CaptureMouse();
    }

    private void FileBoxWindow_MarqueePointerMove(object sender, MouseEventArgs e)
    {
        if (_marqueeOrigin is not { } origin)
        {
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndMarquee();
            return;
        }

        var current = e.GetPosition(FileMarqueeOverlay);
        if (!_marqueeActive)
        {
            if (Math.Abs(current.X - origin.X) < MarqueeThresholdDip
                && Math.Abs(current.Y - origin.Y) < MarqueeThresholdDip)
            {
                return;
            }
            _marqueeActive = true;
            _marqueeBounds = CollectTileBounds();
            FileMarqueeRect.Visibility = Visibility.Visible;
        }

        var rect = new Rect(origin, current);
        FileMarqueeRect.Margin = new Thickness(rect.X, rect.Y, 0d, 0d);
        FileMarqueeRect.Width = Math.Max(1d, rect.Width);
        FileMarqueeRect.Height = Math.Max(1d, rect.Height);
        ApplyMarqueeSelection(rect);
    }

    private void FileBoxWindow_MarqueePointerUp(object sender, MouseButtonEventArgs e)
    {
        if (_marqueeOrigin is null)
        {
            return;
        }
        EndMarquee();
    }

    private void FileBoxWindow_MarqueeLostCapture(object sender, MouseEventArgs e)
    {
        if (_marqueeOrigin is not null)
        {
            EndMarquee();
        }
    }

    private void EndMarquee()
    {
        var wasActive = _marqueeActive;
        _marqueeOrigin = null;
        _marqueeBaseIds = null;
        _marqueeBounds = null;
        _marqueeActive = false;
        if (FileMarqueeRect is not null)
        {
            FileMarqueeRect.Visibility = Visibility.Collapsed;
        }
        if (Mouse.Captured == FileListScrollViewer)
        {
            FileListScrollViewer.ReleaseMouseCapture();
        }
        if (wasActive)
        {
            // 框选结果没有“起点”，Shift 范围从零开始，避免续选时跳回旧锚点。
            _selectionAnchor = null;
            UpdateSelectionSourceStatus();
        }
    }

    /// <summary>当前可见条目的屏幕外框（以框选覆盖层为坐标系），框选开始时取一次。</summary>
    private List<(Guid Id, Rect Bounds)> CollectTileBounds()
    {
        var bounds = new List<(Guid, Rect)>(_items.Count);
        foreach (var tile in _items)
        {
            if (FileList.ItemContainerGenerator.ContainerFromItem(tile) is not FrameworkElement container
                || !container.IsVisible
                || container.ActualWidth <= 0d
                || container.ActualHeight <= 0d)
            {
                continue;
            }
            var origin = container.TranslatePoint(new Point(0d, 0d), FileMarqueeOverlay);
            bounds.Add((tile.Mapping.Id, new Rect(origin, new Size(container.ActualWidth, container.ActualHeight))));
        }
        return bounds;
    }

    private void ApplyMarqueeSelection(Rect rect)
    {
        if (_marqueeBounds is null)
        {
            return;
        }

        var hits = HitTestMarquee(_marqueeBounds, rect);
        var next = _marqueeBaseIds is { } baseIds ? new HashSet<Guid>(baseIds) : [];
        next.UnionWith(hits);
        if (next.SetEquals(_selectedIds))
        {
            return;
        }

        _selectedIds.Clear();
        foreach (var id in next)
        {
            _selectedIds.Add(id);
        }
        SyncSelectionVisuals();
        UpdateSelectionSourceStatus();
    }

    /// <summary>与矩形相交的条目 id；纯几何，便于冒烟测试直接校验。</summary>
    internal static HashSet<Guid> HitTestMarquee(IEnumerable<(Guid Id, Rect Bounds)> tiles, Rect rect)
    {
        var hits = new HashSet<Guid>();
        var normalised = new Rect(
            Math.Min(rect.Left, rect.Right),
            Math.Min(rect.Top, rect.Bottom),
            Math.Abs(rect.Width),
            Math.Abs(rect.Height));
        foreach (var (id, bounds) in tiles)
        {
            if (normalised.IntersectsWith(bounds))
            {
                hits.Add(id);
            }
        }
        return hits;
    }

    private bool IsPointInsideFileArea(Point windowPoint)
    {
        if (FileListScrollViewer is null
            || !FileListScrollViewer.IsVisible
            || FileListScrollViewer.ActualWidth <= 0d
            || FileListScrollViewer.ActualHeight <= 0d)
        {
            return false;
        }
        var origin = FileListScrollViewer.TranslatePoint(new Point(0d, 0d), this);
        return windowPoint.X >= origin.X
            && windowPoint.X <= origin.X + FileListScrollViewer.ActualWidth
            && windowPoint.Y >= origin.Y
            && windowPoint.Y <= origin.Y + FileListScrollViewer.ActualHeight;
    }

    private static bool IsInsideScrollBar(DependencyObject? source)
    {
        for (var node = source; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ScrollBar)
            {
                return true;
            }
        }
        return false;
    }
}
