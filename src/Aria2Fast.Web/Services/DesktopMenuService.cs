namespace Aria2Fast.Web.Services;

internal enum DesktopMenuCommand : uint
{
    Separator,
    Open = 1001,
    CopyUrl,
    OpenDownloads,
    OpenData,
    AutoStart,
    Shortcut,
    RestartAria,
    Exit
}

internal sealed record DesktopMenuItem(DesktopMenuCommand Command, string? Label, bool Enabled = true, bool Checked = false);

public sealed class DesktopMenuService(DesktopService desktop, LocalAriaService local, IHostApplicationLifetime lifetime, ILogger<DesktopMenuService> logger)
{
    private const string AppName = "Aria2Fast Web";
    private static readonly DesktopMenuItem Separator = new(DesktopMenuCommand.Separator, null);

    internal string? Url => desktop.BrowserUrl;

    internal IEnumerable<DesktopMenuItem> Items(bool includeShortcut, string? url)
    {
        var ready = !string.IsNullOrEmpty(url);
        yield return new(DesktopMenuCommand.Open, ready ? $"打开界面（{url!.TrimEnd('/')}）" : "打开界面（启动中…）", ready);
        yield return new(DesktopMenuCommand.CopyUrl, "复制访问地址", ready);
        yield return Separator;
        yield return new(DesktopMenuCommand.OpenDownloads, "打开下载目录");
        yield return new(DesktopMenuCommand.OpenData, "打开数据目录");
        yield return Separator;
        yield return new(DesktopMenuCommand.AutoStart, "开机自动启动", Checked: desktop.IsAutoStartEnabled());
        if (includeShortcut) yield return new(DesktopMenuCommand.Shortcut, "创建桌面快捷方式");
        yield return Separator;
        yield return new(DesktopMenuCommand.RestartAria, "重启本地 Aria2");
        yield return new(DesktopMenuCommand.Exit, "退出 Aria2Fast Web");
    }

    internal void Execute(DesktopMenuCommand command, string? url, Func<string, bool> copy, Action<string, string, bool> feedback)
    {
        // The menu stays visible while the host shuts down; its services may already be stopping or disposed.
        if (lifetime.ApplicationStopping.IsCancellationRequested) return;
        try
        {
            switch (command)
            {
                case DesktopMenuCommand.Open:
                    Open(url, feedback);
                    break;
                case DesktopMenuCommand.CopyUrl:
                    if (!string.IsNullOrEmpty(url))
                    {
                        var copied = copy(url);
                        feedback(AppName, copied ? "已复制访问地址：" + url : "复制地址失败", !copied);
                    }
                    break;
                case DesktopMenuCommand.OpenDownloads:
                    desktop.OpenFolder("downloads");
                    break;
                case DesktopMenuCommand.OpenData:
                    desktop.OpenFolder("data");
                    break;
                case DesktopMenuCommand.AutoStart:
                    var enabled = !desktop.IsAutoStartEnabled();
                    desktop.SetAutoStart(enabled);
                    var enabledMessage = OperatingSystem.IsWindows() ? "已开启开机自动启动（登录后静默驻留托盘）" : "已开启开机自动启动（登录后在后台运行）";
                    feedback(AppName, enabled ? enabledMessage : "已关闭开机自动启动", false);
                    break;
                case DesktopMenuCommand.Shortcut:
                    RunInBackground(async () =>
                    {
                        await desktop.CreateShortcut(CancellationToken.None);
                        feedback(AppName, "已创建桌面快捷方式", false);
                    }, "托盘创建桌面快捷方式失败", "创建快捷方式失败", feedback);
                    break;
                case DesktopMenuCommand.RestartAria:
                    RunInBackground(async () =>
                    {
                        await local.Restart(lifetime.ApplicationStopping);
                        var error = local.Error;
                        feedback(AppName, error ?? "本地 Aria2 已重启", error is not null);
                    }, "托盘重启本地 Aria2 失败", "重启 Aria2 失败", feedback);
                    break;
                case DesktopMenuCommand.Exit:
                    lifetime.StopApplication();
                    break;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "托盘操作执行失败（命令 {Command}）", (uint)command);
            feedback("操作失败", ex.Message, true);
        }
    }

    internal void Open(string? url, Action<string, string, bool> feedback)
    {
        if (string.IsNullOrEmpty(url)) return;
        try { DesktopService.OpenBrowser(url); }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "从托盘打开浏览器失败");
            feedback("打开浏览器失败", ex.Message, true);
        }
    }

    private void RunInBackground(Func<Task> action, string logMessage, string errorTitle, Action<string, string, bool> feedback)
    {
        _ = Task.Run(async () =>
        {
            try { await action(); }
            catch (Exception ex) when ((ex is OperationCanceledException or ObjectDisposedException) && lifetime.ApplicationStopping.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "{Message}", logMessage);
                feedback(errorTitle, ex.Message, true);
            }
        });
    }
}
