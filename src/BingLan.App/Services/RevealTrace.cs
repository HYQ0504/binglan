using System;
using System.IO;
using System.Linq;

namespace BingLan.App.Services;

/// <summary>
/// Temporary diagnostic: records who asks for the fully hidden native taskbar to be
/// revealed, with the calling stack, so an unexpected periodic reveal can be traced
/// back to its trigger.
/// </summary>
internal static class RevealTrace
{
    private const long MaxBytes = 256 * 1024;
    private static readonly object Gate = new();
    private static string? _path;

    internal static void Write(string tag)
    {
        try
        {
            _path ??= Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BingLanWidgets",
                "trace-reveal.log");

            var stack = new System.Diagnostics.StackTrace(1, false);
            var frames = stack.GetFrames()
                .Take(14)
                .Select(frame => frame.GetMethod() is { } method
                    ? (method.DeclaringType?.Name ?? "?") + "." + method.Name
                    : "?");
            var line = $"{DateTime.Now:HH:mm:ss.fff} {tag} | {string.Join(" <- ", frames)}{Environment.NewLine}";
            lock (Gate)
            {
                var info = new FileInfo(_path);
                if (info.Exists && info.Length > MaxBytes)
                {
                    File.Move(_path, _path + ".prev", overwrite: true);
                }

                File.AppendAllText(_path, line);
            }
        }
        catch
        {
            // Diagnostics must never affect behaviour.
        }
    }
}
