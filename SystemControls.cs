using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace MacSkin;

// ---------------- Core Audio (master volume) ----------------

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumeratorCom { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, int mask, out IntPtr devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    [PreserveSig] int RegisterControlChangeNotify(IntPtr p);
    [PreserveSig] int UnregisterControlChangeNotify(IntPtr p);
    [PreserveSig] int GetChannelCount(out uint c);
    [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
    [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
    [PreserveSig] int GetMasterVolumeLevel(out float db);
    [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
    [PreserveSig] int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
    [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
    [PreserveSig] int GetChannelVolumeLevel(uint ch, out float db);
    [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float level);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}

internal static class AudioControl
{
    static IAudioEndpointVolume Endpoint()
    {
        var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        if (en.GetDefaultAudioEndpoint(0, 1, out var dev) != 0 || dev == null) return null; // eRender, eMultimedia
        var iid = typeof(IAudioEndpointVolume).GUID;
        return dev.Activate(ref iid, 23, IntPtr.Zero, out var o) == 0 ? (IAudioEndpointVolume)o : null;
    }

    public static double? Volume
    {
        get
        {
            try { var ep = Endpoint(); if (ep != null && ep.GetMasterVolumeLevelScalar(out float v) == 0) return v; }
            catch (Exception ex) { App.Log(ex); }
            return null;
        }
        set
        {
            try
            {
                var ep = Endpoint();
                if (ep == null || value == null) return;
                var g = Guid.Empty;
                ep.SetMasterVolumeLevelScalar((float)Math.Clamp(value.Value, 0, 1), ref g);
                if (value > 0.001) ep.SetMute(false, ref g);
            }
            catch (Exception ex) { App.Log(ex); }
        }
    }

    public static bool Muted
    {
        get { try { var ep = Endpoint(); return ep != null && ep.GetMute(out bool m) == 0 && m; } catch { return false; } }
        set { try { var g = Guid.Empty; Endpoint()?.SetMute(value, ref g); } catch (Exception ex) { App.Log(ex); } }
    }
}

// ---------------- Display brightness (laptop panels, WMI) ----------------

internal static class BrightnessControl
{
    public static int? Get()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (ManagementObject o in s.Get()) return Convert.ToInt32(o["CurrentBrightness"]);
        }
        catch { }
        return null;
    }

    public static void Set(int level)
    {
        try
        {
            using var c = new ManagementClass(@"root\WMI", "WmiMonitorBrightnessMethods", null);
            foreach (ManagementObject o in c.GetInstances())
            {
                o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)Math.Clamp(level, 0, 100) });
                break;
            }
        }
        catch (Exception ex) { App.Log(ex); }
    }
}

// ---------------- Radios (Wi-Fi / Bluetooth on-off) ----------------

internal static class Radios
{
    public static async Task<global::Windows.Devices.Radios.Radio> Get(global::Windows.Devices.Radios.RadioKind kind)
    {
        try
        {
            await global::Windows.Devices.Radios.Radio.RequestAccessAsync();
            var all = await global::Windows.Devices.Radios.Radio.GetRadiosAsync();
            return all.FirstOrDefault(r => r.Kind == kind);
        }
        catch (Exception ex) { App.Log(ex); return null; }
    }

    public static async Task<bool?> IsOn(global::Windows.Devices.Radios.RadioKind kind)
    {
        var r = await Get(kind);
        return r == null ? null : r.State == global::Windows.Devices.Radios.RadioState.On;
    }

    public static async Task Set(global::Windows.Devices.Radios.RadioKind kind, bool on)
    {
        var r = await Get(kind);
        if (r == null) return;
        try { await r.SetStateAsync(on ? global::Windows.Devices.Radios.RadioState.On : global::Windows.Devices.Radios.RadioState.Off); }
        catch (Exception ex) { App.Log(ex); }
    }
}

// ---------------- Wi-Fi networks (netsh) ----------------

internal sealed record WifiNetwork(string Ssid, int Signal, bool Secured);

