using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace BingLan.App.Windows;

/// <summary>
/// 跨盒拖拽：拖动中指针一旦离开本盒、落到另一个收纳盒窗口上，就把锁指针解掉并给目标盒高亮；
/// 松手时把拖着的映射整体搬过去。指针落在桌面空处仍按“取消、滑回原格”处理。
/// </summary>
public partial class FileBoxWindow
{
    private FileBoxWindow? _crossBoxTarget;

    /// <summary>当前指针是否停在另一个收纳盒上（拖拽期间才可能非空）。</summary>
    internal FileBoxWindow? CrossBoxDropTarget => _crossBoxTarget;

    private void UpdateCrossBoxTarget()
    {
        var hit = FindFileBoxUnderCursor();
        if (ReferenceEquals(hit, _crossBoxTarget))
        {
            return;
        }

        SetCrossBoxHighlight(_crossBoxTarget, false);
        _crossBoxTarget = hit;
        SetCrossBoxHighlight(hit, true);
        // 拖拽期间不再锁指针：锁着的话光标到不了另一个盒子，跨盒搬移就永远触发不了。
        // 图标本身仍被夹在本盒边缘，松手时落在空处就是取消、滑回原格。
        ReleaseDragCursorClip();
    }

    private void ClearCrossBoxTarget()
    {
        SetCrossBoxHighlight(_crossBoxTarget, false);
        _crossBoxTarget = null;
    }

    private static void SetCrossBoxHighlight(FileBoxWindow? box, bool visible) =>
        box?.SetMergeDropHighlight(visible);

    /// <summary>
    /// 找指针底下的另一个收纳盒。用窗口的屏幕矩形判断，折叠条也算命中，
    /// 所以把文件拖到另一个盒子收起的标题条上也能放进去。
    /// </summary>
    private FileBoxWindow? FindFileBoxUnderCursor()
    {
        if (!GetCursorPos(out var cursor))
        {
            return null;
        }

        foreach (Window window in Application.Current.Windows)
        {
            if (window is not FileBoxWindow box
                || ReferenceEquals(box, this)
                || !box.IsVisible
                || box.WindowState == WindowState.Minimized
                || box.ActualWidth <= 0
                || box.ActualHeight <= 0)
            {
                continue;
            }

            try
            {
                var topLeft = box.PointToScreen(new Point(0, 0));
                var bottomRight = box.PointToScreen(new Point(box.ActualWidth, box.ActualHeight));
                if (cursor.X >= topLeft.X && cursor.X <= bottomRight.X
                    && cursor.Y >= topLeft.Y && cursor.Y <= bottomRight.Y)
                {
                    return box;
                }
            }
            catch (InvalidOperationException)
            {
                // 还没上屏的窗口算不出屏幕坐标，跳过。
            }
        }

        return null;
    }

    /// <summary>松手时把拖着的条目整套搬给目标盒；返回 true 表示已经搬完，别再走换位/回弹。</summary>
    private bool TryCommitCrossBoxDrop(PointerDragState drag)
    {
        if (_crossBoxTarget is not { } target)
        {
            return false;
        }

        var ids = drag.Payload.MappingIds;
        ClearCrossBoxTarget();
        if (ids.Length == 0)
        {
            return false;
        }

        TransferMappingsByIdsTo(ids, target);
        target.SetMergeDropHighlight(false);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;

        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);
}
