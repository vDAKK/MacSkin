using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacSkin;

internal static class Screen
{
    static IntPtr PrimaryMonitor => Native.MonitorFromPoint(new POINT(), 1);

    public static RECT Primary
    {
        get
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            Native.GetMonitorInfo(PrimaryMonitor, ref mi);
            return mi.rcMonitor;
        }
    }

    public static double Scale =>
        Native.GetDpiForMonitor(PrimaryMonitor, 0, out uint dx, out _) == 0 ? dx / 96.0 : 1.0;

    // ---------------- every display ----------------

    delegate bool MonitorEnumProc(IntPtr hMon, IntPtr hdc, ref RECT r, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT r, uint flags);

    /// <summary>A display: bounds and work area in physical pixels, its own DPI scale.</summary>
    public readonly record struct Display(IntPtr Handle, RECT Bounds, RECT Work, double Scale, bool IsPrimary)
    {
        /// <summary>Stable key while the layout does not change (handles can be reused after a change).</summary>
        public string Key => $"{Bounds.Left},{Bounds.Top},{Bounds.Width},{Bounds.Height}";
    }

    public static Display Info(IntPtr hMon)
    {
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        Native.GetMonitorInfo(hMon, ref mi);
        double sc = Native.GetDpiForMonitor(hMon, 0, out uint dx, out _) == 0 ? dx / 96.0 : 1.0;
        return new Display(hMon, mi.rcMonitor, mi.rcWork, sc, (mi.dwFlags & 1) != 0);
    }

    /// <summary>Every display, the primary one first.</summary>
    public static List<Display> All()
    {
        var list = new List<Display>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT r, IntPtr data) => { list.Add(Info(hMon)); return true; }, IntPtr.Zero);
        return list.OrderByDescending(d => d.IsPrimary).ThenBy(d => d.Bounds.Left).ThenBy(d => d.Bounds.Top).ToList();
    }

    public static Display PrimaryDisplay => Info(PrimaryMonitor);
    public static Display FromPoint(int x, int y) => Info(Native.MonitorFromPoint(new POINT { X = x, Y = y }, 2));
    public static Display FromWindow(IntPtr h) => Info(MonitorFromWindow(h, 2));
    public static Display FromRect(RECT r) => Info(MonitorFromRect(ref r, 2));

    public static Display AtCursor
    {
        get { Native.GetCursorPos(out var p); return FromPoint(p.X, p.Y); }
    }

    /// <summary>True when the foreground window (not ours, not the desktop) covers this whole display.</summary>
    public static bool HasFullscreenApp(RECT mon)
    {
        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;
        if (Win.Class(fg) is "Progman" or "WorkerW") return false;
        return Native.GetWindowRect(fg, out var r) && r.Left <= mon.Left && r.Top <= mon.Top && r.Right >= mon.Right && r.Bottom >= mon.Bottom;
    }
}

internal static class Win
{
    public static IntPtr Handle(Window w) => new WindowInteropHelper(w).Handle;

