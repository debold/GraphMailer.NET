using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// Opens web pages, help pages and folders from the ConfigTool without handing them the
/// ConfigTool's administrator rights.
///
/// <para>
/// The ConfigTool runs elevated. Started directly, the browser it opens inherits that: an
/// elevated browser showing a web page — the Entra sign-in, a release page — is a far bigger
/// target than the same page in the user's ordinary browser. The target is therefore handed to
/// the desktop's own Explorer, which runs as the signed-in user, through its shell object
/// (<c>IShellDispatch2.ShellExecute</c>). The address travels as a COM string, not on a command
/// line, so it arrives whole however long it is.
/// </para>
/// </summary>
internal static class ExternalLink
{
    private static int _fallbackLogged;

    /// <summary>
    /// Opens <paramref name="target"/> (an http/https address, a file or a folder). Throws what
    /// <see cref="Process.Start(ProcessStartInfo)"/> throws; callers already report that.
    /// </summary>
    internal static void Open(string target) =>
        Open(target, Environment.IsPrivilegedProcess, DesktopShell.ShellExecute, OpenDirectly, LogFallbackOnce);

    /// <summary>
    /// The decision and the fallback, with the three actions passed in so they are testable
    /// without COM or starting anything.
    /// </summary>
    internal static void Open(
        string target, bool elevated,
        Action<string> openThroughDesktopShell, Action<string> openDirectly, Action<Exception> logFallback)
    {
        if (UseDesktopShell(target, elevated))
        {
            try
            {
                openThroughDesktopShell(target);
                return;
            }
            catch (Exception ex)
            {
                // No desktop Explorer (Server Core, Explorer restarting) or the call failed:
                // open it directly rather than not at all.
                logFallback(ex);
            }
        }

        openDirectly(target);
    }

    private static void OpenDirectly(string target)
    {
        using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private static void LogFallbackOnce(Exception ex)
    {
        if (Interlocked.Exchange(ref _fallbackLogged, 1) == 0)
            ConfigToolLog.Error("ExternalLink", ex,
                "The desktop shell could not open a link; it was opened with this tool's rights instead");
    }

    /// <summary>
    /// Whether <paramref name="target"/> goes to the desktop shell. Split from <see cref="Open"/>
    /// so the decision is testable without COM.
    /// </summary>
    /// <param name="elevated">Whether this process runs with administrator rights.</param>
    internal static bool UseDesktopShell(string target, bool elevated) => elevated && IsShellTarget(target);

    /// <summary>
    /// Only web addresses and fully-qualified paths are handed on; anything else (other URL
    /// schemes, relative paths) opens directly, as before.
    /// </summary>
    internal static bool IsShellTarget(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return false;

        if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
            return uri.Scheme is "https" or "http" || (uri.IsFile && Path.IsPathFullyQualified(target));

        return false;
    }

    /// <summary>
    /// The desktop Explorer's shell object: ShellWindows → desktop window → its view →
    /// <c>Application</c> (IShellDispatch2).
    /// </summary>
    private static class DesktopShell
    {
        private const int CSIDL_DESKTOP = 0;
        private const int SWC_DESKTOP = 8;
        private const int SWFO_NEEDDISPATCH = 1;
        private const uint SVGIO_BACKGROUND = 0;
        private const int SW_SHOWNORMAL = 1;

        private static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
        private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
        private static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");
        private static readonly Guid IID_IDispatch = new("00020400-0000-0000-C000-000000000046");

        internal static void ShellExecute(string target)
        {
            object? windows = null, desktop = null, browser = null, view = null, folderView = null, application = null;
            try
            {
                var type = Type.GetTypeFromCLSID(CLSID_ShellWindows, throwOnError: true)!;
                windows = Activator.CreateInstance(type)
                          ?? throw new InvalidOperationException("ShellWindows is not available.");

                object location = CSIDL_DESKTOP;
                object root = null!;
                desktop = ((IShellWindows)windows).FindWindowSW(ref location, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH)
                          ?? throw new InvalidOperationException("The desktop window was not found.");

                var sid = SID_STopLevelBrowser;
                var iid = IID_IShellBrowser;
                browser = ((IServiceProvider)desktop).QueryService(ref sid, ref iid);

                ((IShellBrowser)browser).QueryActiveShellView(out var shellView);
                view = shellView;

                var dispatch = IID_IDispatch;
                folderView = shellView.GetItemObject(SVGIO_BACKGROUND, ref dispatch);

                application = ((dynamic)folderView).Application;
                ((dynamic)application).ShellExecute(target, "", "", "open", SW_SHOWNORMAL);
            }
            finally
            {
                foreach (var o in new[] { application, folderView, view, browser, desktop, windows })
                    if (o is not null && Marshal.IsComObject(o))
                        Marshal.FinalReleaseComObject(o);
            }
        }

        [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface IShellWindows
        {
            // Slots before FindWindowSW, in vtable order; never called.
            void _GetCount(); void _Item(); void _NewEnum(); void _Register();
            void _RegisterPending(); void _Revoke(); void _OnNavigate(); void _OnActivated();

            [return: MarshalAs(UnmanagedType.IDispatch)]
            object FindWindowSW([MarshalAs(UnmanagedType.Struct)] ref object pvarloc,
                                [MarshalAs(UnmanagedType.Struct)] ref object pvarlocRoot,
                                int swClass, out int phwnd, int swfwOptions);
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider
        {
            [return: MarshalAs(UnmanagedType.IUnknown)]
            object QueryService(ref Guid guidService, ref Guid riid);
        }

        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellBrowser
        {
            // IOleWindow and the IShellBrowser slots before QueryActiveShellView; never called.
            void _GetWindow(); void _ContextSensitiveHelp(); void _InsertMenusSB(); void _SetMenuSB();
            void _RemoveMenusSB(); void _SetStatusTextSB(); void _EnableModelessSB(); void _TranslateAcceleratorSB();
            void _BrowseObject(); void _GetViewStateStream(); void _GetControlWindow(); void _SendControlMsg();

            void QueryActiveShellView(out IShellView ppshv);
        }

        [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellView
        {
            // IOleWindow and the IShellView slots before GetItemObject; never called.
            void _GetWindow(); void _ContextSensitiveHelp(); void _TranslateAccelerator(); void _EnableModeless();
            void _UIActivate(); void _Refresh(); void _CreateViewWindow(); void _DestroyViewWindow();
            void _GetCurrentInfo(); void _AddPropertySheetPages(); void _SaveViewState(); void _SelectItem();

            [return: MarshalAs(UnmanagedType.Interface)]
            object GetItemObject(uint uItem, ref Guid riid);
        }
    }
}
