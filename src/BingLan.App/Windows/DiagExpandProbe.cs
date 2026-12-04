using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace BingLan.App.Windows;

/// <summary>
/// 临时诊断（只在设置了 BINGLAN_DIAG_EXPAND 环境变量时生效）：
/// 启动 8 秒后自动把第一个折叠的收纳盒展开，1.2 秒后再折回去，
/// 同时记录名称文字在展开动画期间与稳定后的设备像素对齐情况。
/// 用于排查“刚打开收纳盒时名称文字糊一下”。正式发布前删除。
/// </summary>
internal static class DiagExpandProbe
{
    private static readonly List<WeakReference<FileBoxWindow>> Boxes = [];
    private static readonly List<WeakReference<TrimmedTextBlock>> Names = [];
    private static bool _armed;
    private static int _renderBudget = 4000;
    private static readonly DateTime Start = DateTime.Now;

    internal static bool Enabled =>
        Environment.GetEnvironmentVariable("BINGLAN_DIAG_EXPAND") is { Length: > 0 };

    internal static void Register(FileBoxWindow box)
    {
        Boxes.Add(new WeakReference<FileBoxWindow>(box));
        if (_armed || !Enabled)
        {
            return;
        }

        _armed = true;
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(8)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Expand();
        };
        timer.Start();
        Log($"armed, expand in 8s");
    }

    internal static void RegisterName(TrimmedTextBlock name)
    {
        if (!Enabled)
        {
            return;
        }

        Names.Add(new WeakReference<TrimmedTextBlock>(name));
    }

    /// <summary>名称控件每次绘制时调用，记录它在设备像素上的落点是否对齐整数。</summary>
    internal static void LogRender(TrimmedTextBlock name)
    {
        if (!Enabled || _renderBudget <= 0)
        {
            return;
        }

        _renderBudget--;
        try
        {
            var p = name.PointToScreen(new Point(0, 0));
            var fx = p.X - Math.Floor(p.X);
            var fy = p.Y - Math.Floor(p.Y);
            Log(string.Create(
                CultureInfo.InvariantCulture,
                $"render t={(long)ElapsedMs()}ms screen=({p.X:F2},{p.Y:F2}) frac=({fx:F2},{fy:F2}) size=({name.RenderSize.Width:F2}x{name.RenderSize.Height:F2})"));
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static void Expand()
    {
        foreach (var weak in Boxes)
        {
            if (!weak.TryGetTarget(out var box) || !box.IsLoaded)
            {
                continue;
            }

            Log($"expand start, collapsed={box.State.IsCollapsed}, height={box.Height:F1}");
            var move = Environment.GetEnvironmentVariable("BINGLAN_DIAG_MOVE");
            if (move is { Length: > 0 })
            {
                var parts = move.Split(',');
                if (parts.Length == 2
                    && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var mx)
                    && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var my))
                {
                    box.Left = mx;
                    box.Top = my;
                    Log($"moved to {mx},{my}");
                }
            }
            box.SetCollapsed(false, animate: true);
            var t1 = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(320) };
            t1.Tick += (_, _) =>
            {
                t1.Stop();
                Log($"after 320ms, height={box.Height:F1}");
            };
            t1.Start();
            var t2 = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1200) };
            t2.Tick += (_, _) =>
            {
                t2.Stop();
                Log($"after 1200ms, height={box.Height:F1}, collapse now");
                box.SetCollapsed(true, animate: false);
            };
            t2.Start();
            return;
        }
    }

    private static double ElapsedMs() => (DateTime.Now - Start).TotalMilliseconds;

    private static void Log(string message)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BingLanWidgets");
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, "expand-diag.log"),
                string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:HH:mm:ss.fff}  {message}\n"));
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