    public static void MakeToolNoActivate(Window w)
    {
        var h = Handle(w);
        long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
        ex |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        ex &= ~Native.WS_EX_APPWINDOW;
        Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(ex));
    }

    /// <summary>Acrylic blur behind the window. Color is 0xAABBGGRR.</summary>
    public static void SetBlur(IntPtr h, bool on, uint abgr)
    {
        var accent = new ACCENTPOLICY { AccentState = on ? 4 : 0, AccentFlags = 2, GradientColor = abgr };
        int size = Marshal.SizeOf(accent);
        IntPtr p = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, p, false);
            var data = new WINCOMPATTRDATA { Attribute = 19, Data = p, SizeOfData = size };
            Native.SetWindowCompositionAttribute(h, ref data);
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    public static void NoRoundCorners(IntPtr h)
    {
        int pref = 1; // DWMWCP_DONOTROUND
        Native.DwmSetWindowAttribute(h, 33, ref pref, 4);
    }

    public static void Move(IntPtr h, int x, int y, int w, int hgt) =>
        Native.SetWindowPos(h, IntPtr.Zero, x, y, w, hgt, Native.SWP_NOACTIVATE | Native.SWP_NOZORDER | Native.SWP_NOOWNERZORDER);

    public static string Class(IntPtr h)
    {
        var sb = new StringBuilder(256);
        Native.GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string Title(IntPtr h)
    {
        int n = Native.GetWindowTextLength(h);
        if (n <= 0) return "";
        var sb = new StringBuilder(n + 1);
        Native.GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static bool IsCloaked(IntPtr h) =>
        Native.DwmGetWindowAttribute(h, 14, out int v, 4) == 0 && v != 0;

    public static string ProcessPath(uint pid)
    {
        IntPtr hp = Native.OpenProcess(0x1000, false, pid);
        if (hp == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return Native.QueryFullProcessImageName(hp, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { Native.CloseHandle(hp); }
    }

    public static string Aumid(uint pid)
    {
        IntPtr hp = Native.OpenProcess(0x1000, false, pid);
        if (hp == IntPtr.Zero) return null;
        try
        {
            uint len = 512;
            var sb = new StringBuilder((int)len);
            return Native.GetApplicationUserModelId(hp, ref len, sb) == 0 ? sb.ToString() : null;
        }
        finally { Native.CloseHandle(hp); }
    }

    public static void Activate(IntPtr h)
    {
        if (Native.IsIconic(h)) Native.ShowWindow(h, 9); // SW_RESTORE
        Native.SetForegroundWindow(h);
        if (Native.GetForegroundWindow() != h)
        {
            // Fallback: a synthetic Alt press unlocks SetForegroundWindow.
            Native.keybd_event(0x12, 0, 0, UIntPtr.Zero);
            Native.SetForegroundWindow(h);
            Native.keybd_event(0x12, 0, 2, UIntPtr.Zero);
        }
        Native.BringWindowToTop(h);
    }

    public static void Close(IntPtr h) => Native.PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero);
    public static void Minimize(IntPtr h) => Native.ShowWindow(h, 6);

    /// <summary>Opens a file, app, folder or URI like a double-click (launched by Explorer, see <see cref="ShellLaunch"/>).</summary>
    public static void Run(string file, string args = null)
    {
        try { ShellLaunch.Run(file, args); }
        catch (Exception ex) { App.Log(ex); }
    }
}

internal static class Keys
{
    static readonly HashSet<byte> Extended = new() { 0x5B, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E };

    /// <summary>Presses keys in order, releases in reverse order.</summary>
    public static void Chord(params byte[] vks)
    {
        foreach (var k in vks) Native.keybd_event(k, 0, Extended.Contains(k) ? 1u : 0u, UIntPtr.Zero);
        for (int i = vks.Length - 1; i >= 0; i--)
            Native.keybd_event(vks[i], 0, (Extended.Contains(vks[i]) ? 1u : 0u) | 2u, UIntPtr.Zero);
    }

    public const byte Ctrl = 0x11, Shift = 0x10, Alt = 0x12, WinKey = 0x5B;

    /// <summary>Gives focus back to the target window, then sends the chord.</summary>
    public static void SendTo(IntPtr target, params byte[] vks)
    {
        if (target != IntPtr.Zero && Native.IsWindow(target)) Win.Activate(target);
        Application.Current.Dispatcher.BeginInvoke(() => Chord(vks), DispatcherPriority.Background);
    }
}

/// <summary>Registers a window as a shell app bar so maximized windows avoid it.</summary>
internal sealed class AppBar
{
    public const uint ABE_TOP = 1, ABE_BOTTOM = 3;
    readonly IntPtr hwnd;
    readonly uint edge;
    readonly uint callback;
    int thickness;
    bool registered;

    public event Action<RECT> Positioned;
    public event Action<bool> FullScreen;

    /// <summary>Display the bar sits on (physical px); the primary one when not given.</summary>
    public Func<RECT> Monitor { get; set; } = () => Screen.Primary;

    public AppBar(Window w, uint edge)
    {
        hwnd = Win.Handle(w);
        this.edge = edge;
        callback = Native.RegisterWindowMessage("MacSkinAppBar" + edge);
        HwndSource.FromHwnd(hwnd).AddHook(Hook);
    }

    APPBARDATA Data() => new() { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = hwnd, uCallbackMessage = callback, uEdge = edge };

    /// <summary>Re-reserves the space after <see cref="Monitor"/> changed (the Dock moving to another display).</summary>
    public void Refresh() { if (registered) SetPos(); }

    public void SetThickness(int px)
    {
        // unchanged: no ABM_SETPOS, which would make the shell re-layout every maximized window
        if (registered && px == thickness) return;
        thickness = px;
        if (px <= 0) { Unregister(); return; }
        if (!registered)
        {
            var d = Data();
            Native.SHAppBarMessage(0, ref d); // ABM_NEW
            registered = true;
        }
        SetPos();
    }

    void SetPos()
    {
        var mon = Monitor();
        var d = Data();
        d.rc = mon;
        if (edge == ABE_TOP) d.rc.Bottom = mon.Top + thickness; else d.rc.Top = mon.Bottom - thickness;
        Native.SHAppBarMessage(2, ref d); // ABM_QUERYPOS
        if (edge == ABE_TOP) d.rc.Bottom = d.rc.Top + thickness; else d.rc.Top = d.rc.Bottom - thickness;
        Native.SHAppBarMessage(3, ref d); // ABM_SETPOS
        Positioned?.Invoke(d.rc);
    }

    public void Unregister()
    {
        if (!registered) return;
        var d = Data();
        Native.SHAppBarMessage(1, ref d); // ABM_REMOVE
        registered = false;
    }

    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == callback)
        {
            switch (w.ToInt32())
            {
                case 1: if (registered) SetPos(); break;               // ABN_POSCHANGED
                case 2: FullScreen?.Invoke(l != IntPtr.Zero); break;   // ABN_FULLSCREENAPP
            }
        }
        return IntPtr.Zero;
    }
}

