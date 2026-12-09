using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace MacSkin;

/// <summary>
/// Puts Windows icons into a macOS "squircle" tile (continuous-corner superellipse),
/// with plate, inner highlight and soft drop shadow, like macOS 26 does for legacy icons.
/// Icons that are already full-bleed squares are clipped into the squircle directly.
/// </summary>
internal static class IconStyler
{
    const int S = 256;
    // macOS icon grid: 824/1024 body, centered.
    const double Body = S * 824.0 / 1024.0, Inset = (S - Body) / 2;
    static readonly Dictionary<string, ImageSource> Cache = new();
    static Geometry squircle;

    public static Geometry Squircle(Rect r)
    {
        const int n = 160;
        const double e = 5.0; // superellipse exponent close to Apple's continuous corners
        var pts = new Point[n];
        double a = r.Width / 2, b = r.Height / 2, cx = r.X + a, cy = r.Y + b;
        for (int i = 0; i < n; i++)
        {
            double t = i * 2 * Math.PI / n;
            double c = Math.Cos(t), s = Math.Sin(t);
            pts[i] = new Point(cx + a * Math.Sign(c) * Math.Pow(Math.Abs(c), 2 / e),
                               cy + b * Math.Sign(s) * Math.Pow(Math.Abs(s), 2 / e));
        }
        var fig = new PathFigure { StartPoint = pts[0], IsClosed = true, IsFilled = true };
        fig.Segments.Add(new PolyLineSegment(pts.Skip(1), true));
        var g = new PathGeometry(new[] { fig });
        g.Freeze();
        return g;
    }

    // Built per thread: WPF geometry is thread-affine until frozen; Squircle() freezes it.
    static Geometry Body256 => squircle ??= Squircle(new Rect(Inset, Inset, Body, Body));

    /// <param name="mode">"auto", "light", "dark" or "original".</param>
    public static ImageSource Style(string key, ImageSource src, string mode, int px = S)
    {
        if (src == null || mode == "original") return src;
        bool dark = mode == "dark" || (mode == "auto" && Theme.Dark);
        string ck = key + "|" + (dark ? "d" : "l") + "|" + px;
        lock (Cache) if (Cache.TryGetValue(ck, out var hit)) return hit;

        var bmp = src as BitmapSource;
        Int32Rect bounds = Int32Rect.Empty;
        bool fullBleed = bmp != null && IsFullBleed(bmp, out bounds);

        var root = new ContainerVisual();

        var plate = new DrawingVisual
        {
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 4, Direction = 270, Opacity = dark ? 0.55 : 0.32, Color = Colors.Black }
        };
        using (var dc = plate.RenderOpen())
        {
            if (fullBleed)
            {
                dc.PushClip(Body256);
                var cropped = new CroppedBitmap(bmp, bounds);
                // overscan a little so anti-aliased icon edges do not show inside the squircle
                double o = Body * 0.03;
                dc.DrawImage(cropped, new Rect(Inset - o, Inset - o, Body + 2 * o, Body + 2 * o));
                dc.Pop();
            }
            else
            {
                Brush fill = dark
                    ? new LinearGradientBrush(Color.FromRgb(0x4A, 0x4A, 0x4E), Color.FromRgb(0x24, 0x24, 0x27), 90)
                    : new LinearGradientBrush(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xE3, 0xE3, 0xE8), 90);
                dc.DrawGeometry(fill, null, Body256);
                double g = Body * 0.72, off = (S - g) / 2;
                dc.DrawImage(src, new Rect(off, off, g, g));
            }
            // glass rim: bright top edge fading out
            var rim = new LinearGradientBrush(Color.FromArgb(dark ? (byte)110 : (byte)200, 255, 255, 255), Color.FromArgb(25, 255, 255, 255), 90);
            dc.DrawGeometry(null, new Pen(rim, 2.2), Body256);
            var edge = new Pen(new SolidColorBrush(Color.FromArgb(dark ? (byte)70 : (byte)28, 0, 0, 0)), 1);
            dc.DrawGeometry(null, edge, Squircle(new Rect(Inset - 0.8, Inset - 0.8, Body + 1.6, Body + 1.6)));
        }
        root.Children.Add(plate);

        if (px != S) root.Transform = new ScaleTransform(px / (double)S, px / (double)S);
        var rtb = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);
        rtb.Freeze();
        lock (Cache) Cache[ck] = rtb;
        return rtb;
    }

    public static void ClearCache() { lock (Cache) Cache.Clear(); }

    /// <summary>Already-styled icon, if it was rendered before (no work done).</summary>
    public static ImageSource TryGet(string key, string mode, int px = S)
    {
        bool dark = mode == "dark" || (mode == "auto" && Theme.Dark);
        lock (Cache) return Cache.TryGetValue(key + "|" + (dark ? "d" : "l") + "|" + px, out var hit) ? hit : null;
    }

    /// <summary>Opaque, roughly square content filling its bounding box (tile-style icon).</summary>
    static bool IsFullBleed(BitmapSource src, out Int32Rect bounds)
    {
        bounds = Int32Rect.Empty;
        var b = src.Format == PixelFormats.Pbgra32 || src.Format == PixelFormats.Bgra32 ? src : new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
        int w = b.PixelWidth, h = b.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        b.CopyPixels(px, stride, 0);
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (px[y * stride + x * 4 + 3] > 40)
                {
                    if (x < minX) minX = x; if (x > maxX) maxX = x;
                    if (y < minY) minY = y; if (y > maxY) maxY = y;
                }
        if (maxX < 0) return false;
        int bw = maxX - minX + 1, bh = maxY - minY + 1;
        double aspect = bw / (double)bh;
        if (aspect < 0.88 || aspect > 1.12 || bw < w * 0.5) return false;
        int opaque = 0, total = 0;
        for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                total++;
                if (px[y * stride + x * 4 + 3] > 220) opaque++;
            }
        if (opaque / (double)total < 0.86) return false;
        bounds = new Int32Rect(minX, minY, bw, bh);
        return true;
    }
}
