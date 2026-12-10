using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MacSkin;

/// <summary>macOS "System Settings"-style preferences: sidebar of sections, every feature switchable live.</summary>
public partial class SettingsWindow : Window
{
    readonly Config cfg = App.Cfg;
    readonly List<(string Title, string Glyph, string Color, Action Build)> sections;
    Border selected;

    public SettingsWindow()
    {
        InitializeComponent();
        sections = new()
        {
            ("Général", "", "#8E8E93", General),
            ("Barre des menus", "", "#0A84FF", MenuBar),
            ("Dock", "", "#5E5CE6", DockPage),
            ("Fenêtres", "", "#30B0C7", WindowsPage),
            ("Bureau", "", "#34C759", DesktopPage),
            ("Apparence", "", "#1C1C1E", AppearancePage),
            ("À propos", "", "#8E8E93", About),
        };
        foreach (var s in sections) Sidebar.Children.Add(SideItem(s.Title, s.Glyph, s.Color));
        Show(0);
    }

    // ---------------- chrome ----------------

    // The traffic lights sit in the draggable title area: DragMove would swallow their click, so skip it there.
    void Title_Down(object s, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is System.Windows.Shapes.Ellipse) return;
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
    void Close_Click(object s, MouseButtonEventArgs e) { e.Handled = true; Close(); }
    void Min_Click(object s, MouseButtonEventArgs e) { e.Handled = true; WindowState = WindowState.Minimized; }