internal static class TaskbarHider
{
    static DispatcherTimer timer;

    static IEnumerable<IntPtr> Trays()
    {
        var list = new List<IntPtr>();
        Native.EnumWindows((h, _) =>
        {
            var c = Win.Class(h);
            if ((c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd") && IsExplorer(h)) list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    // MacSkin's tray host also owns a "Shell_TrayWnd": only touch Explorer's real taskbar.
    static bool IsExplorer(IntPtr h)
    {
        Native.GetWindowThreadProcessId(h, out uint pid);
        return Win.ProcessPath(pid)?.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase) == true;
    }

    static IntPtr ExplorerTray()
    {
        IntPtr found = IntPtr.Zero;
        Native.EnumWindows((h, _) => { if (Win.Class(h) == "Shell_TrayWnd" && IsExplorer(h)) { found = h; return false; } return true; }, IntPtr.Zero);
        return found;
    }

    static int GetState()
    {
        var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        return (int)Native.SHAppBarMessage(4, ref d);
    }

    static void SetState(int s)
    {
        var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = ExplorerTray(), lParam = new IntPtr(s) };
        Native.SHAppBarMessage(10, ref d);
    }

    public static bool Active => timer != null;

    public static void Hide(Config cfg)
    {
        if (cfg.PrevTaskbarState == null) { cfg.PrevTaskbarState = GetState(); cfg.Save(); }
        SetState(1); // ABS_AUTOHIDE: frees the work area
        Apply();
        // Normal priority: at Background the check starves while the Dock animates every frame,
        // and the taskbar Windows re-shows (work area change when the Dock moves display) stayed ~1 s.
        timer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal, (_, _) => Apply(), Application.Current.Dispatcher);
        timer.Start();
        // and hide it again the moment Explorer shows it
        if (showHook == IntPtr.Zero)
        {
            showCb = OnShow;
            showHook = Native.SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, showCb, 0, 0, 0x2); // EVENT_OBJECT_SHOW, skip own process
        }
    }

    static IntPtr showHook;
    static Native.WinEventDelegate showCb;

    static void OnShow(IntPtr hk, uint ev, IntPtr h, int obj, int child, uint thread, uint time)
    {
        if (obj != 0 || timer == null) return; // OBJID_WINDOW only, and only while hiding
        if (cachedTrays.Contains(h) || (Win.Class(h) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" && IsExplorer(h)))
        {
            Vanish(h);
            Native.ShowWindow(h, 0);
            if (!cachedTrays.Contains(h)) cachedTrays.Add(h);
        }
    }

    static List<IntPtr> cachedTrays = new();
    static DateTime lastScan;

    /// <summary>Cheap check every tick; the full window scan only every 5 s or when a handle died (Explorer restart).</summary>
    static void Apply()
    {
        if (cachedTrays.Count == 0 || (DateTime.Now - lastScan).TotalSeconds > 5 || cachedTrays.Any(h => !Native.IsWindow(h)))
        {
            cachedTrays = Trays().ToList();
            lastScan = DateTime.Now;
        }
        foreach (var h in cachedTrays)
        {
            Vanish(h);
            if (Native.IsWindowVisible(h)) Native.ShowWindow(h, 0);
        }
    }

    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    const long WS_EX_LAYERED = 0x80000;
    static readonly HashSet<IntPtr> vanished = new();

    /// <summary>
    /// Fully transparent as well as hidden: Explorer re-shows its taskbars whenever the work area changes
    /// (the Dock moving to another display), and they flashed until hidden again. Invisible even then.
    /// </summary>
    static void Vanish(IntPtr h)
    {
        if (vanished.Contains(h) && Native.IsWindow(h)) return;
        long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
        if ((ex & WS_EX_LAYERED) == 0) Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(ex | WS_EX_LAYERED));
        if (SetLayeredWindowAttributes(h, 0, 0, 0x2)) vanished.Add(h); // LWA_ALPHA
    }

    static void Unvanish(IntPtr h)
    {
        long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
        if ((ex & WS_EX_LAYERED) != 0) Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(ex & ~WS_EX_LAYERED));
    }

    public static void Restore(Config cfg)
    {
        timer?.Stop();
        timer = null;
        if (showHook != IntPtr.Zero) { Native.UnhookWinEvent(showHook); showHook = IntPtr.Zero; }
        if (cfg.PrevTaskbarState is int s) SetState(s);
        // always (also from --restore after a crash): Explorer's taskbars are never layered on their own
        foreach (var h in Trays()) { Unvanish(h); Native.ShowWindow(h, 8); } // SW_SHOWNA
        vanished.Clear();
        cfg.PrevTaskbarState = null;
        cfg.Save();
    }
}

internal sealed record AppWindow(IntPtr Hwnd, string Path, string Aumid, string Title);

internal static class WindowTracker
{
    static readonly uint MyPid = (uint)Environment.ProcessId;
    static readonly HashSet<string> IgnoredClasses = new()
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow",
        "ForegroundStaging", "MultitaskingViewFrame", "TaskListThumbnailWnd",
    };

