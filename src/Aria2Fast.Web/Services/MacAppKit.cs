using System.Runtime.InteropServices;

namespace Aria2Fast.Web.Services;

internal static class MacAppKit
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    internal static bool HasGuiSession()
    {
        var session = CGSessionCopyCurrentDictionary();
        if (session == 0) return false;
        CFRelease(session);
        return true;
    }

    internal static nint String(string value) => SendString(Class("NSString"), Selector("stringWithUTF8String:"), value);

    internal static nint Get(nint receiver, string selector) => GetObject(receiver, Selector(selector));

    internal static nint Get(nint receiver, string selector, nint argument) => GetObject(receiver, Selector(selector), argument);

    internal static nint Get(nint receiver, string selector, double argument) => GetObject(receiver, Selector(selector), argument);

    internal static nint Get(nint receiver, string selector, nint first, nint second) => GetObject(receiver, Selector(selector), first, second);

    internal static nint Get(nint receiver, string selector, nint first, nint second, nint third) => GetObject(receiver, Selector(selector), first, second, third);

    internal static bool GetBoolean(nint receiver, string selector, nint argument) => GetBool(receiver, Selector(selector), argument) != 0;

    internal static bool GetBoolean(nint receiver, string selector, nint first, nint second) => GetBool(receiver, Selector(selector), first, second) != 0;

    internal static void Send(nint receiver, string selector) => SendVoid(receiver, Selector(selector));

    internal static void Send(nint receiver, string selector, nint argument) => SendVoid(receiver, Selector(selector), argument);

    internal static void Send(nint receiver, string selector, bool argument) => SendVoid(receiver, Selector(selector), Byte(argument));

    internal static void Send(nint receiver, string selector, nint first, bool second) => SendVoid(receiver, Selector(selector), first, Byte(second));

    internal static void OnMainThread(nint receiver, string selector)
    {
        var pool = Get(Class("NSAutoreleasePool"), "new");
        try { PerformSelector(receiver, Selector("performSelectorOnMainThread:withObject:waitUntilDone:"), Selector(selector), 0, 0); }
        finally { Send(pool, "drain"); }
    }

    internal static void PostWakeEvent(nint app)
    {
        const nuint applicationDefined = 15;
        var wake = OtherEvent(Class("NSEvent"), Selector("otherEventWithType:location:modifierFlags:timestamp:windowNumber:context:subtype:data1:data2:"),
            applicationDefined, default, 0, 0, 0, 0, 0, 0, 0);
        Send(app, "postEvent:atStart:", wake, true);
    }

    internal static void AddMethod(nint type, string name, Delegate method, string encoding)
    {
        if (AddMethod(type, Selector(name), Marshal.GetFunctionPointerForDelegate(method), encoding) == 0)
            throw new InvalidOperationException("无法注册 macOS 菜单栏回调：" + name);
    }

    private static byte Byte(bool value) => value ? (byte)1 : (byte)0;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NSPoint(double X, double Y);

    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern nint CGSessionCopyCurrentDictionary();

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(nint value);

    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    internal static extern nint Class([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    internal static extern nint Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "objc_allocateClassPair")]
    internal static extern nint AllocateClass(nint parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, nuint extraBytes);

    [DllImport(ObjC, EntryPoint = "objc_registerClassPair")]
    internal static extern void RegisterClass(nint type);

    [DllImport(ObjC, EntryPoint = "class_addMethod")]
    private static extern byte AddMethod(nint type, nint selector, nint implementation, [MarshalAs(UnmanagedType.LPUTF8Str)] string types);

    // objc_msgSend must use the target method's argument ABI, including floating-point registers on arm64.
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint SendString(nint receiver, nint selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint GetObject(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint GetObject(nint receiver, nint selector, nint argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint GetObject(nint receiver, nint selector, double argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint GetObject(nint receiver, nint selector, nint first, nint second);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint GetObject(nint receiver, nint selector, nint first, nint second, nint third);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern byte GetBool(nint receiver, nint selector, nint argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern byte GetBool(nint receiver, nint selector, nint first, nint second);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(nint receiver, nint selector, nint argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(nint receiver, nint selector, byte argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(nint receiver, nint selector, nint first, byte second);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void PerformSelector(nint receiver, nint selector, nint action, nint argument, byte wait);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint OtherEvent(nint receiver, nint selector, nuint type, NSPoint location, nuint flags, double time,
        nint window, nint context, short subtype, nint data1, nint data2);
}
