using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace MacSkin;

internal enum DockKind { App, Launchpad, Trash, Separator }

internal sealed class DockItem
{
    public DockKind Kind;
    public string Key = "";
    public string Path, Launch, Aumid, Name = "";
    public bool Pinned;
    public List<IntPtr> Windows = new();
    public Image Img;
    public Ellipse Dot;
    public Rectangle Sep;
    public double Scale = 1, Presence, TargetPresence = 1, BounceStart = -1, Bounce;
    public IntPtr IconWindow; // running window, for apps whose exe is a shared engine (java…)
    public bool Attention;
    public double X, W, BaseCenter, BaseW;
    public bool Running => Windows.Count > 0;
    public IEnumerable<UIElement> Views => new UIElement[] { Img, Dot, Sep }.Where(v => v != null);
}

/// <summary>
/// The dock: a blurred backdrop window (the "pill") plus a transparent window above it
/// that draws the icons, magnification, labels and running dots.
/// </summary>
internal sealed class Dock
{
    const double BottomMargin = 5, PillPad = 6, DotArea = 9, Gap = 8, SepW = 17;

    public static Dock Instance { get; private set; }

    readonly Config cfg;
    readonly Window bg, fg;
    readonly Canvas bgCanvas = new(), canvas = new();
    readonly Border pill = new() { BorderThickness = new Thickness(1) };
    readonly Image glass = new() { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
    readonly RectangleGeometry glassClip = new();
    readonly Rectangle hit = new() { Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
    readonly Border label = new() { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 3, 10, 4), BorderThickness = new Thickness(1), IsHitTestVisible = false, Opacity = 0 };
    readonly TextBlock labelText = new() { FontSize = 13 };
    readonly List<DockItem> items = new();
    readonly DockItem separator, trash;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly DispatcherTimer refreshTimer, edgeTimer, followTimer;
    AppBar appBar;
    IntPtr bgH, fgH;
    double scale = 1, W = 1200, H = 160, PillH = 64, Base = 50, Max = 84;
    RECT mon;
    bool hovering, menuOpen, hooked, fullscreen, refreshQueued;
    double mouseX = double.NaN, anchorX, lastT, hideOffset, hideTarget, hiddenDistance;
    double lastOutsideTime, edgeSince = -1, followSince = -1;
    double tweenFrom, tweenTo, tweenStart, tweenP;
    readonly TranslateTransform slideY = new();
    int slideFrames;
    double slideMaxGap, slideLast;
    // macOS: one Dock, on the display where the pointer last pushed against the bottom edge
    IntPtr dockMonitor, pendingMonitor;
    readonly HashSet<string> fullscreenDisplays = new();
    const double ShowDelay = 0.2, HideDelay = 0.3, FollowDelay = 0.25;
    const int HotkeyAutoHide = 2;
    string lastRegion = "";
    DockItem hoverItem, pressed;

    public Dock(Config cfg)
    {
        Instance = this;
        this.cfg = cfg;

        bg = MakeWindow("MacSkin Dock Backdrop");
        fg = MakeWindow("MacSkin Dock");

        pill.SetResourceReference(Border.BorderBrushProperty, "DockPillBorder");
        bgCanvas.Children.Add(glass);   // blurred wallpaper, clipped to the pill shape
        bgCanvas.Children.Add(pill);    // tint + glass rim on top
        Launchpad.BackdropReady += () => Application.Current.Dispatcher.BeginInvoke(ApplyBlur);
        bg.Content = bgCanvas;

        label.SetResourceReference(Border.BackgroundProperty, "LabelBg");
        label.SetResourceReference(Border.BorderBrushProperty, "LabelBorder");
        labelText.SetResourceReference(TextBlock.ForegroundProperty, "LabelFg");
        labelText.FontFamily = (FontFamily)Application.Current.Resources["UiFont"];
        label.Child = labelText;
        label.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35, Direction = 270 };
        canvas.Children.Add(hit);
        canvas.Children.Add(label);
        Panel.SetZIndex(label, 1000);
        canvas.RenderTransform = slideY; // auto-hide slide: one GPU translation, no per-icon layout
        fg.Content = canvas;

        canvas.MouseMove += (_, e) => { hovering = true; mouseX = anchorX = e.GetPosition(canvas).X; UpdateHover(); Kick(); };
        canvas.MouseLeave += (_, _) => { hovering = false; Kick(); };
        fg.AllowDrop = true;
        fg.DragOver += OnDragOver;
        fg.DragLeave += (_, _) => { hovering = false; Kick(); };
        fg.Drop += OnDrop;

        bg.SourceInitialized += (_, _) =>
        {
            bgH = Win.Handle(bg);
            Win.MakeToolNoActivate(bg);
            Win.NoRoundCorners(bgH);
            // macOS: windows never move when the Dock changes display. The reserved space stays on the
            // primary display (moving it made Windows resize every maximized window at once and stall the slide).
            appBar = new AppBar(bg, AppBar.ABE_BOTTOM) { Monitor = () => Screen.Primary };
            appBar.FullScreen += _ => SetFullscreen(mon, Screen.HasFullscreenApp(mon));
            // Ctrl+Alt+D toggles auto-hide (⌥⌘D on macOS)
            RegisterHotKey(bgH, HotkeyAutoHide, 0x0001 | 0x0002 | 0x4000, (uint)'D'); // MOD_ALT | MOD_CONTROL | MOD_NOREPEAT
            System.Windows.Interop.HwndSource.FromHwnd(bgH).AddHook((IntPtr hw, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == 0x0312 && w.ToInt32() == HotkeyAutoHide) { ToggleAutoHide(); handled = true; }
                return IntPtr.Zero;
            });
        };
        fg.SourceInitialized += (_, _) =>
        {
            fgH = Win.Handle(fg);
            Win.MakeToolNoActivate(fg);
            Win.NoRoundCorners(fgH);
        };

