using System.Runtime.InteropServices;
using ObjCRuntime;

namespace PlxBookCompanion;

/// <summary>
/// Lets the first click in an inactive window do what it clicks on, instead of only bringing the
/// window to the front. AppKit asks the view under the pointer (acceptsFirstMouse:) and NSView says
/// no; Mac Catalyst has no public way to answer, so the answer is replaced in the AppKit classes the
/// window is built from. It was asked for: the app runs alone on its own screen, and every action -
/// Rip, a menu item - took two clicks once another app (the Music app, on every new CD) had been in
/// front. A click meant only to activate the window goes on a spot that does nothing anyway.
/// </summary>
internal static class FirstMouse
{
    private const string LibObjC = "/usr/lib/libobjc.dylib";

    [DllImport(LibObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(LibObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(LibObjC)] private static extern IntPtr object_getClass(IntPtr obj);
    [DllImport(LibObjC)] private static extern IntPtr class_replaceMethod(IntPtr cls, IntPtr sel, IntPtr imp, string types);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] private static extern nuint SendCount(IntPtr receiver, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendIndex(IntPtr receiver, IntPtr sel, nuint index);

    private delegate byte AcceptsFirstMouseFn(IntPtr self, IntPtr sel, IntPtr theEvent);

    // Kept alive for the process: AppKit calls through this pointer from then on.
    private static readonly AcceptsFirstMouseFn Yes = AcceptsFirstMouse;
    private static readonly HashSet<IntPtr> Patched = new();

    [MonoPInvokeCallback(typeof(AcceptsFirstMouseFn))]
    private static byte AcceptsFirstMouse(IntPtr self, IntPtr sel, IntPtr theEvent) => 1;

    /// <summary>
    /// Answers yes for NSView (every view that does not decide for itself) and for each class in the
    /// app's windows right now, since a class with its own answer is not reached through NSView.
    /// Safe to call again; returns how many classes were newly patched.
    /// </summary>
    public static int Apply()
    {
        var selector = sel_registerName("acceptsFirstMouse:");
        var imp = Marshal.GetFunctionPointerForDelegate(Yes);
        var types = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "B@:@" : "c@:@";
        var before = Patched.Count;

        void Patch(IntPtr cls)
        {
            if (cls != IntPtr.Zero && Patched.Add(cls)) class_replaceMethod(cls, selector, imp, types);
        }

        void Walk(IntPtr view, int depth)
        {
            if (view == IntPtr.Zero || depth > 64) return;
            Patch(object_getClass(view));
            var subviews = Send(view, sel_registerName("subviews"));
            if (subviews == IntPtr.Zero) return;
            var count = SendCount(subviews, sel_registerName("count"));
            for (nuint i = 0; i < count; i++)
                Walk(SendIndex(subviews, sel_registerName("objectAtIndex:"), i), depth + 1);
        }

        Patch(objc_getClass("NSView"));
        var app = Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        var windows = app == IntPtr.Zero ? IntPtr.Zero : Send(app, sel_registerName("windows"));
        if (windows != IntPtr.Zero)
        {
            var count = SendCount(windows, sel_registerName("count"));
            for (nuint i = 0; i < count; i++)
            {
                var content = Send(SendIndex(windows, sel_registerName("objectAtIndex:"), i), sel_registerName("contentView"));
                // From the frame view above the content, so the title bar area is included.
                var top = content == IntPtr.Zero ? IntPtr.Zero : Send(content, sel_registerName("superview"));
                Walk(top != IntPtr.Zero ? top : content, 0);
            }
        }
        return Patched.Count - before;
    }
}
