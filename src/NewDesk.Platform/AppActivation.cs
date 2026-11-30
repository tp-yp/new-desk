using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>
/// Starts a Store (packaged) app by its app id through Windows' own activation service, the way
/// Windows' Start does. Unlike "explorer.exe shell:AppsFolder\…", it does not go through Explorer,
/// so it also works while NewDesk is the only shell.
/// </summary>
public static class AppActivation
{
    /// <summary>
    /// Starts the app in the background. Calls <paramref name="failed"/> (on a background thread) when
    /// Windows could not start it.
    /// </summary>
    public static void Start(string appUserModelId, string? arguments = null, Action? failed = null)
    {
        Task.Run(() =>
        {
            if (TryStart(appUserModelId, arguments)) return;
            failed?.Invoke();
        });
    }

    /// <summary>Starts the app now (waits until Windows answers). True when it started.</summary>
    public static bool TryStart(string appUserModelId, string? arguments = null)
    {
        try
        {
            var manager = (IApplicationActivationManager)new ApplicationActivationManager();
            var hr = manager.ActivateApplication(appUserModelId, arguments, 0, out var pid);
            Marshal.ReleaseComObject(manager);
            if (hr >= 0)
            {
                Log.Write($"Started {appUserModelId} (pid {pid}).");
                return true;
            }
            Log.Write($"Windows could not start {appUserModelId} (0x{hr:X8}).");
            return false;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            Log.Write($"Starting {appUserModelId} failed: {ex.Message}");
            return false;
        }
    }

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string? arguments, int options, out uint processId);

        [PreserveSig]
        int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, nint itemArray, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint processId);

        [PreserveSig]
        int ActivateForProtocol([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, nint itemArray, out uint processId);
    }

    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    private class ApplicationActivationManager;
}
