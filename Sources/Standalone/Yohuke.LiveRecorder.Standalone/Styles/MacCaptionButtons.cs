using System.Runtime.InteropServices;

namespace Yohuke.LiveRecorder.Standalone;

internal static class MacCaptionButtons
{
    private const string OBJC = "/usr/lib/libobjc.A.dylib";
    private static readonly nint buttonSelector = Selector("standardWindowButton:");
    private static readonly nint contentSelector = Selector("contentView");
    private static readonly nint boundsSelector = Selector("bounds");
    private static readonly nint convertSelector = Selector("convertRect:toView:");
    private static readonly nint hiddenSelector = Selector("isHiddenOrHasHiddenAncestor");

    internal static double RightEdge(nint window)
    {
        EnsureUnifiedToolbar(window);
        var content = Send(window, contentSelector);
        var edge = 0d;
        for (var index = 0; index < 3; index++)
        {
            var button = GetButton(window, buttonSelector, index);
            if (button == 0 || IsHidden(button, hiddenSelector))
            {
                continue;
            }
            var frame = Convert(button, convertSelector, GetBounds(button, boundsSelector), content);
            edge = Math.Max(edge, frame.X + frame.Width);
        }
        return edge;
    }

    private static void EnsureUnifiedToolbar(nint window)
    {
        if (Send(window, Selector("toolbar")) != 0)
        {
            return;
        }
        var toolbar = Send(GetClass("NSToolbar"), Selector("new"));
        if (toolbar == 0)
        {
            return;
        }
        try
        {
            const int UNIFIED_COMPACT = 4;
            const int SEPARATOR_NONE = 1;
            Set(window, Selector("setToolbar:"), toolbar);
            Set(window, Selector("setToolbarStyle:"), UNIFIED_COMPACT);
            Set(window, Selector("setTitlebarSeparatorStyle:"), SEPARATOR_NONE);
        }
        finally
        {
            Send(toolbar, Selector("release"));
        }
    }

    [DllImport(OBJC, EntryPoint = "objc_lookUpClass")]
    private static extern nint GetClass(string name);

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern void Set(nint target, nint selector, nint value);

    [DllImport(OBJC, EntryPoint = "sel_registerName")]
    private static extern nint Selector(string selector);

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint target, nint selector);

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool IsHidden(nint target, nint selector);

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern nint GetButton(nint target, nint selector, nint index);

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern CaptionRect GetBounds(nint target, nint selector);

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern CaptionRect Convert(nint target, nint selector, CaptionRect rect, nint view);
}
