using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using RadioKind = global::Windows.Devices.Radios.RadioKind;

namespace MacSkin;

/// <summary>Frosted-glass helpers for popups and panels.</summary>
internal static class Glass
{
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);

    /// <summary>Blur behind + rounded window region (radius in DIP).</summary>
    public static void Apply(IntPtr h, double radius, uint tint, Size? dip = null)
    {
        if (h == IntPtr.Zero || !GetWindowRect(h, out var r)) return;
        double s = Screen.Scale;
        int w = dip is Size z ? (int)Math.Ceiling(z.Width * s) : r.Width;
        int hh = dip is Size z2 ? (int)Math.Ceiling(z2.Height * s) : r.Height;
        int d = (int)Math.Round(radius * 2 * s);
        Native.SetWindowRgn(h, Native.CreateRoundRectRgn(0, 0, w + 1, hh + 1, d, d), true);
        Win.SetBlur(h, true, tint);
    }

    /// <summary>
    /// Menus: blur behind + Windows 11's own rounded corners (anti-aliased, clipped by DWM itself).
    /// A window region could go stale when the popup is re-placed or resized after opening,
    /// leaving square, un-clipped corners around the menu; DWM rounding cannot.
    /// </summary>
    public static void ApplyMenu(IntPtr h) => ApplyRounded(h, Theme.MenuTint);

    public static void ApplyRounded(IntPtr h, uint tint)
    {
        if (h == IntPtr.Zero) return;
        Native.SetWindowRgn(h, IntPtr.Zero, false);
        int round = 2;                                   // DWMWCP_ROUND (8 px, matches the menu template)
        Native.DwmSetWindowAttribute(h, 33, ref round, 4);
        int noBorder = unchecked((int)0xFFFFFFFE);       // DWMWA_COLOR_NONE: the template draws its own hairline
        Native.DwmSetWindowAttribute(h, 34, ref noBorder, 4);
        Win.SetBlur(h, true, tint);
    }

    /// <summary>Submenus of app menus get the same glass as their parent menu.</summary>
    public static void OnSubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem mi || e.OriginalSource != mi || mi.Template?.FindName("PART_Popup", mi) is not Popup popup) return;
        void Go()
        {
            if (popup.Child != null && PresentationSource.FromVisual(popup.Child) is HwndSource src) ApplyMenu(src.Handle);
            if (popup.Child != null) popup.Child.Opacity = 1;
        }
        if (popup.Child != null && PresentationSource.FromVisual(popup.Child) is HwndSource) Go();
        else
        {
            if (popup.Child != null) popup.Child.Opacity = 0;
            mi.Dispatcher.BeginInvoke(Go, DispatcherPriority.Render);
        }
    }

    static IntPtr menuHost, returnTo;
    static int openMenus;
    public static bool Switching;

    /// <summary>
    /// The menu bar and Dock never take focus, but a WPF menu only receives clicks when its host
    /// window is in the foreground. Activate the host just before opening; focus returns to the app on close.
    /// </summary>
    public static void PrepareMenuHost(Window host)
    {
        var h = Win.Handle(host);
        var fg = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(fg, out uint pid);
        if (fg != IntPtr.Zero && pid != (uint)Environment.ProcessId) returnTo = fg;
        menuHost = h;
        if (fg != h) Native.SetForegroundWindow(h);
    }

    /// <summary>Called for every ContextMenu: glass + quick macOS fade-in.</summary>
    public static void OnMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu cm) return;
        cm.Opacity = 0;

        openMenus++;
        void Restore(object s2, RoutedEventArgs e2)
        {
            cm.Closed -= Restore;
            openMenus--;
            // Deferred: when hopping to the next menu title, the next menu opens right after this one
            // closes; giving focus back to the app now would close that new menu (the "blink").
            cm.Dispatcher.BeginInvoke(() =>
            {
                if (openMenus > 0 || Switching || MacPanel.Current != null) return;
                var fg = Native.GetForegroundWindow();
                // only if nothing else took focus (an item may have opened a window or activated the app)
                // never bring back a window the user minimized meanwhile
                if ((fg == IntPtr.Zero || fg == menuHost) && Native.IsWindow(returnTo) && !Native.IsIconic(returnTo)
                    && Native.IsWindowVisible(returnTo)) Win.Activate(returnTo);
            }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
        cm.Closed += Restore;

        // macOS menus appear instantly (no fade), already frosted: apply the glass before the first visible frame.
        if (PresentationSource.FromVisual(cm) is HwndSource now)
        {
            ApplyMenu(now.Handle);
            cm.Opacity = 1;
        }
        else
        {
            cm.Dispatcher.BeginInvoke(() =>
            {
                if (PresentationSource.FromVisual(cm) is HwndSource src) ApplyMenu(src.Handle);
                cm.Opacity = 1;
            }, DispatcherPriority.Render);
        }
    }

    public static bool CursorIn(Window w)
    {
        Native.GetCursorPos(out var p);
        var h = Win.Handle(w);
        return GetWindowRect(h, out var r) && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
    }

    public static bool CursorIn(FrameworkElement el)
    {
        if (!el.IsVisible) return false;
        Native.GetCursorPos(out var p);
        var tl = el.PointToScreen(new Point(0, 0));
        var br = el.PointToScreen(new Point(el.ActualWidth, el.ActualHeight));
        return p.X >= tl.X && p.X < br.X && p.Y >= tl.Y && p.Y < br.Y;
    }
}

