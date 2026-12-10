using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace MacSkin;

public partial class MenuBarWindow : Window
{
    const double BarHeight = 28;
    IntPtr h, hook, target;
    AppBar appBar;
    Native.WinEventDelegate fgDelegate;
    readonly DispatcherTimer clockTimer, slowTimer;
    string currentPath;

    /// <summary>The display this bar belongs to (macOS: one menu bar per display).</summary>
    internal Screen.Display Display { get; private set; }
    /// <summary>The bar of the primary display: owns the shell hook and the Spotlight shortcut.</summary>
    public bool IsMain => Display.IsPrimary;
    double Scale => Screen.Info(Display.Handle).Scale;

    public MenuBarWindow() : this(Screen.PrimaryDisplay) { }

    internal MenuBarWindow(Screen.Display display)
    {
        Display = display;
        InitializeComponent();
        SourceInitialized += OnInit;
        // fires right after each minute change (the clock shows minutes only)
        clockTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        clockTimer.Tick += (_, _) => { UpdateClock(); clockTimer.Interval = TimeSpan.FromMilliseconds(60000 - DateTime.Now.Second * 1000 - DateTime.Now.Millisecond + 30); };
        clockTimer.Interval = TimeSpan.FromMilliseconds(60000 - DateTime.Now.Second * 1000 - DateTime.Now.Millisecond + 30);
        slowTimer = new DispatcherTimer(TimeSpan.FromSeconds(20), DispatcherPriority.Background, (_, _) => { UpdateBattery(); UpdateNetwork(); AudioControl.Watch(); }, Dispatcher);
        NetworkChange.NetworkAvailabilityChanged += OnNetAvailability;
        NetworkChange.NetworkAddressChanged += OnNetAddress;
    }

    void OnNetAvailability(object s, NetworkAvailabilityEventArgs e) => Dispatcher.BeginInvoke(UpdateNetwork);
    void OnNetAddress(object s, EventArgs e) => Dispatcher.BeginInvoke(UpdateNetwork);
    void OnAudioChanged() => Dispatcher.BeginInvoke(UpdateVolumeIcon);

    void OnInit(object s, EventArgs e)
    {
        h = Win.Handle(this);
        Win.MakeToolNoActivate(this);
        Win.NoRoundCorners(h);
        ApplyBlur();
        Theme.Changed += ApplyBlur;

        appBar = new AppBar(this, AppBar.ABE_TOP) { Monitor = () => Display.Bounds };
        appBar.Positioned += r => Win.Move(h, r.Left, r.Top, r.Width, (int)Math.Round(BarHeight * Scale));
        appBar.FullScreen += _ => CheckFullscreen();
        appBar.SetThickness((int)Math.Round(BarHeight * Scale));

        // Shell hook: window created/destroyed (faster Dock updates) and "flash" requests (attention bounce)
        uint shellMsg = Native.RegisterWindowMessage("SHELLHOOK");
        if (IsMain) Native.RegisterShellHookWindow(h);
        System.Windows.Interop.HwndSource.FromHwnd(h).AddHook((IntPtr hw, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == 0x0312 && w.ToInt32() == HotkeySpotlight) { MacPanel.Current?.CloseAnimated(); Spotlight.Toggle(); handled = true; return IntPtr.Zero; } // WM_HOTKEY
            if (msg == shellMsg)
            {
                int code = w.ToInt32();
                if (code == 0x8006) App.DockCtl?.Attention(l);              // HSHELL_FLASH
                else if (code is 1 or 2 or 4 or 0x8004) App.DockCtl?.RefreshSoon(); // created / destroyed / activated
            }
            return IntPtr.Zero;
        });

        if (IsMain) SetSpotlightHotkey(App.Cfg.SpotlightHotkey);
        fgDelegate = OnForeground;
        hook = Native.SetWinEventHook(3, 3, IntPtr.Zero, fgDelegate, 0, 0, 0x2); // EVENT_SYSTEM_FOREGROUND, skip own process
        OnForeground(IntPtr.Zero, 3, Native.GetForegroundWindow(), 0, 0, 0, 0);

