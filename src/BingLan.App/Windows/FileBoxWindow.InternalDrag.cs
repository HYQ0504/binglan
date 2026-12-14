using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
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

    /// <summary>落点判定在格子中线两侧留的死区，避免指针贴着中线时来回翻。</summary>
    private const double PointerDragHysteresis = 7;

    /// <summary>对准文件夹时：被拖的图标缩一圈（不淡化，淡了会跟后面的图标糊在一起像重影），文件夹自己放大发光。</summary>
    private const double FolderHoverShrinkScale = 0.80;
    private const double FolderHoverFolderScale = 1.14;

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

    /// <summary>
    /// 浏览器拿到文件就是直接传给网页（邮箱附件、上传框、网盘），误拖一下就会真发出去。
    /// 所以浏览器这一格要多停一会儿才放行：快拖快放是"顺手甩出去"，不算要上传。
    /// </summary>
    private const int BrowserHandoffDelayMs = 400;

    /// <summary>当前指针压在哪个外部进程上，以及从什么时候开始压着（毫秒 tick）。</summary>
    private uint _externalHoverPid;

    private long _externalHoverSince;

    private static readonly HashSet<string> BrowserProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi",
        "360se", "360chrome", "360browser", "qqbrowser", "sogouexplorer",
        "liebao", "maxthon", "ucbrowser", "chromium",
    };

    private Border? _dragSurface;

    private FileTile? _folderHoverTarget;

    private FrameworkElement? _dragSelection;

    private bool TryBeginPointerDrag(Button source, FileTile tile, List<FileTile> tiles)
    {
        if (_pointerDrag is not null || State.IsCollapsed || HasActiveFilter)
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

        // 拖起来只要图标本身浮着：按住态模板会给整块底衬铺「按下」色，这里清成透明，
        // 松手再交还模板。投影负责把图标和底下的内容分开层次。
        _dragSurface = source.Template.FindName("TileSurface", source) as Border;
        if (_dragSurface is not null)
        {
            _dragSurface.Background = Brushes.Transparent;
            _dragSurface.BorderBrush = Brushes.Transparent;
        }

        container.Effect = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 26,
            ShadowDepth = 5,
            Direction = 270,
            Opacity = 0.55,
        };

        // 这里千万不要加 BitmapCache：分层窗口下缓存会在旧位置留一份快照，
        // 画面上就是「图标重合」的双影。帧率实测本来就够，不需要它。
        // 拖动时名字要跟着图标一起走；悬停提示会在拖到一半弹出来，先关掉。
        ToolTipService.SetIsEnabled(source, false);

        // 选中/焦点那圈边框会箍着浮起来的图标，拖动期间一起藏掉。
        _dragSelection = FindNamedDescendant(container, "SelectionHighlight");
        if (_dragSelection is not null)
        {
            _dragSelection.Visibility = Visibility.Collapsed;
        }

        ToolTipService.SetIsEnabled(source, false);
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
        // 盒子里的东西本来就是桌面上的，指针滑出去要能落到另一个收纳盒上才算「跨盒搬移」；
        // 所以拖动期间不再 ClipCursor，图标本身仍被夹在本盒边缘，松手落在空处就是取消。
        ReleaseDragCursorClip();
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

        // 指针还在本盒内就继续锁着；一旦压到另一个收纳盒，这一层放行并让目标盒亮起来。
        UpdateCrossBoxTarget();

        // 压到别的进程身上了（微信、QQ、资源管理器、浏览器）：盒子不再管，交给系统拖放。
        // 别的收纳盒属于本进程，会在上面被当成跨盒搬移，走不到这里。
        if (_crossBoxTarget is null && TryResolveExternalProcess(out var externalPid, out var externalName))
        {
            if (BrowserProcesses.Contains(externalName))
            {
                if (externalPid != _externalHoverPid)
                {
                    _externalHoverPid = externalPid;
                    _externalHoverSince = Environment.TickCount64;
                    FollowPointer(drag, PointerInListClamped());
                    e.Handled = true;
                    return;
                }

                if (Environment.TickCount64 - _externalHoverSince < BrowserHandoffDelayMs)
                {
                    // 还没停够：图标继续贴在本盒边缘等，浏览器收不到东西。
                    FollowPointer(drag, PointerInListClamped());
                    e.Handled = true;
                    return;
                }
            }

            if (externalName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
            {
                // 资源管理器（桌面、普通文件夹）：一律不接。交出去的话它会把这一下当成
                // 「从外部来源移动文件」，同目录时弹「源文件名和目标文件名相同」的确认框，
                // 别的目录时又把文件真搬走。盒子里的条目本来就在桌面上，这里直接回弹，
                // 等于什么都没发生，也不会有任何弹窗。
                FinishPointerDrag(commit: false);
                e.Handled = true;
                return;
            }

            HandOffToSystemDrag(preferMove: false);
            e.Handled = true;
            return;
        }

        _externalHoverPid = 0;

        var screenPoint = ClampIntoBox(e.GetPosition(this));
        var pointer = PointerInListClamped();
        FollowPointer(drag, pointer);

        if (_crossBoxTarget is not null)
        {
            // 已经在别人的地盘上：本盒的换位、文件夹判定全部让位，松手就是整体搬过去。
            drag.Folder = null;
            drag.TargetId = null;
            ClearFolderDropHint();
            ExitFolderHover(drag);
            FileReorderIndicator.Visibility = Visibility.Collapsed;
            ClearReorderPreview();
            e.Handled = true;
            return;
        }

        var under = TileAtPoint(screenPoint, drag.Tiles);
        var folder = ResolveDropFolder(under);
        if (folder is not null
            && !drag.Tiles.Any(item => ReferenceEquals(item, folder))
            && !IsInFolderReorderBandAt(screenPoint, folder))
        {
            drag.Folder = folder;
            drag.TargetId = null;
            HighlightFolderTile(folder);
            ShowFolderDropHint(folder, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
            EnterFolderHover(drag, folder);
            FileReorderIndicator.Visibility = Visibility.Collapsed;
            ClearReorderPreview();
            e.Handled = true;
            return;
        }

        drag.Folder = null;
        ClearFolderDropHint();
        ExitFolderHover(drag);
        FileReorderIndicator.Visibility = Visibility.Collapsed;
        var target = ReorderTargetAt(pointer, drag);
        drag.TargetId = target?.Id;
        drag.TargetAfter = target?.After ?? false;
        UpdateReorderPreview(drag.Payload, drag.TargetId, drag.TargetAfter);
        e.Handled = true;
    }

    private static Point ToPoint(Vector vector) => new(vector.X, vector.Y);

    /// <summary>
    /// 交棒给系统拖放：先停掉内部跟手（图标复位、放开鼠标捕获、收掉盒子这边的拖放状态），
    /// 下一拍再用系统拖放从当前指针位置接管。别在 MouseMove 里直接调 DoDragDrop，
    /// 那层模态循环会卡在自己的消息处理中间。
    /// </summary>
    private void HandOffToSystemDrag(bool preferMove)
    {
        if (_pointerDrag is not { } drag)
        {
            return;
        }

        var tiles = drag.Tiles;
        FinishPointerDrag(commit: false);
        Dispatcher.BeginInvoke(
            new Action(() => RunSystemDrag(this, tiles, preferMove)),
            System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>指针下面压着别的进程的窗口时返回 true，并给出那个进程的名字。</summary>
    private static bool TryResolveExternalProcess(out uint processId, out string processName)
    {
        processId = 0;
        processName = string.Empty;
        if (!GetCursorPos(out var cursor))
        {
            return false;
        }

        var hwnd = WindowFromPoint(cursor);
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(hwnd, out var owner);
        if (owner == 0 || owner == (uint)Environment.ProcessId)
        {
            // 本程序的窗口（另一个收纳盒、顶栏、Dock）不算外部目标，跨盒搬移在上一层处理。
            return false;
        }

        try
        {
            processName = System.Diagnostics.Process.GetProcessById((int)owner).ProcessName;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }

        processId = owner;
        return processName.Length > 0;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    /// <summary>
    /// 「放进文件夹」和「换位」给两套完全不同的动作，免得手上一模一样分不清：
    /// 换位时邻居滑开让位，拖的那个保持大；对准文件夹时拖的那个缩小变淡（像被吸进去），
    /// 文件夹自己放大一点，松手再弹回来。
    /// </summary>
    private void EnterFolderHover(PointerDragState drag, FileTile folder)
    {
        if (ReferenceEquals(_folderHoverTarget, folder))
        {
            return;
        }

        ExitFolderHover(drag);
        _folderHoverTarget = folder;
        SetTileScale(drag.Container, FolderHoverShrinkScale, 140);
        if (TileContainer(folder) is { } target)
        {
            SetTileScale(target, FolderHoverFolderScale, 160, springy: true);
        }
    }

    private void ExitFolderHover(PointerDragState drag)
    {
        if (_folderHoverTarget is not { } folder)
        {
            return;
        }

        _folderHoverTarget = null;
        SetTileScale(drag.Container, PointerDragScale, 140);
        if (TileContainer(folder) is { } target)
        {
            SetTileScale(target, 1, 150);
        }
    }

    /// <summary>缩放补间：从当前看到的缩放接着走，不会因为打断而跳。</summary>
    private static void SetTileScale(FrameworkElement container, double to, double milliseconds, bool springy = false)
    {
        var scale = TileScaleOf(container);
        var from = (double)scale.GetValue(ScaleTransform.ScaleXProperty);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = from;
        scale.ScaleY = from;
        if (Math.Abs(from - to) < 0.001)
        {
            scale.ScaleX = to;
            scale.ScaleY = to;
            return;
        }

        EasingFunctionBase ease = springy
            ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 }
            : new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        var horizontal = new DoubleAnimation(from, to, duration) { EasingFunction = ease };
        horizontal.Completed += (_, _) => LandScale(scale, to);
        var vertical = new DoubleAnimation(from, to, duration) { EasingFunction = ease };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, horizontal);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, vertical);
    }

    private static void LandScale(ScaleTransform scale, double value)
    {
        // 被更新的动画顶掉时不动手，否则会把新的那一路打断。
        if (Math.Abs((double)scale.GetValue(ScaleTransform.ScaleXProperty) - value) > 0.01)
        {
            return;
        }

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = value;
        scale.ScaleY = value;
    }

    /// <summary>
    /// 让被拖的那格跟着鼠标走；面板布局没变，所以位移就是「指针 - 抓取点 - 原格子位置」。
    /// 图标整块都夹在面板里，贴边时不会露半个身子（被裁掉一半看着像丢了）。
    /// </summary>
    private void FollowPointer(PointerDragState drag, Point pointer)
    {
        var maxLeft = Math.Max(0, FileList.ActualWidth - drag.Container.ActualWidth);
        var maxTop = Math.Max(0, FileList.ActualHeight - drag.Container.ActualHeight);
        var left = Math.Clamp(pointer.X - drag.GrabOffset.X, 0, maxLeft);
        var top = Math.Clamp(pointer.Y - drag.GrabOffset.Y, 0, maxTop);

        var translate = TileTranslateOf(drag.Container);
        translate.BeginAnimation(TranslateTransform.XProperty, null);
        translate.BeginAnimation(TranslateTransform.YProperty, null);
        translate.X = left - drag.LayoutOrigin.X;
        translate.Y = top - drag.LayoutOrigin.Y;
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
        _externalHoverPid = 0;
        DetachPointerDragHandlers();
        ReleaseDragCursorClip();
        if (Mouse.Captured == this)
        {
            ReleaseMouseCapture();
        }

        ClearFolderDropHint();
        FileReorderIndicator.Visibility = Visibility.Collapsed;

        // 松手落进文件夹：被拖的那份已经“吸进去”了，让文件夹弹一下收尾；
        // 落在空处或换位，就把缩小/变淡的临时状态收回去。
        if (commit && drag.Folder is { } hoveredFolder)
        {
            _folderHoverTarget = null;
            if (TileContainer(hoveredFolder) is { } target)
            {
                SetTileScale(target, 1, 240, springy: true);
            }
        }
        else
        {
            ExitFolderHover(drag);
        }

        ResetDraggedAppearance(drag.Container);
        Panel.SetZIndex(drag.Container, 0);

        var translate = TileTranslateOf(drag.Container);
        var dx = translate.X;
        var dy = translate.Y;

        if (commit && TryCommitCrossBoxDrop(drag))
        {
            // 条目已经搬给另一个盒子，这里只把复用容器留下的偏移/缩放清干净。
            ResetTileOffsetsImmediately();
            Dispatcher.BeginInvoke(
                new Action(ResetRecycledTileTransforms),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }
        else if (commit && drag.Folder is { } folder)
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
                // 搬完会重建列表，容器复用留下的偏移/缩放/投影要在下一拍清掉，
                // 否则收尾时会有条目顶着别人的位移叠在同一个格子上。
                Dispatcher.BeginInvoke(
                    new Action(ResetRecycledTileTransforms),
                    System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }
        else if (commit && drag.TargetId is { } targetId)
        {
            // 邻居让位动画停在当前位置，换位后由落位动画从这里接着滑，不用先归位。
            ReorderMappings(drag.Payload.MappingIds, targetId, drag.TargetAfter);
        }
        else
        {
            ClearCrossBoxTarget();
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

    /// <summary>把指针锁在盒子矩形内；裁剪是全局的，松手必须马上解掉。</summary>
    private void ApplyDragCursorClip()
    {
        if (!IsVisible || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        try
        {
            var topLeft = PointToScreen(new Point(0, 0));
            var bottomRight = PointToScreen(new Point(ActualWidth, ActualHeight));
            var rect = new NativeRect
            {
                Left = (int)Math.Floor(topLeft.X),
                Top = (int)Math.Floor(topLeft.Y),
                Right = (int)Math.Ceiling(bottomRight.X),
                Bottom = (int)Math.Ceiling(bottomRight.Y),
            };
            if (rect.Right - rect.Left > 8 && rect.Bottom - rect.Top > 8)
            {
                ClipCursor(ref rect);
            }
        }
        catch (InvalidOperationException)
        {
            // 窗口还没上屏时算不出屏幕坐标，下一帧再锁。
        }
    }

    private static void ReleaseDragCursorClip() => ClipCursor(IntPtr.Zero);

    /// <summary>把窗口坐标夹进盒子内，越界时按边缘算。</summary>
    private Point ClampIntoBox(Point point) => new(
        Math.Clamp(point.X, 0, Math.Max(0, ActualWidth)),
        Math.Clamp(point.Y, 0, Math.Max(0, ActualHeight)));

    /// <summary>当前的指针位置（已夹进盒子内），换算到列表坐标。</summary>
    private Point PointerInListClamped() => TranslatePoint(ClampIntoBox(Mouse.GetPosition(this)), FileList);


    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;

        public int Top;

        public int Right;

        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool ClipCursor(ref NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool ClipCursor(IntPtr rect);

    private static FrameworkElement? FindNamedDescendant(DependencyObject root, string name)
    {
        if (root is FrameworkElement element && string.Equals(element.Name, name, StringComparison.Ordinal))
        {
            return element;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            if (FindNamedDescendant(VisualTreeHelper.GetChild(root, index), name) is { } hit)
            {
                return hit;
            }
        }

        return null;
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

        UpdateCrossBoxTarget();
        FollowPointer(drag, PointerInListClamped());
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
        if (_dragSelection is not null)
        {
            _dragSelection.Visibility = Visibility.Visible;
            _dragSelection = null;
        }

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

        // 指针落在格子外（盒子左右留白、某行末尾的空白、拖到最前面去了）时不能判成
        // “没有落点”——那样会把条目算到队尾。按离得最近的一格算，行的优先于列。
        (Guid Id, Rect Bounds)? nearest = null;
        var bestDistance = double.MaxValue;
        foreach (var slot in drag.SlotRects)
        {
            var dx = Math.Max(0, Math.Max(slot.Bounds.Left - pointerInList.X, pointerInList.X - slot.Bounds.Right));
            var dy = Math.Max(0, Math.Max(slot.Bounds.Top - pointerInList.Y, pointerInList.Y - slot.Bounds.Bottom));
            var distance = (dy * 1000) + dx;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                nearest = (slot.Id, slot.Bounds);
            }
        }

        if (nearest is not { } hit)
        {
            return null;
        }

        var beforeOrAfter = vertical
            ? pointerInList.Y >= hit.Bounds.Top + hit.Bounds.Height / 2
            : pointerInList.X >= hit.Bounds.Left + hit.Bounds.Width / 2;
        return (hit.Id, beforeOrAfter);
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