/// <summary>
/// Dropdown panel anchored under a menu bar item: frosted glass, rounded,
/// opens with a fade + slight zoom from its anchor corner, closes on outside click / Esc.
/// </summary>
internal class MacPanel : Window
{
    public static MacPanel Current { get; private set; }
    public Button Anchor { get; private set; }

    protected readonly StackPanel Body = new();
    readonly Border root;
    readonly ScaleTransform zoom = new(0.92, 0.92);
    readonly TranslateTransform slide = new(0, -6);
    readonly DispatcherTimer watch;
    bool closing, alignRight;

    public MacPanel(double width)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "MacSkin Panel";
        FontSize = 13;
        SetResourceReference(FontFamilyProperty, "UiFont");
        SetResourceReference(ForegroundProperty, "Fg");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        var tg = new TransformGroup();
        tg.Children.Add(zoom);
        tg.Children.Add(slide);
        root = new Border
        {
            Width = width,
            CornerRadius = new CornerRadius(8), // matches the Windows 11 rounding that clips the window
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            RenderTransform = tg,
            Opacity = 0,
            Child = Body,
        };
        root.SetResourceReference(Border.BackgroundProperty, "PanelBg");
        root.SetResourceReference(Border.BorderBrushProperty, "PanelBorder");
        Content = root;

