using System.IO;
using System.Text.Json;

namespace MacSkin;

public sealed class PinnedApp
{
    public string Path { get; set; }   // exe/file used to match running windows and load the icon
    public string Name { get; set; }
    public string Launch { get; set; } // optional: what to run instead of Path (lnk, URI, shell:AppsFolder\...)
    public string Aumid { get; set; }  // packaged (Store) apps
}

public sealed class Config
{
    public List<PinnedApp> Pinned { get; set; } = new();
    public double IconSize { get; set; } = 50;
    public double MaxIconSize { get; set; } = 84;
    public bool Magnify { get; set; } = true;
    public bool AutoHideDock { get; set; }
    public bool ReserveDockSpace { get; set; } = true;
    public bool DockBlur { get; set; } = true;
    public bool HideTaskbar { get; set; } = true;
    public string IconStyle { get; set; } = "auto";       // auto | light | dark | original
    public bool TransparentMenuBar { get; set; } = true;  // macOS 26 style
    public bool StyleWindows { get; set; } = true;        // macOS-like window borders / title bars
    public bool ScaleMinimize { get; set; } = true;       // minimize into the Dock (macOS scale effect)
    public bool DesktopMenu { get; set; } = true;         // macOS-style desktop right-click menu
    public bool MenuBarEnabled { get; set; } = true;
    public bool DockEnabled { get; set; } = true;
    public bool TrayEnabled { get; set; } = true;         // notification icons in the menu bar
    public bool AppMenus { get; set; } = true;            // the active app's own menus in the menu bar
    public Dictionary<string, List<string>> MenuTitles { get; set; } = new(); // exe → menu titles, for apps that hide their menu bar
    public bool AutoUpdate { get; set; } = true;
    public bool SpotlightHotkey { get; set; } = true;     // Alt+Espace opens Spotlight
    public bool TrayGlassMenus { get; set; } = true;      // tray icons' menus shown as glass menus          // install new GitHub releases automatically
    public bool FirstRunDone { get; set; }
    public string PrevWallpaper { get; set; }
    public int? PrevTaskbarState { get; set; }
    public int? PrevMinAnimate { get; set; }

    public static string Dir => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MacSkin");
    static string FilePath => System.IO.Path.Combine(Dir, "config.json");
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static Config Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? Defaults();
        }
        catch (Exception ex) { App.Log(ex); }
        return Defaults();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Opts));
        }
        catch (Exception ex) { App.Log(ex); }
    }

    static Config Defaults()
    {
        var c = new Config();
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        void Add(string path, string name, string launch = null)
        {
            if (path.StartsWith("::") || File.Exists(path)) c.Pinned.Add(new PinnedApp { Path = path, Name = name, Launch = launch });
        }

        Add(System.IO.Path.Combine(win, "explorer.exe"), "Explorateur", "explorer.exe");
        Add("::launchpad", "Apps");
        Add(System.IO.Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"), "Microsoft Edge");
        Add(System.IO.Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"), "Google Chrome");
        Add(System.IO.Path.Combine(pf, @"Mozilla Firefox\firefox.exe"), "Firefox");
        Add(System.IO.Path.Combine(local, @"Programs\Microsoft VS Code\Code.exe"), "Visual Studio Code");
        Add(System.IO.Path.Combine(win, @"ImmersiveControlPanel\SystemSettings.exe"), "Paramètres", "ms-settings:");
        return c;
    }
}
