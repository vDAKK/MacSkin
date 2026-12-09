using System.ComponentModel;
using ManagedShell;
using ManagedShell.Common.Helpers;
using ManagedShell.WindowsTray;

namespace MacSkin;

/// <summary>
/// Notification-area icons (the "tray") for the menu bar, via ManagedShell (same engine as RetroBar):
/// it registers as the shell tray host, receives every app's icon and forwards everything
/// to Explorer so Windows keeps working normally.
/// </summary>
internal static class Tray
{
    static ShellManager shell;

    public static System.Collections.IEnumerable Icons => shell?.NotificationArea?.TrayIcons;

    public static void Start()
    {
        if (shell != null) return;
        try
        {
            var cfg = ShellManager.DefaultShellConfig;
            cfg.EnableTasksService = false;
            cfg.AutoStartTasksService = false;
            cfg.EnableTrayService = true;
            cfg.AutoStartTrayService = true;
            shell = new ShellManager(cfg);
        }
        catch (Exception ex) { App.Log(ex); shell = null; }
    }

    public static void Stop()
    {
        try { shell?.Dispose(); } catch (Exception ex) { App.Log(ex); }
        shell = null;
    }

    public static uint MouseParam => MouseHelper.GetCursorPositionParam();

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetDoubleClickTime();
    public static int DoubleClickTime => (int)GetDoubleClickTime();
}
