using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacSkin;

/// <summary>
/// Loads and renders icons on a dedicated background STA thread so the UI thread
/// (Dock animation, Launchpad zoom) never waits on the shell or on bitmap rendering.
/// </summary>
internal static class IconWorker
{
    static readonly BlockingCollection<Action> Queue = new();
    static readonly BlockingCollection<Action> Idle = new();

    static IconWorker()
    {
        var t = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "MacSkin icons" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    static void Run()
    {
        while (true)
        {
            // urgent work first, idle prefetch only when nothing else is waiting
            if (!Queue.TryTake(out var a, 0) && !Idle.TryTake(out a, 0))
                BlockingCollection<Action>.TakeFromAny(new[] { Queue, Idle }, out a);
            try { a(); } catch (Exception ex) { App.Log(ex); }
        }
    }

    /// <summary>Renders on the worker, then hands the frozen result to the UI thread.</summary>
    public static void Request(Func<ImageSource> make, Action<ImageSource> done, bool idle = false)
    {
        var disp = Application.Current.Dispatcher;
        (idle ? Idle : Queue).Add(() =>
        {
            var img = make();
            if (img is Freezable f && f.CanFreeze && !f.IsFrozen) f.Freeze();
            disp.BeginInvoke(() => done(img), DispatcherPriority.Render);
        });
    }

    public static void Prefetch(Action a) => Idle.Add(a);
}

internal static class SpecialIcons
{
    static ImageSource gear;

    public static bool IsSettings(string pathOrId) =>
        pathOrId != null && (pathOrId.EndsWith("SystemSettings.exe", StringComparison.OrdinalIgnoreCase)
                             || pathOrId.Contains("immersivecontrolpanel", StringComparison.OrdinalIgnoreCase)
                             || pathOrId.Equals("ms-settings:", StringComparison.OrdinalIgnoreCase));

    /// <summary>Gray gear tile (full-bleed; IconStyler turns it into a squircle).</summary>
    public static ImageSource Gear()
    {
        if (gear != null) return gear;
        const double S = 512, C = S / 2;   // drawn at 2x, downsampled by RenderTargetBitmap scaling below
        var g = new DrawingGroup();
        Color Hex(string h) => (Color)ColorConverter.ConvertFromString(h);
        Brush Lin(string a, string b) { var br = new LinearGradientBrush(Hex(a), Hex(b), 90); br.Freeze(); return br; }

        // fine-toothed cog outline: trapezoid teeth with flat tops
        Geometry Cog(double rRoot, double rTip, int teeth)
        {
            var pts = new List<Point>();
            double p = 2 * Math.PI / teeth;
            for (int i = 0; i < teeth; i++)
            {
                double a = i * p;
                void Add(double r, double ang) => pts.Add(new Point(C + r * Math.Cos(ang), C + r * Math.Sin(ang)));
                Add(rRoot, a - 0.50 * p);
                Add(rRoot, a - 0.27 * p);
                Add(rTip, a - 0.15 * p);
                Add(rTip, a + 0.15 * p);
                Add(rRoot, a + 0.27 * p);
            }
            var fig = new PathFigure { StartPoint = pts[0], IsClosed = true, IsFilled = true };
            fig.Segments.Add(new PolyLineSegment(pts.Skip(1), true));
            var geo = new PathGeometry(new[] { fig });
            geo.Freeze();
            return geo;
        }
        Geometry Ring(Geometry outer, double rHole) =>
            new CombinedGeometry(GeometryCombineMode.Exclude, outer, new EllipseGeometry(new Point(C, C), rHole, rHole));

        // tile background
        g.Children.Add(new GeometryDrawing(Lin("#F4F4F6", "#B9B9BF"), null, new RectangleGeometry(new Rect(0, 0, S, S))));

        // outer cog (dark, with soft top highlight)
        var outer = Ring(Cog(S * 0.385, S * 0.425, 36), S * 0.300);
        g.Children.Add(new GeometryDrawing(Lin("#2E2E33", "#2E2E33"), null, Offset(outer, 0, 4))); // drop
        g.Children.Add(new GeometryDrawing(Lin("#76767C", "#3C3C42"), new Pen(Lin("#9A9AA0", "#2A2A2E"), 2), outer));

        // recessed well
        g.Children.Add(new GeometryDrawing(Lin("#8F8F95", "#D8D8DD"), null, new EllipseGeometry(new Point(C, C), S * 0.300, S * 0.300)));
        g.Children.Add(new GeometryDrawing(null, new Pen(Lin("#5E5E64", "#E8E8EC"), 3), new EllipseGeometry(new Point(C, C), S * 0.298, S * 0.298)));

        // spokes
        for (int i = 0; i < 3; i++)
        {
            var spoke = new RectangleGeometry(new Rect(C - S * 0.022, C - S * 0.30, S * 0.044, S * 0.60), S * 0.01, S * 0.01)
            { Transform = new RotateTransform(i * 60, C, C) };
            g.Children.Add(new GeometryDrawing(Lin("#6A6A70", "#45454B"), null, spoke));
        }

        // inner cog
        var inner = Ring(Cog(S * 0.150, S * 0.185, 14), S * 0.070);
        g.Children.Add(new GeometryDrawing(Lin("#6E6E74", "#36363B"), new Pen(Lin("#A2A2A8", "#2A2A2E"), 2), inner));
        g.Children.Add(new GeometryDrawing(Lin("#C9C9CE", "#9C9CA2"), null, new EllipseGeometry(new Point(C, C), S * 0.068, S * 0.068)));

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(0.5, 0.5));
            dc.DrawDrawing(g);
        }
        RenderOptions.SetEdgeMode(dv, EdgeMode.Unspecified);
        var rtb = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return gear = rtb;
    }

    static Geometry Offset(Geometry g, double dx, double dy)
    {
        var c = g.Clone();
        c.Transform = new TranslateTransform(dx, dy);
        c.Freeze();
        return c;
    }
}
