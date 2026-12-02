using System.ComponentModel;

namespace Aria2Fast.Web.Services;

/// <summary>
/// The macOS background server writes its console output to desktop.log in the data directory.
/// The log is rotated to desktop.log.1 at startup once it outgrows the limit, so it stays bounded across launches.
/// </summary>
public static class DesktopLog
{
    public const string FileName = "desktop.log";
    public const long MaxBytes = 10 * 1024 * 1024;

    public static string PathIn(string dataDirectory) => Path.Combine(dataDirectory, FileName);

    /// <summary>Renames an oversized log to <c>.1</c>, replacing the older copy. Returns true when the log was rotated.</summary>
    public static bool Rotate(string path, long maxBytes = MaxBytes)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= maxBytes) return false;
            File.Move(path, path + ".1", overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// launchd opens a login item's StandardOutPath before the process starts. After rotating that file,
    /// point standard output at a fresh log so this session does not keep growing the rotated copy.
    /// Must run before anything writes to the console.
    /// </summary>
    public static void RotateInheritedOutput(string path)
    {
        if (!OperatingSystem.IsMacOS() || !Rotate(path)) return;
        try
        {
            using var log = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            MacShell.RedirectStandardOutput((int)log.SafeFileHandle.DangerousGetHandle());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { }
    }
}
