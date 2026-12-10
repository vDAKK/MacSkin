using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace MacSkin;

internal static class Theme
{
    public static bool Dark { get; private set; } = true;
    public static event Action Changed;

    // Acrylic tints (0xAABBGGRR)
    public static uint BarTint => Dark ? 0x40141414u : 0x66F2F2F2u;
    public static uint DockTint => Dark ? 0x30202020u : 0x50F4F4F4u;
    public static uint MenuTint => Dark ? 0x70262626u : 0x90F2F2F2u;
    public static uint PanelTint => Dark ? 0x60202020u : 0x88F0F0F0u;

    public static void Init()
    {
        Application.Current.Resources["UiFont"] = PickFont();
        Dark = ReadDark();
        Apply();
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category != UserPreferenceCategory.General) return;
            Application.Current.Dispatcher.BeginInvoke(() =>
            {
                bool d = ReadDark();
                if (d == Dark) return;
                Dark = d;
                Apply();
            });
        };
    }

    static readonly string[] Preferred = { "SF Pro Text", "SF Pro", "SF Pro Display" };

    /// <summary>Name of the font in use (shown in the settings).</summary>
    public static string FontName => Application.Current.Resources["UiFont"] is FontFamily f
        ? f.Source.Split(',')[0].Split('#').Last().Trim() : "Inter";

    /// <summary>
    /// SF Pro if the user has it — installed in Windows, or font files they put in %APPDATA%\MacSkin\Fonts
    /// (MacSkin never ships Apple's fonts) — otherwise the bundled Inter.
    /// </summary>
    static FontFamily PickFont()
    {
        var names = Fonts.SystemFontFamilies.Select(f => f.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var sf in Preferred)
            if (names.Contains(sf)) return new FontFamily(sf + ", Segoe UI");

        try
        {
            var dir = System.IO.Path.Combine(Config.Dir, "Fonts");
            if (System.IO.Directory.Exists(dir))
            {
                var uri = new Uri(dir.TrimEnd('\\') + "\\");
                var own = Fonts.GetFontFamilies(uri).Select(f => f.FamilyNames.Values.FirstOrDefault() ?? f.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var sf in Preferred)
                    if (own.Contains(sf)) return new FontFamily(uri, "./#" + sf + ", Segoe UI");
            }
        }
        catch (Exception ex) { App.Log(ex); }

        return new FontFamily(new Uri("pack://application:,,,/"), "./Fonts/#Inter, Segoe UI");
    }

    static bool ReadDark()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return k?.GetValue("AppsUseLightTheme") is not int v || v == 0;
    }

    static SolidColorBrush B(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    static LinearGradientBrush G(string top, string bottom)
    {
        var g = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(top), (Color)ColorConverter.ConvertFromString(bottom), 90);
        g.Freeze();
        return g;
    }

    static void Apply()
    {
        var r = Application.Current.Resources;
        void S(string key, string dark, string light) => r[key] = B(Dark ? dark : light);

        S("BarTint", "#22000000", "#33FFFFFF");
        S("BarFg", "#FFFFFFFF", "#FF111111");
        S("BarFgDim", "#B3FFFFFF", "#99111111");
        S("BarHover", "#2EFFFFFF", "#1F000000");
        S("BarPressed", "#40FFFFFF", "#2E000000");
        S("MenuBg", "#80262628", "#A6F6F6F6");
        S("MenuBorder", "#33FFFFFF", "#1F000000");
        S("MenuFg", "#FFF2F2F2", "#FF161616");
        S("MenuSep", "#1FFFFFFF", "#17000000");
        S("Accent", "#FF0A84FF", "#FF007AFF");
        S("WinBg", "#FF1F1F21", "#FFEDEDED");
        S("WinBorder", "#38FFFFFF", "#26000000");
        S("CardBg", "#0FFFFFFF", "#B3FFFFFF");
        S("CardBorder", "#14FFFFFF", "#14000000");
        S("Fg", "#FFF2F2F2", "#FF161616");
        S("SubFg", "#99FFFFFF", "#8C000000");
        S("SwitchOff", "#33FFFFFF", "#26000000");
        S("ButtonBg", "#24FFFFFF", "#FFFFFFFF");
        S("ButtonHover", "#38FFFFFF", "#FFF0F0F0");
        // tint over the blurred wallpaper: neutral smoked glass, readable on any wallpaper (incl. animated ones)
        r["DockPill"] = Dark ? G("#A62C2C30", "#B3202024") : G("#A6FFFFFF", "#8CF4F4F7");
        S("DockPillSolid", "#E6262628", "#EBF2F2F2");
        r["DockPillBorder"] = Dark ? G("#66FFFFFF", "#1AFFFFFF") : G("#E6FFFFFF", "#66FFFFFF");
        S("DockSep", "#66FFFFFF", "#40000000");
        S("LabelBg", "#E62C2C2E", "#F2F2F2F2");
        S("LabelFg", "#FFF2F2F2", "#FF1A1A1A");
        S("LabelBorder", "#33FFFFFF", "#22000000");
        S("Dot", "#D9FFFFFF", "#CC000000");
        // Control Center / dropdown panels
        S("PanelBg", "#59202022", "#8CF2F2F4");
        S("PanelBorder", "#40FFFFFF", "#33FFFFFF");
        S("TileBg", "#1FFFFFFF", "#99FFFFFF");
        S("TileBorder", "#14FFFFFF", "#0F000000");
        S("TileIconOff", "#33FFFFFF", "#1F000000");
        S("TileIconOffFg", "#FFFFFFFF", "#FF222222");
        Changed?.Invoke();
    }
}
