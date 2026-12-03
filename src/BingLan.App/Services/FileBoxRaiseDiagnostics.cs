using System.Globalization;
using System.IO;
using System.Text;

namespace BingLan.App.Services;

/// <summary>
/// Field diagnostics for the "expanded file box got covered" reports: records, once per second
/// per box, every input the stacking decision uses, so a still-open box that lost the topmost
/// band can be explained after the fact instead of guessed at. Writes raise-diag.log next to
/// the other state files; nothing is uploaded.
/// </summary>
internal static class FileBoxRaiseDiagnostics
{
    private const long MaxBytes = 1024 * 1024;

    private static readonly object Gate = new();
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BingLanWidgets",
        "raise-diag.log");

    internal static void Log(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var line = string.Format(
            CultureInfo.InvariantCulture,
            "{0:MM-dd HH:mm:ss.fff}  {1}{2}",
            DateTime.Now,
            message,
            Environment.NewLine);

        lock (Gate)
        {
            try
            {
                var directory = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxBytes)
                {
                    File.Move(LogPath, LogPath + ".prev", overwrite: true);
                }

                File.AppendAllText(LogPath, line, Encoding.UTF8);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine($"raise-diag 写入失败：{exception.Message}");
            }
        }
    }
}
