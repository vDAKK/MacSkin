using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace MacSkin;

/// <summary>
/// macOS "Scale effect": windows shrink into their Dock icon when minimized and grow back out of it.
/// Uses live DWM thumbnails on a transparent overlay; Windows' own minimize animation is turned off meanwhile.
/// </summary>
internal static class MinimizeAnimator
{
    static Window overlay;
    static IntPtr oh, hook;
    static Native.WinEventDelegate cb;
    static int? prevMinAnimate;
    static bool enabled;
    static readonly uint MyPid = (uint)Environment.ProcessId;

    public static void Start()
    {
        if (enabled) return;
        enabled = true;
        var ai = new ANIMATIONINFO { cbSize = 8 };
        if (App.Cfg.PrevMinAnimate == null && Native.SystemParametersInfoAnim(0x48, 8, ref ai, 0))
        {
            App.Cfg.PrevMinAnimate = ai.iMinAnimate; // remembered on disk in case MacSkin is killed
            App.Cfg.Save();
        }
        prevMinAnimate = App.Cfg.PrevMinAnimate;
        ai.iMinAnimate = 0;
        Native.SystemParametersInfoAnim(0x49, 8, ref ai, 0x2);
        if (overlay == null) Build();
        cb = (_, ev, h, obj, _, _, _) =>
        {
            if (obj != 0) return;
            if (ev == 0x16) Animate(h, true);
            else if (ev == 0x17) Animate(h, false);
        };
        hook = Native.SetWinEventHook(0x16, 0x17, IntPtr.Zero, cb, 0, 0, 0x2);
    }

    public static void Stop()
    {
        if (!enabled) return;
        enabled = false;
        if (hook != IntPtr.Zero) Native.UnhookWinEvent(hook);
        hook = IntPtr.Zero;
        RestoreSystemAnimation(App.Cfg);
    }

    public static void RestoreSystemAnimation(Config cfg)
    {
        if (cfg.PrevMinAnimate is not int prev) return;
        var ai = new ANIMATIONINFO { cbSize = 8, iMinAnimate = prev };
        Native.SystemParametersInfoAnim(0x49, 8, ref ai, 0x2);
        cfg.PrevMinAnimate = null;
        cfg.Save();
    }

