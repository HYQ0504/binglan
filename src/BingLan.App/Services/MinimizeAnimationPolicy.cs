using System.IO;
using System.Runtime.InteropServices;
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

    // 只写注册表、或者调用 SystemParametersInfo 时不广播，Explorer 和 DWM 不会刷新，
    // 系统那套「窗口缩向任务栏按钮」的动画照旧在跑，和自绘的飞行叠在一起——看起来就像
    // 窗口往底部任务栏飞。必须带上 UPDATEINIFILE | SENDCHANGE。
    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;
    private const uint SpifNotify = SpifUpdateIniFile | SpifSendChange;

    private static string RestoreFlagPath =>
        Path.Combine(StartupLog.DataDirectory, RestoreFlagFile);

    /// <summary>接管最小化动画：关掉 Windows 自带的，之后由 Dock 画。</summary>
    internal static void TakeOver()
    {
        try
        {
            // 注册表里可能早就是 0，但系统层的开关未必同步：之前有版本只认注册表就提前退出，
            // 结果 SPI 那边还开着，Explorer 照旧做「缩向任务栏按钮」的动画。所以现在每次启动
            // 都无条件对齐一遍，注册表只用来判断「是不是我们自己关的」，方便退出时还回去。
            if (ReadMinAnimate() != 0 && !File.Exists(RestoreFlagPath))
            {
                File.WriteAllText(RestoreFlagPath, "1");
            }

            WriteMinAnimate(0);
            DockNativeMethods.SystemParametersInfoAnimation(
                DockNativeMethods.SpiSetAnimation,
                0,
                0,
                SpifNotify);
            StartupLog.Write($"已关闭 Windows 自带的最小化动画，最小化交给 Dock 飞行（回读：{(ReadSystemAnimation() ? "仍开" : "已关")}）");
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
                SpifNotify);
            File.Delete(RestoreFlagPath);
            StartupLog.Write($"已恢复 Windows 自带的最小化动画（回读：{(ReadSystemAnimation() ? "开" : "关")}）");
        }
        catch (Exception ex)
        {
            StartupLog.Write($"恢复 Windows 最小化动画失败：{ex.Message}");
        }
    }

    /// <summary>回读系统当前的「最小化/最大化动画」开关，用来确认广播真的生效了。</summary>
    private static bool ReadSystemAnimation()
    {
        var buffer = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(buffer, 1);
            var ok = DockNativeMethods.SystemParametersInfoAnimation(
                DockNativeMethods.SpiGetAnimation,
                0,
                buffer,
                0);
            // 读失败时按「还开着」算，免得日志把没关掉的情况报成已关。
            return !ok || Marshal.ReadInt32(buffer) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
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