        UpdateClock(); UpdateBattery(); UpdateNetwork();
        clockTimer.Start(); slowTimer.Start();
        AudioControl.Changed += OnAudioChanged;
        AudioControl.Watch();
        UpdateVolumeIcon();
    }

    /// <summary>Display settings changed (same layout): re-reserve the strip with the display's current DPI.</summary>
    internal void Relayout(Screen.Display display)
    {
        Display = display;
        if (BarEnabled) appBar?.SetThickness((int)Math.Round(BarHeight * Scale));
    }

    /// <summary>A full-screen app on this display (game, video) hides its menu bar, like macOS.</summary>
    void CheckFullscreen()
    {
        // The shell also reports our own overlays (Apps, minimize effect): verify on this display.
        bool fs = Screen.HasFullscreenApp(Display.Bounds);
        if (BarEnabled) Native.ShowWindow(h, fs ? 0 : 8);
        App.DockCtl?.SetFullscreen(Display.Bounds, fs);
    }

    const int HotkeySpotlight = 1;
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);

    /// <summary>Alt+Espace → Spotlight. Returns false when another app (PowerToys Run…) already owns it.</summary>
    public bool SetSpotlightHotkey(bool on)
    {
        UnregisterHotKey(h, HotkeySpotlight);
        if (!on) return true;
        bool ok = RegisterHotKey(h, HotkeySpotlight, 0x0001 | 0x4000, 0x20); // MOD_ALT | MOD_NOREPEAT, VK_SPACE
        if (!ok) App.Log("Alt+Espace déjà utilisé par une autre app : raccourci Spotlight non enregistré");
        return ok;
    }

    public void ApplyBlur()
    {
        if (h == IntPtr.Zero) return;
        bool clear = App.Cfg.TransparentMenuBar;
        Win.SetBlur(h, !clear, Theme.BarTint);
        if (clear)
        {
            // macOS 26: fully transparent bar, text kept legible with a soft shadow
            BarRoot.Background = Brushes.Transparent;
            BarContent.Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = Theme.Dark ? 0.55 : 0.25, Color = Theme.Dark ? Colors.Black : Colors.White };
        }
        else
        {
            BarRoot.SetResourceReference(Border.BackgroundProperty, "BarTint");
            BarContent.Effect = null;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        clockTimer.Stop(); slowTimer.Stop();
        if (hook != IntPtr.Zero) Native.UnhookWinEvent(hook);
        appBar?.Unregister();
        if (IsMain) { UnregisterHotKey(h, HotkeySpotlight); Native.DeregisterShellHookWindow(h); }
        Theme.Changed -= ApplyBlur;
        AudioControl.Changed -= OnAudioChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetAvailability;
        NetworkChange.NetworkAddressChanged -= OnNetAddress;
        base.OnClosed(e);
    }

    // ---------------- active app ----------------

    void OnForeground(IntPtr hk, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time)
    {
        if (hwnd == IntPtr.Zero) return;
        var cls = Win.Class(hwnd);
        if (cls is "Progman" or "WorkerW")
        {
            target = IntPtr.Zero;
            SetAppName("Explorateur", null);
            LoadAppMenus(IntPtr.Zero, null);
            SetActive(Screen.AtCursor.Handle == Display.Handle);
        }
        else if (!WindowTracker.IsShellSurface(hwnd))
        {
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == (uint)Environment.ProcessId) { SetAppName("MacSkin", null); return; }
            uint real = WindowTracker.RealPid(hwnd, out var path);
            target = hwnd;
            string name = Launchpad.NameForAumid(Win.Aumid(real)) ?? WindowTracker.FriendlyName(path);
            if (string.IsNullOrEmpty(name) || name.Equals("Application Frame Host", StringComparison.OrdinalIgnoreCase)) name = Win.Title(hwnd);
            SetAppName(name, path);
            LoadAppMenus(hwnd, path);
            SetActive(Screen.FromWindow(hwnd).Handle == Display.Handle);
        }
        CheckFullscreen();
        if (IsMain) App.DockCtl?.RefreshSoon();
    }

    /// <summary>macOS: the menu bar of the display with the active app is solid, the others are dimmed.</summary>
    void SetActive(bool active)
    {
        double to = active ? 1 : 0.5;
        if (Math.Abs(BarContent.Opacity - to) < 0.01) return;
        BarContent.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(160)));
    }

    void SetAppName(string name, string path)
    {
        currentPath = path;
        if (AppName.Text == name) return;
        AppName.Text = name;
        AppName.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = new QuadraticEase() });
    }

    IEnumerable<IntPtr> TargetAppWindows() =>
        currentPath == null ? Enumerable.Empty<IntPtr>()
        : WindowTracker.GetWindows().Where(w => w.Path.Equals(currentPath, StringComparison.OrdinalIgnoreCase)).Select(w => w.Hwnd);

    // ---------------- menus ----------------

    // ---- macOS menu tracking: first click opens, then hovering another title switches menus ----
    ContextMenu openMenu;
    Button openFrom, lastClosedFrom;
    DateTime lastClosedAt;
    DispatcherTimer tracker;

    IEnumerable<Button> TrackableButtons()
    {
        yield return LogoBtn;
        yield return AppBtn;
        foreach (var b in MenuStrip.Children.OfType<Button>())
            if (b != LogoBtn && b != AppBtn && b.Visibility == Visibility.Visible) yield return b;
        yield return BatteryBtn;
        yield return NetBtn;
        yield return VolBtn;
        yield return CCBtn;
        yield return ClockBtn;
    }

    /// <summary>True when this click should only close the menu that was just open on the same title.</summary>
    bool ClosingClick(Button b) => lastClosedFrom == b && (DateTime.Now - lastClosedAt).TotalMilliseconds < 250;

    void StartTracking()
    {
        tracker ??= new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Input, (_, _) => Track(), Dispatcher);
        tracker.Start();
    }

    void Track()
    {
        Button active = openMenu != null ? openFrom : MacPanel.Current?.Anchor;
        if (active == null) { tracker.Stop(); return; }
        // The bar never takes keyboard focus (so the app keeps it): watch Esc ourselves.
        if (openMenu != null && (Glass.GetAsyncKeyState(0x1B) & 0x8000) != 0) { openMenu.IsOpen = false; return; }
        foreach (var b in TrackableButtons())
        {
            if (b == active || !b.IsVisible || !Glass.CursorIn(b)) continue;
            Glass.Switching = true;
            active.ClearValue(BackgroundProperty); // highlight moves in the same frame, like macOS
            if (openMenu != null) { var m = openMenu; openMenu = null; m.IsOpen = false; }
            MacPanel.Current?.CloseAnimated();
            lastClosedFrom = null;
            b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, b));
            Dispatcher.BeginInvoke(() => Glass.Switching = false, DispatcherPriority.SystemIdle);
            break;
        }
    }

    ContextMenu NewMenu(Button anchor)
    {
        MacPanel.Current?.CloseAnimated();
        var cm = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Bottom,
            HorizontalOffset = 0,
            VerticalOffset = 3,
        };
        // keep the menu title highlighted while its menu is open, like macOS (set now, not one frame later)
        anchor.SetResourceReference(BackgroundProperty, "BarPressed");
        cm.Opened += (_, _) =>
        {
            anchor.SetResourceReference(BackgroundProperty, "BarPressed");
            openMenu = cm;
            openFrom = anchor;
            StartTracking();
        };
        cm.Closed += (_, _) =>
        {
            if (openFrom != anchor || openMenu == cm) anchor.ClearValue(BackgroundProperty);
            if (openMenu == cm) { openMenu = null; lastClosedFrom = anchor; lastClosedAt = DateTime.Now; }
        };
        return cm;
    }

    void TogglePanel(Button anchor, Func<MacPanel> make, bool rightAligned)
    {
        if (MacPanel.Current is { } open && open.Anchor == anchor) { open.CloseAnimated(); return; }
        if (ClosingClick(anchor)) return;
        make().ShowAt(anchor, rightAligned);
        StartTracking();
    }

    static MenuItem Item(ContextMenu cm, string header, Action a, string gesture = null, bool enabled = true)
    {
        var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "", IsEnabled = enabled };
        mi.Click += (_, _) => a();
        cm.Items.Add(mi);
        return mi;
    }

    static void Sep(ContextMenu cm) => cm.Items.Add(new Separator());


    void Logo_Click(object s, RoutedEventArgs e)
    {
        if (ClosingClick((Button)s)) return;
        var cm = NewMenu(LogoBtn);
        Item(cm, "À propos de ce PC", () => Win.Run("ms-settings:about"));
        Sep(cm);
        Item(cm, "Paramètres système…", () => Win.Run("ms-settings:"));
        Item(cm, "Microsoft Store…", () => Win.Run("ms-windows-store:"));
        Sep(cm);
        Item(cm, "Forcer à quitter…", () => Win.Run("taskmgr.exe"), "Ctrl+Maj+Échap");
        Sep(cm);
        Item(cm, "Suspendre", () => Native.SetSuspendState(false, false, false));
        Item(cm, "Redémarrer…", () => { if (MacAlert.Confirm("Voulez-vous vraiment redémarrer l'ordinateur maintenant ?", "Les apps ouvertes seront fermées.", "Redémarrer")) Win.Run("shutdown.exe", "/r /t 0"); });
        Item(cm, "Éteindre…", () => { if (MacAlert.Confirm("Voulez-vous vraiment éteindre l'ordinateur maintenant ?", "Les apps ouvertes seront fermées.", "Éteindre")) Win.Run("shutdown.exe", "/s /t 0"); });
        Sep(cm);
        Item(cm, "Verrouiller l'écran", () => Native.LockWorkStation(), "Win+L");
        Item(cm, "Fermer la session…", () => { if (MacAlert.Confirm("Voulez-vous vraiment fermer la session ?", "Les apps ouvertes seront fermées.", "Fermer la session")) Win.Run("shutdown.exe", "/l"); });
        Sep(cm);
        Item(cm, "Préférences MacSkin…", App.ShowSettings);
        Item(cm, "Quitter MacSkin", () => App.Quit());
        Glass.PrepareMenuHost(this);
        cm.IsOpen = true;
    }

    void App_Click(object s, RoutedEventArgs e)
    {
        if (ClosingClick((Button)s)) return;
        var name = AppName.Text;
        var cm = NewMenu(AppBtn);
        Item(cm, $"À propos de {name}", () =>
        {
            if (currentPath != null && File.Exists(currentPath)) Win.Run("explorer.exe", $"/select,\"{currentPath}\"");
        }, enabled: currentPath != null);
        Sep(cm);
        Item(cm, $"Masquer {name}", () => { foreach (var w in TargetAppWindows()) Win.Minimize(w); }, "Win+↓", currentPath != null);
        Item(cm, "Masquer les autres", () =>
        {
            foreach (var w in WindowTracker.GetWindows())
                if (!w.Path.Equals(currentPath, StringComparison.OrdinalIgnoreCase)) Win.Minimize(w.Hwnd);
        });
        Item(cm, "Afficher le bureau", () => Keys.Chord(Keys.WinKey, (byte)'D'), "Win+D");
        Sep(cm);
        Item(cm, $"Quitter {name}", () => { foreach (var w in TargetAppWindows()) Win.Close(w); }, "Alt+F4", currentPath != null);
        Glass.PrepareMenuHost(this);
        cm.IsOpen = true;
    }

    void Menu_Click(object s, RoutedEventArgs e)
    {
        if (ClosingClick((Button)s)) return;
        var btn = (Button)s;
        var cm = NewMenu(btn);
        var t = target;
        void K(string header, string gesture, params byte[] keys) => Item(cm, header, () => Keys.SendTo(t, keys), gesture, t != IntPtr.Zero);

        switch (btn.Tag as string)
        {
            case "file":
                K("Nouveau", "Ctrl+N", Keys.Ctrl, (byte)'N');
                K("Nouvel onglet", "Ctrl+T", Keys.Ctrl, (byte)'T');
                K("Ouvrir…", "Ctrl+O", Keys.Ctrl, (byte)'O');
                Sep(cm);
                K("Enregistrer", "Ctrl+S", Keys.Ctrl, (byte)'S');
                K("Enregistrer sous…", "Ctrl+Maj+S", Keys.Ctrl, Keys.Shift, (byte)'S');
                Sep(cm);
                K("Imprimer…", "Ctrl+P", Keys.Ctrl, (byte)'P');
                Sep(cm);
                K("Fermer l'onglet", "Ctrl+W", Keys.Ctrl, (byte)'W');
                K("Fermer la fenêtre", "Alt+F4", Keys.Alt, 0x73);
                break;
            case "edit":
                K("Annuler", "Ctrl+Z", Keys.Ctrl, (byte)'Z');
                K("Rétablir", "Ctrl+Y", Keys.Ctrl, (byte)'Y');
                Sep(cm);
                K("Couper", "Ctrl+X", Keys.Ctrl, (byte)'X');
                K("Copier", "Ctrl+C", Keys.Ctrl, (byte)'C');
                K("Coller", "Ctrl+V", Keys.Ctrl, (byte)'V');
                K("Tout sélectionner", "Ctrl+A", Keys.Ctrl, (byte)'A');
                Sep(cm);
                K("Rechercher…", "Ctrl+F", Keys.Ctrl, (byte)'F');
                Sep(cm);
                Item(cm, "Emoji et symboles", () => Keys.SendTo(t, Keys.WinKey, 0xBE), "Win+.");
                Item(cm, "Historique du presse-papiers", () => Keys.SendTo(t, Keys.WinKey, (byte)'V'), "Win+V");
                break;
            case "view":
                K("Zoom avant", "Ctrl+Plus", Keys.Ctrl, 0xBB);
                K("Zoom arrière", "Ctrl+Moins", Keys.Ctrl, 0xBD);
                K("Taille réelle", "Ctrl+0", Keys.Ctrl, (byte)'0');
                Sep(cm);
                K("Actualiser", "F5", 0x74);
                K("Plein écran", "F11", 0x7A);
                break;
            case "window":
                K("Réduire", "Win+↓", Keys.WinKey, 0x28);
                K("Agrandir", "Win+↑", Keys.WinKey, 0x26);
                Sep(cm);
                K("Placer à gauche", "Win+←", Keys.WinKey, 0x25);
                K("Placer à droite", "Win+→", Keys.WinKey, 0x27);
                Item(cm, "Dispositions d'ancrage…", () => Keys.SendTo(t, Keys.WinKey, (byte)'Z'), "Win+Z");
                Sep(cm);
                Item(cm, "Vue des tâches", () => Keys.Chord(Keys.WinKey, 0x09), "Win+Tab");
                Item(cm, "Nouveau bureau", () => Keys.Chord(Keys.WinKey, Keys.Ctrl, (byte)'D'), "Win+Ctrl+D");
                Sep(cm);
                foreach (var w in WindowTracker.GetWindows().Take(12))
                {
                    var title = w.Title.Length > 50 ? w.Title[..48] + "…" : w.Title;
                    var hw = w.Hwnd;
                    var mi = Item(cm, title, () => Win.Activate(hw));
                    mi.IsChecked = hw == t;
                }
                break;
            case "help":
                K("Aide de l'application", "F1", 0x70);
                Item(cm, "Astuces Windows", () => Win.Run("ms-get-started:"));
                Item(cm, "Aide MacSkin", App.ShowSettings);
                break;
        }
        Glass.PrepareMenuHost(this);
        cm.IsOpen = true;
    }

    // ---------------- the active app's own menus ----------------

    int menuToken;
    // shared by every display's bar: one UI Automation read per window
    static readonly Dictionary<IntPtr, (DateTime At, List<AppMenuTitle> Menus)> uiaCache = new();
    static readonly Dictionary<IntPtr, Task<List<AppMenuTitle>>> uiaPending = new();

    /// <summary>
    /// Shows the real menus of the active app (Win32 menu bar, or one found with UI Automation),
    /// or the generic Fichier / Édition / Présentation / Fenêtre / Aide menus when it has none.
    /// </summary>
    void LoadAppMenus(IntPtr hwnd, string path)
    {
        int token = ++menuToken;
        if (hwnd == IntPtr.Zero || !App.Cfg.AppMenus || !AppMenus.Allowed(hwnd, path)) { ShowAppMenus(null); return; }
        List<AppMenuTitle> w32 = null;
        try { w32 = AppMenus.ReadWin32(hwnd); } catch (Exception ex) { App.Log(ex); }
        if (w32 != null) { ShowAppMenus(w32); return; }
        if (!AppMenus.CanProbe(hwnd, path)) { ShowAppMenus(null); return; }
        if (uiaCache.TryGetValue(hwnd, out var c) && (DateTime.Now - c.At).TotalSeconds < 45) { ShowAppMenus(c.Menus); return; }
        ShowAppMenus(null);
        _ = AwaitUiaMenus(hwnd, path, token);
    }

    async Task AwaitUiaMenus(IntPtr hwnd, string path, int token)
    {
        // the other displays' bars ask for the same window at the same moment: share one read
        if (!uiaPending.TryGetValue(hwnd, out var task))
        {
            string exe = System.IO.Path.GetFileName(path).ToLowerInvariant();
            task = ReadUiaMenus(hwnd, exe);
            uiaPending[hwnd] = task;
        }
        var found = await task;
        uiaPending.Remove(hwnd);
        if (token == menuToken && found != null) ShowAppMenus(found);
    }

    static async Task<List<AppMenuTitle>> ReadUiaMenus(IntPtr hwnd, string exe)
    {
        List<AppMenuTitle> found = null;
        try { found = await Task.Run(() => AppMenus.ReadUia(hwnd)); } catch (Exception ex) { Debug.WriteLine(ex); }
        if (found != null)
        {
            // remember the titles: the app may hide its menu bar later (shown again with Alt)
            var titles = found.Select(m => m.Title).ToList();
            if (!App.Cfg.MenuTitles.TryGetValue(exe, out var known) || !known.SequenceEqual(titles))
            {
                App.Cfg.MenuTitles[exe] = titles;
                App.Cfg.Save();
            }
        }
        else if (App.Cfg.MenuTitles.TryGetValue(exe, out var known))
            found = known.Select((t, i) => new AppMenuTitle { Title = t, Hwnd = hwnd, Index = i, Hidden = true }).ToList();
        if (uiaCache.Count > 64)
            foreach (var k in uiaCache.Keys.Where(k => !Native.IsWindow(k)).ToList()) uiaCache.Remove(k);
        uiaCache[hwnd] = (DateTime.Now, found);
        return found;
    }

    void ShowAppMenus(List<AppMenuTitle> menus)
    {
        foreach (var old in MenuStrip.Children.OfType<Button>().Where(b => b.Tag is AppMenuTitle).ToList())
            MenuStrip.Children.Remove(old);
        bool generic = menus == null;
        foreach (var b in MenuStrip.Children.OfType<Button>())
            if (b.Tag is string) b.Visibility = generic ? Visibility.Visible : Visibility.Collapsed;
        if (generic) return;
        var style = (Style)FindResource("BarButton");
        foreach (var m in menus)
        {
            var b = new Button { Style = style, Content = m.Title, Tag = m };
            b.Click += AppMenu_Click;
            MenuStrip.Children.Add(b);
        }
    }

    void AppMenu_Click(object s, RoutedEventArgs e)
    {
        var btn = (Button)s;
        if (ClosingClick(btn) || btn.Tag is not AppMenuTitle t) return;
        if (t.Uia != null || t.Hidden)
        {
            MacPanel.Current?.CloseAnimated();
            if (openMenu != null) { var m = openMenu; openMenu = null; m.IsOpen = false; }
            var key = (t.Hwnd, t.Title);
            if (uiaMenuCache.TryGetValue(key, out var c) && (DateTime.Now - c.At).TotalMinutes < 10) { ShowUiaMenu(btn, t, c.Items); return; }
            // read the app's menu once (it shows for an instant), then show it as a glass menu under the title
            int token = ++uiaMenuToken;
            btn.SetResourceReference(BackgroundProperty, "BarPressed");
            Task.Run(() =>
            {
                List<AppMenuEntry> read = null;
                try { read = AppMenus.ReadUiaMenu(t); } catch (Exception ex) { App.Log(ex); }
                Dispatcher.BeginInvoke(() =>
                {
                    btn.ClearValue(BackgroundProperty);
                    if (token != uiaMenuToken) return;
                    if (read is not { Count: > 0 }) { Task.Run(() => AppMenus.OpenUia(t)); return; } // fallback: the app's own menu
                    uiaMenuCache[key] = (DateTime.Now, read);
                    ShowUiaMenu(btn, t, read);
                });
            });
            return;
        }
        List<AppMenuEntry> items;
        try { items = AppMenus.ReadPopup(t.Hwnd, t.SubMenu, t.Index); }
        catch (Exception ex) { App.Log(ex); return; }
        if (items.Count == 0) return;
        var cm = NewMenu(btn);
        FillMenu(cm.Items, items, t.Hwnd);
        Glass.PrepareMenuHost(this);
        cm.IsOpen = true;
    }

    static readonly Dictionary<(IntPtr, string), (DateTime At, List<AppMenuEntry> Items)> uiaMenuCache = new();
    int uiaMenuToken;

    void ShowUiaMenu(Button btn, AppMenuTitle t, List<AppMenuEntry> items)
    {
        var cm = NewMenu(btn);
        foreach (var it in items)
        {
            if (it.Separator) { cm.Items.Add(new Separator()); continue; }
            var mi = new MenuItem { Header = it.Text, InputGestureText = it.Submenu ? "›" : it.Gesture ?? "", IsEnabled = it.Enabled };
            string label = it.Text;
            mi.Click += (_, _) => Task.Run(() => AppMenus.RunUia(t, label));
            cm.Items.Add(mi);
        }
        Glass.PrepareMenuHost(this);
        cm.IsOpen = true;
    }

    static void FillMenu(ItemCollection into, List<AppMenuEntry> items, IntPtr hwnd)
    {
        foreach (var it in items)
        {
            if (it.Separator) { into.Add(new Separator()); continue; }
            var mi = new MenuItem { Header = it.Text, InputGestureText = it.Gesture ?? "", IsEnabled = it.Enabled, IsChecked = it.Checked };
            if (it.Children is { Count: > 0 }) FillMenu(mi.Items, it.Children, hwnd);
            else { uint id = it.Id; mi.Click += (_, _) => AppMenus.Run(hwnd, id); }
            into.Add(mi);
        }
    }

    // ---------------- tray (menu bar extras) ----------------

    public void AttachTray()
    {
        TrayHost.ItemsSource = Tray.Icons;
    }

    public bool BarEnabled { get; private set; } = true;

    /// <summary>Show/hide the menu bar at runtime (frees the reserved strip at the top of the screen).</summary>
    public void SetBarEnabled(bool on)
    {
        BarEnabled = on;
        if (on)
        {
            appBar?.SetThickness((int)Math.Round(BarHeight * Scale));
            Native.ShowWindow(h, 8);
            clockTimer.Start(); slowTimer.Start();
            UpdateClock(); UpdateBattery(); UpdateNetwork();
        }
        else
        {
            MacPanel.Current?.CloseAnimated();
            appBar?.SetThickness(0);
            Native.ShowWindow(h, 0);
            clockTimer.Stop(); slowTimer.Stop();
        }
    }

    static ManagedShell.WindowsTray.NotifyIcon IconOf(object s) => (s as FrameworkElement)?.DataContext as ManagedShell.WindowsTray.NotifyIcon;

    void Tray_MouseDown(object s, System.Windows.Input.MouseButtonEventArgs e)
    {
        MacPanel.Current?.CloseAnimated();
        ((Border)s).SetResourceReference(Border.BackgroundProperty, "BarPressed");
        TrayMenus.Arm(IconOf(s), (Border)s, e.ChangedButton);
        IconOf(s)?.IconMouseDown(e.ChangedButton, Tray.MouseParam, Tray.DoubleClickTime);
        e.Handled = true;
    }

    void Tray_MouseUp(object s, System.Windows.Input.MouseButtonEventArgs e)
    {
        ((Border)s).Background = Brushes.Transparent;
        IconOf(s)?.IconMouseUp(e.ChangedButton, Tray.MouseParam, Tray.DoubleClickTime);
        e.Handled = true;
    }

    void Tray_MouseEnter(object s, System.Windows.Input.MouseEventArgs e)
    {
        ((Border)s).SetResourceReference(Border.BackgroundProperty, "BarHover");
        IconOf(s)?.IconMouseEnter(Tray.MouseParam);
    }

    void Tray_MouseLeave(object s, System.Windows.Input.MouseEventArgs e)
    {
        ((Border)s).Background = Brushes.Transparent;
        IconOf(s)?.IconMouseLeave(Tray.MouseParam);
    }

    void Tray_MouseMove(object s, System.Windows.Input.MouseEventArgs e) => IconOf(s)?.IconMouseMove(Tray.MouseParam);

    // ---------------- status items ----------------

    void Battery_Click(object s, RoutedEventArgs e) => TogglePanel(BatteryBtn, () => new BatteryPanel(), false);
    void Network_Click(object s, RoutedEventArgs e) => TogglePanel(NetBtn, () => new WifiPanel(), false);
    void Volume_Click(object s, RoutedEventArgs e) => TogglePanel(VolBtn, () => new SoundPanel(), false);
    void Search_Click(object s, RoutedEventArgs e) { MacPanel.Current?.CloseAnimated(); Spotlight.Toggle(); }
    void ControlCenter_Click(object s, RoutedEventArgs e) => TogglePanel(CCBtn, () => new ControlCenterPanel(), true);
    void Clock_Click(object s, RoutedEventArgs e) => TogglePanel(ClockBtn, () => new CalendarPanel(), true);

    /// <summary>Speaker with 0–3 waves following the level, crossed out when muted (like macOS).</summary>
    void UpdateVolumeIcon()
    {
        double v = AudioControl.Volume ?? 0.5;
        VolIcon.Text = AudioControl.Muted || v < 0.005 ? "\uE74F"   // Mute
            : v < 0.34 ? "\uE993"                                    // Volume1
            : v < 0.67 ? "\uE994"                                    // Volume2
            : "\uE995";                                              // Volume3
    }

    void UpdateClock()
    {
        var now = DateTime.Now;
        var txt = now.ToString("ddd d MMM  HH:mm", CultureInfo.CurrentCulture);
        if (txt.Length > 0) txt = char.ToUpper(txt[0]) + txt[1..];
        ClockText.Text = txt;
    }

    void UpdateBattery()
    {
        if (!Native.GetSystemPowerStatus(out var ps) || ps.BatteryFlag == 128 || ps.BatteryFlag == 255 || ps.BatteryLifePercent > 100)
        {
            BatteryBtn.Visibility = Visibility.Collapsed;
            return;
        }
        BatteryBtn.Visibility = Visibility.Visible;
        int pct = ps.BatteryLifePercent;
        BatteryText.Text = pct + " %";
        BatteryFill.Width = Math.Max(1.5, 18 * pct / 100.0);
        BatteryFill.Background = pct <= 15 && ps.ACLineStatus != 1
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0x45, 0x3A))
            : (System.Windows.Media.Brush)FindResource("BarFg");
        Charging.Visibility = ps.ACLineStatus == 1 ? Visibility.Visible : Visibility.Collapsed;
        BatteryFill.Opacity = ps.ACLineStatus == 1 ? 0.45 : 1;
    }

    void UpdateNetwork()
    {
        try
        {
            var up = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .ToList();
            if (up.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)) NetIcon.Text = "";
            else if (up.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet)) NetIcon.Text = "";
            else NetIcon.Text = "";
        }
        catch { }
    }
}