    static void Build()
    {
        overlay = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = false, Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
            Left = -32000, Top = -32000, Width = 10, Height = 10, Title = "MacSkin Genie",
        };
        overlay.SourceInitialized += (_, _) =>
        {
            oh = Win.Handle(overlay);
            var src = HwndSource.FromHwnd(oh);
            src.CompositionTarget.BackgroundColor = Colors.Transparent;
            var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Native.DwmExtendFrameIntoClientArea(oh, ref m);
            Win.MakeToolNoActivate(overlay);
            long ex = Native.GetWindowLongPtr(oh, Native.GWL_EXSTYLE).ToInt64() | 0x20; // WS_EX_TRANSPARENT: clicks pass through
            Native.SetWindowLongPtr(oh, Native.GWL_EXSTYLE, new IntPtr(ex));
            Win.NoRoundCorners(oh);
        };
        overlay.Show();
        var mon = Screen.Primary;
        Win.Move(oh, mon.Left, mon.Top, mon.Width, mon.Height);
        Native.ShowWindow(oh, 0);
    }

    static RECT? NormalRect(IntPtr h)
    {
        var wp = new WINDOWPLACEMENT { length = System.Runtime.InteropServices.Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!Native.GetWindowPlacement(h, ref wp)) return null;
        if ((wp.flags & 2) != 0) // WPF_RESTORETOMAXIMIZED
        {
            var mi = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
            Native.GetMonitorInfo(Native.MonitorFromPoint(new POINT(), 1), ref mi);
            return mi.rcWork;
        }
        // rcNormalPosition is in workspace coordinates
        var mi2 = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        Native.GetMonitorInfo(Native.MonitorFromPoint(new POINT(), 1), ref mi2);
        var r = wp.rcNormalPosition;
        int dx = mi2.rcWork.Left - mi2.rcMonitor.Left, dy = mi2.rcWork.Top - mi2.rcMonitor.Top;
        return new RECT { Left = r.Left + dx, Top = r.Top + dy, Right = r.Right + dx, Bottom = r.Bottom + dy };
    }

    static bool busy;

    static void Animate(IntPtr h, bool minimizing)
    {
        if (busy || oh == IntPtr.Zero) return;
        Native.GetWindowThreadProcessId(h, out uint pid);
        if (pid == MyPid || WindowTracker.IsShellSurface(h)) return;
        long st = Native.GetWindowLongPtr(h, -16).ToInt64();
        if ((st & 0x00C00000) != 0x00C00000) return;

        RECT win;
        if (minimizing) { if (NormalRect(h) is not RECT r) return; win = r; }
        else if (!Native.GetWindowRect(h, out win)) return;

        var winMon = Screen.FromRect(win).Bounds;
        RECT icon = App.DockCtl?.IconRect(h) ?? new RECT { Left = winMon.Left + winMon.Width / 2 - 24, Top = winMon.Bottom - 60, Right = winMon.Left + winMon.Width / 2 + 24, Bottom = winMon.Bottom - 12 };
        // the copy flies between the window's display and the Dock's: the overlay covers both
        var dockMon = Screen.FromRect(icon).Bounds;
        var mon = new RECT
        {
            Left = Math.Min(winMon.Left, dockMon.Left), Top = Math.Min(winMon.Top, dockMon.Top),
            Right = Math.Max(winMon.Right, dockMon.Right), Bottom = Math.Max(winMon.Bottom, dockMon.Bottom),
        };

        // Hide the real window while its copy flies out of the Dock. Cloaking is usually refused for
        // other processes, so fall back to parking the window off-screen (DWM keeps its thumbnail live).
        bool cloaked = false, parked = false;
        if (!minimizing)
        {
            int one = 1;
            cloaked = Native.DwmSetWindowAttribute(h, 13, ref one, 4) == 0;
            if (!cloaked)
            {
                parked = Native.SetWindowPos(h, IntPtr.Zero, win.Left + 40000, win.Top, 0, 0, 0x1 | 0x4 | 0x10 | 0x200); // NOSIZE|NOZORDER|NOACTIVATE|NOOWNERZORDER
                if (!parked) return;
            }
        }
        void Reveal()
        {
            Uncloak(h, cloaked);
            if (parked) Native.SetWindowPos(h, IntPtr.Zero, win.Left, win.Top, 0, 0, 0x1 | 0x4 | 0x10 | 0x200);
        }

        if (Native.DwmRegisterThumbnail(oh, h, out var thumb) != 0) { Reveal(); return; }
        busy = true;
        // 1 px shorter than the monitor so the shell never mistakes the overlay for a full-screen app
        Native.SetWindowPos(oh, new IntPtr(-1), mon.Left, mon.Top, mon.Width, mon.Height - 1, 0x10 | 0x40); // TOPMOST, show
        var from = minimizing ? win : icon;
        var to = minimizing ? icon : win;
        var sw = Stopwatch.StartNew();
        const double dur = 0.34;
        EventHandler frame = null;
        frame = (_, _) =>
        {
            double t = Math.Min(1, sw.Elapsed.TotalSeconds / dur);
            double e = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2; // easeInOutCubic
            // width/height shrink faster than position (slight "suck-in" feel)
            double eSize = minimizing ? Math.Pow(e, 0.8) : 1 - Math.Pow(1 - e, 0.8);
            int L(int a, int b, double k) => (int)Math.Round(a + (b - a) * k);
            int cx = L((from.Left + from.Right) / 2, (to.Left + to.Right) / 2, e);
            int bottom = L(from.Bottom, to.Bottom, e);
            int wdt = L(from.Width, to.Width, eSize), hgt = L(from.Height, to.Height, eSize);
            var p = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = 0x1 | 0x4 | 0x8,
                rcDestination = new RECT { Left = cx - wdt / 2 - mon.Left, Right = cx + wdt / 2 - mon.Left, Top = bottom - hgt - mon.Top, Bottom = bottom - mon.Top },
                opacity = (byte)(minimizing ? 255 - 140 * e : 115 + 140 * e),
                fVisible = 1,
            };
            Native.DwmUpdateThumbnailProperties(thumb, ref p);
            if (t >= 1)
            {
                CompositionTarget.Rendering -= frame;
                FrameRate.Release();
                Reveal();
                Native.DwmUnregisterThumbnail(thumb);
                Native.ShowWindow(oh, 0);
                busy = false;
            }
        };
        FrameRate.Acquire();
        CompositionTarget.Rendering += frame;
    }

    static void Uncloak(IntPtr h, bool cloaked)
    {
        if (!cloaked) return;
        int zero = 0;
        Native.DwmSetWindowAttribute(h, 13, ref zero, 4);
    }
}
