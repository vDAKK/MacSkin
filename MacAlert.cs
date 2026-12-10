using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace MacSkin;

/// <summary>
/// macOS-style alert replacing Windows message boxes: frosted glass, app icon, bold title,
/// short message, rounded buttons side by side (default one in the accent colour). Enter = OK, Esc = cancel.
/// </summary>
internal sealed class MacAlert : Window
{
    bool result;

    MacAlert(string title, string message, string ok, string cancel, bool destructive)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.Height;
        Width = 270;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var display = Screen.AtCursor; // centred on the display you are working on
        Left = display.Bounds.Left / display.Scale + (display.Bounds.Width / display.Scale - Width) / 2;
        Top = display.Bounds.Top / display.Scale + display.Bounds.Height / display.Scale * 0.3;
        Title = "MacSkin";
        SetResourceReference(FontFamilyProperty, "UiFont");
        SetResourceReference(ForegroundProperty, "Fg");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        var body = new StackPanel { Margin = new Thickness(18, 20, 18, 16) };
        body.Children.Add(new Image
        {
            Source = new BitmapImage(new Uri("pack://application:,,,/MacSkin.ico")),
            Width = 60, Height = 60, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 12),
        });
        body.Children.Add(new TextBlock
        {
            Text = title, FontSize = 13.5, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6),
        });
        if (!string.IsNullOrEmpty(message))
        {
            var m = new TextBlock { Text = message, FontSize = 12, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
            m.SetResourceReference(TextBlock.ForegroundProperty, "SubFg");
            body.Children.Add(m);
        }

        var buttons = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        if (cancel != null)
        {
            buttons.ColumnDefinitions.Add(new ColumnDefinition());
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            buttons.ColumnDefinitions.Add(new ColumnDefinition());
            var c = Pill(cancel, false, false, () => Finish(false));
            buttons.Children.Add(c);
        }
        var o = Pill(ok, true, destructive, () => Finish(true));
        Grid.SetColumn(o, cancel != null ? 2 : 0);
        buttons.Children.Add(o);
        body.Children.Add(buttons);

        var root = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = body, Opacity = 0 };
        root.SetResourceReference(Border.BackgroundProperty, "PanelBg");
        root.SetResourceReference(Border.BorderBrushProperty, "PanelBorder");
        var zoom = new ScaleTransform(1.06, 1.06);
        root.RenderTransform = zoom;
        root.RenderTransformOrigin = new Point(0.5, 0.5);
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
            Activate();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.06, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.06, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Finish(true); e.Handled = true; }
            else if (e.Key == Key.Escape) { Finish(cancel == null); e.Handled = true; }
        };
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
    }

    void Finish(bool ok)
    {
        result = ok;
        Close();
    }

    static Border Pill(string text, bool primary, bool destructive, Action click)
    {
        var t = new TextBlock { Text = text, FontSize = 13, FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var b = new Border { Height = 28, CornerRadius = new CornerRadius(14), Child = t, Cursor = Cursors.Arrow };
        if (primary)
        {
            if (destructive) b.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A));
            else b.SetResourceReference(Border.BackgroundProperty, "Accent");
            t.Foreground = Brushes.White;
        }
        else
        {
            b.SetResourceReference(Border.BackgroundProperty, "SwitchOff");
            t.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        }
        b.MouseEnter += (_, _) => b.Opacity = 0.88;
        b.MouseLeave += (_, _) => b.Opacity = 1;
        b.MouseLeftButtonDown += (_, e) => { b.Opacity = 0.7; e.Handled = true; };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; b.Opacity = 1; click(); };
        return b;
    }

    /// <summary>Two buttons; returns true when the default (right) one is chosen.</summary>
    public static bool Confirm(string title, string message = null, string ok = "OK", string cancel = "Annuler", bool destructive = false)
    {
        var a = new MacAlert(title, message, ok, cancel, destructive);
        a.ShowDialog();
        return a.result;
    }

    /// <summary>Information only: a single OK button.</summary>
    public static void Info(string title, string message = null) => new MacAlert(title, message, "OK", null, false).ShowDialog();
}
