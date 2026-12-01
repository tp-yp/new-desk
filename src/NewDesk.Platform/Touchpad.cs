using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>
/// Reads the fingers on a precision touchpad (the kind Windows' touchpad gestures need) through Windows'
/// standard "raw input": each report the touchpad sends is read alongside the normal mouse movement, which
/// is not changed. Used only while NewDesk is the only shell, to do the three- and four-finger gestures
/// Explorer does. No driver, no admin rights; if the touchpad can't be read, nothing happens.
/// </summary>
public sealed partial class Touchpad
{
    private const ushort PageDigitizer = 0x0D, PageGeneric = 0x01;
    private const ushort UsageTouchPad = 0x05, UsageTipSwitch = 0x42, UsageContactId = 0x51, UsageContactCount = 0x54, UsageX = 0x30, UsageY = 0x31;
    private const uint RIDEV_INPUTSINK = 0x100, RID_INPUT = 0x10000003, RIM_TYPEHID = 2, RIDI_PREPARSEDDATA = 0x20000005;
    private const int HidP_Input = 0, HIDP_STATUS_SUCCESS = 0x00110000;

    /// <summary>Where each finger is (0..1 across and down the pad), for every full report of the pad.</summary>
    public event Action<IReadOnlyList<(double X, double Y)>>? Frame;

    private readonly Dictionary<nint, Device> _devices = [];
    private readonly Dictionary<int, (double X, double Y)> _contacts = [];
    private int _expected;
    private int _received;

    /// <summary>Asks Windows to send this window the touchpad's reports, also while another window is in front.</summary>
    public static bool Register(nint hwnd)
    {
        var device = new RawInputDevice { UsagePage = PageDigitizer, Usage = UsageTouchPad, Flags = RIDEV_INPUTSINK, Target = hwnd };
        var ok = RegisterRawInputDevices([device], 1, (uint)Marshal.SizeOf<RawInputDevice>());
        Log.Write(ok ? "Touchpad: listening for gestures." : $"Touchpad: could not listen (error {Marshal.GetLastPInvokeError()}).");
        return ok;
    }

    /// <summary>Call for WM_INPUT with its lParam.</summary>
    public unsafe void OnInput(nint rawInput)
    {
        uint size = 0;
        var headerSize = (uint)Marshal.SizeOf<RawInputHeader>();
        GetRawInputData(rawInput, RID_INPUT, null, ref size, headerSize);
        if (size == 0 || size > 64 * 1024) return;
        var buffer = new byte[size];
        fixed (byte* data = buffer)
        {
            if (GetRawInputData(rawInput, RID_INPUT, data, ref size, headerSize) != size) return;
            var header = *(RawInputHeader*)data;
            if (header.Type != RIM_TYPEHID) return;
            var hid = data + headerSize;
            var reportSize = *(uint*)hid;
            var count = *(uint*)(hid + 4);
            var reports = hid + 8;
            if (DeviceFor(header.Device) is not { } device) return;
            for (uint i = 0; i < count; i++) Read(device, reports + i * reportSize, reportSize);
        }
    }

    private unsafe void Read(Device device, byte* report, uint length)
    {
        // A frame can come in several reports ("hybrid" touchpads): the first carries the number of fingers.
        if (GetValue(device, PageDigitizer, 0, UsageContactCount, report, length) is { } contactCount && contactCount > 0)
        {
            _expected = (int)contactCount;
            _received = 0;
            _contacts.Clear();
        }
        foreach (var finger in device.Fingers)
        {
            if (_received >= _expected) break;
            if (GetValue(device, PageGeneric, finger.Link, UsageX, report, length) is not { } x
                || GetValue(device, PageGeneric, finger.Link, UsageY, report, length) is not { } y) continue;
            var id = (int)(GetValue(device, PageDigitizer, finger.Link, UsageContactId, report, length) ?? (uint)finger.Link);
            _received++;
            if (IsTouching(device, finger.Link, report, length))
                _contacts[id] = ((x - finger.MinX) / (double)Math.Max(1, finger.MaxX - finger.MinX),
                                 (y - finger.MinY) / (double)Math.Max(1, finger.MaxY - finger.MinY));
        }
        if (_received >= _expected)
        {
            Frame?.Invoke(_contacts.Values.ToList());
            _expected = 0;
            _received = 0;
            _contacts.Clear();
        }
    }

    private static unsafe bool IsTouching(Device device, ushort link, byte* report, uint length)
    {
        var usages = stackalloc ushort[16];
        uint count = 16;
        if (HidP_GetUsages(HidP_Input, PageDigitizer, link, usages, ref count, device.Preparsed, report, length) != HIDP_STATUS_SUCCESS) return true;
        for (var i = 0; i < count; i++) if (usages[i] == UsageTipSwitch) return true;
        return false;
    }

