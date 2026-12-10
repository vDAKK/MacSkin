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
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, int mask, out IMMDeviceCollection devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out uint n);
    [PreserveSig] int Item(uint i, out IMMDevice device);
}

[StructLayout(LayoutKind.Sequential)]
internal struct PROPERTYKEY { public Guid fmtid; public int pid; }

[StructLayout(LayoutKind.Explicit)]
internal struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; [FieldOffset(16)] public IntPtr p2; }

[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig] int GetCount(out uint n);
    [PreserveSig] int GetAt(uint i, out PROPERTYKEY key);
    [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
}

// Undocumented but stable since Windows 7: the only way to change the default output device.
[ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
internal class PolicyConfigCom { }

[ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfig
{
    [PreserveSig] int GetMixFormat(string id, IntPtr f);
    [PreserveSig] int GetDeviceFormat(string id, int def, IntPtr f);
    [PreserveSig] int ResetDeviceFormat(string id);
    [PreserveSig] int SetDeviceFormat(string id, IntPtr f, IntPtr m);
    [PreserveSig] int GetProcessingPeriod(string id, int def, IntPtr a, IntPtr b);
    [PreserveSig] int SetProcessingPeriod(string id, IntPtr p);
    [PreserveSig] int GetShareMode(string id, IntPtr m);
    [PreserveSig] int SetShareMode(string id, IntPtr m);
    [PreserveSig] int GetPropertyValue(string id, IntPtr key, IntPtr v);
    [PreserveSig] int SetPropertyValue(string id, IntPtr key, IntPtr v);
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    [PreserveSig] int SetEndpointVisibility(string id, int visible);
}

internal sealed record AudioOutput(string Id, string Name, bool IsDefault);

[ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolumeCallback
{
    [PreserveSig] int OnNotify(IntPtr data);
}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback cb);
    [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback cb);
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

    /// <summary>Active output devices (speakers, headphones, monitors…), the default one flagged.</summary>
    public static List<AudioOutput> Outputs()
    {
        var list = new List<AudioOutput>();
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            string def = null;
            if (en.GetDefaultAudioEndpoint(0, 1, out var d) == 0 && d != null) d.GetId(out def);
            if (en.EnumAudioEndpoints(0, 1, out var col) != 0 || col == null) return list; // eRender, DEVICE_STATE_ACTIVE
            col.GetCount(out uint n);
            var key = new PROPERTYKEY { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 14 }; // PKEY_Device_FriendlyName
            for (uint i = 0; i < n; i++)
            {
                if (col.Item(i, out var dev) != 0 || dev == null) continue;
                dev.GetId(out string id);
                string name = id;
                if (dev.OpenPropertyStore(0, out var ps) == 0 && ps.GetValue(ref key, out var v) == 0 && v.vt == 31) // VT_LPWSTR
                {
                    name = Marshal.PtrToStringUni(v.p);
                    PropVariantClear(ref v);
                }
                list.Add(new AudioOutput(id, name, id == def));
            }
        }
        catch (Exception ex) { App.Log(ex); }
        return list;
    }

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT v);

    public static void SetDefaultOutput(string id)
    {
        try
        {
            var pc = (IPolicyConfig)new PolicyConfigCom();
            for (int role = 0; role < 3; role++) pc.SetDefaultEndpoint(id, role); // console, multimedia, communications
            Watch();
        }
        catch (Exception ex) { App.Log(ex); }
    }

    // ---- change notifications (volume keys, mixer, other apps) ----

    sealed class Callback : IAudioEndpointVolumeCallback
    {
        public int OnNotify(IntPtr data) { Changed?.Invoke(); return 0; } // called on an audio thread
    }

    static IAudioEndpointVolume watched;
    static readonly Callback callback = new();
    static string watchedId;

    /// <summary>Raised (on any thread) when the default output's volume or mute changes.</summary>
    public static event Action Changed;

    /// <summary>Follows the current default output; call again when it may have changed.</summary>
    public static void Watch()
    {
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            if (en.GetDefaultAudioEndpoint(0, 1, out var dev) != 0 || dev == null) return;
            dev.GetId(out string id);
            if (id == watchedId && watched != null) return;
            if (watched != null) watched.UnregisterControlChangeNotify(callback);
            var iid = typeof(IAudioEndpointVolume).GUID;
            if (dev.Activate(ref iid, 23, IntPtr.Zero, out var o) != 0) return;
            watched = (IAudioEndpointVolume)o;
            watched.RegisterControlChangeNotify(callback);
            watchedId = id;
            Changed?.Invoke();
        }
        catch (Exception ex) { App.Log(ex); }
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
