using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace MacSkin;

/// <summary>
/// Right-click on an empty spot of the desktop shows a macOS-style menu instead of Explorer's.
/// Right-clicks on desktop icons still get Explorer's menu, and "Afficher d'autres options"
/// replays the click to Explorer. A low-level mouse hook runs on its own thread so the cursor
/// never waits on the UI.
/// </summary>
internal static class DesktopMenu
{
    delegate IntPtr LowLevelProc(int code, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint msg; public IntPtr w, l; public uint time; public POINT pt; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public MOUSEINPUT mi; public long pad; }

    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, LowLevelProc fn, IntPtr mod, uint tid);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint tid, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("shell32.dll")] static extern void SHChangeNotify(int ev, uint flags, IntPtr a, IntPtr b);

    static readonly IntPtr Marker = new(0x4D53_4B4E); // our replayed clicks carry this
    static LowLevelProc proc;
    static IntPtr hook;
    static uint threadId;
    static bool swallowUp;

    public static void Start()
    {
        if (threadId != 0) return;
        var t = new Thread(() =>
        {
            threadId = GetCurrentThreadId();
            proc = Hook;
            hook = SetWindowsHookEx(14, proc, GetModuleHandle(null), 0); // WH_MOUSE_LL
            while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0) { }
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "MacSkin desktop menu" };
        t.Start();
    }

    public static void Stop()
    {
        if (threadId != 0) PostThreadMessage(threadId, 0x0012, IntPtr.Zero, IntPtr.Zero); // WM_QUIT
        threadId = 0;
    }

    static bool IsDesktop(IntPtr h)
    {
        // SysListView32 (icons) / SHELLDLL_DefView inside Progman or WorkerW
        for (int i = 0; i < 4 && h != IntPtr.Zero; i++)
        {
            var c = Win.Class(h);
            if (c is "Progman" or "WorkerW") return i > 0;
            if (c is not ("SysListView32" or "SHELLDLL_DefView")) return false;
            h = GetParent(h);
        }
        return false;
    }

    static IntPtr Hook(int code, IntPtr w, IntPtr l)
    {
        int msg = w.ToInt32();
        if (code >= 0 && (msg == 0x0204 || msg == 0x0205)) // only right-button messages are decoded
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l);
            if (info.extra != Marker)
            {
                if (msg == 0x0204 && IsDesktop(WindowFromPoint(info.pt))) // WM_RBUTTONDOWN on the desktop
                {
                    swallowUp = true;
                    return new IntPtr(1);
                }
                if (msg == 0x0205 && swallowUp) // WM_RBUTTONUP
                {
                    swallowUp = false;
                    var pt = info.pt;
                    Application.Current.Dispatcher.BeginInvoke(() => Decide(pt));
                    return new IntPtr(1);
                }
            }
        }
        return CallNextHookEx(hook, code, w, l);
    }

    static void Decide(POINT pt)
    {
        bool onIcon = false;
        try
        {
            var el = AutomationElement.FromPoint(new Point(pt.X, pt.Y));
            onIcon = el != null && el.Current.ControlType == ControlType.ListItem;
        }
        catch { }
        if (onIcon) Replay(pt); else Show();
    }

    /// <summary>Sends the right-click again, marked so our hook lets it through to Explorer.</summary>
    static void Replay(POINT pt)
    {
        var inputs = new[]
        {
            new INPUT { type = 0, mi = new MOUSEINPUT { flags = 0x0008, extra = Marker } }, // RIGHTDOWN
            new INPUT { type = 0, mi = new MOUSEINPUT { flags = 0x0010, extra = Marker } }, // RIGHTUP
        };
        SendInput(2, inputs, Marshal.SizeOf<INPUT>());
    }

    static void Show()
    {
        var host = App.Bar;
        if (host == null) return;
        var cm = new ContextMenu { Placement = PlacementMode.MousePoint, PlacementTarget = host };
        Native.GetCursorPos(out var at);
        void Item(string header, Action a)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => { try { a(); } catch (Exception ex) { App.Log(ex); } };
            cm.Items.Add(mi);
        }
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        Item("Nouveau dossier", () =>
        {
            string name = "Nouveau dossier", path = Path.Combine(desktop, name);
            for (int i = 2; Directory.Exists(path); i++) path = Path.Combine(desktop, $"{name} ({i})");
            Directory.CreateDirectory(path);
        });
        cm.Items.Add(new Separator());
        Item("Actualiser", () => SHChangeNotify(0x08000000, 0x1000, IntPtr.Zero, IntPtr.Zero));
        Item("Afficher / masquer les icônes", ToggleIcons);
        cm.Items.Add(new Separator());
        Item("Changer le fond d'écran…", () => Win.Run("ms-settings:personalization-background"));
        Item("Paramètres d'affichage…", () => Win.Run("ms-settings:display"));
        Item("Personnaliser…", () => Win.Run("ms-settings:personalization"));
        cm.Items.Add(new Separator());
        Item("Ouvrir dans le Terminal", () => Win.Run("wt.exe", $"-d \"{desktop}\""));
        Item("Préférences MacSkin…", App.ShowSettings);
        cm.Items.Add(new Separator());
        Item("Afficher d'autres options", () =>
        {
            Native.SetCursorPos(at.X, at.Y);
            Replay(at);
        });

        Glass.PrepareMenuHost(host);
        cm.IsOpen = true;
    }

    static void ToggleIcons()
    {
        IntPtr view = IntPtr.Zero;
        Native.EnumWindows((h, _) =>
        {
            if (Win.Class(h) is "Progman" or "WorkerW")
            {
                IntPtr found = IntPtr.Zero;
                Native.EnumChildWindows(h, (c, _) => { if (Win.Class(c) == "SHELLDLL_DefView") { found = c; return false; } return true; }, IntPtr.Zero);
                if (found != IntPtr.Zero) { view = found; return false; }
            }
            return true;
        }, IntPtr.Zero);
        if (view != IntPtr.Zero) SendMessage(view, 0x0111, new IntPtr(0x7402), IntPtr.Zero); // "Show desktop icons" toggle
    }
}
