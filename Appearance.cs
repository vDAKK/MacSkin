using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MacSkin;

/// <summary>System-wide look: wallpaper, light/dark mode, transparency, autostart.</summary>
internal static class Appearance
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void ApplyLook(Config cfg)
    {
        SetTransparency(true);
        SetDarkMode(true);
        ApplyWallpaper(cfg);
    }

    // ---------- Wallpaper ----------

    public static void ApplyWallpaper(Config cfg)
    {
        try
        {
            if (cfg.PrevWallpaper == null)
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
                cfg.PrevWallpaper = k?.GetValue("Wallpaper") as string ?? "";
                cfg.Save();
            }
            var mon = Screen.Primary;
            string path = Path.Combine(Config.Dir, "wallpaper.png");
            Directory.CreateDirectory(Config.Dir);
            int w = Math.Max(mon.Width, 1920), h = Math.Max(mon.Height, 1080);
            // WPF rendering needs an STA thread; keep the UI responsive meanwhile.
            var t = new Thread(() =>
            {
                try { GenerateWallpaper(path, w, h); SetWallpaper(path); }
                catch (Exception ex) { App.Log(ex); }
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
        catch (Exception ex) { App.Log(ex); }
    }

    public static void RestoreWallpaper(Config cfg)
    {
        if (cfg.PrevWallpaper == null) return;
        if (cfg.PrevWallpaper.Length > 0 && File.Exists(cfg.PrevWallpaper)) SetWallpaper(cfg.PrevWallpaper);
        cfg.PrevWallpaper = null;
        cfg.Save();
    }

    static void SetWallpaper(string path)
    {
        using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", true))
        {
            k?.SetValue("WallpaperStyle", "10"); // Fill
            k?.SetValue("TileWallpaper", "0");
        }
        Native.SystemParametersInfo(0x14, 0, path, 0x3); // SPI_SETDESKWALLPAPER, update ini + broadcast
    }

    /// <summary>Procedural fan of folded blue ribbons (original artwork, generated locally).</summary>
    public static void GenerateWallpaper(string path, int w, int h)
    {
        var root = new ContainerVisual();

        var bgv = new DrawingVisual();
        using (var dc = bgv.RenderOpen())
        {
            var bg = new RadialGradientBrush(
                (Color)ColorConverter.ConvertFromString("#16357A"),
                (Color)ColorConverter.ConvertFromString("#03081C"))
            { Center = new Point(0.75, 0.45), GradientOrigin = new Point(0.8, 0.4), RadiusX = 0.9, RadiusY = 1.1 };
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
        }
        root.Children.Add(bgv);

        var origin = new Point(w * 1.04, h * 0.47);
        double L = w * 1.45;
        const int N = 15;
        var rnd = new Random(7);
        var light = (Color)ColorConverter.ConvertFromString("#D6E6FF");
        var mid = (Color)ColorConverter.ConvertFromString("#4C86F5");
        var deep = (Color)ColorConverter.ConvertFromString("#0C2A82");
        var abyss = (Color)ColorConverter.ConvertFromString("#040C2A");

        for (int k = 0; k < N; k++)
        {
            double angle = 146 + k * (72.0 / (N - 1)) + rnd.NextDouble() * 2.5;
            double phase = k * 0.55 + rnd.NextDouble() * 0.6;
            double amp = h * (0.11 + rnd.NextDouble() * 0.05);
            double freq = 1.15 + rnd.NextDouble() * 0.35;

            var top = new List<Point>();
            var bottom = new List<Point>();
            const int steps = 140;
            for (int i = 0; i <= steps; i++)
            {
                double t = i / (double)steps;
                double wave = Math.Sin(t * Math.PI * freq + phase);
                double y = amp * wave * t;
                double c = Math.Cos(t * Math.PI * freq + phase);
                double twist = 0.3 + 0.7 * c * c; // smooth fold, no cusps
                double hw = (h * 0.004 + t * h * 0.1) * twist;
                top.Add(new Point(t * L, y - hw));
                bottom.Add(new Point(t * L, y + hw));
            }
            bottom.Reverse();
            var fig = new PathFigure { StartPoint = top[0], IsClosed = true, IsFilled = true };
            fig.Segments.Add(new PolyLineSegment(top.Skip(1).Concat(bottom), false));
            var geo = new PathGeometry(new[] { fig });
            geo.Freeze();

            var across = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
            across.GradientStops.Add(new GradientStop(light, 0.0));
            across.GradientStops.Add(new GradientStop(mid, 0.28));
            across.GradientStops.Add(new GradientStop(deep, 0.72));
            across.GradientStops.Add(new GradientStop(abyss, 1.0));

            var along = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            along.GradientStops.Add(new GradientStop(Color.FromArgb(235, 2, 6, 22), 0.0));
            along.GradientStops.Add(new GradientStop(Color.FromArgb(90, 2, 6, 22), 0.25));
            along.GradientStops.Add(new GradientStop(Color.FromArgb(0, 2, 6, 22), 0.5));

            var sheen = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.45));
            sheen.GradientStops.Add(new GradientStop(Color.FromArgb(45, 255, 255, 255), 0.7));
            sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.95));

            var dv = new DrawingVisual
            {
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 60, ShadowDepth = 14, Direction = 290, Opacity = 0.7 }
            };
            using (var dc = dv.RenderOpen())
            {
                var tg = new TransformGroup();
                tg.Children.Add(new RotateTransform(angle));
                tg.Children.Add(new TranslateTransform(origin.X, origin.Y));
                dc.PushTransform(tg);
                dc.DrawGeometry(across, null, geo);
                dc.DrawGeometry(sheen, null, geo);
                dc.DrawGeometry(along, null, geo);
                dc.Pop();
            }
            root.Children.Add(dv);
        }

        var vign = new DrawingVisual();
        using (var dc = vign.RenderOpen())
        {
            var v = new RadialGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(120, 0, 0, 0))
            { RadiusX = 0.85, RadiusY = 0.85 };
            v.GradientStops[0].Offset = 0.55;
            dc.DrawRectangle(v, null, new Rect(0, 0, w, h));
        }
        root.Children.Add(vign);

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    // ---------- Light / dark / transparency ----------

    public static void SetDarkMode(bool dark)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
        {
            k.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            k.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
        }
        Broadcast("ImmersiveColorSet");
    }

    public static void SetTransparency(bool on)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            k.SetValue("EnableTransparency", on ? 1 : 0, RegistryValueKind.DWord);
        Broadcast("ImmersiveColorSet");
    }

    static void Broadcast(string area) =>
        Native.SendMessageTimeout(new IntPtr(0xFFFF), 0x1A, IntPtr.Zero, area, 0x2, 200, out _);

    // ---------- Autostart ----------

    public static bool Autostart
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue("MacSkin") != null;
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue("MacSkin", $"\"{Environment.ProcessPath}\"");
            else k.DeleteValue("MacSkin", false);
        }
    }

    // ---------- Third-party window theming ----------

    public static void WingetInstall(string id) =>
        Win.Run("cmd.exe", $"/k winget install -e --id {id} --accept-source-agreements --accept-package-agreements");
}