        bg.Show();
        fg.Owner = bg;
        fg.Show();

        separator = new DockItem { Kind = DockKind.Separator, Key = "::sep" };
        trash = new DockItem { Kind = DockKind.Trash, Key = "::trash", Name = "Corbeille", Path = "::{645FF040-5081-101B-9F08-00AA002F954E}" };

        Theme.Changed += () => { ApplyBlur(); RestyleIcons(); };
        ApplyConfig();

        refreshTimer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => Refresh(), Application.Current.Dispatcher);
        edgeTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Background, (_, _) => AutoHideTick(), Application.Current.Dispatcher);
        followTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Background, (_, _) => FollowTick(), Application.Current.Dispatcher);
        if (Screen.All().Count > 1) followTimer.Start();
        refreshTimer.Start(); // safety net: window create/destroy events already trigger refreshes
        if (cfg.AutoHideDock) edgeTimer.Start();
        Refresh();
    }

    static Window MakeWindow(string title) => new()
    {
        Title = title,
        WindowStyle = WindowStyle.None,
        AllowsTransparency = true,
        Background = Brushes.Transparent,
        ResizeMode = ResizeMode.NoResize,
        ShowInTaskbar = false,
        Topmost = true,
        ShowActivated = false,
        Left = -32000, Top = -32000, Width = 10, Height = 10,
    };

    // ---------------- configuration / geometry ----------------

    public void ApplyConfig()
    {
        var d = Screen.Info(dockMonitor);
        if (dockMonitor == IntPtr.Zero || d.Bounds.Width <= 0) { d = Screen.PrimaryDisplay; dockMonitor = d.Handle; }
        scale = d.Scale;
        mon = d.Bounds;
        Base = Math.Clamp(cfg.IconSize, 24, 128);
        Max = cfg.Magnify ? Math.Clamp(cfg.MaxIconSize, Base, 160) : Base;
        PillH = Base + PillPad + DotArea;
        H = Max + DotArea + BottomMargin + 52;
        hiddenDistance = PillH + BottomMargin + 8;
        placedWidth = 0;
        PlaceWindows();
        glass.Clip = glassClip;

        double r = Math.Min(PillH / 2, 18);
        pill.CornerRadius = new CornerRadius(r);
        pill.Height = PillH;
        hit.RadiusX = hit.RadiusY = r;

        bool reserve = cfg.ReserveDockSpace && !cfg.AutoHideDock && Enabled;
        appBar?.SetThickness(reserve ? (int)Math.Ceiling((PillH + BottomMargin + 4) * Screen.Scale) : 0);
        if (!cfg.AutoHideDock) hideTarget = 0;
        if (edgeTimer != null) { if (cfg.AutoHideDock) edgeTimer.Start(); else edgeTimer.Stop(); }

        ApplyBlur();
        RestyleIcons();
        lastRegion = "";
        Kick();
    }

    double placedWidth;

    /// <summary>Width the Dock needs (DIP): every slot, the magnification bulge, room for edge labels.</summary>
    double NeededWidth()
    {
        int apps = items.Count(i => i.Kind != DockKind.Separator && i.TargetPresence > 0);
        int seps = items.Count(i => i.Kind == DockKind.Separator && i.TargetPresence > 0);
        double w = apps * (Base + Gap) + seps * SepW + PillPad * 2 + (Max - Base) * 3 + 160;
        return Math.Min(w, mon.Width / scale);
    }

    /// <summary>
    /// The Dock's windows are only as wide as the Dock (centred), not the whole screen:
    /// much less transparent, always-on-top surface for DWM to compose and to sit over other apps.
    /// </summary>
    void PlaceWindows()
    {
        double need = NeededWidth();
        // resize only when it really changes (a slot), not for every presence step
        if (placedWidth > 0 && need <= placedWidth && need > placedWidth - (Base + Gap) * 1.5) return;
        placedWidth = need;
        W = need;
        int wPx = (int)Math.Ceiling(W * scale);
        int left = mon.Left + (mon.Width - wPx) / 2;
        int fgPx = (int)Math.Ceiling(H * scale);
        Win.Move(fgH, left, mon.Bottom - fgPx, wPx, fgPx);
        int bgPx = (int)Math.Ceiling(PillH * scale);
        int bgTop = mon.Bottom - (int)Math.Round(BottomMargin * scale) - bgPx;
        Win.Move(bgH, left, bgTop, wPx, bgPx);
        // the wallpaper image covers the whole screen; shift it so the pill shows the part right behind it
        glass.Width = mon.Width / scale; glass.Height = mon.Height / scale;
        Canvas.SetLeft(glass, -(left - mon.Left) / scale);
        Canvas.SetTop(glass, -(bgTop - mon.Top) / scale);
        lastRegion = "";
        Kick();
    }

    /// <summary>
    /// Frosted glass = the blurred wallpaper itself, drawn by WPF and clipped to the pill
    /// (anti-aliased corners, no full-width DWM blur strip, nothing for DWM to recompute while magnifying).
    /// </summary>
    void ApplyBlur()
    {
        if (bgH == IntPtr.Zero) return;
        Win.SetBlur(bgH, false, 0);
        Native.SetWindowRgn(bgH, IntPtr.Zero, true);
        var wall = Launchpad.BlurredWallpaper;
        glass.Source = wall;
        glass.Visibility = cfg.DockBlur && wall != null ? Visibility.Visible : Visibility.Collapsed;
        pill.SetResourceReference(Border.BackgroundProperty, cfg.DockBlur && wall != null ? "DockPill" : "DockPillSolid");
    }

    static string KeyOf(RECT r) => $"{r.Left},{r.Top},{r.Width},{r.Height}";

    /// <summary>A display got or lost a full-screen app: the Dock hides if it is on that display.</summary>
    public void SetFullscreen(RECT display, bool fs)
    {
        if (fs) fullscreenDisplays.Add(KeyOf(display)); else fullscreenDisplays.Remove(KeyOf(display));
        bool now = fullscreenDisplays.Contains(KeyOf(mon));
        if (now == fullscreen) return;
        fullscreen = now;
        UpdateVisibility();
    }

    /// <summary>Displays plugged / unplugged: stay on the same display if it still exists, else go to the primary one.</summary>
    public void DisplaysChanged()
    {
        var all = Screen.All();
        if (!all.Any(x => x.Handle == dockMonitor && x.Bounds.Width > 0)) dockMonitor = IntPtr.Zero;
        pendingMonitor = IntPtr.Zero;
        fullscreenDisplays.Clear();
        fullscreen = false;
        if (all.Count > 1) followTimer.Start(); else followTimer.Stop();
        ApplyConfig();
        UpdateVisibility();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);

    /// <summary>
    /// Ctrl+Alt+D: only what auto-hide changes (no icon re-render). The space is freed at once when hiding,
    /// and reserved again only once the Dock is back up, so the shell moving windows never stalls the slide.
    /// </summary>
    void ToggleAutoHide()
    {
        cfg.AutoHideDock = !cfg.AutoHideDock;
        cfg.Save();
        if (cfg.AutoHideDock)
        {
            lastOutsideTime = clock.Elapsed.TotalSeconds - HideDelay; // hide now, as on macOS
            edgeTimer.Start();
            // free the reserved space once out of sight (the shell moving windows would stall the slide)
            var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(420) };
            t.Tick += (_, _) => { t.Stop(); if (cfg.AutoHideDock) appBar?.SetThickness(0); };
            t.Start();
        }
        else
        {
            edgeTimer.Stop();
            hideTarget = 0;
            Kick();
            var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(450) };
            t.Tick += (_, _) => { t.Stop(); if (!cfg.AutoHideDock && Enabled) ApplyConfig(); };
            t.Start();
        }
    }

    // ---------------- follow the pointer across displays ----------------

    void FollowTick()
    {
        if (!Enabled || pendingMonitor != IntPtr.Zero) return;
        Native.GetCursorPos(out var p);
        var d = Screen.FromPoint(p.X, p.Y);
        double now = clock.Elapsed.TotalSeconds;
        // pushing against the bottom edge of another display for a moment moves the Dock there
        if (d.Handle != dockMonitor && p.Y >= d.Bounds.Bottom - 2)
        {
            if (followSince < 0) followSince = now;
            else if (now - followSince >= FollowDelay) { followSince = -1; MoveTo(d.Handle); }
        }
        else followSince = -1;
    }

    /// <summary>Slides down, jumps to the other display, slides up there (like macOS).</summary>
    void MoveTo(IntPtr display)
    {
        pendingMonitor = display;
        hideTarget = hiddenDistance;
        Kick();
    }

    void UpdateVisibility()
    {
        int cmd = fullscreen || !Enabled ? 0 : 8; // SW_HIDE / SW_SHOWNA
        Native.ShowWindow(fgH, cmd);
        Native.ShowWindow(bgH, cmd);
    }

    public bool Enabled { get; private set; } = true;

    /// <summary>Show/hide the whole Dock at runtime (frees the reserved screen space when hidden).</summary>
    public void SetEnabled(bool on)
    {
        Enabled = on;
        if (on)
        {
            refreshTimer.Start();
            if (Screen.All().Count > 1) followTimer.Start();
            ApplyConfig();
            UpdateVisibility();
            Refresh();
        }
        else
        {
            refreshTimer.Stop();
            edgeTimer.Stop();
            followTimer.Stop();
            appBar?.SetThickness(0);
            Native.ShowWindow(fgH, 0);
            Native.ShowWindow(bgH, 0);
        }
    }

    public void Close()
    {
        refreshTimer.Stop();
        edgeTimer.Stop();
        followTimer.Stop();
        UnregisterHotKey(bgH, HotkeyAutoHide);
        appBar?.Unregister();
        fg.Close();
        bg.Close();
    }

    // ---------------- items ----------------

    public void RefreshSoon()
    {
        if (refreshQueued) return;
        refreshQueued = true;
        Application.Current.Dispatcher.BeginInvoke(() => { refreshQueued = false; Refresh(); }, DispatcherPriority.Background);
    }

    bool refreshing, refreshAgain;

    /// <summary>Window scan + process/name lookups run on the thread pool; only the diff is applied on the UI thread.</summary>
    void Refresh()
    {
        if (refreshing) { refreshAgain = true; return; }
        refreshing = true;
        Task.Run(() =>
        {
            var wins = WindowTracker.GetWindows();
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var w in wins)
                if (!names.ContainsKey(w.Path)) names[w.Path] = w.Aumid != null ? StoreName(w) : WindowTracker.FriendlyName(w.Path);
            return (wins, names);
        }).ContinueWith(t =>
        {
            refreshing = false;
            if (t.Exception != null) App.Log(t.Exception);
            else Apply(t.Result.wins, t.Result.names);
            if (refreshAgain) { refreshAgain = false; Refresh(); }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void Apply(List<AppWindow> wins, Dictionary<string, string> names)
    {

        var groups = new Dictionary<string, List<AppWindow>>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in wins)
        {
            if (!groups.TryGetValue(w.Path, out var l)) groups[w.Path] = l = new List<AppWindow>();
            l.Add(w);
        }

        var next = new List<DockItem>();
        foreach (var p in cfg.Pinned)
        {
            var key = p.Path;
            if (next.Any(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase))) continue;
            var it = Find(key) ?? Create(p.Path == "::launchpad" ? DockKind.Launchpad : DockKind.App, key, p.Path, p.Name, p.Aumid);
            it.Pinned = true;
            if (it.Kind == DockKind.Launchpad) it.Name = "Apps";
            it.Launch = p.Launch;
            it.Aumid ??= p.Aumid;
            next.Add(it);
        }
        foreach (var old in items.Where(i => i.Kind == DockKind.App && !i.Pinned && i.TargetPresence > 0 && groups.ContainsKey(i.Key)))
            if (!next.Contains(old)) next.Add(old);
        foreach (var (path, ws) in groups)
        {
            if (next.Any(i => i.Key.Equals(path, StringComparison.OrdinalIgnoreCase))) continue;
            var first = ws[0];
            string name = names.TryGetValue(path, out var nm) ? nm : WindowTracker.FriendlyName(path);
            next.Add(Create(DockKind.App, path, path, name, first.Aumid, first.Hwnd));
        }
        next.Add(Ensure(separator));
        next.Add(Ensure(trash));

        foreach (var it in next)
        {
            it.TargetPresence = 1;
            it.Windows = it.Kind == DockKind.App && groups.TryGetValue(it.Key, out var ws) ? ws.Select(w => w.Hwnd).ToList() : new List<IntPtr>();
            if (it.Dot != null) it.Dot.Visibility = it.Running ? Visibility.Visible : Visibility.Hidden;
        }

        // Items that disappeared shrink out in place.
        for (int i = 0; i < items.Count; i++)
        {
            var old = items[i];
            if (next.Contains(old)) continue;
            old.TargetPresence = 0;
            next.Insert(Math.Min(i, next.Count), old);
        }

        bool changed = !items.SequenceEqual(next);
        items.Clear();
        items.AddRange(next);
        if (changed) { PlaceWindows(); Kick(); }
    }

    static string StoreName(AppWindow w)
    {
        if (Launchpad.NameForAumid(w.Aumid) is string known) return known;
        // Packaged apps: window title is usually the app name ("Calculatrice", "Paramètres").
        var n = WindowTracker.FriendlyName(w.Path);
        return n.Length > 0 && !n.Contains('.') ? n : w.Title;
    }

    DockItem Find(string key) => items.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    DockItem Ensure(DockItem it)
    {
        if (it.Img == null && it.Sep == null) BuildViews(it);
        return it;
    }

    DockItem Create(DockKind kind, string key, string path, string name, string aumid, IntPtr window = default)
    {
        var it = new DockItem { Kind = kind, Key = key, Path = path, Name = name ?? WindowTracker.FriendlyName(path), Aumid = aumid, IconWindow = window };
        BuildViews(it);
        return it;
    }

    void BuildViews(DockItem it)
    {
        if (it.Kind == DockKind.Separator)
        {
            it.Sep = new Rectangle { Width = 1 };
            it.Sep.SetResourceReference(Shape.FillProperty, "DockSep");
            canvas.Children.Add(it.Sep);
            return;
        }

        it.Img = new Image { Stretch = Stretch.Uniform, Cursor = Cursors.Arrow };
        LoadIcon(it);
        RenderOptions.SetBitmapScalingMode(it.Img, BitmapScalingMode.HighQuality);
        it.Img.MouseLeftButtonDown += (_, e) => { pressed = it; it.Img.Opacity = 0.62; e.Handled = true; };
        it.Img.MouseLeftButtonUp += (_, e) =>
        {
            it.Img.Opacity = 1;
            if (pressed == it) Click(it);
            pressed = null;
            e.Handled = true;
        };
        it.Img.MouseLeave += (_, _) => { it.Img.Opacity = 1; };
        it.Img.MouseRightButtonUp += (_, e) => { ShowMenu(it); e.Handled = true; };
        it.Img.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle && it.Kind == DockKind.App) Launch(it); };

        it.Dot = new Ellipse { Width = 4, Height = 4, Visibility = Visibility.Hidden, IsHitTestVisible = false };
        it.Dot.SetResourceReference(Shape.FillProperty, "Dot");
        canvas.Children.Add(it.Img);
        canvas.Children.Add(it.Dot);
    }

    DockItem ItemFor(IntPtr hwnd)
    {
        var it = items.FirstOrDefault(i => i.Windows.Contains(hwnd));
        if (it != null) return it;
        WindowTracker.RealPid(hwnd, out var path);
        return path == null ? null : items.FirstOrDefault(i => i.Kind == DockKind.App && i.Key.Equals(path, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Screen rectangle (physical px) of the Dock icon of the app owning this window.</summary>
    public RECT? IconRect(IntPtr hwnd)
    {
        var it = ItemFor(hwnd);
        if (it?.Img == null || !it.Img.IsVisible || it.Img.ActualWidth < 1) return null;
        var tl = it.Img.PointToScreen(new Point(0, 0));
        var br = it.Img.PointToScreen(new Point(it.Img.ActualWidth, it.Img.ActualHeight));
        if (hideOffset > 1) { return new RECT { Left = (int)tl.X, Right = (int)br.X, Top = mon.Bottom - 4, Bottom = mon.Bottom }; }
        return new RECT { Left = (int)tl.X, Top = (int)tl.Y, Right = (int)br.X, Bottom = (int)br.Y };
    }

    /// <summary>macOS attention bounce (app asked for attention / taskbar flash).</summary>
    public void Attention(IntPtr hwnd)
    {
        if (Native.GetForegroundWindow() == hwnd) return;
        var it = ItemFor(hwnd);
        if (it == null || it.BounceStart >= 0) return;
        it.Attention = true;
        it.BounceStart = clock.Elapsed.TotalSeconds;
        Kick();
    }

    /// <summary>Keeps the Dock above full-screen overlays such as Launchpad.</summary>
    public void BringToFront()
    {
        Native.SetWindowPos(bgH, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10);
        Native.SetWindowPos(fgH, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10);
    }

    /// <summary>Icon is fetched and styled off the UI thread; it fades in with the item's grow animation.</summary>
    void LoadIcon(DockItem it)
    {
        var kind = it.Kind; var path = it.Path; var aumid = it.Aumid; var name = it.Name; var window = it.IconWindow;
        var key = (aumid ?? it.Key) + "|" + kind;
        var style = cfg.IconStyle ?? "auto";
        IconWorker.Request(() =>
        {
            ImageSource raw = kind switch
            {
                DockKind.Launchpad => Icons.Launchpad(),
                DockKind.Trash => IconLoader.Get(path),
                _ when SpecialIcons.IsSettings(path) || SpecialIcons.IsSettings(aumid) => SpecialIcons.Gear(),
                // java / python games: their own icon (shipped file, else the window's), not the engine's
                _ when WindowTracker.IsHost(path) => (WindowTracker.HostedIconFile(path) is string f ? IconLoader.FromFile(f) : null)
                                                     ?? (window != IntPtr.Zero ? IconLoader.FromWindow(window) : null) ?? IconLoader.Get(path),
                _ => (aumid != null ? IconLoader.Get(@"shell:AppsFolder\" + aumid) : null) ?? IconLoader.Get(path),
            };
            return IconStyler.Style(key, raw ?? Icons.Fallback(name), style);
        }, img => { if (it.Img != null) it.Img.Source = img; });
    }

    void RestyleIcons()
    {
        foreach (var it in items)
            if (it.Img != null) LoadIcon(it);
    }

    // ---------------- actions ----------------

    void Click(DockItem it)
    {
        switch (it.Kind)
        {
            case DockKind.Launchpad:
                Launchpad.Toggle();
                return;
            case DockKind.Trash:
                Win.Run("explorer.exe", "shell:RecycleBinFolder");
                return;
        }

        var wins = it.Windows.Where(Native.IsWindow).ToList();
        if (wins.Count == 0) { Launch(it); return; }

        var fgw = Native.GetForegroundWindow();
        int idx = wins.IndexOf(fgw);
        if (idx >= 0)
        {
            if (wins.Count == 1) Win.Minimize(fgw);
            else Win.Activate(wins[^1]); // cycle through the app's windows
        }
        else
        {
            Win.Activate(wins.FirstOrDefault(w => !Native.IsIconic(w)) is var v && v != IntPtr.Zero ? v : wins[0]);
        }
    }

    void Launch(DockItem it)
    {
        it.BounceStart = clock.Elapsed.TotalSeconds;
        Kick();
        if (!string.IsNullOrEmpty(it.Launch)) Win.Run(it.Launch);
        else if (it.Aumid != null) Win.Run("explorer.exe", @"shell:AppsFolder\" + it.Aumid);
        else Win.Run(it.Path);
    }

    void ShowMenu(DockItem it)
    {
        var cm = new ContextMenu { PlacementTarget = it.Img, Placement = PlacementMode.Top, VerticalOffset = 2 };
        MenuItem Add(string header, Action a, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => a();
            cm.Items.Add(mi);
            return mi;
        }

        if (it.Kind == DockKind.Trash)
        {
            Add("Ouvrir", () => Click(it));
            Add("Vider la corbeille", () =>
            {
                // macOS-style confirmation, then no Windows dialog / progress window / sound
                if (MacAlert.Confirm("Voulez-vous vraiment supprimer définitivement les éléments de la corbeille ?",
                        "Vous ne pourrez pas annuler cette action.", "Vider la corbeille", destructive: true))
                    Native.SHEmptyRecycleBin(IntPtr.Zero, null, 0x7); // SHERB_NOCONFIRMATION | NOPROGRESSUI | NOSOUND
            });
        }
        else if (it.Kind == DockKind.Launchpad)
        {
            Add("Ouvrir", () => Click(it));
        }
        else
        {
            foreach (var w in it.Windows.Take(10))
            {
                var t = Win.Title(w);
                if (t.Length > 48) t = t[..46] + "…";
                Add(t, () => Win.Activate(w));
            }
            if (it.Running) cm.Items.Add(new Separator());
            Add(it.Running ? "Nouvelle fenêtre" : "Ouvrir", () => Launch(it));
            Add(it.Pinned ? "Retirer du Dock" : "Garder dans le Dock", () => TogglePin(it));
            if (File.Exists(it.Path)) Add("Afficher dans l'Explorateur", () => Win.Run("explorer.exe", $"/select,\"{it.Path}\""));
            if (it.Running)
            {
                cm.Items.Add(new Separator());
                Add("Masquer", () => it.Windows.ForEach(Win.Minimize));
                Add("Quitter", () => it.Windows.ForEach(Win.Close));
            }
        }
        cm.Items.Add(new Separator());
        Add("Préférences du Dock…", App.ShowSettings);

        menuOpen = true;
        cm.Closed += (_, _) => { menuOpen = false; Kick(); };
        Glass.PrepareMenuHost(fg);
        cm.IsOpen = true;
    }

    void TogglePin(DockItem it)
    {
        if (it.Pinned)
        {
            cfg.Pinned.RemoveAll(p => p.Path.Equals(it.Key, StringComparison.OrdinalIgnoreCase));
            it.Pinned = false;
        }
        else
        {
            cfg.Pinned.Add(new PinnedApp
            {
                Path = it.Path,
                Name = it.Name,
                Aumid = it.Aumid,
                Launch = it.Aumid != null ? null : it.Launch,
            });
        }
        cfg.Save();
        Refresh();
    }

    void OnDragOver(object s, DragEventArgs e)
    {
        hovering = true;
        mouseX = anchorX = e.GetPosition(canvas).X;
        UpdateHover();
        Kick();
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? (hoverItem?.Kind == DockKind.Trash ? DragDropEffects.Move : DragDropEffects.Link)
            : DragDropEffects.None;
        e.Handled = true;
    }

    void OnDrop(object s, DragEventArgs e)
    {
        hovering = false;
        Kick();
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        if (hoverItem?.Kind == DockKind.Trash)
        {
            foreach (var f in files)
            {
                try
                {
                    if (Directory.Exists(f))
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    else
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                }
                catch (Exception ex) { App.Log(ex); }
            }
            return;
        }
        foreach (var f in files)
        {
            string target = f, launch = null;
            if (f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                launch = f;
                target = ResolveShortcut(f) ?? f;
            }
            if (cfg.Pinned.Any(p => p.Path.Equals(target, StringComparison.OrdinalIgnoreCase))) continue;
            string name = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? System.IO.Path.GetFileNameWithoutExtension(f) : WindowTracker.FriendlyName(target);
            cfg.Pinned.Add(new PinnedApp { Path = target, Name = name, Launch = launch });
        }
        cfg.Save();
        Refresh();
    }

    static string ResolveShortcut(string lnk)
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            dynamic sh = Activator.CreateInstance(t);
            dynamic sc = sh.CreateShortcut(lnk);
            string target = sc.TargetPath;
            return string.IsNullOrWhiteSpace(target) ? null : target;
        }
        catch { return null; }
    }

    // ---------------- auto-hide ----------------

    /// <summary>
    /// macOS auto-hide: hidden until the pointer rests on the bottom edge of the Dock's display for a moment,
    /// stays while the pointer is over it or a menu is open, slides away shortly after the pointer leaves.
    /// </summary>
    void AutoHideTick()
    {
        if (!cfg.AutoHideDock || pendingMonitor != IntPtr.Zero) return;
        Native.GetCursorPos(out var p);
        double now = clock.Elapsed.TotalSeconds;
        bool onDisplay = p.X >= mon.Left && p.X < mon.Right;
        bool atEdge = onDisplay && p.Y >= mon.Bottom - 2;
        bool inZone = onDisplay && p.Y >= mon.Bottom - (PillH + BottomMargin + 10) * scale;
        double target = hideTarget;
        if (hovering || menuOpen) { target = 0; lastOutsideTime = now; edgeSince = -1; }
        else if (atEdge)
        {
            if (hideTarget == 0) lastOutsideTime = now;
            else
            {
                if (edgeSince < 0) edgeSince = now;
                if (now - edgeSince >= ShowDelay) { target = 0; lastOutsideTime = now; edgeSince = -1; }
            }
        }
        else
        {
            edgeSince = -1;
            if (inZone && hideTarget == 0) lastOutsideTime = now;
            else if (now - lastOutsideTime > HideDelay) target = hiddenDistance;
        }
        if (target != hideTarget) { hideTarget = target; Kick(); }
    }

    // ---------------- animation ----------------

    void Kick()
    {
        if (hooked) return;
        hooked = true;
        lastT = clock.Elapsed.TotalSeconds;
        FrameRate.Acquire();
        CompositionTarget.Rendering += OnFrame;
    }

    void UpdateHover()
    {
        hoverItem = null;
        if (!hovering || double.IsNaN(mouseX)) return;
        foreach (var it in items)
            if (it.Kind != DockKind.Separator && mouseX >= it.X && mouseX < it.X + it.W) { hoverItem = it; break; }
    }

    void OnFrame(object sender, EventArgs e)
    {
        double t = clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(t - lastT, 0, 0.05);
        lastT = t;
        double kScale = 1 - Math.Exp(-dt * 17);
        double kPres = 1 - Math.Exp(-dt * 11);
        bool busy = false;
        double slot = Base + Gap;

        // presence (insert / remove animation)
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var it = items[i];
            double d = it.TargetPresence - it.Presence;
            if (Math.Abs(d) > 0.004) { it.Presence += d * kPres; busy = true; }
            else it.Presence = it.TargetPresence;
            if (it.TargetPresence == 0 && it.Presence == 0)
            {
                foreach (var v in it.Views) canvas.Children.Remove(v);
                items.RemoveAt(i);
            }
        }

        // un-magnified layout drives the magnification targets (no feedback loop)
        double totalBase = 0;
        foreach (var it in items) { it.BaseW = (it.Kind == DockKind.Separator ? SepW : slot) * it.Presence; totalBase += it.BaseW; }
        double cum = (W - totalBase) / 2, baseLeft = cum;
        bool magnify = hovering && !menuOpen && Max > Base && !double.IsNaN(mouseX);
        double R = slot * 2.7;
        foreach (var it in items)
        {
            it.BaseCenter = cum + it.BaseW / 2;
            cum += it.BaseW;
            double target = 1;
            if (magnify && it.Kind != DockKind.Separator)
            {
                double d = Math.Abs(mouseX - it.BaseCenter);
                if (d < R) target = 1 + (Max / Base - 1) * (Math.Cos(d / R * Math.PI) + 1) / 2;
            }
            double ds = target - it.Scale;
            if (Math.Abs(ds) > 0.002) { it.Scale += ds * kScale; busy = true; }
            else it.Scale = target;
        }

        // grow outward from the cursor, like macOS
        double shift = 0;
        foreach (var it in items)
        {
            if (it.Kind == DockKind.Separator) continue;
            double extra = Base * (it.Scale - 1) * it.Presence;
            double frac = Math.Clamp(0.5 - (it.BaseCenter - anchorX) / Math.Max(it.BaseW, 1), 0, 1);
            shift += extra * frac;
        }

        // auto-hide / display-change slide, eased like macOS' Dock:
        // appearing starts fast and lands softly, hiding accelerates away
        if (hideTarget != tweenTo) { tweenFrom = hideOffset; tweenTo = hideTarget; tweenStart = t; tweenP = 0; slideFrames = 0; slideMaxGap = 0; slideLast = t; }
        if (hideOffset != tweenTo)
        {
            slideFrames++;
            slideMaxGap = Math.Max(slideMaxGap, t - slideLast);
            slideLast = t;
            bool showing = tweenTo < tweenFrom;
            double dur = showing ? 0.45 : 0.32;
            // advance by frame time, capped: a stall (the shell moving windows) pauses the slide instead of skipping it
            tweenP += Math.Min(dt, 1 / 40.0) / dur;
            double pr = Math.Clamp(tweenP, 0, 1);
            // appearing: soft ease-out (decelerates into place); hiding: ease-in (accelerates away)
            double ease = showing ? 1 - Math.Pow(1 - pr, 3) : pr * pr * pr;
            hideOffset = pr >= 1 ? tweenTo : tweenFrom + (tweenTo - tweenFrom) * ease;
            busy = true;
            if (pr >= 1)
                App.Log($"[perf] Dock {(showing ? "show" : "hide")}: {slideFrames} frames in {(t - tweenStart) * 1000:0} ms, max gap {slideMaxGap * 1000:0} ms");
        }
        // moving to another display: once out of sight, jump there and slide back up
        if (pendingMonitor != IntPtr.Zero && hideOffset >= hiddenDistance - 0.5)
        {
            dockMonitor = pendingMonitor;
            pendingMonitor = IntPtr.Zero;
            ApplyConfig();
            hideOffset = tweenFrom = tweenTo = hiddenDistance;
            tweenP = 0;
            hideTarget = 0;
            lastOutsideTime = t;
            fullscreen = fullscreenDisplays.Contains(KeyOf(mon)) || Screen.HasFullscreenApp(mon);
            UpdateVisibility();
            busy = true;
        }

        double x = baseLeft - shift, start = x;
        // whole device pixels: no shimmer while sliding
        double slide = Math.Round(hideOffset * scale) / scale;
        slideY.Y = slide;
        double pillBottom = H - BottomMargin;
        double iconBottom = pillBottom - DotArea;
        foreach (var it in items)
        {
            if (it.Kind == DockKind.Separator)
            {
                double sw = SepW * it.Presence;
                it.X = x; it.W = sw;
                Canvas.SetLeft(it.Sep, x + sw / 2 - 0.5);
                it.Sep.Height = Base * 0.78;
                Canvas.SetTop(it.Sep, iconBottom - Base * 0.78 - Base * 0.06);
                it.Sep.Opacity = it.Presence;
                x += sw;
                continue;
            }

            if (it.BounceStart >= 0)
            {
                double bt = t - it.BounceStart;
                const double period = 0.62;
                int n = (int)(bt / period);
                bool stop = it.Attention ? n >= 3 : (n >= 2 && it.Running) || n >= 5;
                if (stop) { it.BounceStart = -1; it.Bounce = 0; it.Attention = false; }
                else
                {
                    // launch: soft bounces; attention: higher, snappier hops (macOS)
                    double amp = it.Attention ? Base * 0.62 : Base * 0.42 * (n == 0 ? 1 : 0.85);
                    double ph = bt % period / period;
                    it.Bounce = it.Attention ? amp * Math.Sin(Math.PI * ph) * (1 - 0.15 * n) : amp * Math.Abs(Math.Sin(Math.PI * bt / period));
                    busy = true;
                }
            }

            double size = Base * it.Scale * it.Presence;
            double w = size + Gap * it.Presence;
            it.X = x; it.W = w;
            it.Img.Width = it.Img.Height = Math.Max(size, 0.1);
            Canvas.SetLeft(it.Img, x + Gap * it.Presence / 2);
            Canvas.SetTop(it.Img, iconBottom - size - it.Bounce);
            it.Img.Opacity = pressed == it ? 0.62 : Math.Min(1, it.Presence * 1.4);
            Canvas.SetLeft(it.Dot, x + w / 2 - 2);
            Canvas.SetTop(it.Dot, pillBottom - 6.5);
            x += w;
        }

        double pillLeft = start - PillPad, pillW = (x - start) + PillPad * 2;

        // hit area: grows upward while hovering so magnified icons keep the hover
        double hitTop = hovering ? iconBottom - Max - 6 : pillBottom - PillH;
        Canvas.SetLeft(hit, pillLeft);
        Canvas.SetTop(hit, hitTop);
        hit.Width = Math.Max(pillW, 1);
        hit.Height = Math.Max(pillBottom - hitTop, 1);

        // backdrop
        Canvas.SetLeft(pill, pillLeft);
        Canvas.SetTop(pill, slide);
        pill.Width = Math.Max(pillW, 1);
        SetRegion(pillLeft, slide, pillW, PillH);

        // label
        UpdateHover();
        double targetOpacity = hoverItem != null && !menuOpen && pressed == null ? 1 : 0;
        if (hoverItem != null)
        {
            if (labelText.Text != hoverItem.Name) { labelText.Text = hoverItem.Name; label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); }
            double lw = label.DesiredSize.Width, lh = label.DesiredSize.Height;
            double iconTop = iconBottom - Base * hoverItem.Scale - hoverItem.Bounce;
            Canvas.SetLeft(label, Math.Clamp(hoverItem.X + hoverItem.W / 2 - lw / 2, 4, W - lw - 4));
            Canvas.SetTop(label, iconTop - lh - 10);
        }
        double dl = targetOpacity - label.Opacity;
        if (Math.Abs(dl) > 0.02) { label.Opacity += dl * (1 - Math.Exp(-dt * 22)); busy = true; } else label.Opacity = targetOpacity;

        if (!busy && !hovering)
        {
            CompositionTarget.Rendering -= OnFrame;
            FrameRate.Release();
            hooked = false;
        }
    }

    void SetRegion(double x, double y, double w, double h)
    {
        // clip of the wallpaper image, in the image's own coordinates
        double r = Math.Min(h / 2, 18);
        glassClip.Rect = new Rect(x - Canvas.GetLeft(glass), y - Canvas.GetTop(glass), Math.Max(w, 0), h);
        glassClip.RadiusX = glassClip.RadiusY = r;
    }
}

internal static class Icons
{
    static ImageSource launchpad;

    public static ImageSource Launchpad()
    {
        if (launchpad != null) return launchpad;
        // macOS 26 "Apps": light glass tile with a 3×3 grid of soft colored squircles (full-bleed; styled into a squircle)
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(new LinearGradientBrush(Color.FromRgb(0xFA, 0xFA, 0xFC), Color.FromRgb(0xD9, 0xDB, 0xE3), 90), null,
            new RectangleGeometry(new Rect(0, 0, 128, 128))));
        (string a, string b)[] colors =
        {
            ("#7DD3FC", "#3B82F6"), ("#C4B5FD", "#8B5CF6"), ("#F9A8D4", "#EC4899"),
            ("#86EFAC", "#22C55E"), ("#FDE68A", "#F59E0B"), ("#FCA5A5", "#EF4444"),
            ("#A5F3FC", "#06B6D4"), ("#BFDBFE", "#6366F1"), ("#FBCFE8", "#D946EF"),
        };
        for (int i = 0; i < 9; i++)
        {
            double cx = 22 + (i % 3) * 30, cy = 22 + (i / 3) * 30;
            var br = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(colors[i].a), (Color)ColorConverter.ConvertFromString(colors[i].b), 90);
            g.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)), null, IconStyler.Squircle(new Rect(cx, cy + 1.5, 24, 24))));
            g.Children.Add(new GeometryDrawing(br, null, IconStyler.Squircle(new Rect(cx, cy, 24, 24))));
        }
        return launchpad = Rasterize(g);
    }

    public static ImageSource Fallback(string name)
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(new LinearGradientBrush(Color.FromRgb(0x8E, 0x8E, 0x93), Color.FromRgb(0x48, 0x48, 0x4A), 90), null,
            new RectangleGeometry(new Rect(0, 0, 128, 128))));
        var letter = string.IsNullOrEmpty(name) ? "?" : name[..1].ToUpperInvariant();
        var ft = new FormattedText(letter, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI Semibold"), 64, Brushes.White, 1.0);
        g.Children.Add(new GeometryDrawing(Brushes.White, null, ft.BuildGeometry(new Point(64 - ft.Width / 2, 64 - ft.Height / 2))));
        return Rasterize(g);
    }

    static System.Windows.Media.Imaging.BitmapSource Rasterize(Drawing d)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(2, 2));
            dc.DrawDrawing(d);
        }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }
}
