using System.Runtime.InteropServices;

namespace Aegis.Core.Tools;

/// <summary>
/// Launches UWP / Store / Game Pass apps the correct way — the Windows IApplicationActivationManager
/// COM API — by AppUserModelID. Unlike "explorer.exe shell:AppsFolder\&lt;AUMID&gt;" (which returns
/// success even when it silently no-ops, e.g. a Game Pass game that never comes up), this returns
/// the launched process ID and a real HRESULT, so we KNOW whether it actually started.
/// </summary>
internal static class UwpLauncher
{
    /// <summary>Activate by AUMID. Returns the new process id (>0) on success; throws on a failure HRESULT.</summary>
    public static uint Activate(string appUserModelId)
    {
        var mgr = (IApplicationActivationManager)new ApplicationActivationManager();
        var hr = mgr.ActivateApplication(appUserModelId, null, ActivateOptions.None, out var pid);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        return pid;
    }

    [Flags]
    private enum ActivateOptions { None = 0, DesignMode = 1, NoErrorUI = 2, NoSplashScreen = 4 }

    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    private class ApplicationActivationManager { }

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig] int ActivateApplication(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments,
            ActivateOptions options, out uint processId);

        [PreserveSig] int ActivateForFile(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            nint itemArray, [MarshalAs(UnmanagedType.LPWStr)] string? verb, out uint processId);

        [PreserveSig] int ActivateForProtocol(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            nint itemArray, out uint processId);
    }
}
