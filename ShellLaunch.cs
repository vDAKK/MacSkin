using System.IO;
using System.Runtime.InteropServices;

namespace MacSkin;

/// <summary>
/// Starts apps the way a double-click on the desktop does: Explorer itself runs the command
/// (IShellWindows → desktop view → IShellDispatch2.ShellExecute). The app then gets Explorer's
/// environment, Explorer as parent and its own working folder, not MacSkin's.
/// Starting apps from MacSkin's own process passed MacSkin's environment on: when MacSkin had been
/// started from a VS Code terminal, Electron apps launched from the Dock inherited VS Code's variables
/// (CHROME_CRASHPAD_PIPE_NAME…) and Ankama Launcher could no longer start Dofus.
/// </summary>
internal static class ShellLaunch
{
    [ComImport, Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")]
    class ShellWindowsCom { }

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object Item(object index);
        [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
        int Register([MarshalAs(UnmanagedType.IDispatch)] object disp, int hwnd, int swClass);
        int RegisterPending(int threadId, ref object loc, ref object locRoot, int swClass);
        void Revoke(int cookie);
        void OnNavigate(int cookie, ref object loc);
        void OnActivated(int cookie, [MarshalAs(UnmanagedType.VariantBool)] bool active);
        [return: MarshalAs(UnmanagedType.IDispatch)] object FindWindowSW(ref object loc, ref object locRoot, int swClass, out int hwnd, int options);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        void GetWindow(out IntPtr hwnd);
        void ContextSensitiveHelp(int enter);
        void InsertMenusSB(IntPtr shared, IntPtr widths);
        void SetMenuSB(IntPtr shared, IntPtr olemenu, IntPtr hwndActive);
        void RemoveMenusSB(IntPtr shared);
        void SetStatusTextSB(IntPtr text);
        void EnableModelessSB(int enable);
        void TranslateAcceleratorSB(IntPtr msg, ushort id);
        void BrowseObject(IntPtr pidl, uint flags);
        void GetViewStateStream(uint mode, out IntPtr stream);
        void GetControlWindow(uint id, out IntPtr hwnd);
        void SendControlMsg(uint id, uint msg, IntPtr w, IntPtr l, out IntPtr ret);
        void QueryActiveShellView(out IShellView view);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellView
    {
        void GetWindow(out IntPtr hwnd);
        void ContextSensitiveHelp(int enter);
        void TranslateAccelerator(IntPtr msg);
        void EnableModeless(int enable);
        void UIActivate(uint state);
        void Refresh();
        void CreateViewWindow(IntPtr prev, IntPtr settings, IntPtr browser, IntPtr rect, out IntPtr hwnd);
        void DestroyViewWindow();
        void GetCurrentInfo(IntPtr settings);
        void AddPropertySheetPages(uint reserved, IntPtr fn, IntPtr l);
        void SaveViewState();
        void SelectItem(IntPtr pidl, uint flags);
        [return: MarshalAs(UnmanagedType.IDispatch)] object GetItemObject(uint item, ref Guid riid);
    }

    const int SWC_DESKTOP = 8, SWFO_NEEDDISPATCH = 1, SVGIO_BACKGROUND = 0;
    static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");

    /// <summary>Explorer's IShellDispatch2 (Shell.Application living in Explorer), or null.</summary>
    static dynamic ExplorerShell()
    {
        var windows = (IShellWindows)new ShellWindowsCom();
        object loc = 0, root = null; // CSIDL_DESKTOP
        var disp = windows.FindWindowSW(ref loc, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH);
        if (disp is not IServiceProvider sp) return null;
        var sid = SID_STopLevelBrowser;
        var iid = typeof(IShellBrowser).GUID;
        if (sp.QueryService(ref sid, ref iid, out var b) != 0 || b is not IShellBrowser browser) return null;
        browser.QueryActiveShellView(out var view);
        var idisp = new Guid("00020400-0000-0000-C000-000000000046");
        dynamic folderView = view.GetItemObject(SVGIO_BACKGROUND, ref idisp); // IShellFolderViewDual
        return folderView.Application;
    }

    /// <summary>Runs a file, shortcut, folder or URI through Explorer; falls back to MacSkin's own shell execute.</summary>
    public static void Run(string file, string args = null)
    {
        string dir = WorkingDir(file);
        try
        {
            var shell = ExplorerShell();
            if (shell != null)
            {
                shell.ShellExecute(file, args ?? "", dir ?? "", "open", 1);
                return;
            }
        }
        catch (Exception ex) { App.Log("launch via Explorer failed, direct start: " + ex.Message); }

        var psi = new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true };
        if (!string.IsNullOrEmpty(args)) psi.Arguments = args;
        if (dir != null) psi.WorkingDirectory = dir;
        System.Diagnostics.Process.Start(psi);
    }

    /// <summary>An app's own folder (what a shortcut would use); none for URIs and shell names.</summary>
    static string WorkingDir(string file)
    {
        try
        {
            if (file.Contains("://") || file.EndsWith(":") || !Path.IsPathRooted(file)) return null;
            if (Directory.Exists(file)) return null;
            return File.Exists(file) ? Path.GetDirectoryName(file) : null;
        }
        catch { return null; }
    }
}