        Deactivated += (_, _) => CloseAnimated();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) CloseAnimated(); };
        watch = new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Input, (_, _) => Watch(), Dispatcher);
        SourceInitialized += (_, _) =>
        {
            var h = Win.Handle(this);
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() | Native.WS_EX_TOOLWINDOW;
            Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(ex));
        };
    }

    void Watch()
    {
        bool down = (Glass.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Glass.GetAsyncKeyState(0x02) & 0x8000) != 0;
        if (down && !Glass.CursorIn(this) && !(Anchor != null && Glass.CursorIn(Anchor))) CloseAnimated();
    }

    public void ShowAt(Button anchor, bool rightAligned)
    {
        Current?.CloseAnimated();
        Current = this;
        Anchor = anchor;
        alignRight = rightAligned;
        anchor.SetResourceReference(Control.BackgroundProperty, "BarPressed");

        Left = -32000; Top = -32000;
        Show();
        UpdateLayout();
        Place();
        root.SizeChanged += (_, e) => { if (!closing) { Place(); Glass.ApplyRounded(Win.Handle(this), Theme.PanelTint); } };

        zoom.CenterX = rightAligned ? root.ActualWidth : 0;
        zoom.CenterY = 0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 };
        root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease });
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = spring });
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = spring });
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        // Glass comes in once the content is mostly visible, so the blur does not "pop" before it.
        var h = Win.Handle(this);
        new DispatcherTimer(TimeSpan.FromMilliseconds(70), DispatcherPriority.Render, (s, _) =>
        {
            ((DispatcherTimer)s).Stop();
            if (!closing) Glass.ApplyRounded(h, Theme.PanelTint);
        }, Dispatcher).Start();

        Activate();
        watch.Start();
        _ = LoadAsync();
    }

    void Place()
    {
        var p = Anchor.PointToScreen(new Point(0, Anchor.ActualHeight));
        var display = Screen.FromPoint((int)p.X, (int)p.Y - 2); // the display of the bar it hangs from
        double scale = display.Scale;
        var mon = display.Bounds;
        double w = ActualWidth;
        Top = p.Y / scale + 6;
        double screenRight = mon.Right / scale;
        Left = alignRight ? screenRight - w - 8 : Math.Max(mon.Left / scale + 6, Math.Min(p.X / scale - 4, screenRight - w - 8));
    }

    protected virtual Task LoadAsync() => Task.CompletedTask;

    public void CloseAnimated()
    {
        if (closing) return;
        closing = true;
        watch.Stop();
        Anchor?.ClearValue(Control.BackgroundProperty);
        if (Current == this) Current = null;
        Win.SetBlur(Win.Handle(this), false, 0);
        var a = new DoubleAnimation(root.Opacity, 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new QuadraticEase() };
        a.Completed += (_, _) => Close();
        root.BeginAnimation(OpacityProperty, a);
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, TimeSpan.FromMilliseconds(140)));
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, TimeSpan.FromMilliseconds(140)));
    }

    // ---------------- building blocks ----------------

    protected static FontFamily IconFont => (FontFamily)Application.Current.Resources["IconFont"];

    protected static Border Tile(UIElement child, double pad = 10)
    {
        var b = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(pad), BorderThickness = new Thickness(1), Child = child };
        b.SetResourceReference(Border.BackgroundProperty, "TileBg");
        b.SetResourceReference(Border.BorderBrushProperty, "TileBorder");
        return b;
    }

    protected static TextBlock Text(string s, double size = 13, FontWeight? weight = null, bool dim = false)
    {
        var t = new TextBlock { Text = s, FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (dim) t.SetResourceReference(TextBlock.ForegroundProperty, "SubFg");
        return t;
    }

    /// <summary>Round icon badge: blue when on, gray when off.</summary>
    protected sealed class Badge : Border
    {
        readonly TextBlock glyph;
        public Badge(string g, double size = 28)
        {
            Width = Height = size;
            CornerRadius = new CornerRadius(size / 2);
            glyph = new TextBlock { Text = g, FontFamily = IconFont, FontSize = size * 0.48, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Child = glyph;
            On = false;
        }
        public bool On
        {
            set
            {
                if (value) { SetResourceReference(BackgroundProperty, "Accent"); glyph.Foreground = Brushes.White; }
                else { SetResourceReference(BackgroundProperty, "TileIconOff"); glyph.SetResourceReference(TextBlock.ForegroundProperty, "TileIconOffFg"); }
            }
        }
    }

    /// <summary>Clickable row with hover highlight.</summary>
    protected static Border Row(UIElement content, Action click, double pad = 6)
    {
        var b = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(pad, 4, pad, 4), Background = Brushes.Transparent, Child = content, Cursor = Cursors.Arrow };
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "BarHover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    protected static Border Sep() { var s = new Border { Height = 1, Margin = new Thickness(6, 6, 6, 6) }; s.SetResourceReference(Border.BackgroundProperty, "MenuSep"); return s; }

    protected Border Link(string s, Action a) => Row(Text(s), () => { CloseAnimated(); a(); });

    protected static UIElement HeaderWithSwitch(string title, CheckBox sw)
    {
        var d = new DockPanel { Margin = new Thickness(6, 2, 4, 6) };
        DockPanel.SetDock(sw, System.Windows.Controls.Dock.Right);
        d.Children.Add(sw);
        d.Children.Add(Text(title, 13, FontWeights.SemiBold));
        return d;
    }

    protected static CheckBox Switch()
    {
        var c = new CheckBox();
        c.SetResourceReference(StyleProperty, "MacSwitch");
        return c;
    }

    protected static Slider CCSlider(double value)
    {
        var s = new Slider { Value = value };
        s.SetResourceReference(StyleProperty, "CCSlider");
        return s;
    }
}

// ======================= Control Center =======================

internal sealed class ControlCenterPanel : MacPanel
{
    readonly Badge wifiB = new(""), btB = new(""), darkB = new("");
    readonly TextBlock wifiS = Text("…", 11, dim: true), btS = Text("…", 11, dim: true), darkS = Text("", 11, dim: true);
    readonly StackPanel brightnessBox = new() { Visibility = Visibility.Collapsed };
    readonly Slider brightness = CCSlider(50), volume = CCSlider(50);
    readonly Border media = new() { Visibility = Visibility.Collapsed };
    readonly DispatcherTimer brightnessTimer;
    int pendingBrightness = -1;
    bool wifiOn, btOn;

    public ControlCenterPanel() : base(330)
    {
        // --- top grid: connectivity tile | shortcuts
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        var conn = new StackPanel();
        conn.Children.Add(ToggleRow(wifiB, "Wi-Fi", wifiS, async () => { wifiOn = !wifiOn; wifiB.On = wifiOn; wifiS.Text = wifiOn ? "Activé" : "Désactivé"; await Radios.Set(RadioKind.WiFi, wifiOn); }));
        conn.Children.Add(ToggleRow(btB, "Bluetooth", btS, async () => { btOn = !btOn; btB.On = btOn; btS.Text = btOn ? "Activé" : "Désactivé"; await Radios.Set(RadioKind.Bluetooth, btOn); }));
        conn.Children.Add(ToggleRow(darkB, "Mode sombre", darkS, () => { Appearance.SetDarkMode(!Theme.Dark); return Task.CompletedTask; }));
        var connTile = Tile(conn, 8);
        grid.Children.Add(connTile);

        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition());
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        right.RowDefinitions.Add(new RowDefinition());
        var mirror = Tile(Shortcut("", "Recopie de\nl'écran", () => Keys.Chord(Keys.WinKey, (byte)'K')), 8);
        var small = new Grid();
        small.ColumnDefinitions.Add(new ColumnDefinition());
        small.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        small.ColumnDefinitions.Add(new ColumnDefinition());
        var snap = Tile(Square("", "Ancrage", () => Keys.Chord(Keys.WinKey, (byte)'Z')), 6);
        var shot = Tile(Square("", "Capture", () => Keys.Chord(Keys.WinKey, Keys.Shift, (byte)'S')), 6);
        Grid.SetColumn(shot, 2);
        small.Children.Add(snap);
        small.Children.Add(shot);
        Grid.SetRow(small, 2);
        right.Children.Add(mirror);
        right.Children.Add(small);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        Body.Children.Add(grid);

        // --- display
        brightnessBox.Children.Add(Text("Écran", 13, FontWeights.SemiBold));
        brightness.Margin = new Thickness(0, 8, 0, 0);
        brightnessBox.Children.Add(brightness);
        var bTile = Tile(brightnessBox);
        bTile.Margin = new Thickness(0, 0, 0, 10);
        bTile.SetBinding(VisibilityProperty, new System.Windows.Data.Binding("Visibility") { Source = brightnessBox });
        Body.Children.Add(bTile);
        brightnessTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) =>
        {
            if (pendingBrightness < 0) return;
            int v = pendingBrightness; pendingBrightness = -1;
            Task.Run(() => BrightnessControl.Set(v));
        }, Dispatcher);
        brightness.ValueChanged += (_, e) => { pendingBrightness = (int)e.NewValue; brightnessTimer.Start(); };

        // --- sound
        var sound = new StackPanel();
        sound.Children.Add(Text("Son", 13, FontWeights.SemiBold));
        volume.Margin = new Thickness(0, 8, 0, 0);
        volume.ValueChanged += (_, e) => AudioControl.Volume = e.NewValue / 100.0;
        sound.Children.Add(volume);
        var sTile = Tile(sound);
        sTile.Margin = new Thickness(0, 0, 0, 10);
        Body.Children.Add(sTile);

        // --- now playing
        Body.Children.Add(media);
        media.Margin = new Thickness(0, 0, 0, 0);

        Body.Children.Add(Sep());
        Body.Children.Add(Link("Modifier les commandes…", () => Win.Run("ms-settings:")));
    }

    Border ToggleRow(Badge badge, string title, TextBlock status, Func<Task> toggle)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(badge);
        var texts = new StackPanel { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Text(title, 12.5, FontWeights.SemiBold));
        texts.Children.Add(status);
        sp.Children.Add(texts);
        return Row(sp, async () => { try { await toggle(); } catch (Exception ex) { App.Log(ex); } }, 2);
    }

    UIElement Shortcut(string glyph, string title, Action a)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var badge = new Badge(glyph);
        sp.Children.Add(badge);
        sp.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return Row(sp, () => { CloseAnimated(); a(); }, 2);
    }

    UIElement Square(string glyph, string title, Action a)
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 17, HorizontalAlignment = HorizontalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = title, FontSize = 10.5, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
        var r = Row(sp, () => { CloseAnimated(); a(); }, 2);
        r.HorizontalAlignment = HorizontalAlignment.Stretch;
        return r;
    }

    protected override async Task LoadAsync()
    {
        darkB.On = Theme.Dark;
        darkS.Text = Theme.Dark ? "Activé" : "Désactivé";
        volume.Value = (AudioControl.Volume ?? 0.5) * 100;

        var b = await Task.Run(BrightnessControl.Get);
        if (b is int bv) { brightness.Value = bv; brightnessBox.Visibility = Visibility.Visible; }

        var w = await Radios.IsOn(RadioKind.WiFi);
        wifiOn = w == true;
        wifiB.On = wifiOn;
        wifiS.Text = w == null ? "Indisponible" : wifiOn ? (await Wifi.CurrentSsid() ?? "Activé") : "Désactivé";

        var bt = await Radios.IsOn(RadioKind.Bluetooth);
        btOn = bt == true;
        btB.On = btOn;
        btS.Text = bt == null ? "Indisponible" : btOn ? "Activé" : "Désactivé";

        await LoadMedia();
    }

    async Task LoadMedia()
    {
        var np = await Media.Current();
        if (np == null || string.IsNullOrEmpty(np.Title)) { media.Visibility = Visibility.Collapsed; return; }

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var art = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(8), ClipToBounds = true };
        art.SetResourceReference(Border.BackgroundProperty, "TileIconOff");
        if (np.Art != null) art.Background = new ImageBrush(np.Art) { Stretch = Stretch.UniformToFill };
        else art.Child = new TextBlock { Text = "", FontFamily = IconFont, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(art);

        var texts = new StackPanel { Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Text(np.Title, 12.5, FontWeights.SemiBold));
        texts.Children.Add(Text(np.Artist ?? "", 11.5, dim: true));
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);

        var ctrls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        UIElement Btn(string glyph, Func<Task> a) =>
            Row(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 15 }, async () => { await a(); await Task.Delay(250); await LoadMedia(); }, 5);
        ctrls.Children.Add(Btn("", Media.Previous));
        ctrls.Children.Add(Btn(np.Playing ? "" : "", Media.PlayPause));
        ctrls.Children.Add(Btn("", Media.Next));
        Grid.SetColumn(ctrls, 2);
        g.Children.Add(ctrls);

        var tile = Tile(g, 8);
        media.Child = tile;
        media.Margin = new Thickness(0, 0, 0, 2);
        media.Visibility = Visibility.Visible;
    }
}

