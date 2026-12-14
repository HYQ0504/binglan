using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BingLan.App.Interop;

internal static class NativeMethods
{
    internal const int WmDeviceChange = 0x0219;
    internal const long DbtDevNodesChanged = 0x0007;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    internal const long WsExNoRedirectionBitmap = 0x00200000L;
    internal const int DwmwaUseHostBackdropBrush = 17;
    internal delegate nint WindowProcedure(nint hwnd, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WindowClass
    {
        internal uint Size, Style;
        internal WindowProcedure Procedure;
        internal int ClassExtra, WindowExtra;
        internal nint Instance, Icon, Cursor, Background;
        internal string? Menu, Name;
        internal nint SmallIcon;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern ushort RegisterClassEx(ref WindowClass windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern nint CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, nint owner, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    internal static extern nint DefWindowProc(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyWindow(nint hwnd);
    internal const int WmSize = 0x0005;
    internal const int WmShowWindow = 0x0018;
    internal const int WmSettingChange = 0x001A;
    internal const int SpiSetWorkArea = 0x002F;
    internal const int WmWindowPosChanging = 0x0046;
    internal const int WmWindowPosChanged = 0x0047;
    internal const int WmNcCalcSize = 0x0083;
    internal const int WmNcHitTest = 0x0084;
    internal const int WmThemeChanged = 0x031A;
    internal const int WmDwmCompositionChanged = 0x031E;

    internal const int SizeMinimized = 1;

    internal const int HtTransparent = -1;
    internal const int HtClient = 1;

    internal const int GwlStyle = -16;
    internal const long WsChild = 0x40000000;
    internal const int GwlExStyle = -20;

    internal const long WsCaption = 0x00C00000L;
    internal const long WsPopup = 0x80000000L;
    internal const long WsThickFrame = 0x00040000L;
    internal const long WsMaximizeBox = 0x00010000L;
    internal const long WsExAcceptFiles = 0x00000010L;
    internal const long WsExToolWindow = 0x00000080L;
    internal const long WsExAppWindow = 0x00040000L;
    internal const long WsExLayered = 0x00080000L;
    internal const long WsExNoActivate = 0x08000000L;
    internal const long WsExTopmost = 0x00000008L;
    internal const long WsExTransparent = 0x00000020L;

    internal const uint LwaColorKey = 0x00000001;
    internal const uint LwaAlpha = 0x00000002;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetLayeredWindowAttributes(
        nint hwnd,
        out uint crKey,
        out byte bAlpha,
        out uint dwFlags);

    internal const uint SwpNoSize = 0x0001;
    internal const uint SwpNoMove = 0x0002;
    internal const uint SwpNoZOrder = 0x0004;
    internal const uint SwpNoActivate = 0x0010;
    internal const uint SwpAsyncWindowPos = 0x4000;
    internal const uint SwpFrameChanged = 0x0020;
    internal const uint SwpShowWindow = 0x0040;
    internal const uint SwpHideWindow = 0x0080;

    internal const int DwmwaNcRenderingPolicy = 2;
    internal const int DwmwaCloaked = 14;
    internal const int DwmwaWindowCornerPreference = 33;
    internal const int DwmwaBorderColor = 34;
    internal const int DwmwaSystemBackdropType = 38;
    internal const int DwmwaUseImmersiveDarkMode = 20;
    internal const int DwmWindowCornerDoNotRound = 1;
    internal const int DwmWindowCornerRound = 2;
    internal const int DwmNcRenderingDisabled = 1;
    internal const int DwmColorNone = unchecked((int)0xFFFFFFFE);
    internal const int DwmSystemBackdropNone = 1;
    internal const int DwmSystemBackdropMainWindow = 2;
    internal const int DwmSystemBackdropTransientWindow = 3;

    internal const uint DwmTnpRectDestination = 0x00000001;
    internal const uint DwmTnpRectSource = 0x00000002;
    internal const uint DwmTnpOpacity = 0x00000004;
    internal const uint DwmTnpVisible = 0x00000008;
    internal const uint DwmTnpSourceClientAreaOnly = 0x00000010;

    internal const int SwHide = 0;

    [StructLayout(LayoutKind.Sequential)]
    internal struct DwmSize
    {
        internal int Width;
        internal int Height;
    }

    // dwmapi.h wraps all structs in #include <pshpack1.h>; Pack = 1 is required so
    // fVisible sits at byte offset 37 instead of 40 on x64.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct DwmThumbnailProperties
    {
        internal uint Flags;
        internal DockNativeMethods.NativeRect Destination;
        internal DockNativeMethods.NativeRect Source;
        internal byte Opacity;
        [MarshalAs(UnmanagedType.Bool)]
        internal bool Visible;
        [MarshalAs(UnmanagedType.Bool)]
        internal bool SourceClientAreaOnly;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Margins
    {
        internal int Left;
        internal int Right;
        internal int Top;
        internal int Bottom;
    }

    internal const uint FoDelete = 0x0003;
    internal const ushort FofSilent = 0x0004;
    internal const ushort FofNoConfirmation = 0x0010;
    internal const ushort FofAllowUndo = 0x0040;
    internal const ushort FofNoErrorUi = 0x0400;
    internal const ushort FofWantNukeWarning = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ShFileOperation
    {
        internal nint Window;
        internal uint Function;
        internal string From;
        internal string? To;
        internal ushort Flags;
        [MarshalAs(UnmanagedType.Bool)]
        internal bool AnyOperationsAborted;
        internal nint NameMappings;
        internal string? ProgressTitle;
    }

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    internal static extern int SHFileOperation(ref ShFileOperation operation);

    // OPENASINFO for SHOpenWithDialog: OAIF_EXEC runs the chosen app on the file.
    // 结构与 SHOpenWithDialog 声明统一放在文件末尾（官方 v1.3.0 那处带 MarshalAs 的版本）。
    internal const int OpenAsExec = 0x4;
    // HRESULT_FROM_WIN32(ERROR_CANCELLED): the user closed the dialog.
    internal const int OpenAsCancelled = unchecked((int)0x800704C7);

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowPos
    {
        internal nint Window;
        internal nint InsertAfter;
        internal int X;
        internal int Y;
        internal int Cx;
        internal int Cy;
        internal uint Flags;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    internal static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    internal static extern nint SetWindowLongPtr(nint window, int index, nint newValue);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPos(
        nint window,
        nint insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern nint BeginDeferWindowPos(int windowCount);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern nint DeferWindowPos(
        nint batch, nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EndDeferWindowPos(nint batch);

    internal const uint GwHwndNext = 2;

    internal const uint GwHwndPrev = 3;

    internal const uint GwOwner = 4;

    [DllImport("user32.dll")]
    internal static extern nint GetWindow(nint window, uint command);

    internal static nint GetWindowAboveInBand(nint window, bool topmost)
    {
        if (window == 0 || !DockNativeMethods.IsWindow(window) || IsTopmostWindow(window) != topmost)
        {
            return DockNativeMethods.HwndBottom;
        }

        var above = GetWindow(window, GwHwndPrev);
        return above != 0 && IsTopmostWindow(above) == topmost
            ? above
            : topmost ? DockNativeMethods.HwndTopmost : DockNativeMethods.HwndTop;
    }

    internal static bool IsTopmostWindow(nint window) =>
        (GetExStyleOf(window) & WsExTopmost) != 0;

    /// <summary>Whether <paramref name="window"/> sits above <paramref name="reference"/> in the Z order.</summary>
    internal static bool IsWindowAbove(nint window, nint reference)
    {
        if (window == 0 || reference == 0)
        {
            return false;
        }

        var cursor = window;
        for (var depth = 0; depth < 128 && cursor != 0; depth++)
        {
            if (cursor == reference)
            {
                return true;
            }

            cursor = GetWindow(cursor, GwHwndPrev);
        }

        return false;
    }

    internal const int SwShowNoActivate = 4;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowVisible(nint window);

    internal static long GetExStyleOf(nint window) => GetWindowLongPtr(window, GwlExStyle);

    // Controls inside a window (toolbar buttons, list items) raise the same object
    // events as top-level windows. A destroyed window reads as not a child.
    internal static bool IsChildWindow(nint window) => ((long)GetWindowLongPtr(window, GwlStyle) & WsChild) != 0;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern nint FindWindowW(string className, string? windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern nint FindWindowExW(
        nint parentWindow,
        nint childAfter,
        string? className,
        string? windowName);

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);

    internal delegate bool EnumWindowsProc(nint window, nint parameter);

    public delegate void WinEventProc(
        nint hook, uint eventType, nint window, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    internal static extern nint SetWinEventHook(
        uint eventMin,
        uint eventMax,
        nint module,
        WinEventProc callback,
        uint processId,
        uint threadId,
        uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll")]
    internal static extern int SetWindowRgn(nint window, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("gdi32.dll")]
    internal static extern nint CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeleteObject(nint handle);

    // 抓窗口画面用（最小化飞行动画把窗口整体缩向 Dock 图标）：
    // 离屏 DC + PrintWindow(PW_RENDERFULLCONTENT) 才能拿到 DWM 合成后的内容。
    internal const uint PwRenderFullContent = 0x00000002;

    [DllImport("user32.dll")]
    internal static extern nint GetDC(nint window);

    [DllImport("user32.dll")]
    internal static extern int ReleaseDC(nint window, nint dc);

    [DllImport("gdi32.dll")]
    internal static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll")]
    internal static extern nint CreateCompatibleBitmap(nint dc, int width, int height);

    [DllImport("gdi32.dll")]
    internal static extern nint SelectObject(nint dc, nint obj);

    [DllImport("gdi32.dll")]
    internal static extern bool DeleteDC(nint dc);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PrintWindow(nint window, nint dc, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(nint window, out WindowRect rect);

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowRect
    {
        internal int Left, Top, Right, Bottom;
    }

    /// <summary>
    /// Restricts a Win32 window's region to <paramref name="localRegion"/>, or clears the region
    /// when <paramref name="localRegion"/> is null. Safely frees the GDI region if Windows rejects it.
    /// </summary>
    internal static bool ApplyWindowRegion(nint window, BingLan.Core.Dock.PixelRect? localRegion)
    {
        if (window == 0)
        {
            return false;
        }
        if (localRegion is not { HasArea: true } rect)
        {
            return SetWindowRgn(window, 0, true) != 0;
        }
        var hrgn = CreateRectRgn(rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (hrgn == 0)
        {
            return false;
        }
        if (SetWindowRgn(window, hrgn, true) == 0)
        {
            DeleteObject(hrgn);
            return false;
        }
        return true;
    }

    [DllImport("dwmapi.dll")]
    internal static extern int DwmExtendFrameIntoClientArea(
        nint window,
        ref Margins margins);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmSetWindowAttribute(
        nint window,
        int attribute,
        ref int value,
        int valueSize);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmGetWindowAttribute(
        nint window,
        int attribute,
        out int value,
        int valueSize);

    internal const uint SpiGetDeskWallpaper = 0x0073;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SystemParametersInfoW(
        uint action,
        uint param,
        System.Text.StringBuilder value,
        uint winIni);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ShowWindowAsync(nint hWnd, int nCmdShow);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmIsCompositionEnabled(
        [MarshalAs(UnmanagedType.Bool)] out bool enabled);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmRegisterThumbnail(
        nint destination,
        nint source,
        out nint thumbnail);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmUnregisterThumbnail(nint thumbnail);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmQueryThumbnailSourceSize(
        nint thumbnail,
        out DwmSize size);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmUpdateThumbnailProperties(
        nint thumbnail,
        ref DwmThumbnailProperties properties);

    /// <summary>
    /// Whether DWM cloaks the window (suspended UWP hosts and similar stay
    /// IsWindowVisible while being fully off screen), or false when the attribute
    /// is unavailable on the current Windows build.
    /// </summary>
    internal static bool IsWindowCloaked(nint window) =>
        DwmGetWindowAttribute(window, DwmwaCloaked, out int cloaked, sizeof(int)) == 0
        && cloaked != 0;

    // OAIF_ALLOW_REGISTRATION | OAIF_EXEC: the user may pick any installed app, and picking
    // one opens the file right away instead of only writing the association.
    internal const int OpenAsAllowRegistrationAndExec = 0x00000001 | 0x00000004;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct OpenAsInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        internal string File;
        [MarshalAs(UnmanagedType.LPWStr)]
        internal string? Class;
        internal int Flags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern int SHOpenWithDialog(nint owner, ref OpenAsInfo info);
}
