using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;

namespace BingLan.App.Interop;

/// <summary>
/// One entry of the system's recommended "open with" list for a file type, reduced to what a
/// submenu can actually launch: a display name and a concrete executable path.
/// </summary>
internal sealed class OpenWithHandler
{
    internal OpenWithHandler(string displayName, string executablePath, ImageSource? icon)
    {
        DisplayName = displayName;
        ExecutablePath = executablePath;
        Icon = icon;
    }

    internal string DisplayName { get; }
    internal string ExecutablePath { get; }
    internal ImageSource? Icon { get; }
}

internal static class OpenWithHandlerProvider
{
    private const int AssocFilterRecommended = 0x00000001;
    private const int MaximumHandlers = 10;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHAssocEnumHandlers(
        [MarshalAs(UnmanagedType.LPWStr)] string extension,
        int filter,
        [MarshalAs(UnmanagedType.Interface)] out IEnumAssocHandlers handlers);

    /// <summary>
    /// Enumerates the handlers Windows itself recommends for this file, in the same order as
    /// the system picker. Handlers that only expose a display name (packaged apps) are dropped,
    /// because this menu must be able to start the program itself; they remain reachable
    /// through "选择其他应用…".
    /// </summary>
    internal static IReadOnlyList<OpenWithHandler> GetHandlers(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return [];
        }

        var extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension))
        {
            return [];
        }

        try
        {
            if (SHAssocEnumHandlers(extension, AssocFilterRecommended, out var enumerator) != 0
                || enumerator is null)
            {
                return [];
            }

            var handlers = new List<OpenWithHandler>(MaximumHandlers);
            var buffer = new IAssocHandler[1];
            while (handlers.Count < MaximumHandlers
                   && enumerator.Next(1, buffer, out var fetched) == 0
                   && fetched == 1)
            {
                var handler = buffer[0];
                Array.Clear(buffer, 0, 1);
                if (handler is null)
                {
                    continue;
                }

                var executable = ReadString((out nint value) => handler.GetName(out value));
                if (executable.Length == 0
                    || !Path.IsPathFullyQualified(executable)
                    || !File.Exists(executable))
                {
                    continue;
                }

                var displayName = ReadString((out nint value) => handler.GetUIName(out value));
                if (displayName.Length == 0)
                {
                    displayName = Path.GetFileNameWithoutExtension(executable);
                }

                handlers.Add(new OpenWithHandler(displayName, executable, ReadIcon(handler, executable)));
            }

            return handlers;
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException
            or InvalidCastException or ArgumentException)
        {
            return [];
        }
    }

    private delegate int StringGetter(out nint value);

    private static string ReadString(StringGetter read)
    {
        var buffer = nint.Zero;
        if (read(out buffer) != 0 || buffer == 0)
        {
            return string.Empty;
        }

        try
        {
            return Marshal.PtrToStringUni(buffer) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeCoTaskMem(buffer);
        }
    }

    private static ImageSource? ReadIcon(IAssocHandler handler, string executable)
    {
        var location = nint.Zero;
        int index = 0;
        if (handler.GetIconLocation(out location, out index) != 0 || location == 0)
        {
            return ShellIconProvider.GetIcon(executable);
        }

        string iconLocation;
        try
        {
            iconLocation = Marshal.PtrToStringUni(location) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeCoTaskMem(location);
        }

        // Packaged handlers report their icon as "@{PackageFullName?}" which only the shell
        // can resolve; falling back to the executable keeps the menu usable either way.
        if (iconLocation.Length == 0 || iconLocation.StartsWith("@", StringComparison.Ordinal))
        {
            return ShellIconProvider.GetIcon(executable);
        }

        var iconPath = Environment.ExpandEnvironmentVariables(iconLocation.Trim('"'));
        if (!File.Exists(iconPath))
        {
            return ShellIconProvider.GetIcon(executable);
        }

        return ShellIconProvider.GetLocalIconResource(iconPath, index)
               ?? ShellIconProvider.GetIcon(iconPath);
    }
}

/// <summary>
/// Only the read-only members are declared on purpose: invoking a handler through
/// <c>IAssocHandler::Invoke</c> crashes inside the shell on this build, so the card launches
/// the handler's executable directly instead.
/// </summary>
[ComImport]
[Guid("f04061ac-1659-4a3f-a954-775aa57fc083")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAssocHandler
{
    [PreserveSig]
    int GetName(out nint name);

    [PreserveSig]
    int GetUIName(out nint uiName);

    [PreserveSig]
    int GetIconLocation(out nint path, out int index);
}

[ComImport]
[Guid("973810ae-9599-4b88-9e4d-6ee98c9552da")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IEnumAssocHandlers
{
    [PreserveSig]
    int Next(
        int count,
        [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.Interface, SizeParamIndex = 0)]
        IAssocHandler[] handlers,
        out int fetched);
}