// ======================= Wi-Fi =======================

internal sealed class WifiPanel : MacPanel
{
    readonly CheckBox sw = Switch();
    readonly StackPanel known = new(), others = new();
    bool loading = true;

    public WifiPanel() : base(290)
    {
        Body.Children.Add(HeaderWithSwitch("Wi-Fi", sw));
        sw.Click += async (_, _) => { if (!loading) { await Radios.Set(RadioKind.WiFi, sw.IsChecked == true); await LoadAsync(); } };
        Body.Children.Add(known);
        Body.Children.Add(others);
        Body.Children.Add(Sep());
        Body.Children.Add(Link("Réglages Wi-Fi…", () => Win.Run("ms-settings:network-wifi")));
    }

    protected override async Task LoadAsync()
    {
        loading = true;
        var on = await Radios.IsOn(RadioKind.WiFi);
        sw.IsChecked = on == true;
        loading = false;
        known.Children.Clear();
        others.Children.Clear();
        if (on != true) return;

        var current = await Wifi.CurrentSsid();
        if (current != null)
        {
            known.Children.Add(Sep());
            known.Children.Add(Section("Réseau connu"));
            known.Children.Add(NetRow(current, 100, true, true));
        }
        others.Children.Add(Section("Autres réseaux"));
        var searching = Text("Recherche…", 12.5, dim: true);
        searching.Margin = new Thickness(6, 2, 0, 6);
        others.Children.Add(searching);
        var nets = (await Wifi.Networks()).Where(n => n.Ssid != current).Take(8).ToList();
        others.Children.Remove(searching);
        if (nets.Count == 0)
        {
            var none = Text("Aucun réseau trouvé", 12.5, dim: true);
            none.Margin = new Thickness(6, 2, 0, 6);
            others.Children.Add(none);
        }
        foreach (var n in nets) others.Children.Add(NetRow(n.Ssid, n.Signal, n.Secured, false));
    }

