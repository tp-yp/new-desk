using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>Battery and power source, read from Windows (GetSystemPowerStatus). Read only.</summary>
public static partial class PowerStatus
{
    public readonly record struct Reading(bool HasBattery, bool OnAcPower, byte Percent, bool BatterySaver, int SecondsLeft);

    public static Reading? Read()
    {
        if (!GetSystemPowerStatus(out var s)) return null;
        var hasBattery = (s.BatteryFlag & 128) == 0 && s.BatteryFlag != 255;
        return new Reading(hasBattery, s.ACLineStatus == 1, s.BatteryLifePercent, (s.SystemStatusFlag & 1) != 0, unchecked((int)s.BatteryLifeTime));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SystemPowerStatus status);
}
