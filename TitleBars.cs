using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MacSkin;

/// <summary>
/// macOS title bars.
/// • Windows with a system-drawn caption get a full macOS title bar laid over it:
///   traffic lights on the left, centered title, drag to move, double-click to zoom.
/// • Windows that draw their own title bar (browsers, VS Code, Explorer tabs) keep their content;
///   only their caption buttons are replaced by traffic lights, where those buttons are.
/// Each overlay is *owned* by its window, so Windows keeps it right above it in the z-order,
/// hides it when the window is minimized, and it never steals focus.
/// </summary>
internal static class TrafficLights
{
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();

    const long WS_CAPTION = 0x00C00000, WS_SYSMENU = 0x80000, WS_MINIMIZEBOX = 0x20000, WS_MAXIMIZEBOX = 0x10000;
    static readonly uint MyPid = (uint)Environment.ProcessId;
    static readonly Dictionary<IntPtr, Bar> bars = new();
    static readonly List<IntPtr> hooks = new();
    static Native.WinEventDelegate cb;
    static IntPtr foreground;
    public static bool Enabled { get; private set; }

    public static void Start()
    {
        if (Enabled) return;
        Enabled = true;
        cb = OnEvent;
        void Hook(uint a, uint b) => hooks.Add(Native.SetWinEventHook(a, b, IntPtr.Zero, cb, 0, 0, 0x2));
        Hook(3, 3);                 // foreground
        Hook(0x16, 0x17);           // minimize start/end
        Hook(0x8001, 0x8003);       // destroy, show, hide
        Hook(0x800B, 0x800C);       // location, name change
        Hook(0x8017, 0x8018);       // cloaked / uncloaked (virtual desktops)
        foreground = Native.GetForegroundWindow();
        Native.EnumWindows((h, _) => { Ensure(h); return true; }, IntPtr.Zero);
        Theme.Changed += RestyleAll;
    }

    public static void Stop()
    {
        if (!Enabled) return;
        Enabled = false;
        foreach (var h in hooks) if (h != IntPtr.Zero) Native.UnhookWinEvent(h);
        hooks.Clear();
        Theme.Changed -= RestyleAll;
        foreach (var b in bars.Values.ToList()) b.Dispose();
        bars.Clear();
    }

    static void OnEvent(IntPtr hook, uint ev, IntPtr h, int obj, int child, uint thread, uint time)
    {
        if (obj != 0 || child != 0 || h == IntPtr.Zero) return; // ignore cursor/caret/child events fast
        switch (ev)
        {
            case 3:
                var prev = foreground;
                foreground = h;
                if (bars.TryGetValue(prev, out var pb)) pb.SetActive(false);
                if (!bars.ContainsKey(h)) Ensure(h);
                if (bars.TryGetValue(h, out var fb)) { fb.SetActive(true); fb.Place(); }
                break;
            case 0x8002: case 0x8018: case 0x17:
                if (bars.TryGetValue(h, out var sb)) sb.Place(); else Ensure(h);
                break;
            case 0x8003: case 0x8017:
                if (bars.TryGetValue(h, out var hb)) hb.Hide();
                break;
            case 0x8001:
                if (bars.Remove(h, out var db)) db.Dispose();
                break;
            case 0x800B:
                if (bars.TryGetValue(h, out var lb)) lb.Place();
                break;
            case 0x800C:
                if (bars.TryGetValue(h, out var nb)) nb.UpdateTitle();
                break;
        }
    }