    static UIElement Section(string s)
    {
        var t = Text(s, 11.5, FontWeights.SemiBold, dim: true);
        t.Margin = new Thickness(6, 2, 0, 4);
        return t;
    }

    UIElement NetRow(string ssid, int signal, bool secured, bool connected)
    {
        var d = new DockPanel();
        var badge = new Badge("", 24) { On = connected };
        d.Children.Add(badge);
        if (secured)
        {
            var lockT = new TextBlock { Text = "", FontFamily = IconFont, FontSize = 12, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(lockT, System.Windows.Controls.Dock.Right);
            d.Children.Insert(0, lockT);
        }
        var t = Text(ssid);
        t.Margin = new Thickness(9, 0, 6, 0);
        d.Children.Add(t);
        return Row(d, async () => { if (!connected) { await Wifi.Connect(ssid); await Task.Delay(2500); await LoadAsync(); } }, 6);
    }
}

// ======================= Sound =======================

internal sealed class SoundPanel : MacPanel
{
    readonly Slider vol = CCSlider(50);

    public SoundPanel() : base(280)
    {
        var t = Text("Son", 13, FontWeights.SemiBold);
        t.Margin = new Thickness(6, 2, 0, 8);
        Body.Children.Add(t);
        vol.Margin = new Thickness(6, 0, 6, 4);
        vol.ValueChanged += (_, e) => AudioControl.Volume = e.NewValue / 100.0;
        Body.Children.Add(vol);
        Body.Children.Add(Sep());
        var h = Text("Sortie", 11.5, FontWeights.SemiBold, dim: true);
        h.Margin = new Thickness(6, 2, 0, 4);
        Body.Children.Add(h);
        Body.Children.Add(outputs);
        Body.Children.Add(Sep());
        Body.Children.Add(Link("Volume des apps…", () => Win.Run("ms-settings:apps-volume")));
        Body.Children.Add(Link("Réglages Son…", () => Win.Run("ms-settings:sound")));
    }