    private static unsafe uint? GetValue(Device device, ushort page, ushort link, ushort usage, byte* report, uint length) =>
        HidP_GetUsageValue(HidP_Input, page, link, usage, out var value, device.Preparsed, report, length) == HIDP_STATUS_SUCCESS ? value : null;

    private sealed class Device
    {
        public nint Preparsed;
        public List<Finger> Fingers = [];
    }

    private readonly record struct Finger(ushort Link, int MinX, int MaxX, int MinY, int MaxY);

    /// <summary>The touchpad's description (where each finger's X and Y are in its reports), read once.</summary>
    private unsafe Device? DeviceFor(nint handle)
    {
        if (_devices.TryGetValue(handle, out var known)) return known.Fingers.Count > 0 ? known : null;
        var device = new Device();
        _devices[handle] = device;
        uint size = 0;
        GetRawInputDeviceInfo(handle, RIDI_PREPARSEDDATA, null, ref size);
        if (size == 0) return null;
        device.Preparsed = Marshal.AllocHGlobal((int)size);
        if (GetRawInputDeviceInfo(handle, RIDI_PREPARSEDDATA, (void*)device.Preparsed, ref size) == unchecked((uint)-1)) return null;
        if (HidP_GetCaps(device.Preparsed, out var caps) != HIDP_STATUS_SUCCESS || caps.NumberInputValueCaps == 0) return null;
        var valueCaps = new HidpValueCaps[caps.NumberInputValueCaps];
        var count = caps.NumberInputValueCaps;
        fixed (HidpValueCaps* p = valueCaps)
            if (HidP_GetValueCaps(HidP_Input, p, ref count, device.Preparsed) != HIDP_STATUS_SUCCESS) return null;
        foreach (var group in valueCaps.Take(count).Where(c => c.UsagePage == PageGeneric).GroupBy(c => c.LinkCollection))
        {
            var x = group.FirstOrDefault(c => UsageOf(c) == UsageX);
            var y = group.FirstOrDefault(c => UsageOf(c) == UsageY);
            if (UsageOf(x) != UsageX || UsageOf(y) != UsageY) continue;
            device.Fingers.Add(new Finger(group.Key, x.LogicalMin, x.LogicalMax, y.LogicalMin, y.LogicalMax));
        }
        Log.Write($"Touchpad: {device.Fingers.Count} finger slot(s) found.");
        return device.Fingers.Count > 0 ? device : null;
    }

    /// <summary>The usage (NotRange.Usage shares its place with Range.UsageMin).</summary>
    private static ushort UsageOf(HidpValueCaps c) => c.UsageMin;

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type;
        public uint Size;
        public nint Device;
        public nint WParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct HidpCaps
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        public fixed ushort Reserved[17];
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
            NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
            NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    /// <summary>HIDP_VALUE_CAPS (72 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct HidpValueCaps
    {
        public ushort UsagePage;
        public byte ReportID;
        public byte IsAlias;
        public ushort BitField;
        public ushort LinkCollection;
        public ushort LinkUsage;
        public ushort LinkUsagePage;
        public byte IsRange;
        public byte IsStringRange;
        public byte IsDesignatorRange;
        public byte IsAbsolute;
        public byte HasNull;
        public byte Reserved;
        public ushort BitSize;
        public ushort ReportCount;
        public ushort Reserved2a, Reserved2b, Reserved2c, Reserved2d, Reserved2e;
        public uint UnitsExp;
        public uint Units;
        public int LogicalMin, LogicalMax;
        public int PhysicalMin, PhysicalMax;
        // Range / NotRange union: UsageMin is Usage when IsRange is 0.
        public ushort UsageMin, UsageMax;
        public ushort StringMin, StringMax;
        public ushort DesignatorMin, DesignatorMax;
        public ushort DataIndexMin, DataIndexMax;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterRawInputDevices([In] RawInputDevice[] devices, uint count, uint size);

    [LibraryImport("user32.dll")]
    private static unsafe partial uint GetRawInputData(nint rawInput, uint command, void* data, ref uint size, uint headerSize);

    [LibraryImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")]
    private static unsafe partial uint GetRawInputDeviceInfo(nint device, uint command, void* data, ref uint size);

    [LibraryImport("hid.dll")]
    private static partial int HidP_GetCaps(nint preparsed, out HidpCaps caps);

    [LibraryImport("hid.dll")]
    private static unsafe partial int HidP_GetValueCaps(int reportType, HidpValueCaps* caps, ref ushort length, nint preparsed);

    [LibraryImport("hid.dll")]
    private static unsafe partial int HidP_GetUsageValue(int reportType, ushort page, ushort link, ushort usage, out uint value, nint preparsed, byte* report, uint length);

    [LibraryImport("hid.dll")]
    private static unsafe partial int HidP_GetUsages(int reportType, ushort page, ushort link, ushort* usages, ref uint length, nint preparsed, byte* report, uint length2);
}
