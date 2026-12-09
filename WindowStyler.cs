namespace MacSkin;

/// <summary>
/// macOS-like frames for every app window via public DWM attributes
/// (same mechanism Mica For Everyone uses): rounded corners, thin neutral border
/// instead of the accent one, neutral title bar colors, dark frame in dark mode.
/// Apps that draw their own title bar (Chrome, VS Code…) only get the border/corners.
/// </summary>
internal static class WindowStyler
{
    const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20, DWMWA_CORNER = 33, DWMWA_BORDER = 34, DWMWA_CAPTION = 35, DWMWA_TEXT = 36;
    const int COLOR_DEFAULT = unchecked((int)0xFFFFFFFF);
    const long WS_CAPTION = 0x00C00000;
    static IntPtr hookShow, hookFg;
    static Native.WinEventDelegate cb;
    static readonly uint MyPid = (uint)Environment.ProcessId;
    public static bool Enabled { get; private set; }
    public static int CaptionColor => Theme.Dark ? 0x002D2B2B : 0x00ECECEC; // COLORREF of #2B2B2D / #ECECEC
    public static int TextColor => Theme.Dark ? 0x00E6E6E6 : 0x00262626;

    public static void SetTitleHidden(IntPtr h, bool hidden)
    {
        if (!Enabled) return;
        Set(h, DWMWA_TEXT, hidden ? CaptionColor : TextColor);
    }

    public static void Start()
    {
        if (Enabled) return;
        Enabled = true;
        cb = (_, ev, h, obj, child, _, _) => { if (obj == 0 && child == 0) Style(h); };
        hookShow = Native.SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, cb, 0, 0, 0x2); // EVENT_OBJECT_SHOW
        hookFg = Native.SetWinEventHook(3, 3, IntPtr.Zero, cb, 0, 0, 0x2);             // EVENT_SYSTEM_FOREGROUND
        Theme.Changed += StyleAll;
        StyleAll();
    }

    public static void Stop()
    {
        if (!Enabled) return;
        Enabled = false;
        if (hookShow != IntPtr.Zero) Native.UnhookWinEvent(hookShow);
        if (hookFg != IntPtr.Zero) Native.UnhookWinEvent(hookFg);
        hookShow = hookFg = IntPtr.Zero;
        Theme.Changed -= StyleAll;
        ForEachWindow(Reset);
    }

    static void StyleAll() => ForEachWindow(Style);

    static void ForEachWindow(Action<IntPtr> a) =>
        Native.EnumWindows((h, _) => { a(h); return true; }, IntPtr.Zero);

    static bool Eligible(IntPtr h)
    {
        if (!Native.IsWindowVisible(h)) return false;
        long style = Native.GetWindowLongPtr(h, -16).ToInt64();
        if ((style & WS_CAPTION) != WS_CAPTION) return false;
        Native.GetWindowThreadProcessId(h, out uint pid);
        return pid != MyPid && !WindowTracker.IsShellSurface(h);
    }

    static void Set(IntPtr h, int attr, int v) => Native.DwmSetWindowAttribute(h, attr, ref v, 4);

    static void Style(IntPtr h)
    {
        if (!Enabled || !Eligible(h)) return;
        bool dark = Theme.Dark;
        Set(h, DWMWA_USE_IMMERSIVE_DARK_MODE, dark ? 1 : 0);
        Set(h, DWMWA_CORNER, 2);                                    // round
        Set(h, DWMWA_BORDER, dark ? 0x00464646 : 0x00B8B8B8);       // COLORREF 0x00BBGGRR — thin neutral hairline like macOS
        Set(h, DWMWA_CAPTION, CaptionColor);
        // when MacSkin draws the macOS title bar on top, the native title text is made invisible
        Set(h, DWMWA_TEXT, TrafficLights.OwnsTitle(h) ? CaptionColor : TextColor);
    }

    static void Reset(IntPtr h)
    {
        if (!Eligible(h)) return;
        Set(h, DWMWA_BORDER, COLOR_DEFAULT);
        Set(h, DWMWA_CAPTION, COLOR_DEFAULT);
        Set(h, DWMWA_TEXT, COLOR_DEFAULT);
    }
}
