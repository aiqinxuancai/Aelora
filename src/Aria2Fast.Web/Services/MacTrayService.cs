using System.Runtime.InteropServices;
using static Aria2Fast.Web.Services.MacAppKit;

namespace Aria2Fast.Web.Services;

public sealed class MacTrayService
{
    private const string AppName = "Aria2Fast Web";
    private static readonly ActionCallback RefreshCallback = (_, _, _) => Invoke(tray => tray.Refresh());
    private static readonly ActionCallback RebuildCallback = (_, _, _) => Invoke(tray => tray.RebuildMenu());
    private static readonly ActionCallback CommandCallback = (_, _, item) => Invoke(tray => tray.Execute(item));
    private static readonly ActionCallback StopCallback = (_, _, _) => Invoke(tray => tray.StopLoop());
    private static readonly ReopenCallback Reopen = (_, _, _, _) => { Invoke(tray => tray.ReopenBrowser()); return 0; };
    private static readonly TerminateCallback Terminate = (_, _, _) =>
    {
        Invoke(tray => tray.RequestTermination());
        return 2; // NSTerminateLater
    };

    private static MacTrayService? current;
    private readonly CancellationTokenSource shutdown = new();
    private nint app;
    private nint appDelegate;
    private nint statusBar;
    private nint statusItem;
    private nint menu;
    private bool reopenRequested;
    private bool terminationRequested;
    private volatile bool available;
    private volatile DesktopMenuService? actions;

    private MacTrayService() { }

    public bool Available => available;

    public static int Run(Func<MacTrayService?, CancellationToken, Task<int>> runServer)
    {
        if (!OperatingSystem.IsMacOS() || !HasGuiSession())
            return runServer(null, CancellationToken.None).GetAwaiter().GetResult();

        var tray = new MacTrayService();
        nint pool = 0;
        try
        {
            try
            {
                NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
                pool = Get(Class("NSAutoreleasePool"), "new");
                tray.Initialize();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("初始化 macOS 菜单栏失败：" + ex.Message);
                return runServer(null, CancellationToken.None).GetAwaiter().GetResult();
            }

            current = tray;
            // AppKit owns the original process thread. The web host may asynchronously wait or retry ports.
            var server = Task.Run(() => runServer(tray, tray.shutdown.Token));
            if (!server.IsCompleted)
            {
                var finish = server.ContinueWith(_ => OnMainThread(tray.appDelegate, "aria2fastStop:"), TaskScheduler.Default);
                Send(tray.app, "run");
                if (!server.IsCompleted) tray.shutdown.Cancel();
                finish.GetAwaiter().GetResult();
            }
            return server.GetAwaiter().GetResult();
        }
        finally
        {
            current = null;
            tray.Release();
            if (pool != 0) Send(pool, "drain");
            tray.shutdown.Dispose();
        }
    }

    public void Attach(DesktopMenuService menuActions)
    {
        actions = menuActions;
        OnMainThread(appDelegate, "aria2fastRefresh:");
    }

    private void Initialize()
    {
        app = Get(Class("NSApplication"), "sharedApplication");
        if (app == 0) throw new InvalidOperationException("无法创建 macOS 菜单栏应用");
        // An LSUIElement bundle already runs as an accessory. A directly spawned executable may reject the policy change.
        GetBoolean(app, "setActivationPolicy:", 1); // NSApplicationActivationPolicyAccessory

        var type = AllocateClass(Class("NSObject"), "Aria2FastStatusDelegate", 0);
        if (type == 0) throw new InvalidOperationException("无法创建 macOS 菜单栏代理");
        AddMethod(type, "aria2fastRefresh:", RefreshCallback, "v@:@");
        AddMethod(type, "aria2fastStop:", StopCallback, "v@:@");
        AddMethod(type, "menuNeedsUpdate:", RebuildCallback, "v@:@");
        AddMethod(type, "aria2fastCommand:", CommandCallback, "v@:@");
        var reopenEncoding = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "B@:@B" : "c@:@c";
        AddMethod(type, "applicationShouldHandleReopen:hasVisibleWindows:", Reopen, reopenEncoding);
        AddMethod(type, "applicationShouldTerminate:", Terminate, "Q@:@");
        RegisterClass(type);
        appDelegate = Get(type, "new");
        Send(app, "setDelegate:", appDelegate);
    }