internal static class Wifi
{
    static Wifi() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    static async Task<string> Netsh(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("netsh.exe", args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
            };
            using var p = Process.Start(psi);
            string s = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            return s;
        }
        catch (Exception ex) { App.Log(ex); return ""; }
    }

    public static async Task<string> CurrentSsid()
    {
        var m = Regex.Match(await Netsh("wlan show interfaces"), @"^\s*SSID\s*:\s*(.+?)\s*$", RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>
    /// Visible networks. Asks the adapter for a fresh scan first (netsh only returns Windows' cached
    /// scan, which is empty right after start-up or while on Ethernet); netsh is the fallback.
    /// </summary>
    public static async Task<List<WifiNetwork>> Networks()
    {
        try
        {
            var scanned = await Scan();
            if (scanned is { Count: > 0 }) return scanned;
        }
        catch (Exception ex) { App.Log("wifi scan: " + ex.Message); }
        return await NetshNetworks();
    }

    static async Task<List<WifiNetwork>> Scan()
    {
        if (await global::Windows.Devices.WiFi.WiFiAdapter.RequestAccessAsync() != global::Windows.Devices.WiFi.WiFiAccessStatus.Allowed) return null;
        var adapters = await global::Windows.Devices.WiFi.WiFiAdapter.FindAllAdaptersAsync();
        var list = new List<WifiNetwork>();
        foreach (var a in adapters)
        {
            var scan = a.ScanAsync().AsTask();
            await Task.WhenAny(scan, Task.Delay(6000));
            foreach (var n in a.NetworkReport.AvailableNetworks)
            {
                if (string.IsNullOrWhiteSpace(n.Ssid)) continue; // hidden networks
                bool open = n.SecuritySettings.NetworkAuthenticationType is global::Windows.Networking.Connectivity.NetworkAuthenticationType.Open80211
                                                                       or global::Windows.Networking.Connectivity.NetworkAuthenticationType.None;
                list.Add(new WifiNetwork(n.Ssid, Math.Clamp(n.SignalBars * 25, 0, 100), !open));
            }
        }
        return list.GroupBy(n => n.Ssid).Select(g => g.OrderByDescending(n => n.Signal).First())
                   .OrderByDescending(n => n.Signal).ToList();
    }

    static async Task<List<WifiNetwork>> NetshNetworks()
    {
        var text = await Netsh("wlan show networks mode=bssid");
        var list = new List<WifiNetwork>();
        var blocks = Regex.Split(text, @"^SSID \d+\s*:", RegexOptions.Multiline).Skip(1);
        foreach (var b in blocks)
        {
            var name = b.Split('\n')[0].Trim();
            if (string.IsNullOrEmpty(name)) continue;
            var sig = Regex.Match(b, @"(\d+)\s*%");
            bool open = Regex.IsMatch(b, @":\s*(Ouvert|Open)\s*$", RegexOptions.Multiline);
            list.Add(new WifiNetwork(name, sig.Success ? int.Parse(sig.Groups[1].Value) : 0, !open));
        }
        return list.GroupBy(n => n.Ssid).Select(g => g.OrderByDescending(n => n.Signal).First())
                   .OrderByDescending(n => n.Signal).ToList();
    }

    public static Task Connect(string ssid) => Netsh($"wlan connect name=\"{ssid.Replace("\"", "")}\"");
}

// ---------------- Now playing (system media session) ----------------

internal sealed record NowPlaying(string Title, string Artist, bool Playing, BitmapImage Art);

internal static class Media
{
    static async Task<global::Windows.Media.Control.GlobalSystemMediaTransportControlsSession> Session()
    {
        try
        {
            var mgr = await global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            return mgr.GetCurrentSession();
        }
        catch (Exception ex) { App.Log(ex); return null; }
    }

    public static async Task<NowPlaying> Current()
    {
        var s = await Session();
        if (s == null) return null;
        try
        {
            var props = await s.TryGetMediaPropertiesAsync();
            bool playing = s.GetPlaybackInfo()?.PlaybackStatus == global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            BitmapImage art = null;
            if (props.Thumbnail != null)
            {
                using var ras = await props.Thumbnail.OpenReadAsync();
                using var st = ras.AsStreamForRead();
                var ms = new MemoryStream();
                await st.CopyToAsync(ms);
                ms.Position = 0;
                art = new BitmapImage();
                art.BeginInit();
                art.CacheOption = BitmapCacheOption.OnLoad;
                art.StreamSource = ms;
                art.EndInit();
                art.Freeze();
            }
            return new NowPlaying(props.Title, props.Artist, playing, art);
        }
        catch (Exception ex) { App.Log(ex); return null; }
    }

    public static async Task PlayPause() { var s = await Session(); if (s != null) await s.TryTogglePlayPauseAsync(); }
    public static async Task Next() { var s = await Session(); if (s != null) await s.TrySkipNextAsync(); }
    public static async Task Previous() { var s = await Session(); if (s != null) await s.TrySkipPreviousAsync(); }
}
