using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>One program's sound in the volume mixer.</summary>
public sealed class AudioSession
{
    private readonly ISimpleAudioVolume _volume;

    internal AudioSession(ISimpleAudioVolume volume, uint processId, string name, string? exePath, bool isSystemSounds)
    {
        _volume = volume;
        ProcessId = processId;
        Name = name;
        ExePath = exePath;
        IsSystemSounds = isSystemSounds;
    }

    public uint ProcessId { get; }
    public string Name { get; }
    public string? ExePath { get; }
    public bool IsSystemSounds { get; }

    public float Level
    {
        get { try { _volume.GetMasterVolume(out var v); return v; } catch (COMException) { return 0; } }
        set { try { var g = Guid.Empty; _volume.SetMasterVolume(Math.Clamp(value, 0f, 1f), ref g); } catch (COMException ex) { Log.Write($"Audio: setting {Name} volume failed: {ex.Message}"); } }
    }

    public bool Muted
    {
        get { try { _volume.GetMute(out var m); return m; } catch (COMException) { return false; } }
        set { try { var g = Guid.Empty; _volume.SetMute(value, ref g); } catch (COMException ex) { Log.Write($"Audio: muting {Name} failed: {ex.Message}"); } }
    }
}

/// <summary>
/// The speakers' volume and the per-program mixer, through Windows' Core Audio API (the same one
/// Windows' own volume controls use). Volume and mute are changed, and which speakers or headphones Windows uses.
/// Every call catches its own errors: a missing or unplugged sound device must not take the bar down.
/// </summary>
public static class Audio
{
    private static IMMDeviceEnumerator? _enumerator;

    public readonly record struct Reading(float Level, bool Muted, string? DeviceName);

    private static IMMDevice? DefaultDevice()
    {
        try
        {
            // Made on a worker (MTA) thread: made on the UI thread, every call from the worker that reads the
            // volume would be sent back through the UI thread, and wait on it.
            _enumerator ??= Thread.CurrentThread.GetApartmentState() == ApartmentState.STA
                ? Task.Run(() => (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject()).GetAwaiter().GetResult()
                : (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            return _enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var device) == 0 ? device : null;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return null; // no speakers at all
        }
    }

    /// <summary>Speakers or headphones that can be used now.</summary>
    public sealed record Output(string Id, string Name, bool IsDefault);

    /// <summary>The connected speakers and headphones. Called from a worker thread.</summary>
    public static List<Output> Outputs()
    {
        var result = new List<Output>();
        try
        {
            string? current = null;
            if (DefaultDevice() is { } device) device.GetId(out current);
            if (_enumerator is null || _enumerator.EnumAudioEndpoints(0 /* eRender */, 1 /* DEVICE_STATE_ACTIVE */, out var devices) != 0) return result;
            devices.GetCount(out var count);
            for (var i = 0; i < count; i++)
            {
                if (devices.Item(i, out var item) != 0 || item.GetId(out var id) != 0) continue;
                result.Add(new Output(id, FriendlyName(item) ?? id, id == current));
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            Log.Write($"Audio: reading the devices failed: {ex.Message}");
        }
        return result;
    }

    /// <summary>Whether this Windows has the call that chooses the speakers (for the self-check).</summary>
    public static bool CanChoose()
    {
        try { return new PolicyConfigComObject() is IPolicyConfig; }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { return false; }
    }

    /// <summary>
    /// Makes these the speakers Windows uses, for everything (as choosing them in Windows' quick settings does).
    /// Windows has no published call for it; this is the one its own sound settings use, the same since Windows 7.
    /// </summary>
    public static bool UseOutput(string id)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigComObject();
            var done = true;
            for (var role = 0; role <= 2; role++) // sounds, music and films, calls
                done &= policy.SetDefaultEndpoint(id, role) == 0;
            Log.Write(done ? "Audio: another output device was chosen." : "Audio: Windows refused the output device.");
            return done;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            Log.Write($"Audio: choosing the output device failed: {ex.Message}");
            return false;
        }
    }

    private static IAudioEndpointVolume? EndpointVolume(IMMDevice device)
    {
        var iid = typeof(IAudioEndpointVolume).GUID;
        return device.Activate(ref iid, 0x17 /* CLSCTX_ALL */, 0, out var o) == 0 ? o as IAudioEndpointVolume : null;
    }

    /// <summary>The default speakers right now, or null when there are none.</summary>
    public static Reading? Read(bool withName = false)
    {
        try
        {
            if (DefaultDevice() is not { } device || EndpointVolume(device) is not { } volume) return null;
            volume.GetMasterVolumeLevelScalar(out var level);
            volume.GetMute(out var muted);
            return new Reading(level, muted, withName ? FriendlyName(device) : null);
        }
        catch (COMException)
        {
            return null;
        }
    }

