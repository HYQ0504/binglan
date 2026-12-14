using System.Collections.ObjectModel;
using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;
using Button = System.Windows.Controls.Button;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;
using WpfOpenFolderDialog = Microsoft.Win32.OpenFolderDialog;

namespace BingLan.App.Windows;

public partial class FileBoxWindow
{
    internal override bool OffersLockMenuItem => false;
    private string? _folderDropHintBefore;
    private string? _lastFolderTargetLog;
    private static readonly string DropDebugLogPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BingLanWidgets",
        "drop-debug.log");
    private FileTile? _highlightedFolder;
    private Action? _undoGone;
    private System.Windows.Threading.DispatcherTimer? _contextMenuTopmostTimer;
    private nint _contextMenuHandle;

    /// <summary>
    /// Adds the clipboard's files and folders to this box as references; the originals stay
    /// where they are, matching the way a box holds pointers rather than copies.
    /// </summary>
    private async Task PasteClipboardIntoBoxAsync()
    {
        string[] paths;
        try
        {
            if (!System.Windows.Clipboard.ContainsFileDropList())
            {
                SetOperationStatus("剪贴板里没有可以加入的文件");
                return;
            }
            paths = System.Windows.Clipboard.GetFileDropList().Cast<string>().ToArray();
        }
        catch (Exception)
        {
            // The clipboard can be locked by another process for a few hundred milliseconds.
            SetOperationStatus("剪贴板暂时被其他程序占用，稍后再试");
            return;
        }
        if (paths.Length == 0)
        {
            return;
        }
        PushUndo("粘贴");
        await AddMappingsWithStatusAsync(paths);
    }

    /// <summary>
    /// Creates a folder on the real desktop and adds it to this box, matching Explorer's
    /// "New folder" on the desktop surface; the box only holds a reference to it.
    /// </summary>
    private async Task CreateDesktopFolderAsync()
    {
        var desktop = DesktopFolderPath();
        if (string.IsNullOrEmpty(desktop) || !Directory.Exists(desktop))
        {
            SetOperationStatus("找不到桌面文件夹，无法新建");
            return;
        }

        string? created;
        try
        {
            created = CreateUniqueDirectory(desktop, "新建文件夹");
        }
        catch (Exception)
        {
            created = null;
        }

        if (created is null)
        {
            SetOperationStatus("新建文件夹失败，桌面可能没有写入权限");
            return;
        }

        PushUndo("新建文件夹", created);
        await AddMappingsWithStatusAsync([created]);
    }

    /// <summary>Makes “新建文件夹”, “新建文件夹 (2)”, … and returns the path it created.</summary>
    private static string? CreateUniqueDirectory(string parent, string baseName)
    {
        for (var index = 1; index <= 99; index++)
        {
            var name = index == 1 ? baseName : $"{baseName} ({index})";
            var candidate = Path.Combine(parent, name);
            if (Directory.Exists(candidate) || File.Exists(candidate))
            {
                continue;
            }
            Directory.CreateDirectory(candidate);
            return candidate;
        }

        return null;
    }

    private static bool ClipboardHasFileDropList()
    {
        try
        {
            return System.Windows.Clipboard.ContainsFileDropList();
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>拖进来的东西是否都在桌面目录之下（决定空白处是“移出到桌面”还是“只加记录”）。</summary>
    private static bool IsDesktopChildDrop(object? data)
    {
        if (data is not string[] paths || paths.Length == 0)
        {
            return false;
        }

        var desktopRoot = SafeFullPath(DesktopFolderPath());
        return desktopRoot.Length > 0
            && paths.All(path =>
            {
                var full = SafeFullPath(path);
                return full.Length > 0
                    && full.StartsWith(desktopRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            });
    }

    /// <summary>
    /// 拖放诊断日志：只在拖放路径上写，体积很小，出问题时能直接看到命中到哪一层。
    /// </summary>
    internal static void LogDropDebug(string message)
    {
        try
        {
            var file = new FileInfo(DropDebugLogPath);
            if (file.Exists && file.Length > 256 * 1024)
            {
                file.Delete();
            }

            File.AppendAllText(
                DropDebugLogPath,
                $"{DateTime.Now:MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            // 日志写不进去不影响交互。
        }
    }

    private void TrackFolderDropTarget(System.Windows.DragEventArgs e, FileTile? folder)
    {
        var key = folder?.Path ?? "-";
        if (string.Equals(_lastFolderTargetLog, key, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _lastFolderTargetLog = key;
        LogDropDebug(
            $"dragover box=\"{State.Title}\" unclaimed={IsUnclaimedDesktop} collapsed={State.IsCollapsed} "
            + $"source={e.OriginalSource?.GetType().Name} target={key} items={FileList.Items.Count} "
            + $"chain={DescribeVisualChain(e.OriginalSource as DependencyObject)}");
    }

    /// <summary>诊断用：把命中元素往上几层的类型串起来，判断落点是在磁贴里还是在滚动条、边框上。</summary>
    private static string DescribeVisualChain(DependencyObject? source)
    {
        var names = new List<string>();
        var node = source;
        for (var depth = 0; node is not null && depth < 8; depth++)
        {
            names.Add(node.GetType().Name);
            try
            {
                node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(node)
                    : LogicalTreeHelper.GetParent(node);
            }
            catch (InvalidOperationException)
            {
                break;
            }
        }

        return string.Join("<", names);
    }

    /// <summary>
    /// 光标所在的文件夹磁贴（仅真实存在、非系统入口的文件夹），用作“拖进文件夹”的落点。
    /// 先按命中的元素往上找容器，找不到再按坐标落在哪个磁贴范围里兜底，
    /// 这样滚动容器、叠加层或模板多包一层都不会把落点吃掉。
    /// </summary>
    private FileTile? GetFolderDropTarget(System.Windows.DragEventArgs e)
    {
        if (State.IsCollapsed)
        {
            return null;
        }

        var byElement = ResolveDropFolder(ContainerTileOf(e.OriginalSource as DependencyObject));
        if (byElement is not null)
        {
            return byElement;
        }

        return ResolveDropFolder(TileAtPoint(e.GetPosition(this)));
    }

    private FileTile? ContainerTileOf(DependencyObject? source)
    {
        if (source is null)
        {
            return null;
        }

        try
        {
            return ItemsControl.ContainerFromElement(FileList, source) is FrameworkElement container
                && FileList.ItemContainerGenerator.ItemFromContainer(container) is FileTile tile
                ? tile
                : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private FileTile? TileAtPoint(System.Windows.Point point, IReadOnlyList<FileTile>? excluding = null)
    {
        for (var index = 0; index < FileList.Items.Count; index++)
        {
            if (excluding is not null
                && FileList.Items[index] is FileTile skipped
                && excluding.Contains(skipped))
            {
                // 正被拖着的那几个跟着指针走，不能算“指针下面的格子”。
                continue;
            }

            if (FileList.Items[index] is not FileTile tile
                || FileList.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container
                || container.ActualWidth <= 0
                || container.ActualHeight <= 0)
            {
                continue;
            }

            System.Windows.Rect bounds;
            try
            {
                var transform = container.TransformToAncestor(this);
                var start = transform.Transform(new System.Windows.Point(0, 0));
                var end = transform.Transform(new System.Windows.Point(container.ActualWidth, container.ActualHeight));
                bounds = new System.Windows.Rect(start, end);
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            if (bounds.Contains(point))
            {
                return tile;
            }
        }

        return null;
    }

    /// <summary>把磁贴解析成“能接收拖放的文件夹”：系统入口、失效项和普通文件都不算。</summary>
    private static FileTile? ResolveDropFolder(FileTile? tile)
    {
        if (tile is null || tile.IsShellEntry || tile.IsMissing)
        {
            return null;
        }

        try
        {
            return Directory.Exists(tile.Path) ? tile : null;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private void ShowFolderDropHint(FileTile folder, bool copyInto)
    {
        HighlightFolderTile(folder);
        var text = $"松开即可{(copyInto ? "复制" : "移动")}到“{folder.Name}”，按住 Ctrl {(copyInto ? "移动" : "复制")}";
        if (StatusText.Text == text)
        {
            return;
        }

        _folderDropHintBefore ??= StatusText.Text;
        StatusText.Text = text;
    }

    /// <summary>把当前落点文件夹描一圈，拖的同时一眼能看出会落到哪个文件夹。</summary>
    private void HighlightFolderTile(FileTile? folder)
    {
        if (ReferenceEquals(_highlightedFolder, folder))
        {
            return;
        }

        SetFolderHighlight(_highlightedFolder, false);
        _highlightedFolder = folder;
        SetFolderHighlight(folder, true);
    }

    private void SetFolderHighlight(FileTile? folder, bool on)
    {
        if (folder is null
            || FileList.ItemContainerGenerator.ContainerFromItem(folder) is not FrameworkElement container)
        {
            return;
        }

        container.Effect = on
            ? new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.DeepSkyBlue,
                BlurRadius = 22,
                ShadowDepth = 0,
                Opacity = 0.95
            }
            : null;
    }

    private void ClearFolderDropHint()
    {
        HighlightFolderTile(null);
        if (_folderDropHintBefore is not { } previous)
        {
            return;
        }

        _folderDropHintBefore = null;
        StatusText.Text = previous;
    }

    private List<string> CollectFolderDropPaths(
        System.Windows.DragEventArgs e, InternalBoxDragPayload? payload)
    {
        if (payload is not null)
        {
            // 跨盒子拖过来时，路径要从来源盒子自己的清单里取。
            IEnumerable<FileMappingState> sourceItems = payload.SourceBoxId == State.Id
                ? State.Items
                : ResolveBoxAndTab(payload.SourceBoxId)?.Tab.Items ?? Enumerable.Empty<FileMappingState>();
            return payload.MappingIds
                .Select(id => sourceItems.FirstOrDefault(item => item.Id == id)?.Path)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => path!)
                .ToList();
        }

        return e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths
            ? paths.Where(path => !string.IsNullOrWhiteSpace(path)).ToList()
            : [];
    }

    /// <summary>
    /// 把拖来的文件/文件夹真正移进目标文件夹（按住 Ctrl 则是复制），
    /// 并把盒子里指向旧位置的映射收掉，让目录与盒子保持一致。
    /// </summary>
    private void DropPathsIntoFolder(
        FileTile folder,
        List<string> paths,
        bool copyInto,
        InternalBoxDragPayload? payload = null)
    {
        if (paths.Count == 0)
        {
            return;
        }

        var moved = 0;
        var skipped = 0;
        string? firstError = null;
        var movedSources = new List<string>();
        var targetRoot = SafeFullPath(folder.Path);
        if (!copyInto)
        {
            // The sweep may see these disappear before the move finishes; it must not report it.
            ExpectRemoval?.Invoke(paths);
        }
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var source = SafeFullPath(path);
                if (source.Length == 0 || targetRoot.Length == 0)
                {
                    skipped++;
                    continue;
                }

                if (string.Equals(source, targetRoot, StringComparison.OrdinalIgnoreCase))
                {
                    // 把自己拖到自己身上。
                    skipped++;
                    continue;
                }

                var sourceParent = Path.GetDirectoryName(source);
                if (sourceParent is not null
                    && string.Equals(SafeFullPath(sourceParent), targetRoot, StringComparison.OrdinalIgnoreCase))
                {
                    // 已经在目标文件夹里，不用再动。
                    skipped++;
                    continue;
                }

                var destination = BuildFolderDestination(folder.Path, Path.GetFileName(source));
                if (Directory.Exists(source))
                {
                    if (copyInto)
                    {
                        CopyDirectory(source, destination);
                    }
                    else
                    {
                        Directory.Move(source, destination);
                    }
                }
                else if (File.Exists(source))
                {
                    if (copyInto)
                    {
                        File.Copy(source, destination, overwrite: false);
                    }
                    else
                    {
                        File.Move(source, destination);
                    }
                }
                else
                {
                    skipped++;
                    continue;
                }

                moved++;
                movedSources.Add(source);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException or PathTooLongException)
            {
                firstError ??= exception.Message;
            }
        }

        if (!copyInto && movedSources.Count > 0)
        {
            RemoveMappingsForPaths(movedSources);
            // 从别的盒子拖过来的，来源盒子里指向旧位置的条目也要收掉。
            if (payload is not null
                && payload.SourceBoxId != State.Id
                && ResolveBoxAndTab(payload.SourceBoxId) is { } source)
            {
                source.Window.RemoveMappingsForPaths(movedSources);
            }
        }

        LogDropDebug(
            $"moved box=\"{State.Title}\" folder=\"{folder.Path}\" into={moved + skipped} ok={moved} skipped={skipped} error={firstError ?? "-"}");

        if (moved > 0)
        {
            ReloadItems();
            NotifyStateChanged();
        }

        StatusText.Text = moved > 0
            ? $"已{(copyInto ? "复制" : "移动")} {moved} 项到“{folder.Name}”"
                + (skipped > 0 ? $"，跳过 {skipped} 项" : string.Empty)
                + (firstError is not null ? $"，{moved}项中另有失败" : string.Empty)
            : string.IsNullOrEmpty(firstError)
                ? "没有可移动的项目"
                : $"无法移入“{folder.Name}”：{firstError}";
    }

    private void RemoveMappingsForPaths(IReadOnlyCollection<string> paths)
    {
        var affected = State.Items
            .Where(item => paths.Contains(item.Path, StringComparer.OrdinalIgnoreCase))
            .Select(item => item.Id)
            .ToList();
        if (affected.Count == 0)
        {
            return;
        }

        CaptureState();
        foreach (var id in affected)
        {
            FileMappingService.Remove(State, id, excludeFromAutomaticCollection: true);
        }
    }

    private static string SafeFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException
            or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// 把桌面子文件夹里的项目搬回桌面根目录：盒子本身不是磁盘位置，拖到空白处就按“回到桌面”处理，
    /// 这样拖出以后原来的子文件夹里也不会再有它。只管桌面目录之下的路径，别的位置原样跳过。
    /// </summary>
    private List<(string OriginalPath, string NewPath)> MoveOutToDesktop(IReadOnlyList<string> paths)
    {
        var moved = new List<(string OriginalPath, string NewPath)>();
        var desktopRoot = SafeFullPath(DesktopFolderPath());
        if (desktopRoot.Length == 0)
        {
            return moved;
        }

        foreach (var path in paths)
        {
            var source = SafeFullPath(path);
            if (source.Length == 0
                || !source.StartsWith(desktopRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                var destination = BuildFolderDestination(desktopRoot, Path.GetFileName(source));
                if (Directory.Exists(source))
                {
                    Directory.Move(source, destination);
                }
                else if (File.Exists(source))
                {
                    File.Move(source, destination);
                }
                else
                {
                    continue;
                }

                moved.Add((source, destination));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException or PathTooLongException)
            {
                LogDropDebug($"move-out-failed path={source} error={exception.Message}");
            }
        }

        return moved;
    }

    private static string BuildFolderDestination(string folderPath, string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            fileName = "未命名";
        }

        var candidate = Path.Combine(folderPath, fileName);
        if (!File.Exists(candidate) && !Directory.Exists(candidate))
        {
            return candidate;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var index = 2; index < 1000; index++)
        {
            candidate = Path.Combine(folderPath, $"{stem} ({index}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(folderPath, $"{stem} ({Guid.NewGuid():N}){extension}");
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: false);
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }

    /// <summary>
    /// 系统拖放这条路：拖出盒子、跨盒子、拖到资源管理器/Dock 时用。
    /// 内部换位默认走 PointerDrag，不走这里。
    /// </summary>
    /// <param name="preferMove">
    /// 只对资源管理器写 Preferred DropEffect = Move：同目录拖放等于原地不动，不会多出副本；
    /// 得分不同的目录才是真的"移出去"。聊天窗口（微信/QQ）看到这个标记会拒收，
    /// 所以给它们一律不写，让目标按自己的默认（复制）处理。
    /// </param>
    private void RunSystemDrag(DependencyObject source, List<FileTile> draggedTiles, bool preferMove)
    {
        var externalPaths = draggedTiles
            .Where(item => !item.IsShellEntry && !item.IsMissing)
            .Select(item => item.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var data = new System.Windows.DataObject();
        // Folder box tiles are not mappings; dragging them out carries only the files.
        if (!IsFolderView)
        {
            data.SetData(
                InternalBoxDragFormat,
                new InternalBoxDragPayload(State.Id, draggedTiles.Select(item => item.Mapping.Id).ToArray()));
        }
        if (externalPaths.Length > 0)
        {
            data.SetData(System.Windows.DataFormats.FileDrop, externalPaths);

            // 只有去资源管理器（桌面、文件夹）才写 Move：同一目录拖放就是原地不动、
            // 不会在 E:\桌面 多出同名副本。写给别人（微信、QQ 这类聊天窗口）会被直接拒收，
            // 它们看到是"移动别人的文件"就不接，所以那一路一律不写，让它们按复制处理。
            if (preferMove)
            {
                var preferred = new System.IO.MemoryStream(BitConverter.GetBytes((int)System.Windows.DragDropEffects.Move));
                data.SetData("Preferred DropEffect", preferred);
            }
        }
        var systemPlaces = draggedTiles
            .Where(item => item.IsShellEntry)
            .Select(item => item.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (systemPlaces.Length > 0)
        {
            // 此电脑、回收站没有文件路径；单独带上位置，拖到 Dock 上即可固定。
            data.SetData(BingLan.App.Dock.DockShortcuts.SystemPlaceDragFormat, systemPlaces);
        }

        _isTileOrFileDragActive = true;
        RefreshAutoCollapseTimer();
        NotifyOverlapLayoutChanged();
        DragOutStarted?.Invoke();
        // 放大 + 投影要在 DoDragDrop 之前设好：系统拖影就是按那一刻的样子抓的。
        BeginTileDragLift(draggedTiles);
        var droppedEffect = System.Windows.DragDropEffects.None;
        try
        {
            // Move 也放进允许集合：拖到资源管理器/桌面这类目标就是“移出”，
            // 聊天窗口和 Dock 只接受 Copy/Link，它们自己会回复制，不会把文件搬走。
            // 落到盒子内部（文件夹磁贴、别的盒子、排序）时由 DragOver 报 Link/Copy，
            // 真正的磁盘操作由这边自己的代码做。
            droppedEffect = DragDrop.DoDragDrop(
                source,
                data,
                System.Windows.DragDropEffects.Copy
                | System.Windows.DragDropEffects.Move
                | System.Windows.DragDropEffects.Link);
        }
        finally
        {
            FileReorderIndicator.Visibility = Visibility.Collapsed;
            ClearReorderPreview();
            EndTileDragLift();
            _isTileOrFileDragActive = false;
            if (!IsActive)
            {
                ClearTransientTileHighlightOnDeactivate();
            }
            RefreshAutoCollapseTimer();
            RefreshHoverRevealState();
            NotifyOverlapLayoutChanged();
            DragOutEnded?.Invoke();
        }

        if (droppedEffect == System.Windows.DragDropEffects.Move)
        {
            PruneMappingsMovedOut(draggedTiles);
        }
    }

    /// <summary>
    /// 拖到外部且系统按“移动”执行完之后，把盒子里已经失效的记录收掉，
    /// 让盒子跟磁盘保持一致；文件还在原处（没真移走）的条目一律不动。
    /// </summary>
    private void PruneMappingsMovedOut(IReadOnlyList<FileTile> tiles)
    {
        var gonePaths = tiles
            .Where(tile => !tile.IsShellEntry)
            .Select(tile => tile.Path)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Where(path => !File.Exists(path) && !Directory.Exists(path))
            .ToList();
        if (gonePaths.Count == 0)
        {
            return;
        }

        ExpectRemoval?.Invoke(gonePaths);
        RemoveMappingsForPaths(gonePaths);
        ReloadItems();
        NotifyStateChanged();
        StatusText.Text = $"已移出 {gonePaths.Count} 项";
        LogDropDebug($"moved-out box=\"{State.Title}\" count={gonePaths.Count}");
    }

    /// <summary>
    /// Rebuilds the submenu from the same recommended handlers Explorer shows for this type,
    /// so the app list stays in sync with what Windows considers valid for the file.
    /// </summary>
    private void PopulateOpenWithHandlers(System.Windows.Controls.MenuItem parentItem, FileTile tile)
    {
        parentItem.Items.Clear();
        foreach (var handler in OpenWithHandlerProvider.GetHandlers(tile.Path))
        {
            var item = new System.Windows.Controls.MenuItem
            {
                Header = handler.DisplayName,
                Tag = handler,
                DataContext = tile,
            };
            if (handler.Icon is { } icon)
            {
                item.Icon = new System.Windows.Controls.Image
                {
                    Source = icon,
                    Width = 16,
                    Height = 16,
                };
            }
            item.Click += OpenWithHandler_Click;
            parentItem.Items.Add(item);
        }

        if (parentItem.Items.Count > 0)
        {
            parentItem.Items.Add(new Separator());
        }

        var pickAnother = new System.Windows.Controls.MenuItem { Header = "选择其他应用…" };
        var targetPath = tile.Path;
        pickAnother.Click += (_, _) => ShowOpenWithDialog(targetPath);
        parentItem.Items.Add(pickAnother);
    }

    private void OpenWithHandler_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement) is not { Tag: OpenWithHandler handler } item
            || item.DataContext is not FileTile tile
            || !File.Exists(tile.Path))
        {
            return;
        }

        StartShell(new ProcessStartInfo(handler.ExecutablePath, $"\"{tile.Path}\"")
        {
            UseShellExecute = true,
        });
        ItemOpened?.Invoke();
    }

    private void ShowOpenWithDialog(string path)
    {
        var owner = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var info = new NativeMethods.OpenAsInfo
        {
            File = path,
            Class = null,
            Flags = NativeMethods.OpenAsAllowRegistrationAndExec,
        };

        int result;
        try
        {
            result = NativeMethods.SHOpenWithDialog(owner, ref info);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException
            or System.Runtime.InteropServices.COMException)
        {
            result = -1;
        }

        if (result != 0)
        {
            // Older builds reject the modern dialog for unassociated types; the classic
            // shell entry opens the same picker, so the menu never becomes a dead end.
            StartShell(new ProcessStartInfo("rundll32.exe", $"shell32.dll,OpenAs_RunDLL \"{path}\"")
            {
                UseShellExecute = true,
            });
        }
    }

    /// <summary>
    /// 失效条目在「重新定位…」里列出附近像它的文件——同名、同大小、修改时间接近的排序在前，
    /// 只有用户点了其中一条才会把映射接过去，不做自动重连。
    /// </summary>
    private void PopulateMissingCandidates(System.Windows.Controls.MenuItem relinkParent, FileTile tile)
        => _ = PopulateMissingCandidatesAsync(relinkParent, tile);

    /// <summary>
    /// 列目录是同步 IO：桌面文件几千个时会把右键菜单卡住。先在菜单里放一条“正在查找…”，
    /// 扫完再回填；菜单中途被关掉也不要紧，下次打开会重新构建。
    /// </summary>
    private async Task PopulateMissingCandidatesAsync(
        System.Windows.Controls.MenuItem relinkParent,
        FileTile tile)
    {
        var find = relinkParent.Items.OfType<System.Windows.Controls.MenuItem>()
            .FirstOrDefault(menuItem => Equals(menuItem.Tag, "MissingFind"));
        if (find is null)
        {
            return;
        }

        find.Items.Clear();
        if (!tile.IsMissing || tile.IsShellEntry)
        {
            find.Visibility = Visibility.Collapsed;
            return;
        }

        var placeholder = new System.Windows.Controls.MenuItem
        {
            Header = "正在查找附近文件…",
            IsEnabled = false
        };
        find.Items.Add(placeholder);
        find.Visibility = Visibility.Visible;

        var mapping = tile.Mapping;
        var desktopRoot = DesktopFolderPath();
        IReadOnlyList<MissingCandidate> candidates;
        try
        {
            candidates = await Task.Run(() => MissingFileFinder.Find(mapping, desktopRoot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            candidates = [];
        }

        if (find.Items.Count == 1 && find.Items[0] == placeholder)
        {
            find.Items.Clear();
        }

        foreach (var candidate in candidates)
        {
            var menuItem = new System.Windows.Controls.MenuItem
            {
                Header = $"{Path.GetFileName(candidate.Path)}（{candidate.Reason}）",
                Tag = candidate.Path
            };
            menuItem.Click += (_, _) => ApplyRelink(tile, candidate.Path);
            find.Items.Add(menuItem);
        }

        find.Visibility = candidates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Rebuilds every tab after the shared state changed from outside this window.</summary>
    internal void RefreshAfterMappingsChanged()
    {
        ReloadItems();
        RefreshTabStripItems();
        NotifyStateChanged();
    }

    internal void ShowGoneUndo(int count, Action undo)
    {
        _undoGone = undo;
        SetOperationStatus($"已自动移除 {count} 项已失效映射");
        UndoGoneButton.Visibility = Visibility.Visible;
    }

    internal void HideGoneUndo()
    {
        _undoGone = null;
        if (UndoGoneButton is not null)
        {
            UndoGoneButton.Visibility = Visibility.Collapsed;
        }
        if (StatusText is not null
            && StatusText.Text.StartsWith("已自动移除", StringComparison.Ordinal))
        {
            StatusText.Text = string.Empty;
        }
    }

    private void UndoGone_Click(object sender, RoutedEventArgs e)
    {
        var undo = _undoGone;
        HideGoneUndo();
        undo?.Invoke();
    }

/// <summary>
    /// Redraws the tiles whose files were rewritten, the same way the desktop repaints an
    /// icon after a save. Paths that no tile in this window holds are ignored.
    /// </summary>
    public void RefreshIconsForPaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }
        var changed = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        var tiles = _items.Where(tile => changed.Contains(tile.Path)).ToArray();
        if (tiles.Length == 0)
        {
            return;
        }
        _ = ProbeTilesAsync(tiles, loadMissingIcons: false, forceReloadIcon: true);
    }

    private static string ThumbnailKeyPrefix(string path) => "filebox\0thumbnail\0" + path + "\0";

    private static string ThumbnailKeyForPath(string path)
    {
        // Explorer drops a file's cached thumbnail when its bytes change. Keyed on the path
        // alone, this cache would keep returning the bitmap it decoded the first time.
        try
        {
            var info = new FileInfo(path);
            if (info.Exists)
            {
                return ThumbnailKeyPrefix(path) + info.LastWriteTimeUtc.Ticks + "\0" + info.Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            // A path that cannot be stamped still gets a stable key.
        }
        return ThumbnailKeyPrefix(path) + "0";
    }

    /// <summary>
    /// Keeps a right-click menu above the card. While the card is expanded it sits in the topmost
    /// band, and WPF popups are ordinary windows, so the menu would otherwise open underneath it.
    /// </summary>
    private void KeepContextMenuAboveCard(System.Windows.Controls.ContextMenu menu)
    {
        if (PresentationSource.FromVisual(menu) is not System.Windows.Interop.HwndSource { Handle: var handle }
            || handle == 0)
        {
            return;
        }

        _contextMenuHandle = handle;
        // 250ms 一格：菜单只要提到最上层就保持住了，抬升是“补一刀”而不是动画，没必要
        // 每 80ms 去看一次（菜单开着的整段时间都在跑这条计时器）。
        _contextMenuTopmostTimer ??= new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _contextMenuTopmostTimer.Tick -= OnContextMenuTopmostTick;
        _contextMenuTopmostTimer.Tick += OnContextMenuTopmostTick;
        RaiseContextMenu();
        _contextMenuTopmostTimer.Start();
    }

    private void OnContextMenuTopmostTick(object? sender, EventArgs e) => RaiseContextMenu();

    /// <summary>
    /// The card just moved to the front of the topmost band, which would put it in front of its own
    /// open menu. Lift the menu again immediately so it never spends even one frame behind the card.
    /// </summary>
    protected override void OnRaisedAboveDesktop()
    {
        base.OnRaisedAboveDesktop();
        RaiseContextMenu(force: true);
    }

    /// <summary>
    /// Lifts the open menu into the topmost band while it is not there yet. Once it is there the
    /// card stops competing for the top of that band, so no per-tick raising is needed — except
    /// when the card itself was re-raised in the meantime (see <paramref name="force"/>).
    /// </summary>
    private void RaiseContextMenu(bool force = false)
    {
        var handle = _contextMenuHandle;
        if (handle == 0 || !NativeMethods.IsWindowVisible(handle))
        {
            return;
        }

        if (!force && NativeMethods.IsTopmostWindow(handle))
        {
            return;
        }

        NativeMethods.SetWindowPos(
            handle,
            DockNativeMethods.HwndTopmost,
            0, 0, 0, 0,
            NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
    }

    private void ReleaseContextMenuTopmost()
    {
        _contextMenuTopmostTimer?.Stop();
        _contextMenuHandle = 0;
    }

    /// <summary>
    /// Raised before this window moves or deletes originals, so the sweep can tell an action
    /// this app caused from a file that disappeared on its own.
    /// </summary>
    internal Action<IReadOnlyCollection<string>>? ExpectRemoval { get; set; }

    /// <summary>
    /// Removes the mappings whose originals disappeared and hands back what was taken, so the
    /// caller can offer to put them back.
    /// </summary>
    internal IReadOnlyList<(FileBoxState Box, IReadOnlyList<FileMappingService.GoneMapping> Gone)>
        TakeGoneMappings(IReadOnlyDictionary<Guid, string> gonePaths, Guid? targetBoxId = null)
    {
        var result = new List<(FileBoxState Box, IReadOnlyList<FileMappingService.GoneMapping> Gone)>();
        foreach (var tab in _tabs)
        {
            if (targetBoxId is { } onlyTabId && tab.Id != onlyTabId)
            {
                continue;
            }
            var taken = FileMappingService.TakeGone(tab, gonePaths);
            if (taken.Count > 0)
            {
                result.Add((tab, taken));
            }
        }
        if (result.Count == 0)
        {
            return result;
        }

        CaptureState();
        if (result.Any(entry => entry.Box.Id == State.Id))
        {
            ReloadItems();
            PruneSelection();
        }
        RefreshTabStripItems();
        NotifyStateChanged();
        return result;
    }
}
