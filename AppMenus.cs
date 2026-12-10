using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace MacSkin;

/// <summary>One top-level menu of the foreground app (shown as a title in the menu bar).</summary>
internal sealed class AppMenuTitle
{
    public string Title;
    public IntPtr Hwnd;              // the app window that owns the menu
    public IntPtr SubMenu;           // Win32 menus: the popup HMENU, rebuilt as a glass menu on click
    public int Index;
    public AutomationElement Uia;    // UI Automation menus: expanded in the app itself on click
    public bool Hidden;              // remembered title of a menu bar the app currently hides (opened with Alt)
}

/// <summary>One entry of a Win32 popup menu, read from another process.</summary>
internal sealed class AppMenuEntry
{
    public string Text, Gesture;
    public uint Id;
    public bool Separator, Enabled, Checked, Submenu;
    public int Pos;                     // position in its native menu (to select it there)
    public List<AppMenuEntry> Children; // non-null for submenus
}

/// <summary>
/// Reads the real menus of the foreground app, macOS style:
/// classic Win32 menu bars (HMENU) are rebuilt item by item and run with WM_COMMAND;
/// other toolkits (WinUI, Qt, WPF, VS Code…) are found with UI Automation and their own menu is opened.
/// </summary>
internal static class AppMenus
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MENUITEMINFO
    {
        public uint cbSize, fMask, fType, fState, wID;
        public IntPtr hSubMenu, hbmpChecked, hbmpUnchecked, dwItemData, dwTypeData;
        public uint cch;
        public IntPtr hbmpItem;
    }

    [DllImport("user32.dll")] static extern IntPtr GetMenu(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsMenu(IntPtr m);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(IntPtr m);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMenuItemInfo(IntPtr m, uint item, bool byPos, ref MENUITEMINFO mii);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);

    const uint MIIM_STATE = 0x1, MIIM_ID = 0x2, MIIM_SUBMENU = 0x4, MIIM_STRING = 0x40, MIIM_FTYPE = 0x100;
    const uint MFT_SEPARATOR = 0x800, MFS_DISABLED = 0x3, MFS_CHECKED = 0x8;
    const uint WM_COMMAND = 0x111, WM_INITMENU = 0x116, WM_INITMENUPOPUP = 0x117;
    const uint SMTO_ABORTIFHUNG = 0x2;

    // ---------------- Win32 menus ----------------

    /// <summary>Top-level titles of a classic Win32 menu bar, or null when the window has none.</summary>
    public static List<AppMenuTitle> ReadWin32(IntPtr hwnd)
    {
        var menu = GetMenu(hwnd);
        if (menu == IntPtr.Zero || !IsMenu(menu)) return null;
        int n = GetMenuItemCount(menu);
        if (n <= 0) return null;
        var list = new List<AppMenuTitle>();
        for (int i = 0; i < n; i++)
        {
            var mii = Info(menu, i, out string text);
            if (mii.hSubMenu == IntPtr.Zero || (mii.fType & MFT_SEPARATOR) != 0) continue;
            var (title, _) = Clean(text);
            if (string.IsNullOrWhiteSpace(title)) continue;
            list.Add(new AppMenuTitle { Title = title, Hwnd = hwnd, SubMenu = mii.hSubMenu, Index = i });
        }
        return list.Count > 0 ? list : null;
    }

    /// <summary>Items of a popup menu, after letting the app update them (enabled / checked / recent files).</summary>
    public static List<AppMenuEntry> ReadPopup(IntPtr hwnd, IntPtr popup, int index, bool init = true, int depth = 0)
    {
        if (init)
        {
            if (depth == 0) SendMessageTimeout(hwnd, WM_INITMENU, GetMenu(hwnd), IntPtr.Zero, SMTO_ABORTIFHUNG, 150, out _);
            SendMessageTimeout(hwnd, WM_INITMENUPOPUP, popup, new IntPtr(index & 0xFFFF), SMTO_ABORTIFHUNG, 150, out _);
        }
        var list = new List<AppMenuEntry>();
        if (!IsMenu(popup)) return list;
        int n = GetMenuItemCount(popup);
        for (int i = 0; i < n; i++)
        {
            var mii = Info(popup, i, out string text);
            if ((mii.fType & MFT_SEPARATOR) != 0)
            {
                if (list.Count > 0 && !list[^1].Separator) list.Add(new AppMenuEntry { Separator = true });
                continue;
            }
            var (label, gesture) = Clean(text);
            if (string.IsNullOrWhiteSpace(label)) { Unreadable++; continue; } // owner-drawn / bitmap items: nothing to show
            var e = new AppMenuEntry
            {
                Text = label, Gesture = gesture, Id = mii.wID, Pos = i,
                Enabled = (mii.fState & MFS_DISABLED) == 0,
                Checked = (mii.fState & MFS_CHECKED) != 0,
            };
            if (mii.hSubMenu != IntPtr.Zero && depth < 4) e.Children = ReadPopup(hwnd, mii.hSubMenu, i, init, depth + 1);
            list.Add(e);
        }
        if (list.Count > 0 && list[^1].Separator) list.RemoveAt(list.Count - 1);
        return list;
    }

    /// <summary>Items skipped by <see cref="ReadPopup"/> because they have no text (owner-drawn); reset by the caller.</summary>
    [ThreadStatic] public static int Unreadable;

    public static void Run(IntPtr hwnd, uint id) => Native.PostMessage(hwnd, WM_COMMAND, new IntPtr(id & 0xFFFF), IntPtr.Zero);

    static MENUITEMINFO Info(IntPtr menu, int pos, out string text)
    {
        var mii = new MENUITEMINFO { cbSize = (uint)Marshal.SizeOf<MENUITEMINFO>(), fMask = MIIM_STATE | MIIM_ID | MIIM_SUBMENU | MIIM_FTYPE | MIIM_STRING };
        text = null;
        if (!GetMenuItemInfo(menu, (uint)pos, true, ref mii)) return mii;
        if (mii.cch == 0 || (mii.fType & MFT_SEPARATOR) != 0) return mii;
        uint cch = mii.cch + 1;
        var buf = Marshal.AllocHGlobal((int)cch * 2);
        try
        {
            mii.dwTypeData = buf;
            mii.cch = cch;
            if (GetMenuItemInfo(menu, (uint)pos, true, ref mii)) text = Marshal.PtrToStringUni(buf);
        }
        finally { Marshal.FreeHGlobal(buf); mii.dwTypeData = IntPtr.Zero; }
        return mii;
    }

    /// <summary>"&amp;Fichier\tCtrl+N" → ("Fichier", "Ctrl+N").</summary>
    static (string, string) Clean(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return (raw, "");
        string gesture = "";
        int tab = raw.IndexOf('\t');
        if (tab >= 0) { gesture = raw[(tab + 1)..].Trim(); raw = raw[..tab]; }
        var sb = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '&') { if (i + 1 < raw.Length && raw[i + 1] == '&') { sb.Append('&'); i++; } continue; }
            sb.Append(raw[i]);
        }
        return (sb.ToString().Trim(), gesture);
    }

    // ---------------- UI Automation menus ----------------

    // Chromium/Electron turn on their (costly) accessibility mode for any UI Automation client, and VS Code then
    // assumes a screen reader. Only probe the Electron editors whose menu bar we want; skip other Chromium windows.
    static readonly string[] ChromiumAllowed = { "code", "code - insiders", "cursor", "vscodium", "windsurf", "kiro", "trae" };

    // Games never have a menu bar, and their anti-cheat can take a UI Automation client for a bot
    // (Dofus refused to start while it was being probed): never touch them.
    static readonly string[] GameClasses = { "UnityWndClass", "UnrealWindow", "SDL_app", "GLFW30", "CryENGINE", "LaunchUnrealUWindowsClient", "Valve001" };
    static readonly string[] GameFolders =
    {
        @"\ankama\", @"\ankama launcher", @"\steamapps\", @"\epic games\", @"\riot games\", @"\battle.net\", @"\xboxgames\",
        @"\ea games\", @"\electronic arts\", @"\ubisoft\", @"\gog galaxy\", @"\rockstar games\", @"\curseforge\", @"\minecraft",
    };

    static bool IsGame(IntPtr hwnd, string path)
    {
        var cls = Win.Class(hwnd);
        if (GameClasses.Any(c => cls.StartsWith(c, StringComparison.OrdinalIgnoreCase))) return true;
        var p = path.ToLowerInvariant();
        return GameFolders.Any(p.Contains);
    }

    /// <summary>False for windows whose menus must not be read at all (games: not even their Win32 menu).</summary>
    public static bool Allowed(IntPtr hwnd, string path) => string.IsNullOrEmpty(path) || !IsGame(hwnd, path);

    public static bool CanProbe(IntPtr hwnd, string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        if (IsGame(hwnd, path)) return false;
        var exe = System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        if (exe is "explorer" or "applicationframehost" or "searchhost" or "startmenuexperiencehost" or "shellexperiencehost") return false;
        if (Win.Class(hwnd).StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)) return ChromiumAllowed.Contains(exe);
        if (Win.Class(hwnd).StartsWith("MozillaWindowClass", StringComparison.Ordinal)) return false;
        return true;
    }

    static readonly Condition MenuBarCond = new AndCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuBar),
        new NotCondition(new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemMenuBar")),
        new NotCondition(new PropertyCondition(AutomationElement.AutomationIdProperty, "MenuBar_System")));

    /// <summary>Top-level titles of the app's own menu bar found with UI Automation (slow: call off the UI thread).</summary>
    public static List<AppMenuTitle> ReadUia(IntPtr hwnd, bool retry = true)
    {
        var root = AutomationElement.FromHandle(hwnd);
        var bar = root.FindFirst(TreeScope.Descendants, MenuBarCond);
        if (bar == null && retry)
        {
            // Chromium builds its accessibility tree on the first request: ask once more.
            if (!Win.Class(hwnd).StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)) return null;
            Thread.Sleep(400);
            bar = root.FindFirst(TreeScope.Descendants, MenuBarCond);
            if (bar == null) return null;
        }
        if (bar == null) return null;
        var list = new List<AppMenuTitle>();
        var items = bar.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem));
        foreach (AutomationElement it in items)
        {
            string name;
            try { if (it.Current.IsOffscreen) continue; name = it.Current.Name; } catch { continue; }
            var (title, _) = Clean(name);
            if (string.IsNullOrWhiteSpace(title)) continue;
            list.Add(new AppMenuTitle { Title = title, Hwnd = hwnd, Uia = it, Index = list.Count });
        }
        return list.Count > 0 ? list : null;
    }

    static bool Usable(AutomationElement el)
    {
        try { return el != null && !el.Current.IsOffscreen && !el.Current.BoundingRectangle.IsEmpty; }
        catch { return false; }
    }

    /// <summary>
    /// Opens the app's own menu for this title. When the app hides its menu bar (VS Code with
    /// "window.menuBarVisibility": "toggle"), Alt brings it back first, then the title is found by name.
    /// Runs off the UI thread.
    /// </summary>
    public static void OpenUia(AppMenuTitle t) => Expand(t, out _);

    /// <summary>Opens the title's menu in the app; <paramref name="usedAlt"/> tells whether its bar had to be shown with Alt.</summary>
    static bool Expand(AppMenuTitle t, out bool usedAlt)
    {
        usedAlt = false;
        var el = t.Uia;
        if (!Usable(el))
        {
            el = null;
            // the window's elements can be recreated: look the title up again before resorting to Alt
            try { el = ReadUia(t.Hwnd, retry: false)?.FirstOrDefault(m => m.Title == t.Title)?.Uia; } catch { }
            if (!Usable(el))
            {
                Native.SetForegroundWindow(t.Hwnd);
                Thread.Sleep(60);
                Keys.Chord(Keys.Alt);
                usedAlt = true;
                el = null;
                for (int i = 0; i < 8 && el == null; i++)
                {
                    Thread.Sleep(80);
                    try { el = ReadUia(t.Hwnd, retry: false)?.FirstOrDefault(m => m.Title == t.Title)?.Uia; } catch { }
                }
                if (el == null) return false;
            }
            t.Uia = el;
        }
        try
        {
            if (el.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var p)) { ((ExpandCollapsePattern)p).Expand(); return true; }
            if (el.TryGetCurrentPattern(InvokePattern.Pattern, out var i)) { ((InvokePattern)i).Invoke(); return true; }
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        try
        {
            var r = el.Current.BoundingRectangle;
            if (r.IsEmpty) return false;
            Native.GetCursorPos(out var back);
            Native.SetCursorPos((int)(r.Left + r.Width / 2), (int)(r.Top + r.Height / 2));
            mouse_event(0x2, 0, 0, 0, UIntPtr.Zero); // left down
            mouse_event(0x4, 0, 0, 0, UIntPtr.Zero); // left up
            Native.SetCursorPos(back.X, back.Y);
            return true;
        }
        catch (Exception ex) { App.Log(ex); return false; }
    }

    static AutomationElement WaitForMenu(IntPtr hwnd)
    {
        var root = AutomationElement.FromHandle(hwnd);
        var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Menu);
        for (int i = 0; i < 12; i++)
        {
            var m = root.FindFirst(TreeScope.Descendants, cond);
            if (m != null) return m;
            Thread.Sleep(50);
        }
        return null;
    }

    static void CloseMenu(AppMenuTitle t, bool usedAlt)
    {
        try
        {
            if (t.Uia != null && t.Uia.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var p)) ((ExpandCollapsePattern)p).Collapse();
        }
        catch { }
        if (usedAlt) { Thread.Sleep(30); Keys.Chord(0x1B); Keys.Chord(0x1B); } // Esc: leave the menu bar so the app hides it again
    }

    /// <summary>
    /// Contents of a UI Automation menu (VS Code, Cursor…): the app's menu is opened for an instant,
    /// read (label, shortcut, enabled, separators, submenus) and closed again. Runs off the UI thread.
    /// </summary>
    public static List<AppMenuEntry> ReadUiaMenu(AppMenuTitle t)
    {
        if (!Expand(t, out bool alt)) return null;
        try
        {
            var menu = WaitForMenu(t.Hwnd);
            if (menu == null) return null;
            var list = new List<AppMenuEntry>();
            foreach (AutomationElement c in menu.FindAll(TreeScope.Children, Condition.TrueCondition))
            {
                var info = c.Current;
                if (info.ControlType == ControlType.MenuItem)
                {
                    // Name is "Label Shortcut"; the label alone is the name of its first child
                    string full = info.Name ?? "", label = full;
                    try { if (TreeWalker.ControlViewWalker.GetFirstChild(c) is { } lbl && !string.IsNullOrEmpty(lbl.Current.Name)) label = lbl.Current.Name; } catch { }
                    string gesture = full.StartsWith(label, StringComparison.Ordinal) ? full[label.Length..].Trim() : "";
                    var (text, _) = Clean(label);
                    bool sub = c.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out _);
                    list.Add(new AppMenuEntry { Text = text, Gesture = sub ? "" : gesture, Enabled = info.IsEnabled, Submenu = sub });
                }
                else if (string.IsNullOrEmpty(info.Name) && list.Count > 0 && !list[^1].Separator)
                    list.Add(new AppMenuEntry { Separator = true });
            }
            if (list.Count > 0 && list[^1].Separator) list.RemoveAt(list.Count - 1);
            return list;
        }
        finally { CloseMenu(t, alt); }
    }

    /// <summary>Runs an item of a UI Automation menu: opens the app's menu and invokes the item by label.</summary>
    public static void RunUia(AppMenuTitle t, string label)
    {
        if (!Expand(t, out bool alt)) return;
        var menu = WaitForMenu(t.Hwnd);
        if (menu == null) { CloseMenu(t, alt); return; }
        foreach (AutomationElement c in menu.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem)))
        {
            string name;
            try { name = TreeWalker.ControlViewWalker.GetFirstChild(c)?.Current.Name ?? c.Current.Name; } catch { continue; }
            if (Clean(name).Item1 != label) continue;
            try
            {
                if (c.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var ex)) { ((ExpandCollapsePattern)ex).Expand(); return; } // submenu: shown in the app
                if (c.TryGetCurrentPattern(InvokePattern.Pattern, out var inv)) { ((InvokePattern)inv).Invoke(); return; }
            }
            catch (Exception e) { App.Log(e); }
            return;
        }
        CloseMenu(t, alt);
    }
}
