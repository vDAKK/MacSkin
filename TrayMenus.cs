using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using ManagedShell.WindowsTray;

namespace MacSkin;

/// <summary>
/// Glass menus for the tray icons. Their menus are classic Win32 popup menus drawn by each app
/// (Explorer, Steam, 7-Zip…), which another process cannot restyle. So, right after a click on a tray
/// icon: the app's popup is caught as it opens, read (MN_GETHMENU), cancelled, and the same items are
/// shown as a MacSkin glass menu under the icon. Choosing an item replays the click with the native
/// popup kept off-screen and selects that item in it, so the app runs its own command as usual.
/// An app whose menu cannot be read or does not reopen keeps its Windows menu.
/// </summary>
internal static class TrayMenus
{
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc cb, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);

    const uint EVENT_SYSTEM_MENUPOPUPSTART = 0x0006;
    const uint MN_GETHMENU = 0x01E1, MN_SELECTITEM = 0x01E5, MN_CANCELMENUS = 0x01E6;
    const uint WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101;
    const int VK_RETURN = 0x0D, VK_RIGHT = 0x27;
    const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

    static IntPtr hook;
    static WinEventProc cb;

    // armed by a click on a tray icon
    static NotifyIcon armedIcon;
    static FrameworkElement armedAnchor;
    static MouseButton armedButton;
    static uint armedPid;
    static DateTime armedUntil, clickedAt;

    // replaying a choice: path of item positions to select in the (hidden) native menu
    static List<int> replay;
    static int replayDepth;
    static string replayKey;

    // apps whose menu could not be reopened: they keep their Windows menu for this session
    static readonly HashSet<string> broken = new();

    public static void Start()
    {
        if (hook != IntPtr.Zero) return;
        cb = OnPopup;
        hook = SetWinEventHook(EVENT_SYSTEM_MENUPOPUPSTART, EVENT_SYSTEM_MENUPOPUPSTART, IntPtr.Zero, cb, 0, 0, 0x2); // out of context, skip own process
    }

    public static void Stop()
    {
        if (hook != IntPtr.Zero) UnhookWinEvent(hook);
        hook = IntPtr.Zero;
        armedIcon = null;
        replay = null;
    }

    static string KeyOf(NotifyIcon icon) => icon.Path + "|" + icon.UID;

    /// <summary>Called on mouse down on a tray icon, before the click is forwarded to its app.</summary>
    public static void Arm(NotifyIcon icon, FrameworkElement anchor, MouseButton button)
    {
        if (hook == IntPtr.Zero || icon == null || replay != null) return;
        if (broken.Contains(KeyOf(icon))) { armedIcon = null; return; }
        Native.GetWindowThreadProcessId(icon.HWnd, out armedPid);
        armedIcon = icon;
        armedAnchor = anchor;
        armedButton = button;
        clickedAt = DateTime.Now;
        armedUntil = clickedAt.AddMilliseconds(1500);
    }

    static void OnPopup(IntPtr hk, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time)
    {
        try
        {
            if (Win.Class(hwnd) != "#32768") return;
            if (replay != null) { Continue(hwnd); return; }
            if (armedIcon == null || DateTime.Now > armedUntil) return;
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != armedPid) return;
            Intercept(hwnd);
        }
        catch (Exception ex) { App.Log(ex); }
    }

    static IntPtr MenuOf(IntPtr popupWnd) =>
        SendMessageTimeout(popupWnd, MN_GETHMENU, IntPtr.Zero, IntPtr.Zero, 0x2, 150, out var hm) == IntPtr.Zero ? IntPtr.Zero : hm;

    static void Intercept(IntPtr popupWnd)
    {
        var icon = armedIcon;
        var anchor = armedAnchor;
        armedIcon = null;
        var hm = MenuOf(popupWnd);
        if (hm == IntPtr.Zero) return;

        AppMenus.Unreadable = 0;
        var items = AppMenus.ReadPopup(IntPtr.Zero, hm, 0, init: false);
        if (items.Count == 0 || AppMenus.Unreadable > 0) return; // owner-drawn menu: leave the app's own

        Native.SetWindowPos(popupWnd, IntPtr.Zero, -32000, -32000, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        SendMessageTimeout(popupWnd, MN_CANCELMENUS, IntPtr.Zero, IntPtr.Zero, 0x2, 150, out _);
        Show(icon, anchor, items);
    }

    static void Show(NotifyIcon icon, FrameworkElement anchor, List<AppMenuEntry> items)
    {
        if (anchor == null || !anchor.IsVisible || Window.GetWindow(anchor) is not Window host) return;
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom, VerticalOffset = 3 };
        var button = armedButton;
        Fill(cm.Items, items, new List<int>(), icon, button);
        anchor.SetResourceReference(Border.BackgroundProperty, "BarPressed");
        cm.Closed += (_, _) => ((Border)anchor).Background = System.Windows.Media.Brushes.Transparent;
        Glass.PrepareMenuHost(host);
        cm.IsOpen = true;
    }

    static void Fill(ItemCollection into, List<AppMenuEntry> items, List<int> parent, NotifyIcon icon, MouseButton button)
    {
        foreach (var it in items)
        {
            if (it.Separator) { into.Add(new Separator()); continue; }
            var mi = new MenuItem { Header = it.Text, InputGestureText = it.Gesture ?? "", IsEnabled = it.Enabled, IsChecked = it.Checked };
            var path = new List<int>(parent) { it.Pos };
            if (it.Children is { Count: > 0 }) Fill(mi.Items, it.Children, path, icon, button);
            else mi.Click += (_, _) => Choose(icon, path, button);
            into.Add(mi);
        }
    }

    /// <summary>Reopens the icon's native menu off-screen and selects the chosen item in it.</summary>
    static async void Choose(NotifyIcon icon, List<int> path, MouseButton button)
    {
        // a second click too soon would be taken for a double-click
        var wait = TimeSpan.FromMilliseconds(Tray.DoubleClickTime + 60) - (DateTime.Now - clickedAt);
        await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(80, wait.TotalMilliseconds)));

        replay = path;
        replayDepth = 0;
        replayKey = KeyOf(icon);
        int token = ++replayToken;
        uint mouse = Tray.MouseParam;
        icon.IconMouseDown(button, mouse, Tray.DoubleClickTime);
        icon.IconMouseUp(button, mouse, Tray.DoubleClickTime);

        await Task.Delay(2000);
        if (replay != null && token == replayToken)
        {
            // the app did not reopen its menu: it keeps its Windows menu from now on
            broken.Add(replayKey);
            App.Log($"tray menu: no reopening for {replayKey}, Windows menu kept");
            replay = null;
        }
    }

    static int replayToken;

    static void Continue(IntPtr popupWnd)
    {
        Native.SetWindowPos(popupWnd, IntPtr.Zero, -32000, -32000, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        int pos = replay[replayDepth];
        SendMessageTimeout(popupWnd, MN_SELECTITEM, new IntPtr(pos), IntPtr.Zero, 0x2, 150, out _);
        if (replayDepth < replay.Count - 1)
        {
            replayDepth++;                                       // open the submenu: the next popup continues
            Native.PostMessage(popupWnd, WM_KEYDOWN, new IntPtr(VK_RIGHT), IntPtr.Zero);
            Native.PostMessage(popupWnd, WM_KEYUP, new IntPtr(VK_RIGHT), IntPtr.Zero);
            return;
        }
        replay = null;
        Native.PostMessage(popupWnd, WM_KEYDOWN, new IntPtr(VK_RETURN), IntPtr.Zero);
        Native.PostMessage(popupWnd, WM_KEYUP, new IntPtr(VK_RETURN), IntPtr.Zero);
    }
}