    private void Refresh()
    {
        if (statusItem == 0)
        {
            statusBar = Get(Class("NSStatusBar"), "systemStatusBar");
            statusItem = Get(Get(statusBar, "statusItemWithLength:", -1.0), "retain"); // NSVariableStatusItemLength
            if (statusItem == 0) throw new InvalidOperationException("无法创建 macOS 菜单栏图标");
            var button = Get(statusItem, "button");
            var image = Get(Class("NSImage"), "imageWithSystemSymbolName:accessibilityDescription:", String("arrow.down.circle"), String(AppName));
            if (image == 0) Send(button, "setTitle:", String("Aria2Fast"));
            else
            {
                Send(image, "setTemplate:", true);
                Send(button, "setImage:", image);
            }

            menu = Get(Class("NSMenu"), "new");
            Send(menu, "setAutoenablesItems:", false);
            Send(menu, "setDelegate:", appDelegate);
            Send(statusItem, "setMenu:", menu);
        }

        var url = actions?.Url;
        Send(Get(statusItem, "button"), "setToolTip:", String(url is null ? AppName : $"{AppName}\n{url.TrimEnd('/')}"));
        RebuildMenu();
        available = true;
        if (reopenRequested) ReopenBrowser();
    }

    private void RebuildMenu()
    {
        if (actions is not { } menuActions) return;
        Send(menu, "removeAllItems");
        var type = Class("NSMenuItem");
        foreach (var entry in menuActions.Items(includeShortcut: false, menuActions.Url))
        {
            if (entry.Command == DesktopMenuCommand.Separator)
            {
                Send(menu, "addItem:", Get(type, "separatorItem"));
                continue;
            }

            var item = Get(Get(type, "alloc"), "initWithTitle:action:keyEquivalent:", String(entry.Label!), Selector("aria2fastCommand:"), String(""));
            Send(item, "setTarget:", appDelegate);
            Send(item, "setTag:", (nint)entry.Command);
            Send(item, "setEnabled:", entry.Enabled);
            Send(item, "setState:", entry.Checked ? 1 : 0);
            Send(menu, "addItem:", item);
            Send(item, "release");
        }
    }

    private void Execute(nint item)
    {
        if (actions is { } menuActions)
            menuActions.Execute((DesktopMenuCommand)Get(item, "tag"), menuActions.Url, Copy, ShowFeedback);
    }

    private void ReopenBrowser()
    {
        if (actions is not { Url.Length: > 0 } menuActions)
        {
            reopenRequested = true;
            return;
        }

        reopenRequested = false;
        Console.WriteLine("重新打开已有实例：" + menuActions.Url);
        menuActions.Open(menuActions.Url, ShowFeedback);
    }

    private static bool Copy(string text)
    {
        var pasteboard = Get(Class("NSPasteboard"), "generalPasteboard");
        Get(pasteboard, "clearContents");
        return GetBoolean(pasteboard, "setString:forType:", String(text), String("public.utf8-plain-text"));
    }

    private static void ShowFeedback(string title, string message, bool warning) =>
        // osascript blocks until the dialog closes, so keep it off the AppKit thread.
        _ = Task.Run(() =>
        {
            if (warning) DesktopDialogs.ShowError(title, message);
            else MacShell.ShowNotification(title, message);
        });

    private void RequestTermination()
    {
        terminationRequested = true;
        _ = Task.Run(shutdown.Cancel);
    }

    private void StopLoop()
    {
        if (terminationRequested)
        {
            // The host has completed disposal and released the aria2 session and instance lock.
            Release();
            Send(app, "replyToApplicationShouldTerminate:", true);
            return;
        }

        Send(app, "stop:", 0);
        // AppKit only re-checks the stop flag after dispatching an event.
        PostWakeEvent(app);
    }

    private void Release()
    {
        available = false;
        if (statusItem != 0)
        {
            Send(statusBar, "removeStatusItem:", statusItem);
            Send(statusItem, "release");
            statusItem = 0;
        }
        if (menu != 0)
        {
            Send(menu, "release");
            menu = 0;
        }
        if (appDelegate != 0)
        {
            Send(app, "setDelegate:", 0);
            Send(appDelegate, "release");
            appDelegate = 0;
        }
    }

    private static void Invoke(Action<MacTrayService> action)
    {
        try { if (current is { } tray) action(tray); }
        catch (Exception ex) { Console.Error.WriteLine("macOS 菜单栏操作失败：" + ex.Message); }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ActionCallback(nint self, nint selector, nint sender);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte ReopenCallback(nint self, nint selector, nint application, byte hasWindows);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nuint TerminateCallback(nint self, nint selector, nint application);
}
