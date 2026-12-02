namespace Aria2Fast.Web.Services;

public static class DesktopDialogs
{
    public static bool HasTerminal =>
        !Console.IsInputRedirected || !Console.IsOutputRedirected || !Console.IsErrorRedirected;

    public static void ShowError(string title, string message)
    {
        if (OperatingSystem.IsWindows()) WindowsShell.ShowErrorBox(title, message);
        else if (OperatingSystem.IsMacOS()) MacShell.ShowErrorDialog(title, message);
    }
}