    readonly StackPanel outputs = new();

    protected override Task LoadAsync()
    {
        vol.Value = (AudioControl.Muted ? 0 : AudioControl.Volume ?? 0.5) * 100;
        outputs.Children.Clear();
        // macOS sound menu: every output, the current one checked; a click switches to it
        foreach (var o in AudioControl.Outputs().OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var d = new DockPanel();
            var badge = new Badge("\uE767", 24) { On = o.IsDefault };
            d.Children.Add(badge);
            var t = Text(o.Name);
            t.Margin = new Thickness(9, 0, 6, 0);
            d.Children.Add(t);
            var id = o.Id;
            outputs.Children.Add(Row(d, () => { AudioControl.SetDefaultOutput(id); _ = LoadAsync(); }, 6));
        }
        return Task.CompletedTask;
    }
}

// ======================= Calendar (clock) =======================

/// <summary>Clicking the clock: today's date and a month calendar (‹ › to change month), like macOS' Notification Centre widget.</summary>
internal sealed class CalendarPanel : MacPanel
{
    DateTime month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    readonly TextBlock title = Text("", 13, FontWeights.SemiBold);
    readonly UniformGrid grid = new() { Columns = 7 };

    public CalendarPanel() : base(300)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var today = DateTime.Today;
        var big = Text(culture.TextInfo.ToTitleCase(today.ToString("dddd", culture)), 12, FontWeights.SemiBold, dim: true);
        big.Margin = new Thickness(6, 0, 0, 0);
        var date = Text(today.ToString("d MMMM yyyy", culture), 20, FontWeights.SemiBold);
        date.Margin = new Thickness(6, 0, 0, 10);
        Body.Children.Add(big);
        Body.Children.Add(date);

