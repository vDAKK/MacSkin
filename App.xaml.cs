using System.IO;
using System.Windows;

namespace MacSkin;

public partial class App : Application
{
    public static Config Cfg { get; private set; }
    /// <summary>One menu bar per display (macOS); <see cref="Bar"/> is the primary display's.</summary>
    internal static readonly List<MenuBarWindow> Bars = new();
    internal static MenuBarWindow Bar => Bars.FirstOrDefault(b => b.IsMain) ?? Bars.FirstOrDefault();
    static string barLayout;
    internal static Dock DockCtl;
    static SettingsWindow settings;
    static Mutex mutex;
    static bool quitting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, a) => { Log(a.Exception); a.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => { Log(a.ExceptionObject); SafeRestore(); };

        Cfg = Config.Load();

        if (e.Args.Contains("--restore"))
        {
            TaskbarHider.Restore(Cfg);
            MinimizeAnimator.RestoreSystemAnimation(Cfg);
            Appearance.RestoreWallpaper(Cfg);
            Shutdown();
            return;
        }

        Updater.OnStartup(e.Args); // after an update: let the previous instance exit first
        mutex = new Mutex(true, "MacSkin.SingleInstance", out bool first);
        if (!first)
        {
            // already running: ask it to open its settings window (works even with the menu bar turned off)
            try { using var ev = EventWaitHandle.OpenExisting("MacSkin.ShowSettings"); ev.Set(); } catch { }
            Shutdown();
            return;
        }
        var showSettings = new EventWaitHandle(false, EventResetMode.AutoReset, "MacSkin.ShowSettings");
        new Thread(() => { while (showSettings.WaitOne()) Current.Dispatcher.BeginInvoke(ShowSettings); }) { IsBackground = true }.Start();

        FrameRate.Init();
        // WPF menus inherit Windows' fade/slide popup animation: macOS menus open and switch instantly.
        Resources[SystemParameters.MenuPopupAnimationKey] = System.Windows.Controls.Primitives.PopupAnimation.None;
        Theme.Init();
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ContextMenu), System.Windows.Controls.ContextMenu.OpenedEvent, new RoutedEventHandler(Glass.OnMenuOpened));
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.MenuItem), System.Windows.Controls.MenuItem.SubmenuOpenedEvent, new RoutedEventHandler(Glass.OnSubmenuOpened));
        if (Cfg.HideTaskbar) TaskbarHider.Hide(Cfg);
        if (Cfg.StyleWindows) WindowStyler.Start();
        Launchpad.Preload();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e2) =>
        {
            if (e2.Category == Microsoft.Win32.UserPreferenceCategory.Desktop) Launchpad.RefreshBackdrop(); // wallpaper changed
        };

        if (Cfg.TrayEnabled) Tray.Start();
        if (Cfg.TrayGlassMenus) TrayMenus.Start();
        CreateBars();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Current.Dispatcher.BeginInvoke(OnDisplaysChanged);
        DockCtl = new Dock(Cfg);
        if (!Cfg.DockEnabled) DockCtl.SetEnabled(false);
        if (Cfg.ScaleMinimize) MinimizeAnimator.Start();
        if (Cfg.DesktopMenu) MacSkin.DesktopMenu.Start();

        if (!Cfg.FirstRunDone)
        {
            Appearance.ApplyLook(Cfg);
            Cfg.FirstRunDone = true;
            Cfg.Save();
            ShowSettings();
        }

        SessionEnding += (_, _) => SafeRestore();
        Updater.Start();
    }

    public static void ShowSettings()
    {
        if (settings == null)
        {
            settings = new SettingsWindow();
            settings.Closed += (_, _) => settings = null;
            settings.Show();
        }
        settings.Activate();
    }

    static void CreateBars()
    {
        var displays = Screen.All();
        barLayout = string.Join(";", displays.Select(d => d.Key));
        foreach (var d in displays)
        {
            var bar = new MenuBarWindow(d);
            Bars.Add(bar);
            bar.Show();
            bar.AttachTray();
            if (!Cfg.MenuBarEnabled) bar.SetBarEnabled(false);
        }
    }

    /// <summary>A display was plugged, unplugged or rearranged: one bar per display again, Dock back on a valid one.</summary>
    static void OnDisplaysChanged()
    {
        var displays = Screen.All();
        string layout = string.Join(";", displays.Select(d => d.Key));
        if (layout != barLayout)
        {
            foreach (var b in Bars) b.Close();
            Bars.Clear();
            CreateBars();
        }
        else
            foreach (var b in Bars) b.Relayout(displays.First(d => d.Key == b.Display.Key));
        DockCtl?.DisplaysChanged();
    }

    public static void SetMenuBar(bool on) { Cfg.MenuBarEnabled = on; Cfg.Save(); foreach (var b in Bars) b.SetBarEnabled(on); }
    public static void SetDock(bool on) { Cfg.DockEnabled = on; Cfg.Save(); DockCtl?.SetEnabled(on); }
    public static void SetTray(bool on)
    {
        Cfg.TrayEnabled = on; Cfg.Save();
        if (on) Tray.Start(); else Tray.Stop();
        foreach (var b in Bars) b.AttachTray();
    }
    public static void SetDesktopMenu(bool on) { Cfg.DesktopMenu = on; Cfg.Save(); if (on) MacSkin.DesktopMenu.Start(); else MacSkin.DesktopMenu.Stop(); }

    public static void SetTaskbarHidden(bool hide)
    {
        Cfg.HideTaskbar = hide;
        Cfg.Save();
        if (hide) TaskbarHider.Hide(Cfg); else TaskbarHider.Restore(Cfg);
    }

    public static void Quit(bool restoreLook = false)
    {
        if (quitting) return;
        quitting = true;
        SafeRestore();
        try { WindowStyler.Stop(); MinimizeAnimator.Stop(); MacSkin.DesktopMenu.Stop(); } catch (Exception ex) { Log(ex); }
        if (restoreLook) Appearance.RestoreWallpaper(Cfg);
        try { DockCtl?.Close(); foreach (var b in Bars.ToList()) b.Close(); Tray.Stop(); } catch (Exception ex) { Log(ex); }
        Cfg.Save();
        Current.Shutdown();
    }

    static void SafeRestore()
    {
        try { if (TaskbarHider.Active || Cfg?.PrevTaskbarState != null) TaskbarHider.Restore(Cfg); }
        catch (Exception ex) { Log(ex); }
        try { MinimizeAnimator.Stop(); } catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SafeRestore();
        base.OnExit(e);
    }

    public static void Log(object o)
    {
        try
        {
            Directory.CreateDirectory(Config.Dir);
            File.AppendAllText(Path.Combine(Config.Dir, "log.txt"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {o}\n");
        }
        catch { }
    }
}