    static bool Eligible(IntPtr h)
    {
        if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || Win.IsCloaked(h)) return false;
        long st = Native.GetWindowLongPtr(h, -16).ToInt64();
        bool caption = (st & WS_CAPTION) == WS_CAPTION && (st & WS_SYSMENU) != 0;
        // frameless apps that draw their own title bar (VS Code, Discord…) still expose min/max boxes
        bool appDrawn = (st & (WS_MINIMIZEBOX | WS_MAXIMIZEBOX)) != 0 && (st & 0x00040000) != 0; // + WS_THICKFRAME
        if (!caption && !appDrawn) return false;
        long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return false;
        Native.GetWindowThreadProcessId(h, out uint pid);
        if (pid == MyPid || WindowTracker.IsShellSurface(h)) return false;
        return Native.GetWindowRect(h, out var r) && r.Width >= 160 && r.Height >= 60;
    }

    static void Ensure(IntPtr h)
    {
        if (!Enabled || bars.ContainsKey(h) || !Eligible(h)) return;
        try
        {
            var b = new Bar(h);
            bars[h] = b;
            b.SetActive(h == foreground);
            b.Place();
        }
        catch (Exception ex) { App.Log(ex); }
    }

    static void RestyleAll() { foreach (var b in bars.Values) { b.Restyle(); b.Place(); } }

    /// <summary>True when the window's title text is drawn by us (so the native one is hidden).</summary>
    public static bool OwnsTitle(IntPtr h) => Enabled && bars.TryGetValue(h, out var b) && !b.Custom;

    // ======================================================================

    sealed class Bar
    {
        readonly IntPtr target;
        readonly Window w;
        readonly IntPtr oh;
        readonly Border plate = new();
        readonly Grid lightsRow = new() { VerticalAlignment = VerticalAlignment.Center };
        readonly Ellipse[] dots = new Ellipse[3];
        readonly UIElement[] glyphs = new UIElement[3];
        readonly TextBlock title = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        bool active, hover, canMin, canMax, hidden = true, titleHidden;
        string lastGeom = "";
        public bool Custom { get; private set; }

        static readonly string[] Fill = { "#FF5F57", "#FEBC2E", "#28C840" }, Stroke = { "#E2463F", "#E1A116", "#14AE2B" }, Ink = { "#8C1A10", "#985712", "#0B650D" };

        public Bar(IntPtr target)
        {
            this.target = target;
            w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = false,
                Left = -32000, Top = -32000, Width = 10, Height = 10, Title = "MacSkin Title Bar",
            };
            w.SetResourceReference(Window.FontFamilyProperty, "UiFont");
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);

            var lights = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent };
            for (int i = 0; i < 3; i++)
            {
                int k = i;
                var g = new Grid { Width = 12, Height = 12, Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0), Background = Brushes.Transparent };
                var e = new Ellipse { StrokeThickness = 0.6 };
                dots[i] = e;
                g.Children.Add(e);
                var ink = B(Ink[i]);
                UIElement glyph = i switch
                {
                    0 => new Path { Data = Geometry.Parse("M3.6,3.6 L8.4,8.4 M8.4,3.6 L3.6,8.4"), Stroke = ink, StrokeThickness = 1.2 },
                    1 => new Path { Data = Geometry.Parse("M3,6 L9,6"), Stroke = ink, StrokeThickness = 1.3 },
                    _ => new Path { Data = Geometry.Parse("M3.4,3.4 L7.4,3.4 L3.4,7.4 Z M8.6,8.6 L4.6,8.6 L8.6,4.6 Z"), Fill = ink },
                };
                glyph.Visibility = Visibility.Hidden;
                glyph.IsHitTestVisible = false;
                glyphs[i] = glyph;
                g.Children.Add(glyph);
                g.MouseLeftButtonDown += (_, e2) => e2.Handled = true;
                g.MouseLeftButtonUp += (_, e2) => { e2.Handled = true; Press(k); };
                lights.Children.Add(g);
            }
            lights.MouseEnter += (_, _) => { hover = true; Restyle(); };
            lights.MouseLeave += (_, _) => { hover = false; Restyle(); };
            lightsRow.Children.Add(lights);

            var grid = new Grid();
            grid.Children.Add(title);
            grid.Children.Add(lightsRow);
            plate.Child = grid;
            plate.MouseLeftButtonDown += OnPlateDown;
            w.Content = plate;

            w.SourceInitialized += (_, _) =>
            {
                var h = Win.Handle(w);
                Win.MakeToolNoActivate(w);
                Win.NoRoundCorners(h);
                // Owned by the app window: same z-order band, hidden with it when minimized.
                Native.SetWindowLongPtr(h, -8, target);
            };
            w.Show();
            oh = Win.Handle(w);
            Native.ShowWindow(oh, 0);

            long st = Native.GetWindowLongPtr(target, -16).ToInt64();
            canMin = (st & WS_MINIMIZEBOX) != 0;
            canMax = (st & WS_MAXIMIZEBOX) != 0;
            UpdateTitle();
            Restyle();
        }

        static SolidColorBrush B(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }

        public void SetActive(bool a) { if (active == a) return; active = a; Restyle(); ScheduleResample(); }

        System.Windows.Threading.DispatcherTimer resample;
        int sampleX, sampleY;
        double sampleS = 1;

        /// <summary>The app repaints its title bar a moment after moves / focus changes: re-read its color then.</summary>
        void ScheduleResample()
        {
            if (!Custom) return;
            resample ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(220), System.Windows.Threading.DispatcherPriority.Background, (_, _) =>
            {
                resample.Stop();
                if (hidden || !Custom) return;
                if (Background(sampleX, sampleY, sampleS) is Color c && !(plate.Background is SolidColorBrush cur && cur.Color == c))
                    plate.Background = Frozen(c);
            }, w.Dispatcher);
            resample.Stop();
            resample.Start();
        }

        public void Restyle()
        {
            bool dark = Theme.Dark;
            for (int i = 0; i < 3; i++)
            {
                bool enabled = i == 0 || (i == 1 ? canMin : canMax);
                bool colored = (active || hover) && enabled;
                dots[i].Fill = colored ? B(Fill[i]) : B(dark ? "#4A4A4D" : "#D0D0D2");
                dots[i].Stroke = colored ? B(Stroke[i]) : B(dark ? "#5A5A5E" : "#BDBDC0");
                glyphs[i].Visibility = hover && enabled ? Visibility.Visible : Visibility.Hidden;
            }
            title.Foreground = B(dark ? (active ? "#E6E6E6" : "#8A8A8D") : (active ? "#262626" : "#9A9A9A"));
        }

        public void UpdateTitle() => title.Text = Win.Title(target);

        void Press(int i)
        {
            if (i == 1 && !canMin) return;
            if (i == 2 && !canMax) return;
            uint cmd = i switch { 0 => 0xF060u, 1 => 0xF020u, _ => Native.IsZoomed(target) ? 0xF120u : 0xF030u };
            Native.PostMessage(target, 0x0112, new IntPtr(cmd), IntPtr.Zero);
        }

        void OnPlateDown(object s, MouseButtonEventArgs e)
        {
            if (Custom) return;
            Win.Activate(target);
            Native.GetCursorPos(out var p);
            var lp = new IntPtr((p.Y << 16) | (p.X & 0xFFFF));
            if (e.ClickCount == 2) { Native.PostMessage(target, 0x00A3, new IntPtr(2), lp); return; } // WM_NCLBUTTONDBLCLK, HTCAPTION → zoom
            ReleaseCapture();
            Native.PostMessage(target, 0x00A1, new IntPtr(2), lp); // WM_NCLBUTTONDOWN, HTCAPTION → native move / snap
        }

        public void Hide()
        {
            if (hidden) return;
            hidden = true;
            Native.ShowWindow(oh, 0);
        }

        public void Place()
        {
            if (!Native.IsWindowVisible(target) || Native.IsIconic(target) || Win.IsCloaked(target)) { Hide(); return; }
            if (!Native.GetWindowRect(target, out var wr)) { Hide(); return; }
            if (Native.DwmGetWindowAttribute(target, 9, out RECT ext, 16) != 0) ext = wr; // visible frame
            var mon = Screen.Primary;
            if (ext.Left <= mon.Left && ext.Top <= mon.Top && ext.Right >= mon.Right && ext.Bottom >= mon.Bottom) { Hide(); return; }

            double s = Screen.Scale;
            var tl = new POINT();
            ClientToScreen(target, ref tl);
            int caption = tl.Y - ext.Top;
            bool zoomed = Native.IsZoomed(target);
            Custom = caption < (int)(10 * s);

            int x, y, cw, ch;
            if (!Custom)
            {
                // full macOS title bar over the system caption (inside the 1px DWM border)
                int inset = zoomed ? 0 : 1;
                x = ext.Left + inset; y = ext.Top + inset; cw = ext.Width - 2 * inset; ch = caption - inset;
                lightsRow.HorizontalAlignment = HorizontalAlignment.Left;
                lightsRow.Margin = new Thickness(13, 0, 0, 0);
                title.Visibility = Visibility.Visible;
                plate.Background = CaptionBrush(x, y, ch);
                if (!titleHidden) { titleHidden = true; WindowStyler.SetTitleHidden(target, true); }
            }
            else
            {
                // App-drawn title bar (browsers, VS Code…): its caption buttons are the standard
                // 3 × 46 px block in the top-right corner; its height is measured on screen.
                int inset = zoomed ? 0 : 1;
                cw = (int)Math.Round(138 * s);
                x = ext.Right - inset - cw;
                y = ext.Top + inset;
                sampleX = x; sampleY = y; sampleS = s;
                var bg = Background(x, y, s);
                ch = MeasureBarHeight(x, y, bg, s);
                lightsRow.HorizontalAlignment = HorizontalAlignment.Right;
                lightsRow.Margin = new Thickness(0, 0, 16, 0);
                title.Visibility = Visibility.Collapsed;
                plate.Background = bg is Color c0 ? Frozen(c0) : B(Theme.Dark ? "#202020" : "#F3F3F3");
                ScheduleResample();
            }
            if (cw < 40 || ch < 12) { Hide(); return; }

            double r = zoomed ? 0 : 8;
            plate.CornerRadius = Custom ? new CornerRadius(0, r, 0, 0) : new CornerRadius(r, r, 0, 0);

            string geom = $"{x},{y},{cw},{ch}";
            if (geom != lastGeom || hidden)
            {
                lastGeom = geom;
                hidden = false;
                Native.SetWindowPos(oh, IntPtr.Zero, x, y, cw, ch, 0x10 | 0x4 | 0x200 | 0x40); // NOACTIVATE|NOZORDER|NOOWNERZORDER|SHOW
            }
        }

        Brush CaptionBrush(int x, int y, int ch)
        {
            // We color the system caption ourselves when window styling is on, so the color is known.
            if (WindowStyler.Enabled) return B(Theme.Dark ? "#2B2B2D" : "#ECECEC"); // same as WindowStyler.CaptionColor
            return Sample(x + ch * 3, y + ch / 2);
        }

        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        static Color? Pixel(int x, int y)
        {
            var dc = Native.GetDC(IntPtr.Zero);
            uint c = Native.GetPixel(dc, x, y);
            Native.ReleaseDC(IntPtr.Zero, dc);
            return c == 0xFFFFFFFF ? null : Color.FromRgb((byte)(c & 0xFF), (byte)((c >> 8) & 0xFF), (byte)((c >> 16) & 0xFF));
        }

        static int Dist(uint p, Color c) =>
            Math.Abs((int)(p & 0xFF) - c.R) + Math.Abs((int)((p >> 8) & 0xFF) - c.G) + Math.Abs((int)((p >> 16) & 0xFF) - c.B);

        /// <summary>Columns just left of the caption buttons (never covered by our overlay).</summary>
        static int[] Columns(int x, double s) => new[] { x - (int)(3 * s), x - (int)(9 * s), x - (int)(16 * s) };

        /// <summary>Title-bar color = the most common color among several points left of the buttons
        /// (a single point can land on an icon or on anti-aliased text).</summary>
        static Color? Background(int x, int top, double s)
        {
            var votes = new Dictionary<uint, int>();
            var dc = Native.GetDC(IntPtr.Zero);
            try
            {
                foreach (int cx in Columns(x, s))
                    foreach (int dy in new[] { 2, 4, 7, 10 })
                    {
                        uint p = Native.GetPixel(dc, cx, top + (int)(dy * s));
                        if (p == 0xFFFFFFFF) continue;
                        votes[p] = votes.TryGetValue(p, out var n) ? n + 1 : 1;
                    }
            }
            finally { Native.ReleaseDC(IntPtr.Zero, dc); }
            if (votes.Count == 0) return null;
            uint best = votes.OrderByDescending(v => v.Value).First().Key;
            return Color.FromRgb((byte)(best & 0xFF), (byte)((best >> 8) & 0xFF), (byte)((best >> 16) & 0xFF));
        }

        /// <summary>Walks down until most sample columns leave the title-bar color (thin bars ≈ 22 px work too).</summary>
        static int MeasureBarHeight(int x, int top, Color? bg, double s)
        {
            int min = (int)(12 * s), max = (int)(60 * s), fallback = (int)(30 * s);
            if (bg is not Color c) return fallback;
            var cols = Columns(x, s);
            var dc = Native.GetDC(IntPtr.Zero);
            try
            {
                for (int dy = min; dy <= max; dy++)
                {
                    int off = 0;
                    foreach (int cx in cols)
                    {
                        uint p = Native.GetPixel(dc, cx, top + dy);
                        if (p != 0xFFFFFFFF && Dist(p, c) > 12) off++;
                    }
                    if (off >= 2) return Math.Max(dy, (int)(20 * s));
                }
            }
            finally { Native.ReleaseDC(IntPtr.Zero, dc); }
            return fallback;
        }

        static Brush Sample(int x, int y)
        {
            var dc = Native.GetDC(IntPtr.Zero);
            uint c = Native.GetPixel(dc, x, y);
            Native.ReleaseDC(IntPtr.Zero, dc);
            if (c == 0xFFFFFFFF) return B(Theme.Dark ? "#2B2B2D" : "#ECECEC");
            var br = new SolidColorBrush(Color.FromRgb((byte)(c & 0xFF), (byte)((c >> 8) & 0xFF), (byte)((c >> 16) & 0xFF)));
            br.Freeze();
            return br;
        }

        public void Dispose()
        {
            try { if (titleHidden && Native.IsWindow(target)) WindowStyler.SetTitleHidden(target, false); } catch { }
            try { w.Close(); } catch { }
        }
    }
}