        var head = new DockPanel { Margin = new Thickness(6, 0, 2, 6) };
        var next = Arrow("\uE76C", 1);
        var prev = Arrow("\uE76B", -1);
        DockPanel.SetDock(next, System.Windows.Controls.Dock.Right);
        DockPanel.SetDock(prev, System.Windows.Controls.Dock.Right);
        head.Children.Add(next);
        head.Children.Add(prev);
        head.Children.Add(title);
        Body.Children.Add(head);

        var names = new UniformGrid { Columns = 7, Margin = new Thickness(0, 0, 0, 2) };
        var first = culture.DateTimeFormat.FirstDayOfWeek;
        for (int i = 0; i < 7; i++)
        {
            var dn = culture.DateTimeFormat.AbbreviatedDayNames[((int)first + i) % 7];
            var t = Text(dn.TrimEnd('.').Substring(0, Math.Min(3, dn.Length)), 10.5, FontWeights.SemiBold, dim: true);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            names.Children.Add(t);
        }
        Body.Children.Add(names);
        Body.Children.Add(grid);
        Body.Children.Add(Sep());
        Body.Children.Add(Link("Notifications Windows…", () => Keys.Chord(Keys.WinKey, (byte)'N')));
        Body.Children.Add(Link("Réglages Date et heure…", () => Win.Run("ms-settings:dateandtime")));
        Fill();
    }

    UIElement Arrow(string glyph, int delta)
    {
        var t = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 11, Width = 26, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        return Row(t, () => { month = month.AddMonths(delta); Fill(); }, 2);
    }

    void Fill()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        title.Text = culture.TextInfo.ToTitleCase(month.ToString("MMMM yyyy", culture));
        grid.Children.Clear();
        int offset = ((int)month.DayOfWeek - (int)culture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        var start = month.AddDays(-offset);
        for (int i = 0; i < 42; i++)
        {
            var d = start.AddDays(i);
            bool inMonth = d.Month == month.Month, isToday = d == DateTime.Today;
            var t = new TextBlock { Text = d.Day.ToString(), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var cell = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Child = t, Margin = new Thickness(0, 1, 0, 1) };
            if (isToday) { cell.SetResourceReference(Border.BackgroundProperty, "Accent"); t.Foreground = Brushes.White; t.FontWeight = FontWeights.SemiBold; }
            else if (!inMonth) t.SetResourceReference(TextBlock.ForegroundProperty, "SubFg");
            if (!inMonth) t.Opacity = 0.55;
            grid.Children.Add(cell);
        }
    }
}

// ======================= Battery =======================

internal sealed class BatteryPanel : MacPanel
{
    public BatteryPanel() : base(270)
    {
        Native.GetSystemPowerStatus(out var ps);
        var d = new DockPanel { Margin = new Thickness(6, 2, 6, 2) };
        var pct = Text(ps.BatteryLifePercent <= 100 ? ps.BatteryLifePercent + " %" : "—", 13, dim: true);
        DockPanel.SetDock(pct, System.Windows.Controls.Dock.Right);
        d.Children.Add(pct);
        d.Children.Add(Text("Batterie", 13, FontWeights.SemiBold));
        Body.Children.Add(d);
        var src = Text("Source d'alimentation : " + (ps.ACLineStatus == 1 ? "Adaptateur secteur" : "Batterie"), 12, dim: true);
        src.Margin = new Thickness(6, 4, 6, 0);
        Body.Children.Add(src);
        Body.Children.Add(Sep());
        Body.Children.Add(Link("Mode d'alimentation…", () => Win.Run("ms-settings:powersleep")));
        Body.Children.Add(Link("Réglages de la batterie…", () => Win.Run("ms-settings:batterysaver")));
    }
}