    public static bool IsShellSurface(IntPtr h) => IgnoredClasses.Contains(Win.Class(h));

    static bool IsAppWindow(IntPtr h)
    {
        if (!Native.IsWindowVisible(h)) return false;
        if (Native.GetWindow(h, 4) != IntPtr.Zero) return false; // owned
        long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
        bool appWin = (ex & Native.WS_EX_APPWINDOW) != 0;
        if (!appWin && (ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0) return false;
        if (Native.GetWindowTextLength(h) == 0) return false;
        if (Win.IsCloaked(h)) return false;
        return !IgnoredClasses.Contains(Win.Class(h));
    }

    /// <summary>Real process id behind a window (unwraps UWP ApplicationFrameHost).</summary>
    public static uint RealPid(IntPtr h, out string path)
    {
        Native.GetWindowThreadProcessId(h, out uint pid);
        path = Win.ProcessPath(pid);
        if (path != null && path.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            uint host = pid, child = 0;
            Native.EnumChildWindows(h, (c, _) =>
            {
                Native.GetWindowThreadProcessId(c, out uint p);
                if (p != host) { child = p; return false; }
                return true;
            }, IntPtr.Zero);
            if (child != 0) { pid = child; path = Win.ProcessPath(child) ?? path; }
        }
        return pid;
    }

    public static List<AppWindow> GetWindows()
    {
        var result = new List<AppWindow>();
        var cache = new Dictionary<uint, string>();
        Native.EnumWindows((h, _) =>
        {
            if (!IsAppWindow(h)) return true;
            uint pid = RealPid(h, out var path);
            if (pid == MyPid || path == null) return true;
            if (path.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) return true;
            if (!cache.TryGetValue(pid, out var aumid)) cache[pid] = aumid = Win.Aumid(pid);
            result.Add(new AppWindow(h, path, aumid, Win.Title(h)));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    static readonly Dictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);

    // ---- apps run by a shared engine (Wakfu = Ankama\Wakfu\jre\bin\javaw.exe) ----

    static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase) { "javaw.exe", "java.exe", "pythonw.exe", "python.exe" };
    static readonly HashSet<string> EngineFolders = new(StringComparer.OrdinalIgnoreCase) { "bin", "jre", "jdk", "runtime", "java", "lib", "jvm", "x64", "x86", "amd64", "server", "client", "scripts" };

    /// <summary>True for java / python executables: the app is the program they run, not them.</summary>
    public static bool IsHost(string path) => !string.IsNullOrEmpty(path) && Hosts.Contains(Path.GetFileName(path));

    /// <summary>
    /// The app's own folder above a bundled engine (…\Wakfu\jre\bin → …\Wakfu),
    /// or null for a shared install (Program Files\Java, Python310…).
    /// </summary>
    public static string HostedHome(string path)
    {
        try
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(path));
            while (dir?.Parent != null && (EngineFolders.Contains(dir.Name) || dir.Name.StartsWith("jdk", StringComparison.OrdinalIgnoreCase)
                   || dir.Name.StartsWith("jre", StringComparison.OrdinalIgnoreCase)))
                dir = dir.Parent;
            if (dir == null) return null;
            var n = dir.Name.ToLowerInvariant();
            if (n.StartsWith("java") || n.StartsWith("python") || n.StartsWith("openjdk") || n.Contains("adoptium") || n.Contains("temurin")
                || n is "program files" or "program files (x86)" or "programs" or "windowsapps") return null;
            return dir.FullName;
        }
        catch { return null; }
    }

