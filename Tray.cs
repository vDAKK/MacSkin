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

    // Windows' own Volume / Network / Power icons: the menu bar has its own (Son, Wi-Fi, batterie);
    // keeping them would show a second speaker that opens Windows' Quick Settings instead.
    static readonly HashSet<Guid> Replaced = new()
    {
        new("7820ae73-23e3-4229-82c1-e41cb67d5b9c"), // volume
        new("7820ae74-23e3-4229-82c1-e41cb67d5b9c"), // network
        new("7820ae75-23e3-4229-82c1-e41cb67d5b9c"), // power
    };

    static System.Windows.Data.ListCollectionView view;
    static object viewSource;

    public static System.Collections.IEnumerable Icons
    {
        get
        {
            var icons = shell?.NotificationArea?.TrayIcons;
            if (icons == null) return null;
            if (view == null || !ReferenceEquals(viewSource, icons))
            {
                viewSource = icons;
                view = new System.Windows.Data.ListCollectionView(icons) { Filter = o => !(o is NotifyIcon n && Replaced.Contains(n.GUID)) };
            }
            return view;
        }
    }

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
