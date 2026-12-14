using System.Collections.Generic;

namespace BingLan.App.Windows;

/// <summary>
/// 图片单击即开自己的看图窗口：把当前页所有能解码的图片收集起来当相册，
/// 点哪张开哪张，左右方向键接着翻。
/// </summary>
public partial class FileBoxWindow
{
    private bool TryOpenImageViewer(FileTile tile)
    {
        if (tile.IsShellEntry || tile.IsMissing || !CanDrawThumbnail(tile.Path))
        {
            return false;
        }

        var paths = new List<string>();
        foreach (var item in _items)
        {
            if (item.IsShellEntry || item.IsMissing || !CanDrawThumbnail(item.Path))
            {
                continue;
            }

            if (!paths.Contains(item.Path))
            {
                paths.Add(item.Path);
            }
        }

        if (paths.Count == 0)
        {
            return false;
        }

        if (!paths.Contains(tile.Path))
        {
            paths.Insert(0, tile.Path);
        }

        ImageViewerWindow.ShowPaths(paths, tile.Path);
        return true;
    }
}