    /// <summary>Icon shipped in a hosted app's folder (icon.png, icon.ico, the first .ico…), or null.</summary>
    public static string HostedIconFile(string path)
    {
        var home = HostedHome(path);
        if (home == null) return null;
        try
        {
            foreach (var n in new[] { "icon.png", "icon.ico", "logo.png", "app.ico", "app.png" })
                if (File.Exists(Path.Combine(home, n))) return Path.Combine(home, n);
            return Directory.EnumerateFiles(home, "*.ico").FirstOrDefault();
        }
        catch { return null; }
    }

    public static string FriendlyName(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        string n;
        lock (NameCache) if (NameCache.TryGetValue(path, out n)) return n;
        string file = Path.GetFileName(path);
        if (file.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) n = "Explorateur";
        else if (IsHost(path) && HostedHome(path) is string home) n = Path.GetFileName(home);
        else
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(path);
                n = !string.IsNullOrWhiteSpace(vi.FileDescription) ? vi.FileDescription.Trim()
                  : !string.IsNullOrWhiteSpace(vi.ProductName) ? vi.ProductName.Trim() : null;
            }
            catch { }
            n ??= Path.GetFileNameWithoutExtension(path);
            if (n.Length > 32) n = Path.GetFileNameWithoutExtension(path);
        }
        lock (NameCache) NameCache[path] = n;
        return n;
    }
}