    public static void SetLevel(float level)
    {
        try
        {
            if (DefaultDevice() is not { } device || EndpointVolume(device) is not { } volume) return;
            var g = Guid.Empty;
            volume.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref g);
            // Like Windows: moving the slider up un-mutes.
            volume.GetMute(out var muted);
            if (muted && level > 0) volume.SetMute(false, ref g);
        }
        catch (COMException ex)
        {
            Log.Write($"Audio: setting the volume failed: {ex.Message}");
        }
    }

    public static void SetMute(bool mute)
    {
        try
        {
            if (DefaultDevice() is not { } device || EndpointVolume(device) is not { } volume) return;
            var g = Guid.Empty;
            volume.SetMute(mute, ref g);
        }
        catch (COMException ex)
        {
            Log.Write($"Audio: muting failed: {ex.Message}");
        }
    }

    /// <summary>Programs that currently have sound on the default speakers (the mixer).</summary>
    public static List<AudioSession> Sessions()
    {
        var result = new List<AudioSession>();
        try
        {
            if (DefaultDevice() is not { } device) return result;
            var iid = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref iid, 0x17, 0, out var o) != 0 || o is not IAudioSessionManager2 manager) return result;
            manager.GetSessionEnumerator(out var sessions);
            sessions.GetCount(out var count);
            var seen = new HashSet<uint>();
            for (var i = 0; i < count; i++)
            {
                sessions.GetSession(i, out var control);
                if (control is not IAudioSessionControl2 control2) continue;
                control2.GetState(out var state);
                if (state == 2 /* expired */) continue;
                control2.GetProcessId(out var pid);
                var system = control2.IsSystemSoundsSession() == 0;
                if (!system && !seen.Add(pid)) continue; // one row per program
                if (control is not ISimpleAudioVolume volume) continue;
                control2.GetDisplayName(out var display);
                var (name, path) = ProcessInfo(pid);
                if (!string.IsNullOrWhiteSpace(display) && !display.StartsWith('@')) name = display;
                result.Add(new AudioSession(volume, pid, name, path, system));
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            Log.Write($"Audio: reading the mixer failed: {ex.Message}");
        }
        return result;
    }

    private static (string Name, string? Path) ProcessInfo(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            string? path = null;
            try { path = p.MainModule?.FileName; } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            string? description = null;
            if (path is not null)
            {
                try { description = FileVersionInfo.GetVersionInfo(path).FileDescription; } catch (FileNotFoundException) { }
            }
            return (string.IsNullOrWhiteSpace(description) ? p.ProcessName : description!, path);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return ($"#{pid}", null);
        }
    }

    private static string? FriendlyName(IMMDevice device)
    {
        try
        {
            if (device.OpenPropertyStore(0 /* STGM_READ */, out var store) != 0) return null;
            var key = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
            if (store.GetValue(ref key, out var value) != 0) return null;
            try
            {
                return value.Type == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.Pointer) : null;
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }
        catch (COMException)
        {
            return null;
        }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);
}

#pragma warning disable SYSLIB1096 // classic COM interop is fine here: the shell is Windows-only and not trimmed

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumeratorComObject;

[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey
{
    public Guid Format;
    public int Id;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropVariant
{
    public ushort Type;
    public ushort Reserved1, Reserved2, Reserved3;
    public nint Pointer;
    public nint Pointer2;
}

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int Item(int index, out IMMDevice device);
}

[ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
internal class PolicyConfigComObject;

/// <summary>Only <see cref="SetDefaultEndpoint"/> is used; the ones before it only hold their places.</summary>
[ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfig
{
    [PreserveSig] int GetMixFormat();
    [PreserveSig] int GetDeviceFormat();
    [PreserveSig] int ResetDeviceFormat();
    [PreserveSig] int SetDeviceFormat();
    [PreserveSig] int GetProcessingPeriod();
    [PreserveSig] int SetProcessingPeriod();
    [PreserveSig] int GetShareMode();
    [PreserveSig] int SetShareMode();
    [PreserveSig] int GetPropertyValue();
    [PreserveSig] int SetPropertyValue();
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
}

[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetAt(int index, out PropertyKey key);
    [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    void RegisterControlChangeNotify(nint notify);
    void UnregisterControlChangeNotify(nint notify);
    void GetChannelCount(out uint count);
    void SetMasterVolumeLevel(float levelDb, ref Guid context);
    void SetMasterVolumeLevelScalar(float level, ref Guid context);
    void GetMasterVolumeLevel(out float levelDb);
    void GetMasterVolumeLevelScalar(out float level);
    void SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
    void SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
    void GetChannelVolumeLevel(uint channel, out float levelDb);
    void GetChannelVolumeLevelScalar(uint channel, out float level);
    void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
    void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    void GetAudioSessionControl(nint sessionGuid, uint flags, out nint control);
    void GetSimpleAudioVolume(nint sessionGuid, uint flags, out nint volume);
    void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
    void GetCount(out int count);
    void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
}

[ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
    // IAudioSessionControl
    void GetState(out int state);
    void GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
    void SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid context);
    void GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
    void SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid context);
    void GetGroupingParam(out Guid grouping);
    void SetGroupingParam(ref Guid grouping, ref Guid context);
    void RegisterAudioSessionNotification(nint events);
    void UnregisterAudioSessionNotification(nint events);
    // IAudioSessionControl2
    void GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
    void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
    void GetProcessId(out uint pid);
    [PreserveSig] int IsSystemSoundsSession();
}

[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISimpleAudioVolume
{
    void SetMasterVolume(float level, ref Guid context);
    void GetMasterVolume(out float level);
    void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
    void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}

#pragma warning restore SYSLIB1096
