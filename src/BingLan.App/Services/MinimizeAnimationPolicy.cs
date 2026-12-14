using System.IO;
using BingLan.App.Interop;
using Microsoft.Win32;

namespace BingLan.App.Services;

/// <summary>
/// 冰蓝自己画「窗口缩进 Dock 图标」的动画，所以把 Windows 自带的那套关掉——否则窗口会同时
/// 飞向底部任务栏，两个动画叠在一起。仅关闭「最小化/最大化时动画」这一项，不影响窗口淡入淡出等
/// 其他视觉效果；关闭前记一个标记，关闭 Dock 或退出程序时按原值还回去。
/// </summary>
internal static class MinimizeAnimationPolicy
{
    private const string MetricsKey = @"Control Panel\Desktop\WindowMetrics";
    private const string ValueName = "MinAnimate";
    private const string RestoreFlagFile = "minimize-animation-restore.flag";

    private static string RestoreFlagPath =>
        Path.Combine(StartupLog.DataDirectory, RestoreFlagFile);

    /// <summary>接管最小化动画：关掉 Windows 自带的，之后由 Dock 画。</summary>
    internal static void TakeOver()
    {
        try
        {
            if (ReadMinAnimate() == 0)
            {
                // 用户自己本来就是关的，不用记原值。
                return;
            }

            if (!File.Exists(RestoreFlagPath))
            {
                File.WriteAllText(RestoreFlagPath, "1");
            }

            WriteMinAnimate(0);
            DockNativeMethods.SystemParametersInfoAnimation(
                DockNativeMethods.SpiSetAnimation,
                0,
                0,
                0);
            StartupLog.Write("已关闭 Windows 自带的最小化动画，最小化交给 Dock 飞行");
        }
        catch (Exception ex)
        {
            StartupLog.Write($"关闭 Windows 最小化动画失败：{ex.Message}");
        }
    }

    /// <summary>把 Windows 自带的动画还回去（只在确实是我们关的情况下）。</summary>
    internal static void Release()
    {
        try
        {
            if (!File.Exists(RestoreFlagPath))
            {
                return;
            }

            WriteMinAnimate(1);
            DockNativeMethods.SystemParametersInfoAnimation(
                DockNativeMethods.SpiSetAnimation,
                1u,
                0,
                0);
            File.Delete(RestoreFlagPath);
            StartupLog.Write("已恢复 Windows 自带的最小化动画");
        }
        catch (Exception ex)
        {
            StartupLog.Write($"恢复 Windows 最小化动画失败：{ex.Message}");
        }
    }

    private static int ReadMinAnimate()
    {
        using var key = Registry.CurrentUser.OpenSubKey(MetricsKey);
        var raw = key?.GetValue(ValueName);
        return raw is string text && int.TryParse(text, out var value) ? value : 1;
    }

    private static void WriteMinAnimate(int value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(MetricsKey);
        key?.SetValue(ValueName, value.ToString(), RegistryValueKind.String);
    }
}