using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace MacSkin;

/// <summary>
/// Updates MacSkin from the GitHub releases: checks shortly after start-up and every 6 hours,
/// downloads MacSkin.exe (checked against the release's MacSkin.exe.sha256), swaps it in and restarts.
/// </summary>
internal static class Updater
{
    const string Repo = "vDAKK/MacSkin";
    const string AfterUpdateArg = "--after-update";
    static readonly HttpClient http = CreateClient();
    static DispatcherTimer timer;
    static bool busy;

    public static Version Current => typeof(App).Assembly.GetName().Version ?? new Version(0, 0);

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("MacSkin-Updater");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    /// <summary>Start-up: finish a previous update (wait for the old process, remove its exe) and schedule checks.</summary>
    public static void OnStartup(string[] args)
    {
        int i = Array.IndexOf(args, AfterUpdateArg);
        if (i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out int pid))
        {
            try { using var old = Process.GetProcessById(pid); old.WaitForExit(15000); } catch { }
        }
        try
        {
            var exe = Environment.ProcessPath;
            if (exe != null && File.Exists(exe + ".old")) File.Delete(exe + ".old");
        }
        catch { }
    }

    public static void Start()
    {
        timer ??= new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick -= Tick;
        timer.Tick += Tick;
        timer.Start();
    }

    public static void Stop() => timer?.Stop();

    static async void Tick(object s, EventArgs e)
    {
        timer.Interval = TimeSpan.FromHours(6);
        if (App.Cfg.AutoUpdate) await CheckAsync(manual: false);
    }

    record Release(Version Version, string Tag, string ExeUrl, string ShaUrl);

    static async Task<Release> LatestAsync()
    {
        using var doc = JsonDocument.Parse(await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest"));
        var root = doc.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v)) return null;
        string exe = null, sha = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString();
            var url = a.GetProperty("browser_download_url").GetString();
            if (string.Equals(name, "MacSkin.exe", StringComparison.OrdinalIgnoreCase)) exe = url;
            else if (string.Equals(name, "MacSkin.exe.sha256", StringComparison.OrdinalIgnoreCase)) sha = url;
        }
        return exe == null ? null : new Release(v, tag, exe, sha);
    }

    /// <summary>Checks GitHub; installs a newer release (asks first when <paramref name="manual"/>).</summary>
    public static async Task CheckAsync(bool manual)
    {
        if (busy) return;
        busy = true;
        try
        {
            var exePath = Environment.ProcessPath;
            // a development build (dotnet run / bin\…) is never replaced automatically
            if (!manual && (exePath == null || exePath.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase))) return;

            Release rel;
            try { rel = await LatestAsync(); }
            catch (Exception ex)
            {
                App.Log("update check: " + ex.Message);
                if (manual) Message("Impossible de joindre GitHub pour vérifier les mises à jour.\n\n" + ex.Message);
                return;
            }
            var cur = Current;
            if (rel == null || rel.Version <= new Version(cur.Major, cur.Minor, Math.Max(cur.Build, 0)))
            {
                if (manual) Message($"MacSkin est à jour (version {cur.ToString(3)}).");
                return;
            }
            if (manual && MessageBox.Show($"MacSkin {rel.Version.ToString(3)} est disponible (tu as la {cur.ToString(3)}).\n\nL'installer maintenant ? MacSkin redémarrera.",
                    "MacSkin", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;

            try { await InstallAsync(rel, exePath); }
            catch (Exception ex)
            {
                App.Log(ex);
                if (manual) Message("La mise à jour a échoué :\n\n" + ex.Message);
            }
        }
        finally { busy = false; }
    }

    static async Task InstallAsync(Release rel, string exePath)
    {
        string dir = Path.GetDirectoryName(exePath);
        string tmp = Path.Combine(dir, "MacSkin.exe.new");
        // same folder as the running exe, so the final swap is a rename on the same volume
        using (var resp = await http.GetAsync(rel.ExeUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            resp.EnsureSuccessStatusCode();
            await using var fs = File.Create(tmp);
            await resp.Content.CopyToAsync(fs);
        }

        var bytes = await File.ReadAllBytesAsync(tmp);
        if (bytes.Length < 1_000_000 || bytes[0] != 'M' || bytes[1] != 'Z') { File.Delete(tmp); throw new InvalidDataException("fichier téléchargé invalide"); }
        if (rel.ShaUrl != null)
        {
            var expected = (await http.GetStringAsync(rel.ShaUrl)).Trim().Split(' ', '\t', '\n')[0];
            var actual = Convert.ToHexString(SHA256.HashData(bytes));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase)) { File.Delete(tmp); throw new InvalidDataException("somme de contrôle SHA-256 différente"); }
        }

        // Windows lets a running exe be renamed (not overwritten): move it aside, put the new one in place.
        string old = exePath + ".old";
        if (File.Exists(old)) File.Delete(old);
        File.Move(exePath, old);
        try { File.Move(tmp, exePath); }
        catch { File.Move(old, exePath); throw; }

        App.Log($"updated to {rel.Tag}, restarting");
        Process.Start(new ProcessStartInfo(exePath, $"{AfterUpdateArg} {Environment.ProcessId}") { UseShellExecute = false, WorkingDirectory = dir });
        App.Quit();
    }

    static void Message(string text) => MessageBox.Show(text, "MacSkin", MessageBoxButton.OK, MessageBoxImage.Information);
}
