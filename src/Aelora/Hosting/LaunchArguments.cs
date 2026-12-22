using Aelora.Services;

namespace Aelora.Hosting;

/// <summary>The switches desktop launches use (autostart, the macOS launcher and server roles, the updater's hand-off); the rest goes to the ASP.NET Core host.</summary>
public sealed record LaunchArguments(bool AutoStart, bool Server, bool ExplicitLauncher, bool Detached, string? UpdatedFrom, string[] HostArgs)
{
    public static LaunchArguments Parse(string[] args, bool mac)
    {
        var autoStart = args.Contains("--autostart", StringComparer.OrdinalIgnoreCase);
        var server = mac && args.Contains(MacDesktopLauncher.ServerArgument, StringComparer.OrdinalIgnoreCase);
        var explicitLauncher = mac && args.Contains(MacDesktopLauncher.LauncherArgument, StringComparer.OrdinalIgnoreCase);
        var detached = server && args.Contains(MacDesktopLauncher.ChildArgument, StringComparer.OrdinalIgnoreCase);
        // Set by the installer: the page that started the update reloads itself, so the restarted version need not open another tab.
        var updatedFromIndex = Array.FindIndex(args, arg => arg.Equals(UpdateInstaller.UpdatedFromArgument, StringComparison.OrdinalIgnoreCase));
        var updatedFrom = updatedFromIndex >= 0 && updatedFromIndex + 1 < args.Length ? args[updatedFromIndex + 1] : null;
        var hostArgs = args.Where((arg, index) => !arg.Equals("--autostart", StringComparison.OrdinalIgnoreCase) &&
            (updatedFromIndex < 0 || index != updatedFromIndex && index != updatedFromIndex + 1) &&
            (!mac || !IsMacLaunchArgument(arg))).ToArray();
        return new(autoStart, server, explicitLauncher, detached, updatedFrom, hostArgs);
    }

    private static bool IsMacLaunchArgument(string arg) =>
        arg.Equals(MacDesktopLauncher.ServerArgument, StringComparison.OrdinalIgnoreCase) ||
        arg.Equals(MacDesktopLauncher.LauncherArgument, StringComparison.OrdinalIgnoreCase) ||
        arg.Equals(MacDesktopLauncher.ChildArgument, StringComparison.OrdinalIgnoreCase) ||
        arg.StartsWith("-psn_", StringComparison.Ordinal);
}
