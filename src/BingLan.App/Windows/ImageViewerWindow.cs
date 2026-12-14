using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BingLan.App.Interop;

namespace BingLan.App.Windows;

/// <summary>
/// 全屏看图：收纳盒里点一张图直接开，左右方向键翻页，Esc 关闭。
/// 只读原文件、不写回，滚轮也能翻；窗口置顶，看完即关。
/// </summary>
internal sealed class ImageViewerWindow : Window
{
    private const int DecodePixels = 2400;

    private static ImageViewerWindow? _current;

    private readonly List<string> _paths;
    private readonly Image _image = new()
    {
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _title = new();
    private readonly TextBlock _position = new();
    private int _index;

    private ImageViewerWindow(IReadOnlyList<string> paths, string currentPath)
    {
        _paths = [.. paths];
        _index = Math.Max(0, _paths.IndexOf(currentPath));

        Title = "看图";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;
        ShowInTaskbar = false;
        Topmost = true;
        Background = new SolidColorBrush(Color.FromArgb(0xF4, 0x10, 0x11, 0x13));
        Foreground = Brushes.White;
        Cursor = Cursors.Arrow;
        UseLayoutRounding = true;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);

        var caption = new Grid
        {
            Height = 44,
            Margin = new Thickness(24, 0, 24, 12),
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        caption.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        caption.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _title.FontSize = 15;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.VerticalAlignment = VerticalAlignment.Center;
        _title.Opacity = 0.92;
        caption.Children.Add(_title);

        _position.FontSize = 12;
        _position.Opacity = 0.62;
        _position.VerticalAlignment = VerticalAlignment.Center;
        _position.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(_position, 1);
        caption.Children.Add(_position);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(new Border { Margin = new Thickness(24, 24, 24, 56), Child = _image });
        root.Children.Add(caption);
        Content = root;

        PreviewKeyDown += OnViewerKeyDown;
        MouseLeftButtonDown += OnViewerMouseDown;
        MouseWheel += OnViewerMouseWheel;

        ShowCurrent();
    }

    internal static void ShowPaths(IReadOnlyList<string> paths, string currentPath)
    {
        if (paths.Count == 0)
        {
            return;
        }

        if (_current is { } existing)
        {
            existing._paths.Clear();
            existing._paths.AddRange(paths);
            existing._index = Math.Max(0, existing._paths.IndexOf(currentPath));
            existing.Activate();
            existing.ShowCurrent();
            return;
        }

        var viewer = new ImageViewerWindow(paths, currentPath);
        viewer.Closed += (_, _) =>
        {
            if (ReferenceEquals(_current, viewer))
            {
                _current = null;
            }
        };
        _current = viewer;
        viewer.Show();
    }

    private void ShowCurrent()
    {
        if (_paths.Count == 0)
        {
            Close();
            return;
        }

        _index = Math.Clamp(_index, 0, _paths.Count - 1);
        var path = _paths[_index];
        var name = Path.GetFileName(path);
        _title.Text = name;
        _title.ToolTip = path;
        _position.Text = _paths.Count > 1
            ? $"{_index + 1} / {_paths.Count}　← → 翻页　Esc 关闭"
            : "Esc 关闭";

        var image = LoadImage(path);
        if (image is null)
        {
            _image.Source = null;
            _title.Text = $"{name}（打不开这张图）";
            return;
        }

        _image.Source = image;
    }

    private static ImageSource? LoadImage(string path)
    {
        try
        {
            return ShellIconProvider.LoadRasterImageFile(path, DecodePixels, cropToSquare: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private void Step(int delta)
    {
        if (_paths.Count < 2)
        {
            return;
        }

        _index = (_index + delta + _paths.Count) % _paths.Count;
        ShowCurrent();
    }

    private void OnViewerKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                Close();
                break;
            case Key.Left:
            case Key.PageUp:
                e.Handled = true;
                Step(-1);
                break;
            case Key.Right:
            case Key.PageDown:
            case Key.Space:
                e.Handled = true;
                Step(1);
                break;
            case Key.Home:
                e.Handled = true;
                _index = 0;
                ShowCurrent();
                break;
            case Key.End:
                e.Handled = true;
                _index = _paths.Count - 1;
                ShowCurrent();
                break;
        }
    }

    private void OnViewerMouseDown(object sender, MouseButtonEventArgs e)
    {
        // 左半屏上一张、右半屏下一张，双击关闭；鼠标不动就能翻完整个相册。
        if (e.ClickCount >= 2)
        {
            Close();
            return;
        }

        Step(e.GetPosition(this).X < ActualWidth / 2 ? -1 : 1);
    }

    private void OnViewerMouseWheel(object sender, MouseWheelEventArgs e)
    {
        Step(e.Delta > 0 ? -1 : 1);
        e.Handled = true;
    }
}