    Border SideItem(string title, string glyph, string color)
    {
        var badge = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
            Child = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(badge);
        sp.Children.Add(new TextBlock { Text = title, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var b = new Border { Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 1, 0, 1), Child = sp, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        b.MouseLeftButtonUp += (_, _) => Show(Sidebar.Children.IndexOf(b));
        b.MouseEnter += (_, _) => { if (b != selected) b.SetResourceReference(Border.BackgroundProperty, "BarHover"); };
        b.MouseLeave += (_, _) => { if (b != selected) b.Background = Brushes.Transparent; };
        return b;
    }

    void Show(int i)
    {
        if (selected != null) { selected.Background = Brushes.Transparent; ((TextBlock)((StackPanel)selected.Child).Children[1]).ClearValue(TextBlock.ForegroundProperty); }
        selected = (Border)Sidebar.Children[i];
        selected.SetResourceReference(Border.BackgroundProperty, "Accent");
        ((TextBlock)((StackPanel)selected.Child).Children[1]).Foreground = Brushes.White;
        PageTitle.Text = sections[i].Title;
        Page.Children.Clear();
        sections[i].Build();
        Page.Opacity = 0;
        Page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
    }

    // ---------------- building blocks ----------------

    StackPanel card;

    void Card(string title = null)
    {
        if (title != null) Page.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 14, 0, 7), Foreground = (Brush)FindResource("SubFg") });
        card = new StackPanel();
        Page.Children.Add(new Border { Style = (Style)FindResource("Card"), Child = card, Margin = new Thickness(0, title == null ? 8 : 0, 0, 6) });
    }

    void Sep() { if (card.Children.Count > 0) card.Children.Add(new Border { Style = (Style)FindResource("RowSep") }); }

    static UIElement Label(string title, string hint)
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (hint != null)
        {
            var t = new TextBlock { Text = hint, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 12, 0) };
            t.SetResourceReference(TextBlock.ForegroundProperty, "SubFg");
            sp.Children.Add(t);
        }
        return sp;
    }

    void Switch(string title, bool value, Action<bool> set, string hint = null)
    {
        Sep();
        var d = new DockPanel { Margin = new Thickness(0, 8, 0, 8) };
        var cb = new CheckBox { IsChecked = value, Style = (Style)FindResource("MacSwitch") };
        cb.Click += (_, _) => { try { set(cb.IsChecked == true); } catch (Exception ex) { App.Log(ex); } };
        DockPanel.SetDock(cb, System.Windows.Controls.Dock.Right);
        d.Children.Add(cb);
        d.Children.Add(Label(title, hint));
        card.Children.Add(d);
    }

    void SliderRow(string title, double min, double max, double value, Action<double> set)
    {
        Sep();
        var d = new DockPanel { Margin = new Thickness(0, 8, 0, 8) };
        var sl = new Slider { Minimum = min, Maximum = max, Value = value, Style = (Style)FindResource("MacSlider") };
        sl.ValueChanged += (_, e) => set(Math.Round(e.NewValue));
        DockPanel.SetDock(sl, System.Windows.Controls.Dock.Right);
        d.Children.Add(sl);
        d.Children.Add(Label(title, null));
        card.Children.Add(d);
    }

    void Buttons(params (string Text, Action Click, bool Accent)[] items)
    {
        Sep();
        var wp = new WrapPanel { Margin = new Thickness(0, 10, 0, 2) };
        foreach (var (text, click, accent) in items)
        {
            var b = new Button { Content = text, Style = (Style)FindResource(accent ? "AccentButton" : "MacButton") };
            b.Click += (_, _) => { try { click(); } catch (Exception ex) { App.Log(ex); } };
            wp.Children.Add(b);
        }
        card.Children.Add(wp);
    }

    void Segments(string title, string current, (string Label, string Value)[] options, Action<string> set)
    {
        Sep();
        var sp = new StackPanel { Margin = new Thickness(0, 8, 0, 4) };
        sp.Children.Add(Label(title, null));
        var wp = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        void Mark() { foreach (Button b in wp.Children) b.Style = (Style)FindResource((string)b.Tag == current ? "AccentButton" : "MacButton"); }
        foreach (var (label, value) in options)
        {
            var b = new Button { Content = label, Tag = value };
            b.Click += (_, _) => { current = value; Mark(); set(value); };
            wp.Children.Add(b);
        }
        Mark();
        sp.Children.Add(wp);
        card.Children.Add(sp);
    }

    void Note(string text)
    {
        Sep();
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8), LineHeight = 19 };
        t.SetResourceReference(TextBlock.ForegroundProperty, "SubFg");
        card.Children.Add(t);
    }

    void Save() => cfg.Save();
    void DockChanged() { cfg.Save(); App.DockCtl?.ApplyConfig(); }

    // ---------------- pages ----------------

    void General()
    {
        Card();
        Switch("Lancer MacSkin à l'ouverture de session", Appearance.Autostart, v => Appearance.Autostart = v);
        Switch("Masquer la barre des tâches Windows", cfg.HideTaskbar, App.SetTaskbarHidden,
            "Le Dock et la barre des menus la remplacent.");
        Card("Quitter");
        Buttons(("Quitter MacSkin", () => App.Quit(), false),
                ("Tout restaurer et quitter", () => { Appearance.Autostart = false; App.Quit(restoreLook: true); }, false));
        Note("« Tout restaurer » remet la barre des tâches, l'animation de réduction de Windows et ton ancien fond d'écran, et désactive le lancement automatique.");
    }

    void MenuBar()
    {
        Card();
        Switch("Afficher la barre des menus", cfg.MenuBarEnabled, App.SetMenuBar,
            "Si tu la désactives, relance MacSkin (raccourci ou Apps) pour rouvrir ces réglages.");
        Switch("Barre transparente (macOS 26)", cfg.TransparentMenuBar, v => { cfg.TransparentMenuBar = v; Save(); foreach (var b in App.Bars) b.ApplyBlur(); },
            "Désactivé : barre en verre dépoli.");
        Switch("Icônes de notification (tray)", cfg.TrayEnabled, App.SetTray,
            "Les icônes des apps en arrière-plan, à droite de la barre.");
        Switch("Menus du tray en verre", cfg.TrayGlassMenus, v => { cfg.TrayGlassMenus = v; Save(); if (v) TrayMenus.Start(); else TrayMenus.Stop(); },
            "Les menus des icônes de notification prennent le style macOS. Une app dont le menu ne peut pas être repris garde son menu Windows.");
        Switch("Spotlight avec Alt+Espace", cfg.SpotlightHotkey, v =>
            {
                cfg.SpotlightHotkey = v; Save();
                if (App.Bar?.SetSpotlightHotkey(v) == false)
                    MacAlert.Info("Alt+Espace est déjà utilisé", "Une autre app (PowerToys Run, Palette de commandes…) a déjà ce raccourci. Change-le dans cette app, puis réactive cette option.");
            },
            "La loupe de la barre des menus ouvre aussi Spotlight.");
        Switch("Menus de l'app active", cfg.AppMenus, v => { cfg.AppMenus = v; Save(); },
            "Affiche les vrais menus de l'app au premier plan (Bloc-notes, VS Code, Notepad++…). Sinon : Fichier, Édition, Présentation, Fenêtre, Aide.");
    }

    void DockPage()
    {
        Card();
        Switch("Afficher le Dock", cfg.DockEnabled, App.SetDock);
        SliderRow("Taille", 32, 80, cfg.IconSize, v => { cfg.IconSize = v; if (cfg.MaxIconSize < v) cfg.MaxIconSize = v; DockChanged(); });
        Switch("Agrandissement", cfg.Magnify, v => { cfg.Magnify = v; DockChanged(); });
        SliderRow("Taille agrandie", 48, 128, cfg.MaxIconSize, v => { cfg.MaxIconSize = Math.Max(v, cfg.IconSize); DockChanged(); });
        Switch("Masquer et afficher le Dock automatiquement", cfg.AutoHideDock, v => { cfg.AutoHideDock = v; DockChanged(); },
            "Raccourci : Ctrl+Alt+D. Avec plusieurs écrans, pousse la souris contre le bas d'un écran pour y amener le Dock.");
        Switch("Les fenêtres agrandies s'arrêtent au-dessus du Dock", cfg.ReserveDockSpace, v => { cfg.ReserveDockSpace = v; DockChanged(); });
        Switch("Effet de verre dépoli", cfg.DockBlur, v => { cfg.DockBlur = v; DockChanged(); });
        Card("Icônes");
        Segments("Style des icônes", cfg.IconStyle ?? "auto",
            new[] { ("Auto", "auto"), ("Clair", "light"), ("Sombre", "dark"), ("Originales", "original") },
            v => { cfg.IconStyle = v; DockChanged(); });
        Note("Astuce : glisse un raccourci ou un .exe sur le Dock pour l'épingler, clic droit sur une icône pour la retirer, glisse un fichier sur la Corbeille pour le supprimer.");
    }

    void WindowsPage()
    {
        Card();
        Switch("Bordures et barres de titre façon macOS", cfg.StyleWindows,
            v => { cfg.StyleWindows = v; Save(); if (v) WindowStyler.Start(); else WindowStyler.Stop(); },
            "Fine bordure neutre et barre de titre grise unie.");
        Switch("Réduire les fenêtres dans le Dock (effet d'échelle)", cfg.ScaleMinimize,
            v => { cfg.ScaleMinimize = v; Save(); if (v) MinimizeAnimator.Start(); else MinimizeAnimator.Stop(); });
        Card("Transparence (outils tiers)");
        Note("Pour rendre les fenêtres elles-mêmes translucides : Mica For Everyone, ou Windhawk avec le mod « Translucent Windows ».");
        Buttons(("Installer Mica For Everyone", () => Appearance.WingetInstall("MicaForEveryone.MicaForEveryone"), false),
                ("Installer Windhawk", () => Appearance.WingetInstall("RamenSoftware.Windhawk"), false));
    }

    void DesktopPage()
    {
        Card();
        Switch("Menu macOS au clic droit sur le bureau", cfg.DesktopMenu, App.SetDesktopMenu,
            "Le clic droit sur une icône garde le menu Windows. « Afficher d'autres options » ouvre le menu complet.");
        Card("Fond d'écran");
        Buttons(("Appliquer le fond d'écran MacSkin", () => Appearance.ApplyWallpaper(cfg), true),
                ("Restaurer mon ancien fond", () => Appearance.RestoreWallpaper(cfg), false));
    }

    void AppearancePage()
    {
        Card();
        Buttons(("Mode sombre", () => Appearance.SetDarkMode(true), Theme.Dark),
                ("Mode clair", () => Appearance.SetDarkMode(false), !Theme.Dark));
        Note("Le Dock, la barre des menus, les menus et ces réglages suivent automatiquement le mode de Windows.");

        Card("Police");
        Note($"Police utilisée : {Theme.FontName}. MacSkin fournit Inter ; pour le rendu exact de macOS, télécharge SF Pro sur le site d'Apple "
           + "et dépose ses fichiers (.otf) dans le dossier des polices de MacSkin. Elle sera utilisée au prochain démarrage de MacSkin.");
        Buttons(("Ouvrir le dossier des polices", () =>
                {
                    var dir = System.IO.Path.Combine(Config.Dir, "Fonts");
                    System.IO.Directory.CreateDirectory(dir);
                    Win.Run("explorer.exe", $"\"{dir}\"");
                }, false),
                ("Télécharger SF Pro (Apple)", () => Win.Run("https://developer.apple.com/fonts/"), false));
    }

    void About()
    {
        Card();
        var v = typeof(App).Assembly.GetName().Version;
        Note($"MacSkin {v?.ToString(3)}\nLook macOS pour Windows : barre des menus, Dock, Apps, Centre de contrôle.\n\nPolice : Inter (SIL Open Font License). Tray : ManagedShell (Apache 2.0).");
        Card("Mises à jour");
        Switch("Installer automatiquement les mises à jour", cfg.AutoUpdate, v => { cfg.AutoUpdate = v; Save(); },
            "MacSkin vérifie les nouvelles versions publiées sur GitHub toutes les 6 heures et redémarre tout seul après l'installation.");
        Buttons(("Rechercher les mises à jour…", () => _ = Updater.CheckAsync(manual: true), true));
        Card();
        Buttons(("Ouvrir le dossier de MacSkin", () => Win.Run("explorer.exe", $"\"{AppContext.BaseDirectory}\""), false),
                ("Ouvrir le dossier des réglages", () => Win.Run("explorer.exe", $"\"{Config.Dir}\""), false));
    }
}
