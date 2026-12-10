using System.Data.OleDb;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MacSkin;

/// <summary>
/// Spotlight: a frosted search field in the upper middle of the screen. Instant results from the apps,
/// files from the Windows Search index, and a web search. ↑/↓ to choose, Entrée to open, Échap to close.
/// </summary>
internal sealed class Spotlight : Window
{
    static Spotlight current;

    readonly TextBox box = new();
    readonly TextBlock placeholder = new();
    readonly StackPanel results = new();
    readonly Border resultsHost = new();
    readonly Border root = new();
    readonly List<(Border Row, Action Open)> rows = new();
    int selected = -1, query;
    bool closing;

    public static void Toggle()
    {
        if (current != null) { current.CloseAnimated(); return; }
        current = new Spotlight();
        current.Show();
        current.Activate();
    }

    Spotlight()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 680;
        SizeToContent = SizeToContent.Height;
        Title = "Spotlight";
        SetResourceReference(FontFamilyProperty, "UiFont");
        SetResourceReference(ForegroundProperty, "Fg");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        var display = Screen.AtCursor; // the display you are working on
        var mon = display.Bounds;
        double s = display.Scale;
        Left = mon.Left / s + (mon.Width / s - Width) / 2;
        Top = mon.Top / s + mon.Height / s * 0.22;

