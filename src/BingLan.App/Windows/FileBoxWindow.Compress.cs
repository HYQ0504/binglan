using System.IO;
using System.IO.Compression;
using System.Windows;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

/// <summary>
/// 右键“压缩为 ZIP”：就地生成压缩包，不移动原文件。
/// 单个文件 → 同名 .zip；单个文件夹 → 含该文件夹目录的 .zip；多选 → “压缩文件.zip”。
/// </summary>
public sealed partial class FileBoxWindow
{
    private bool _compressing;

    private void CompressTile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FileTile tile
            || tile.IsShellEntry || tile.IsMissing)
        {
            return;
        }

        CompressPathsAsync([tile.Path]);
    }

    private void BatchCompress_Click(object sender, RoutedEventArgs e)
    {
        var paths = SelectedTiles()
            .Where(tile => !tile.IsShellEntry && !tile.IsMissing)
            .Select(tile => tile.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (paths.Length > 0)
        {
            CompressPathsAsync(paths);
        }
    }

    private async void CompressPathsAsync(string[] paths)
    {
        if (_compressing || paths.Length == 0)
        {
            return;
        }

        var target = BuildArchivePath(paths);
        if (target is null)
        {
            StatusText.Text = "无法确定压缩包位置，可能没有写入权限";
            return;
        }

        _compressing = true;
        StatusText.Text = paths.Length == 1
            ? "正在压缩…"
            : $"正在压缩 {paths.Length} 个项目…";
        string? created = null;
        try
        {
            // Handing a count to the status line every so often: a big folder looks frozen
            // otherwise, and "how far along is it" is the only thing the user can ask.
            var lastReported = 0L;
            void Report(int processed)
            {
                var now = Environment.TickCount64;
                if (processed > 0 && now - lastReported < 100)
                {
                    return;
                }

                lastReported = now;
                Dispatcher.BeginInvoke(new Action(() =>
                    StatusText.Text = $"正在压缩… 已处理 {processed} 个文件"));
            }

            await Task.Run(() => CreateArchive(paths, target, Report));
            created = target;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or InvalidDataException)
        {
            StatusText.Text = $"压缩失败：{exception.Message}";
        }
        catch (Exception exception)
        {
            // Compressing is the one place a stray exception still leaves the window usable;
            // escaping a void handler would take the whole app down instead.
            Services.RuntimeDiagnostics.Record("FileBox.Compress", exception.ToString());
            StatusText.Text = $"压缩失败：{exception.Message}";
        }
        finally
        {
            _compressing = false;
        }

        if (created is null)
        {
            ReloadItems();
            return;
        }

        // The archive is the file the user just made, so it joins this box right away (and is
        // pulled out of any other box that picked it up). Looking for it elsewhere would be a
        // step backwards.
        var added = await AddMappingsAsync([created]);
        ReloadItems();
        var shown = FocusCompressedArchive(created);
        var name = Path.GetFileName(created);
        StatusText.Text = shown
            ? added > 0
                ? $"已压缩为“{name}”，已放进本盒"
                : $"已压缩为“{name}”，本盒已有"
            : $"已压缩为“{name}”（当前筛选看不到它，清掉筛选即可）";
    }

    /// <summary>
    /// Selects the tile for a path and scrolls it into view; false when the current filter
    /// hides it, so the caller can say why the user cannot see it.
    /// </summary>
    private bool FocusCompressedArchive(string path)
    {
        var normalized = FileMappingService.NormalizePath(path);
        var tile = _items.FirstOrDefault(item => string.Equals(
            FileMappingService.NormalizePath(item.Mapping.Path), normalized, StringComparison.OrdinalIgnoreCase));
        if (tile is null)
        {
            return false;
        }

        _selectedIds.Clear();
        _selectedIds.Add(tile.Mapping.Id);
        _selectionAnchor = tile.Mapping.Id;
        SyncSelectionVisuals();
        UpdateSelectionSourceStatus();
        FileList.UpdateLayout();
        if (FileList.ItemContainerGenerator.ContainerFromItem(tile) is FrameworkElement container)
        {
            container.BringIntoView();
        }

        return true;
    }

    /// <summary>压缩包的落点：第一条项目的所在目录；同名文件自动加 (2)(3) 后缀。</summary>
    private static string? BuildArchivePath(IReadOnlyList<string> paths)
    {
        var first = paths[0];
        var directory = Directory.Exists(first)
            ? Path.GetDirectoryName(first.TrimEnd(Path.DirectorySeparatorChar))
            : Path.GetDirectoryName(first);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return null;
        }

        var baseName = paths.Count == 1
            ? Directory.Exists(first)
                ? new DirectoryInfo(first.TrimEnd(Path.DirectorySeparatorChar)).Name
                : Path.GetFileNameWithoutExtension(first)
            : "压缩文件";
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "压缩文件";
        }

        var candidate = Path.Combine(directory, baseName + ".zip");
        for (var index = 2; File.Exists(candidate) && index < 1000; index++)
        {
            candidate = Path.Combine(directory, $"{baseName} ({index}).zip");
        }

        return candidate;
    }

    private static void CreateArchive(IReadOnlyList<string> paths, string archivePath, Action<int>? progress)
    {
        // 先写临时文件再改名，压到一半失败不会留下半个 zip。
        var temp = archivePath + ".tmp";
        if (File.Exists(temp))
        {
            File.Delete(temp);
        }

        var processed = 0;
        progress?.Invoke(processed);
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach (var path in paths)
            {
                if (Directory.Exists(path))
                {
                    var root = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    var rootName = Path.GetFileName(root);
                    var rootParent = Path.GetDirectoryName(root) ?? root;
                    foreach (var file in Directory.EnumerateFiles(root, "*", SubdirectoryOptions))
                    {
                        var relative = Path.GetRelativePath(rootParent, file).Replace('\\', '/');
                        var entryName = string.IsNullOrEmpty(rootName) ? Path.GetFileName(file) : relative;
                        archive.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
                        processed++;
                        progress?.Invoke(processed);
                    }
                }
                else if (File.Exists(path))
                {
                    archive.CreateEntryFromFile(path, Path.GetFileName(path), CompressionLevel.Optimal);
                    processed++;
                    progress?.Invoke(processed);
                }
            }
        }

        File.Move(temp, archivePath, overwrite: true);
    }

    private bool IsCompressMenuItemEnabled(FileTile? tile) =>
        !_compressing && tile is { IsShellEntry: false, IsMissing: false };

    /// <summary>跳过隐藏、系统文件和链接点：链接点会把同一个目录算两次，甚至绕成圈。</summary>
    private static readonly EnumerationOptions SubdirectoryOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
    };
}

