using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Animation;

namespace MacSkin;

/// <summary>
/// WPF animates at 60 fps by default. Match the monitor's real refresh rate (e.g. 144 Hz):
/// clock animations get it via DesiredFrameRate, and while code-driven animations
/// (Dock magnification, minimize effect) run, a silent animation keeps the render loop at full speed.
/// </summary>
internal static class FrameRate
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string dev, int mode, ref DEVMODE dm);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra; public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels; public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
    }

    public static int Hz { get; private set; } = 60;
    static readonly FrameworkElement dummy = new();
    static int users;

    public static void Init()
    {
        var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        if (EnumDisplaySettings(null, -1, ref dm) && dm.dmDisplayFrequency > 30) Hz = Math.Min(dm.dmDisplayFrequency, 240);
        Timeline.DesiredFrameRateProperty.OverrideMetadata(typeof(Timeline), new FrameworkPropertyMetadata { DefaultValue = Hz });
    }

    /// <summary>Keep the render loop at full refresh rate while a code-driven animation runs.</summary>
    public static void Acquire()
    {
        if (users++ > 0) return;
        var a = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(a, Hz);
        dummy.BeginAnimation(UIElement.OpacityProperty, a);
    }

    public static void Release()
    {
        if (users == 0 || --users > 0) return;
        dummy.BeginAnimation(UIElement.OpacityProperty, null);
    }
}