        // search field
        var field = new Grid { Height = 54 };
        var glass = new TextBlock { Text = "", FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 20, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), IsHitTestVisible = false };
        placeholder.Text = "Recherche Spotlight";
        placeholder.FontSize = 22;
        placeholder.Opacity = 0.45;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.Margin = new Thickness(54, 0, 0, 2);
        placeholder.IsHitTestVisible = false;
        box.FontSize = 22;
        box.Background = Brushes.Transparent;
        box.BorderThickness = new Thickness(0);
        box.SetResourceReference(Control.ForegroundProperty, "Fg");
        box.SetResourceReference(TextBoxBase.CaretBrushProperty, "Fg");
        box.Padding = new Thickness(50, 0, 16, 0);
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.FocusVisualStyle = null;
        box.TextChanged += (_, _) => { placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden; Search(); };
        field.Children.Add(glass);
        field.Children.Add(placeholder);
        field.Children.Add(box);

        var sep = new Border { Height = 1, Visibility = Visibility.Collapsed };
        sep.SetResourceReference(Border.BackgroundProperty, "MenuSep");
        resultsHost.Child = new ScrollViewer { Content = results, MaxHeight = 440, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8, 6, 8, 8) };
        resultsHost.Visibility = Visibility.Collapsed;
        resultsHost.IsVisibleChanged += (_, _) => sep.Visibility = resultsHost.Visibility;

        var stack = new StackPanel();
        stack.Children.Add(field);
        stack.Children.Add(sep);
        stack.Children.Add(resultsHost);
        root.Child = stack;
        root.CornerRadius = new CornerRadius(8);
        root.BorderThickness = new Thickness(1);
        root.SetResourceReference(Border.BackgroundProperty, "PanelBg");
        root.SetResourceReference(Border.BorderBrushProperty, "PanelBorder");
        root.Opacity = 0;
        root.RenderTransform = new ScaleTransform(0.97, 0.97);
        root.RenderTransformOrigin = new Point(0.5, 0);
        Content = root;

        SourceInitialized += (_, _) =>
        {
            var h = Win.Handle(this);
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() | Native.WS_EX_TOOLWINDOW;
            Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(ex));
            Glass.ApplyRounded(h, Theme.PanelTint);
        };
        Loaded += (_, _) =>
        {
            box.Focus();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
            var z = new DoubleAnimation(0.97, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
            root.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, z);
            root.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, z);
        };
        Deactivated += (_, _) => CloseAnimated();
        PreviewKeyDown += OnKey;
    }

    void CloseAnimated()
    {
        if (closing) return;
        closing = true;
        if (current == this) current = null;
        var a = new DoubleAnimation(root.Opacity, 0, TimeSpan.FromMilliseconds(100));
        a.Completed += (_, _) => Close();
        root.BeginAnimation(OpacityProperty, a);
    }

    void OnKey(object s, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                if (box.Text.Length > 0) box.Text = ""; else CloseAnimated();
                e.Handled = true; break;
            case Key.Down: Select(Math.Min(rows.Count - 1, selected + 1)); e.Handled = true; break;
            case Key.Up: Select(Math.Max(0, selected - 1)); e.Handled = true; break;
            case Key.Enter:
                if (selected >= 0 && selected < rows.Count) Open(rows[selected].Open);
                e.Handled = true; break;
        }
    }

    void Open(Action a)
    {
        CloseAnimated();
        a();
    }

    // ---------------- search ----------------

    async void Search()
    {
        int q = ++query;
        string text = box.Text.Trim();
        rows.Clear();
        results.Children.Clear();
        selected = -1;
        if (text.Length == 0) { resultsHost.Visibility = Visibility.Collapsed; return; }

        // apps: names starting with the text first, then containing it
        var apps = Launchpad.Apps
            .Where(a => a.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(a => a.Name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1)
            .ThenBy(a => a.Name.Length)
            .Take(6).ToList();
        if (apps.Count > 0)
        {
            Section("Applications");
            foreach (var a in apps)
            {
                var img = Icon();
                Launchpad.SetIcon(a, img);
                var app = a;
                AddRow(img, a.Name, null, () => Launchpad.Run(app));
            }
        }
        Section("Web");
        AddRow(Glyph(""), $"Rechercher « {text} » sur le web", null,
            () => Win.Run("https://www.google.com/search?q=" + Uri.EscapeDataString(text)));
        resultsHost.Visibility = Visibility.Visible;
        Select(0);

        // files from the Windows Search index, off the UI thread
        if (text.Length < 2) return;
        await Task.Delay(120); // typing: wait for a pause
        if (q != query) return;
        List<(string Path, string Name, string Folder)> files;
        try { files = await Task.Run(() => FindFiles(text)); }
        catch (Exception ex) { App.Log("spotlight: " + ex.Message); return; }
        if (q != query || files.Count == 0) return;

        int at = results.Children.IndexOf(webHeader);
        var header = SectionBlock("Fichiers");
        results.Children.Insert(at++, header);
        int rowAt = rows.Count - 1; // before the web row
        foreach (var f in files)
        {
            var img = Icon();
            var path = f.Path;
            IconWorker.Request(() => IconLoader.GetUncached(path, 64), i => img.Source = i);
            var (row, open) = MakeRow(img, f.Name, f.Folder, () => Win.Run(path));
            results.Children.Insert(at++, row);
            rows.Insert(rowAt++, (row, open));
        }
        Select(Math.Max(0, selected));
    }

    static List<(string, string, string)> FindFiles(string text)
    {
        var list = new List<(string, string, string)>();
        string like = text.Replace("'", "''").Replace("%", "[%]").Replace("_", "[_]");
        using var cn = new OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
        cn.Open();
        using var cmd = new OleDbCommand(
            // ItemPathDisplay is localised ("C:\Utilisateurs\…"): open the real path from ItemUrl, show the localised folder
            "SELECT TOP 8 System.ItemUrl, System.ItemNameDisplay, System.ItemFolderPathDisplay FROM SystemIndex " +
            $"WHERE SCOPE='file:' AND System.ItemNameDisplay LIKE '%{like}%' ORDER BY System.DateModified DESC", cn);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            if (r[0] is string url && r[1] is string name && url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                list.Add((url[5..].Replace('/', '\\'), name, r[2] as string ?? ""));
        return list;
    }

    // ---------------- rows ----------------

    TextBlock webHeader;

    void Section(string title)
    {
        var t = SectionBlock(title);
        if (title == "Web") webHeader = t;
        results.Children.Add(t);
    }

    static TextBlock SectionBlock(string title)
    {
        var t = new TextBlock { Text = title, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 8, 0, 4) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "SubFg");
        return t;
    }

    static Image Icon()
    {
        var img = new Image { Width = 26, Height = 26, Margin = new Thickness(0, 0, 10, 0) };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return img;
    }

    static FrameworkElement Glyph(string g) => new TextBlock
    {
        Text = g, FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 17, Width = 26,
        TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
    };

    void AddRow(FrameworkElement icon, string title, string sub, Action open)
    {
        var (row, o) = MakeRow(icon, title, sub, open);
        results.Children.Add(row);
        rows.Add((row, o));
    }

    (Border, Action) MakeRow(FrameworkElement icon, string title, string sub, Action open)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
        if (sub != null) text.Children.Add(new TextBlock { Text = sub, FontSize = 11.5, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis });
        var dp = new DockPanel();
        dp.Children.Add(icon);
        dp.Children.Add(text);
        var row = new Border { Child = dp, Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(7), Background = Brushes.Transparent };
        row.MouseEnter += (_, _) => Select(rows.FindIndex(r => r.Row == row));
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; Open(open); };
        return (row, open);
    }

    void Select(int i)
    {
        if (i < 0 || i >= rows.Count) return;
        if (selected >= 0 && selected < rows.Count)
        {
            rows[selected].Row.Background = Brushes.Transparent;
            rows[selected].Row.ClearValue(TextElement.ForegroundProperty);
        }
        selected = i;
        var r = rows[i].Row;
        r.SetResourceReference(Border.BackgroundProperty, "Accent");
        TextElement.SetForeground(r, Brushes.White);
        r.BringIntoView();
    }
}