internal static class IconLoader
{
    static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource Get(string parsingName)
    {
        if (string.IsNullOrEmpty(parsingName)) return null;
        ImageSource img;
        lock (Cache) if (Cache.TryGetValue(parsingName, out img)) return img;
        img = Load(parsingName, 256);
        lock (Cache) Cache[parsingName] = img;
        return img;
    }

    /// <summary>Not cached: for one-shot uses (Launchpad keeps only the styled result).</summary>
    public static ImageSource GetUncached(string parsingName, int size) => string.IsNullOrEmpty(parsingName) ? null : Load(parsingName, size);

    /// <summary>An image file itself (not its file-type icon): png / ico shipped with an app.</summary>
    public static ImageSource FromFile(string file)
    {
        try
        {
            var bi = new System.Windows.Media.Imaging.BitmapImage();
            bi.BeginInit();
            bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bi.UriSource = new Uri(file);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] static extern IntPtr GetClassLongPtr(IntPtr h, int i);

    /// <summary>The icon a window shows in its title bar (big one first).</summary>
    public static ImageSource FromWindow(IntPtr hwnd)
    {
        try
        {
            IntPtr icon = IntPtr.Zero;
            foreach (int kind in new[] { 1, 2, 0 }) // ICON_BIG, ICON_SMALL2, ICON_SMALL
            {
                SendMessageTimeout(hwnd, 0x7F, new IntPtr(kind), IntPtr.Zero, 0x2, 100, out icon); // WM_GETICON
                if (icon != IntPtr.Zero) break;
            }
            if (icon == IntPtr.Zero) icon = GetClassLongPtr(hwnd, -14); // GCLP_HICON
            if (icon == IntPtr.Zero) return null;
            var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        catch { return null; }
    }

    static ImageSource Load(string name, int size)
    {
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            Native.SHCreateItemFromParsingName(name, IntPtr.Zero, ref iid, out var fac);
            try
            {
                int hr = fac.GetImage(new SIZE { cx = size, cy = size }, 0x1 | 0x4, out IntPtr hbmp); // BIGGERSIZEOK | ICONONLY
                if (hr != 0) hr = fac.GetImage(new SIZE { cx = size, cy = size }, 0x1, out hbmp);
                if (hr != 0 || hbmp == IntPtr.Zero) return null;
                try { return FromHBitmap(hbmp); }
                finally { Native.DeleteObject(hbmp); }
            }
            finally { Marshal.ReleaseComObject(fac); }
        }
        catch { return null; }
    }

    static BitmapSource FromHBitmap(IntPtr h)
    {
        var ds = new DIBSECTION();
        int n = Native.GetObject(h, Marshal.SizeOf<DIBSECTION>(), ref ds);
        var bm = ds.dsBm;
        if (n == 0 || bm.bmBitsPixel != 32 || bm.bmBits == IntPtr.Zero)
        {
            var b = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            b.Freeze();
            return b;
        }
        int w = bm.bmWidth, hh = Math.Abs(bm.bmHeight), stride = w * 4;
        var px = new byte[stride * hh];
        Marshal.Copy(bm.bmBits, px, 0, px.Length);
        bool bottomUp = n >= Marshal.SizeOf<DIBSECTION>() && ds.dsBmih.biHeight > 0;
        if (bottomUp)
        {
            var row = new byte[stride];
            for (int y = 0; y < hh / 2; y++)
            {
                Buffer.BlockCopy(px, y * stride, row, 0, stride);
                Buffer.BlockCopy(px, (hh - 1 - y) * stride, px, y * stride, stride);
                Buffer.BlockCopy(row, 0, px, (hh - 1 - y) * stride, stride);
            }
        }
        bool alpha = false;
        for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { alpha = true; break; }
        var bmp = BitmapSource.Create(w, hh, 96, 96, alpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, px, stride);
        bmp.Freeze();
        return bmp;
    }
}
