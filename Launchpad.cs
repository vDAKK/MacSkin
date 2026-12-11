using System.Collections;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace MacSkin;

internal sealed record LaunchApp(string Name, string Id);

/// <summary>
/// "Apps" (macOS 26, successor of Launchpad): a floating frosted-glass window centred on the screen,
/// every app in one alphabetical grid with smooth inertial vertical scrolling, grid/list toggle,
/// instant search. Opaque window (glass = the blurred wallpaper behind it) so every frame is GPU-composited.
/// </summary>
internal sealed class Launchpad : Window
{
    static Launchpad current;
    static List<LaunchApp> cache;
    static ImageSource blurredWallpaper;
    static string blurredFor;
    const int Cols = 7;

    readonly Grid root = new() { Background = Brushes.Black };
    readonly Image shot = new() { Stretch = Stretch.Fill };
    readonly Canvas backdropHost = new() { ClipToBounds = true, IsHitTestVisible = false, Opacity = 0 };
    readonly Image backdrop = new() { Stretch = Stretch.UniformToFill };
    readonly Rectangle dim = new() { Fill = new SolidColorBrush(Color.FromArgb(0x59, 0x14, 0x14, 0x16)), Opacity = 0, IsHitTestVisible = false };
    readonly Grid content = new() { Opacity = 0 };
    readonly ScaleTransform zoom = new(0.94, 0.94);
    readonly Canvas viewport = new() { ClipToBounds = true, Background = Brushes.Transparent };
    readonly StackPanel body = new();                 // grid or list, scrolled by translating it
    readonly TranslateTransform scrollY = new();
    readonly Border scrollThumb = new() { Width = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(0x70, 255, 255, 255)), Opacity = 0, IsHitTestVisible = false };
    readonly TextBox search = new();
    readonly TextBlock placeholder = new();
    readonly Border gridBtn = new(), listBtn = new();
    List<LaunchApp> shown = new();
    bool listView, closing, scrolling;
    double offset, target, lastT, thumbHold;
    readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

    static string IconMode => (App.Cfg.IconStyle ?? "auto") == "auto" ? "light" : App.Cfg.IconStyle; // macOS default: light tiles

    bool isOpen, built;
    string builtMode;
    double builtWidth;
    readonly Dictionary<LaunchApp, UIElement> gridTiles = new();
    StackPanel listPanel;

    public static void Toggle()
    {
        if (current is { isOpen: true }) { current.CloseAnimated(null); return; }
        current ??= new Launchpad();
        current.Open();
    }

    /// <summary>Builds the window and rasterizes the whole grid once, hidden, after all icons are ready.</summary>
    public static void Prewarm()
    {
        if (current != null) return;
        current = new Launchpad();
        current.Left = -32000; current.Top = -32000;
        current.ShowActivated = false;
        current.Show(); // stays shown off-screen: WPF keeps the rasterized grid, opening is just a move
    }

    /// <summary>Wallpaper changed: re-blur it in the background (Dock glass + Apps backdrop).</summary>
    public static void RefreshBackdrop()
    {
        var t = new Thread(() => { try { PrepareBackdrop(); } catch (Exception ex) { App.Log(ex); } }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    /// <summary>Every app, alphabetical (shared with Spotlight).</summary>
    public static List<LaunchApp> Apps => cache ??= LoadApps();

    /// <summary>Puts the app's styled icon into <paramref name="img"/> (now if ready, else when rendered).</summary>
    public static void SetIcon(LaunchApp app, Image img)
    {
        var mode = IconMode;
        var ready = mode == "original" ? null : IconStyler.TryGet("lp|" + app.Id, mode, 192);
        if (ready != null) img.Source = ready;
        else IconWorker.Request(() => StyledIcon(app, mode), i => img.Source = i);
    }

    public static void Run(LaunchApp app)
    {
        // apps found outside the Start menu (registered browsers) are an exe path, not an AppsFolder id
        if (System.IO.Path.IsPathRooted(app.Id) && File.Exists(app.Id)) Win.Run(app.Id);
        else Win.Run("explorer.exe", @"shell:AppsFolder\" + app.Id);
    }

    /// <summary>Display name of a packaged app ("Bloc-notes" instead of "Notepad.exe").</summary>
    public static string NameForAumid(string aumid) =>
        aumid == null || cache == null ? null : cache.FirstOrDefault(a => a.Id.Equals(aumid, StringComparison.OrdinalIgnoreCase))?.Name;

    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    /// <summary>"{KnownFolderGuid}\Google\Chrome\Application\chrome.exe" → real file path.</summary>
    static string ResolveId(string id)
    {
        try
        {
            if (File.Exists(id)) return id;
            if (id.Length > 39 && id[0] == '{' && id[37] == '}' && Guid.TryParse(id[..38], out var g)
                && SHGetKnownFolderPath(g, 0, IntPtr.Zero, out var p) == 0)
            {
                string root = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                string full = System.IO.Path.Combine(root, id[39..]);
                if (File.Exists(full)) return full;
            }
        }
        catch { }
        return null;
    }

    static byte[] genericSig;

    /// <summary>16×16 grayscale+alpha signature of an icon.</summary>
    static byte[] Signature(BitmapSource b)
    {
        var f = b.Format == PixelFormats.Pbgra32 ? b : new FormatConvertedBitmap(b, PixelFormats.Pbgra32, null, 0);
        int w = f.PixelWidth, h = f.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        f.CopyPixels(px, stride, 0);
        var sig = new byte[16 * 16 * 2];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                int i = (y * h / 16) * stride + (x * w / 16) * 4;
                sig[(y * 16 + x) * 2] = (byte)((px[i] + px[i + 1] + px[i + 2]) / 3);
                sig[(y * 16 + x) * 2 + 1] = px[i + 3];
            }
        return sig;
    }

    /// <summary>True when the shell returned its generic "unknown file" icon (apps without a real icon).</summary>
    static bool IsGenericIcon(BitmapSource b)
    {
        try
        {
            if (genericSig == null)
            {
                string probe = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "macskin_probe.zzunknownext");
                if (!File.Exists(probe)) File.WriteAllText(probe, "");
                if (IconLoader.GetUncached(probe, 128) is not BitmapSource g) return false;
                genericSig = Signature(g);
            }
            var s = Signature(b);
            int diff = 0;
            for (int i = 0; i < s.Length; i++) diff += Math.Abs(s[i] - genericSig[i]);
            return diff / (double)s.Length < 8;
        }
        catch { return false; }
    }

    static ImageSource StyledIcon(LaunchApp app, string mode)
    {
        ImageSource raw;
        if (SpecialIcons.IsSettings(app.Id)) raw = SpecialIcons.Gear();
        else
        {
            // the executable itself gives the real, high-resolution icon; then the Start-menu shortcut's
            // icon (its icon file, else its target: Cursor, Play Games titles…); the shell item last
            var file = app.Id.Contains("://") ? null : ResolveId(app.Id);
            raw = file != null ? IconLoader.GetUncached(file, 128) : null;
            if (raw == null && shortcuts.TryGetValue(app.Name, out var all) && all.FirstOrDefault(Alive) is Shortcut sc)
            {
                if (sc.Icon != null && File.Exists(sc.Icon)) raw = IconLoader.GetUncached(sc.Icon, 128);
                if (raw == null && sc.Target != null && File.Exists(sc.Target)) raw = IconLoader.GetUncached(sc.Target, 128);
            }
            if (raw == null && !app.Id.Contains("://")) raw = IconLoader.GetUncached(@"shell:AppsFolder\" + app.Id, 128);
            if (raw is BitmapSource bmp && IsGenericIcon(bmp)) raw = null; // blank "unknown file" page → letter tile instead
        }
        return IconStyler.Style("lp|" + app.Id, raw ?? Icons.Fallback(app.Name), mode, 192);
    }

    /// <summary>App list, every icon and the blurred wallpaper are prepared in the background.</summary>
    public static void Preload()
    {
        var t = new Thread(() =>
        {
            try
            {
                PrepareBackdrop();
                cache = LoadApps();
                var mode = IconMode;
                foreach (var a in cache) IconWorker.Prefetch(() => StyledIcon(a, mode));
                var disp = Application.Current.Dispatcher;
                IconWorker.Prefetch(() => disp.BeginInvoke(Prewarm, DispatcherPriority.ApplicationIdle)); // runs after every icon above
            }
            catch (Exception ex) { App.Log(ex); }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        WatchInstalls();
    }

    // ---------------- new / removed apps ----------------

    static readonly List<FileSystemWatcher> watchers = new();
    static DispatcherTimer reloadTimer;
    static bool reloading;

    /// <summary>
    /// The list was read once at start-up: apps installed or removed later never showed.
    /// Start-menu changes (installers add / remove shortcuts there) reload it shortly after;
    /// Store apps without a shortcut are caught by a quiet re-check every 10 minutes.
    /// </summary>
    static void WatchInstalls()
    {
        var disp = Application.Current.Dispatcher;
        reloadTimer = new DispatcherTimer(DispatcherPriority.Background, disp) { Interval = TimeSpan.FromSeconds(3) };
        // Windows lists a new shortcut in its apps a few seconds after it appears: read again a little later
        reloadTimer.Tick += (_, _) =>
        {
            reloadTimer.Stop();
            ReloadApps();
            if (reloadTimer.Interval.TotalSeconds < 10) { reloadTimer.Interval = TimeSpan.FromSeconds(15); reloadTimer.Start(); }
            else reloadTimer.Interval = TimeSpan.FromSeconds(3);
        };
        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms) })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                var w = new FileSystemWatcher(dir) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
                FileSystemEventHandler h = (_, _) => disp.BeginInvoke(() => { reloadTimer.Stop(); reloadTimer.Interval = TimeSpan.FromSeconds(3); reloadTimer.Start(); }); // debounce installers' bursts
                w.Created += h; w.Deleted += h; w.Renamed += (o, e) => h(o, e);
                w.EnableRaisingEvents = true;
                watchers.Add(w);
            }
            catch (Exception ex) { App.Log(ex); }
        }
        new DispatcherTimer(TimeSpan.FromMinutes(10), DispatcherPriority.Background, (_, _) => ReloadApps(), disp).Start();
    }

    /// <summary>Re-reads the app list in the background; the grid is rebuilt only if it changed.</summary>
    static void ReloadApps()
    {
        if (reloading) return;
        reloading = true;
        var disp = Application.Current.Dispatcher;
        var t = new Thread(() =>
        {
            try
            {
                var fresh = LoadApps();
                var mode = IconMode;
                foreach (var a in fresh) IconWorker.Prefetch(() => StyledIcon(a, mode));
                disp.BeginInvoke(() =>
                {
                    reloading = false;
                    if (cache != null && fresh.Select(a => a.Id).ToHashSet().SetEquals(cache.Select(a => a.Id))) return;
                    if (cache != null)
                    {
                        var added = fresh.Where(f => !cache.Any(c => c.Id == f.Id)).Select(f => f.Name);
                        var removed = cache.Where(c => !fresh.Any(f => f.Id == c.Id)).Select(c => c.Name);
                        App.Log($"[apps] list updated: +[{string.Join(", ", added)}] -[{string.Join(", ", removed)}]");
                    }
                    cache = fresh;
                    current?.AppsChanged();
                });
            }
            catch (Exception ex) { App.Log(ex); disp.BeginInvoke(() => reloading = false); }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    void AppsChanged()
    {
        if (!built) return;
        shown = cache;
        Rebuild();
        if (search.Text.Length > 0) Filter();
    }

    // ---------------- app list ----------------

    // Not applications: developer consoles, documentation, uninstallers, updaters, crash reporters…
    static readonly string[] JunkNames =
    {
        "uninstall", "désinstall", "desinstall", "readme", "lisez", "help", "aide ", "documentation", "release notes",
        "website", "site web", "license", "licence", "à propos", "a propos", "about ", "verifier", "debug", "sdk ",
        "manual", "manuel", "changelog", "what's new", "nouveautés",
        // Visual Studio / SDK consoles and tools
        " for vs", " pour vs", "developer powershell", "developer command prompt", "command prompt",
        "software development kit", "app cert kit", "samples for ", "tools for desktop", "tools for windows store",
        "module docs", "faqs", "install additional tools", "reload configuration", "start adb server",
        // maintenance helpers
        "error reporter", "rapport d’erreurs", "rapport d'erreurs", "report a problem", "updater",
        "reset preferences", "git cmd", "skinned",
    };

    // documents, links and bare consoles listed in the Start menu
    static readonly string[] JunkExtensions = { ".chm", ".txt", ".html", ".htm", ".url", ".pdf", ".md", ".bat", ".cmd" };
    static readonly string[] Consoles = { "python.exe", "node.exe", "nvm.exe", "java.exe", "javaw.exe" };

    static bool IsJunk(string name, string id)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id) || name.StartsWith("@")) return true;
        if (id.StartsWith("http", StringComparison.OrdinalIgnoreCase) || id.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) return true;
        if (JunkExtensions.Any(e => id.EndsWith(e, StringComparison.OrdinalIgnoreCase))) return true;
        if (Consoles.Any(c => id.EndsWith("\\" + c, StringComparison.OrdinalIgnoreCase))) return true;
        var low = name.ToLowerInvariant();
        return JunkNames.Any(j => low.Contains(j));
    }

    sealed record Shortcut(string Target, string Icon);
    static Dictionary<string, List<Shortcut>> shortcuts = new(StringComparer.OrdinalIgnoreCase);

    static bool Alive(Shortcut sc) => (sc.Target != null && File.Exists(sc.Target)) || (sc.Icon != null && File.Exists(sc.Icon));

    /// <summary>Start-menu shortcuts by name: their target and icon file.</summary>
    static void LoadShortcuts()
    {
        var map = new Dictionary<string, List<Shortcut>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            dynamic ws = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            foreach (var root in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            })
            {
                if (!Directory.Exists(root)) continue;
                foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                {
                    var name = System.IO.Path.GetFileNameWithoutExtension(lnk);
                    try
                    {
                        dynamic sc = ws.CreateShortcut(lnk);
                        string target = sc.TargetPath, icon = sc.IconLocation;
                        if (!string.IsNullOrEmpty(icon)) { int comma = icon.LastIndexOf(','); if (comma > 0) icon = icon[..comma]; icon = Environment.ExpandEnvironmentVariables(icon); }
                        if (!map.TryGetValue(name, out var same)) map[name] = same = new List<Shortcut>();
                        same.Add(new Shortcut(string.IsNullOrEmpty(target) ? null : target, string.IsNullOrEmpty(icon) ? null : icon));
                    }
                    catch { }
                }
            }
        }
        catch (Exception ex) { App.Log(ex); }
        shortcuts = map;
    }

    /// <summary>
    /// Leftover of an uninstalled app: a link whose scheme no app handles any more (googleplaygames://),
    /// or a shortcut whose program and icon are both gone (Android apps after removing WSA).
    /// </summary>
    static bool IsOrphan(string name, string id)
    {
        int sep = id.IndexOf("://", StringComparison.Ordinal);
        if (sep > 0)
        {
            using var k = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(id[..sep]);
            return k == null;
        }
        // several shortcuts can share a name (an old Android "Firefox" and the real one): orphan only if all are dead
        if (!shortcuts.TryGetValue(name, out var all) || all.Any(sc => sc.Target == null)) return false;
        return !all.Any(Alive);
    }

    static List<LaunchApp> LoadApps()
    {
        var list = new List<LaunchApp>();
        var type = Type.GetTypeFromProgID("Shell.Application");
        dynamic shell = Activator.CreateInstance(type);
        dynamic folder = shell.NameSpace("shell:AppsFolder");
        LoadShortcuts();
        foreach (dynamic item in (IEnumerable)folder.Items())
        {
            string name = item.Name, id = item.Path;
            if (IsJunk(name, id) || IsOrphan(name, id)) continue;
            list.Add(new LaunchApp(name, id));
        }
        AddRegisteredBrowsers(list);
        return list.GroupBy(a => a.Name).Select(g => g.First())
                   .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// Browsers registered with Windows but without a Start-menu shortcut (Brave when its shortcut
    /// was removed) are added from Clients\StartMenuInternet, unless already listed.
    /// </summary>
    static void AddRegisteredBrowsers(List<LaunchApp> list)
    {
        // "Google Chrome" = "Chrome", "Mozilla Firefox" = "Firefox"… (letters and digits only)
        static string Norm(string n)
        {
            n = string.Join(" ", n.ToLowerInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries)); // any space, incl. non-breaking
            foreach (var w in new[] { "microsoft ", "mozilla ", "google ", " browser", " navigateur" }) n = n.Replace(w, "");
            return new string(n.Where(char.IsLetterOrDigit).ToArray());
        }
        var names = list.Select(a => Norm(a.Name)).ToHashSet();
        var paths = list.Select(a => ResolveId(a.Id)).Where(p => p != null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
        {
            try
            {
                using var root = hive.OpenSubKey(@"SOFTWARE\Clients\StartMenuInternet");
                if (root == null) continue;
                foreach (var sub in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(sub);
                    string name = k?.GetValue(null) as string;
                    string cmd = k?.OpenSubKey(@"shell\open\command")?.GetValue(null) as string;
                    if (string.IsNullOrWhiteSpace(cmd)) continue;
                    string exe = cmd.StartsWith("\"") ? cmd[1..cmd.IndexOf('"', 1)] : cmd.Split(' ')[0];
                    if (!File.Exists(exe) || exe.Contains(@"\Internet Explorer\", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.IsNullOrWhiteSpace(name) || name.StartsWith("@")) name = WindowTracker.FriendlyName(exe);
                    name = name.Replace(" Browser", "").Trim();
                    if (paths.Contains(exe) || names.Contains(Norm(name))) continue;
                    list.Add(new LaunchApp(name, exe));
                    names.Add(Norm(name));
                    paths.Add(exe);
                }
            }
            catch (Exception ex) { App.Log(ex); }
        }
    }

    // ---------------- backdrop: blurred wallpaper (rendered small, blur hides the upscale) ----------------

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SystemParametersInfo(uint a, uint p, StringBuilder s, uint w);

    static string WallpaperPath()
    {
        var sb = new StringBuilder(520);
        SystemParametersInfo(0x73, (uint)sb.Capacity, sb, 0); // SPI_GETDESKWALLPAPER
        var p = sb.ToString();
        return File.Exists(p) ? p : null;
    }

    public static ImageSource BlurredWallpaper => blurredWallpaper;
    public static event Action BackdropReady;

    static void PrepareBackdrop()
    {
        var path = WallpaperPath();
        if (path == null) return;
        string stamp = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
        if (stamp == blurredFor && blurredWallpaper != null) return;
        blurredWallpaper = Blur(LoadSmall(path, 960));
        blurredFor = stamp;
        BackdropReady?.Invoke();
    }

    static BitmapSource LoadSmall(string path, int width)
    {
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.DecodePixelWidth = width;
        bi.UriSource = new Uri(path);
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    static ImageSource Blur(BitmapSource src)
    {
        if (src == null) return null;
        int w = src.PixelWidth, h = src.PixelHeight;
        var dv = new DrawingVisual { Effect = new BlurEffect { Radius = 26, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality } };
        using (var dc = dv.RenderOpen())
        {
            // overscan so the blur does not darken the edges
            dc.DrawImage(src, new Rect(-w * 0.08, -h * 0.08, w * 1.16, h * 1.16));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)), null, new Rect(0, 0, w, h)); // slight frosted lift
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    // ---------------- screen snapshot (the screen dissolves into Launchpad) ----------------

    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biX, biY, biClrUsed, biClrImportant; }
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    static WriteableBitmap snapBuffer;

    /// <summary>Screen copy straight into a reused WriteableBitmap (one BitBlt + one memcpy).</summary>
    static BitmapSource Snapshot(RECT r)
    {
        int w = r.Width, h = r.Height;
        var bi = new BITMAPINFO { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var screen = Native.GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var dib = CreateDIBSection(screen, ref bi, 0, out var bits, IntPtr.Zero, 0);
        var old = SelectObject(mem, dib);
        try
        {
            BitBlt(mem, 0, 0, w, h, screen, r.Left, r.Top, 0x00CC0020);
            if (snapBuffer == null || snapBuffer.PixelWidth != w || snapBuffer.PixelHeight != h)
                snapBuffer = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
            snapBuffer.WritePixels(new Int32Rect(0, 0, w, h), bits, w * h * 4, w * 4);
            return snapBuffer;
        }
        finally
        {
            SelectObject(mem, old);
            Native.DeleteObject(dib);
            DeleteDC(mem);
            Native.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // ---------------- window ----------------

    Launchpad()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Title = "Apps";
        Background = Brushes.Black;
        SetResourceReference(FontFamilyProperty, "UiFont");
        Foreground = Brushes.White;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        var card = CardRect(Screen.PrimaryDisplay);
        double s = Screen.Scale;
        Left = card.Left / s; Top = card.Top / s; Width = card.Width / s; Height = card.Height / s;

        backdropHost.Children.Add(backdrop);
        root.Children.Add(shot);
        root.Children.Add(backdropHost);
        root.Children.Add(dim);
        root.Children.Add(content);
        Content = root;

        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(64) });
        content.RowDefinitions.Add(new RowDefinition());
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        content.RenderTransform = zoom;

        BuildTopBar();

        body.RenderTransform = scrollY;
        body.CacheMode = new BitmapCache(Screen.Scale) { SnapsToDevicePixels = true }; // scrolling = GPU translate
        viewport.Children.Add(body);
        viewport.Children.Add(scrollThumb);
        Grid.SetRow(viewport, 1);
        content.Children.Add(viewport);

        SourceInitialized += (_, _) =>
        {
            var h = Win.Handle(this);
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() | Native.WS_EX_TOOLWINDOW;
            Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(ex));
            int round = 2; // DWMWCP_ROUND: anti-aliased corners + the system shadow, like a macOS window
            Native.DwmSetWindowAttribute(h, 33, ref round, 4);
        };
        Loaded += (_, _) => EnsureBuilt();
        Deactivated += (_, _) => { if (isOpen) CloseAnimated(null); };
        PreviewKeyDown += OnKey;
        PreviewMouseWheel += (_, e) => { ScrollBy(-e.Delta * 1.1); e.Handled = true; };
    }

    /// <summary>Floating window rectangle (device px): centred in the space between the menu bar and the Dock.</summary>
    /// <summary>Opens on the display under the pointer (macOS: the active display).</summary>
    static RECT CardRect(Screen.Display d)
    {
        var mon = d.Bounds;
        double s = d.Scale;
        int top = mon.Top + (int)Math.Round(28 * s), bottom = mon.Bottom - (int)Math.Round(((App.Cfg?.IconSize ?? 50) + 30) * s);
        int w = (int)Math.Round(Math.Min(mon.Width * 0.62, 1000 * s));
        int h = (int)Math.Round(Math.Min((bottom - top) * 0.86, 700 * s));
        int x = mon.Left + (mon.Width - w) / 2, y = top + (bottom - top - h) / 2;
        return new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
    }

    /// <summary>Lays the screen-sized blurred wallpaper under the window so it reads as glass.</summary>
    void PlaceBackdrop(RECT card, Screen.Display d)
    {
        var mon = d.Bounds;
        double s = d.Scale;
        backdrop.Width = mon.Width / s; backdrop.Height = mon.Height / s;
        Canvas.SetLeft(backdrop, (mon.Left - card.Left) / s);
        Canvas.SetTop(backdrop, (mon.Top - card.Top) / s);
    }

    // ---------------- top bar: search + grid/list ----------------

    void BuildTopBar()
    {
        var bar = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6) };
        var box = new Grid { Width = 380, Height = 34, HorizontalAlignment = HorizontalAlignment.Center };
        box.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(18),
            Background = new SolidColorBrush(Color.FromArgb(0x2E, 255, 255, 255)),
            BorderBrush = new LinearGradientBrush(Color.FromArgb(0x70, 255, 255, 255), Color.FromArgb(0x18, 255, 255, 255), 90),
            BorderThickness = new Thickness(1),
        });
        var glass = new TextBlock { Text = "", FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 13, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(15, 1, 0, 0), IsHitTestVisible = false };
        placeholder.Text = "Rechercher des apps";
        placeholder.FontSize = 14;
        placeholder.Opacity = 0.6;
        placeholder.HorizontalAlignment = HorizontalAlignment.Left;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.Margin = new Thickness(40, 0, 0, 1);
        placeholder.IsHitTestVisible = false;
        search.Background = Brushes.Transparent;
        search.BorderThickness = new Thickness(0);
        search.Foreground = Brushes.White;
        search.CaretBrush = Brushes.White;
        search.FontSize = 14;
        search.Padding = new Thickness(38, 0, 14, 0);
        search.VerticalContentAlignment = VerticalAlignment.Center;
        search.FocusVisualStyle = null;
        search.TextChanged += (_, _) => { placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden; Filter(); };
        box.Children.Add(glass);
        box.Children.Add(placeholder);
        box.Children.Add(search);
        bar.Children.Add(box);

        // grid / list segmented control
        var seg = new Border
        {
            CornerRadius = new CornerRadius(18), Padding = new Thickness(3), HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(380 + 2 * 14 + 80, 0, 0, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x2E, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), BorderThickness = new Thickness(1),
        };
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        Segment(gridBtn, "", false);
        Segment(listBtn, "", true);
        sp.Children.Add(gridBtn);
        sp.Children.Add(listBtn);
        seg.Child = sp;
        bar.Children.Add(seg);
        content.Children.Add(bar);
        MarkSegments();
    }

    void Segment(Border b, string glyph, bool list)
    {
        b.Width = 38; b.Height = 28; b.CornerRadius = new CornerRadius(14); b.Cursor = Cursors.Hand;
        b.Child = new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (listView == list) return; listView = list; MarkSegments(); offset = target = 0; Rebuild(); if (search.Text.Length > 0) Filter(); };
    }

    void MarkSegments()
    {
        gridBtn.Background = !listView ? new SolidColorBrush(Color.FromArgb(0x50, 255, 255, 255)) : Brushes.Transparent;
        listBtn.Background = listView ? new SolidColorBrush(Color.FromArgb(0x50, 255, 255, 255)) : Brushes.Transparent;
    }

    // ---------------- animation ----------------

    void Animate(bool open, Action done)
    {
        var dur = TimeSpan.FromMilliseconds(open ? 320 : 220);
        IEasingFunction ease = open ? new CubicEase { EasingMode = EasingMode.EaseOut } : new QuadraticEase { EasingMode = EasingMode.EaseIn };
        double from = open ? 0 : 1, to = open ? 1 : 0;
        var fade = new DoubleAnimation(from, to, dur) { EasingFunction = ease };
        if (done != null) fade.Completed += (_, _) => done();
        backdropHost.BeginAnimation(OpacityProperty, fade);
        dim.BeginAnimation(OpacityProperty, new DoubleAnimation(from, to, dur) { EasingFunction = ease });
        content.BeginAnimation(OpacityProperty, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(open ? 260 : 170)) { EasingFunction = ease });
        double zFrom = open ? 0.96 : 1, zTo = open ? 1 : 0.97;
        var z = new DoubleAnimation(zFrom, zTo, TimeSpan.FromMilliseconds(open ? 460 : 220))
        { EasingFunction = open ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.18 } : ease };
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, z);
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, z);
    }

    void CloseAnimated(Action after)
    {
        if (closing || !isOpen) return;
        closing = true;
        StopScroll();
        Animate(open: false, () =>
        {
            // park off-screen instead of hiding, so the rasterized grid survives for the next opening
            Native.SetWindowPos(Win.Handle(this), IntPtr.Zero, -32000, -32000, 0, 0, 0x1 | 0x4 | 0x10);
            isOpen = false;
            closing = false;
            after?.Invoke();
        });
    }

    // ---------------- smooth inertial scrolling ----------------

    double MaxOffset => Math.Max(0, body.ActualHeight - viewport.ActualHeight + 30);

    void ScrollBy(double dy)
    {
        target = Math.Clamp(target + dy, 0, MaxOffset);
        thumbHold = 0.9;
        if (!scrolling)
        {
            scrolling = true;
            lastT = clock.Elapsed.TotalSeconds;
            FrameRate.Acquire();
            CompositionTarget.Rendering += OnFrame;
        }
    }

    void StopScroll()
    {
        if (!scrolling) return;
        scrolling = false;
        CompositionTarget.Rendering -= OnFrame;
        FrameRate.Release();
    }

    void OnFrame(object s, EventArgs e)
    {
        double t = clock.Elapsed.TotalSeconds, dt = Math.Clamp(t - lastT, 0, 0.05);
        lastT = t;
        offset += (target - offset) * (1 - Math.Exp(-dt * 13));
        if (Math.Abs(target - offset) < 0.3) offset = target;
        scrollY.Y = -Math.Round(offset * Screen.Scale) / Screen.Scale;
        UpdateThumb();
        thumbHold -= dt;
        double want = thumbHold > 0 ? 1 : 0;
        scrollThumb.Opacity += (want - scrollThumb.Opacity) * (1 - Math.Exp(-dt * 10));
        if (offset == target && thumbHold <= 0 && scrollThumb.Opacity < 0.02) { scrollThumb.Opacity = 0; StopScroll(); }
    }

    void UpdateThumb()
    {
        double vh = viewport.ActualHeight, bh = Math.Max(body.ActualHeight, 1);
        if (bh <= vh) { scrollThumb.Height = 0; return; }
        double h = Math.Max(40, vh * vh / bh);
        scrollThumb.Height = h;
        Canvas.SetLeft(scrollThumb, viewport.ActualWidth - 14);
        Canvas.SetTop(scrollThumb, (vh - h) * (offset / Math.Max(1, MaxOffset)));
    }

    // ---------------- input ----------------

    void OnKey(object s, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                if (search.Text.Length > 0) search.Text = ""; else CloseAnimated(null);
                e.Handled = true; break;
            case Key.Down: ScrollBy(140); e.Handled = true; break;
            case Key.Up: ScrollBy(-140); e.Handled = true; break;
            case Key.PageDown: ScrollBy(viewport.ActualHeight * 0.85); e.Handled = true; break;
            case Key.PageUp: ScrollBy(-viewport.ActualHeight * 0.85); e.Handled = true; break;
            case Key.Enter:
                if (shown.Count > 0) Launch(shown[0]);
                e.Handled = true; break;
        }
    }

    /// <summary>Hides non-matching tiles (no rebuild: the grid stays cached, filtering is instant).</summary>
    void Filter()
    {
        var q = search.Text.Trim();
        shown = q.Length == 0 ? cache : cache.Where(a => a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var set = shown.ToHashSet();
        foreach (var (app, tile) in gridTiles) tile.Visibility = set.Contains(app) ? Visibility.Visible : Visibility.Collapsed;
        if (listPanel != null)
            foreach (FrameworkElement el in listPanel.Children)
                el.Visibility = el.Tag is LaunchApp a ? (set.Contains(a) ? Visibility.Visible : Visibility.Collapsed)
                                                     : (q.Length == 0 ? Visibility.Visible : Visibility.Collapsed); // letter headers
        offset = target = 0;
        scrollY.Y = 0;
        UpdateThumb();
    }

    void EnsureBuilt()
    {
        if (cache == null) cache = LoadApps();
        if (built && builtMode == IconMode) return;
        shown = cache;
        Rebuild();
        built = true;
        builtMode = IconMode;
        builtWidth = viewport.ActualWidth;
    }

    void Open()
    {
        var display = Screen.AtCursor;
        var card = CardRect(display);
        // the window opens showing exactly what was under it, then the glass fades in over that copy
        try { shot.Source = Snapshot(card); } catch (Exception ex) { App.Log(ex); }
        if (blurredWallpaper == null) try { PrepareBackdrop(); } catch (Exception ex) { App.Log(ex); }
        backdrop.Source = blurredWallpaper;
        PlaceBackdrop(card, display);
        if (IsLoaded) EnsureBuilt();
        if (search.Text.Length > 0) search.Text = "";
        offset = target = 0; scrollY.Y = 0;
        content.Opacity = 0; backdropHost.Opacity = 0; dim.Opacity = 0;
        isOpen = true;
        closing = false;
        if (!IsVisible) { Left = -32000; Top = -32000; ShowActivated = false; Show(); }
        var h = Win.Handle(this);
        Native.SetWindowPos(h, new IntPtr(-1), card.Left, card.Top, card.Width, card.Height, 0x10 | 0x40); // topmost, on screen
        zoom.CenterX = card.Width / display.Scale / 2; zoom.CenterY = card.Height / display.Scale / 2;
        // another display size: the grid is laid out again for the new width
        Dispatcher.BeginInvoke(() => { if (Math.Abs(viewport.ActualWidth - builtWidth) > 1) { builtWidth = viewport.ActualWidth; Rebuild(); if (search.Text.Length > 0) Filter(); } }, DispatcherPriority.Loaded);
        // start the animation on the first frame actually presented, so it never begins "late" with a jump
        EventHandler first = null;
        first = (_, _) =>
        {
            CompositionTarget.Rendering -= first;
            Animate(open: true, null);
        };
        CompositionTarget.Rendering += first;
        Activate();
        search.Focus();
        Dispatcher.BeginInvoke(() => App.DockCtl?.BringToFront(), DispatcherPriority.ApplicationIdle);
    }

    // ---------------- content ----------------

    void Rebuild()
    {
        body.Children.Clear();
        double w = viewport.ActualWidth;
        if (w <= 0) return;
        double side = 22;
        body.Width = w;
        var mode = IconMode;
        if (!listView)
        {
            double cellW = (w - 2 * side) / Cols;
            double icon = Math.Round(Math.Min(72, cellW * 0.56));
            var g = new UniformGrid { Columns = Cols, Margin = new Thickness(side, 10, side, 24) };
            gridTiles.Clear();
            foreach (var app in cache) { var t = Tile(app, icon, cellW, mode); gridTiles[app] = t; g.Children.Add(t); }
            body.Children.Add(g);
        }
        else
        {
            var col = new StackPanel { Width = Math.Min(620, w - 2 * side), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 40) };
            listPanel = col;
            char letter = '\0';
            foreach (var app in cache)
            {
                char c = char.ToUpperInvariant(app.Name.FirstOrDefault(char.IsLetterOrDigit));
                if (!char.IsLetter(c)) c = '#';
                if (c != letter)
                {
                    letter = c;
                    col.Children.Add(new TextBlock { Text = c.ToString(), FontSize = 13, FontWeight = FontWeights.SemiBold, Opacity = 0.6, Margin = new Thickness(12, 14, 0, 4) });
                }
                col.Children.Add(Row(app, mode));
            }
            body.Children.Add(col);
        }
        body.UpdateLayout();
        UpdateThumb();
    }

    ImageSource IconFor(LaunchApp app, string mode, Image target)
    {
        var ready = mode == "original" ? null : IconStyler.TryGet("lp|" + app.Id, mode, 192);
        if (ready == null) IconWorker.Request(() => StyledIcon(app, mode), i => target.Source = i);
        return ready;
    }

    UIElement Tile(LaunchApp app, double icon, double cellW, string mode)
    {
        var img = new Image { Width = icon, Height = icon, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        img.Source = IconFor(app, mode, img);
        var label = new TextBlock
        {
            Text = app.Name, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = cellW * 0.9, Margin = new Thickness(0, 6, 0, 0),
            Effect = new DropShadowEffect { BlurRadius = 5, ShadowDepth = 1, Direction = 270, Opacity = 0.5 },
        };
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 16), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        sp.Children.Add(img);
        sp.Children.Add(label);
        Press(sp, img, app);
        return sp;
    }

    UIElement Row(LaunchApp app, string mode)
    {
        var img = new Image { Width = 30, Height = 30, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 12, 0) };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        img.Source = IconFor(app, mode, img);
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(img);
        sp.Children.Add(new TextBlock { Text = app.Name, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
        var b = new Border { Child = sp, Padding = new Thickness(10, 5, 10, 5), CornerRadius = new CornerRadius(9), Background = Brushes.Transparent, Cursor = Cursors.Hand, Tag = app };
        b.MouseEnter += (_, _) => b.Background = new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255));
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        Press(b, img, app);
        return b;
    }

    void Press(FrameworkElement el, Image img, LaunchApp app)
    {
        el.MouseLeftButtonDown += (_, e) => { img.Opacity = 0.55; e.Handled = true; };
        el.MouseLeave += (_, _) => img.Opacity = 1;
        el.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (img.Opacity < 1) { img.Opacity = 1; Launch(app); } };
    }

    void Launch(LaunchApp app)
    {
        CloseAnimated(null);
        Run(app);
    }
}
