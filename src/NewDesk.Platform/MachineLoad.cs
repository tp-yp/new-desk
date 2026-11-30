using System.IO;
using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>
/// How busy the computer is, for the widgets board: processor use since the last reading, memory in use,
/// and the system drive's free space. Read only.
/// </summary>
public sealed class MachineLoad
{
    private ulong _idle, _total;

    /// <summary>Processor use in percent since the previous call (the first call gives 0).</summary>
    public int Processor()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return 0;
        var idleNow = idle.Value;
        var totalNow = kernel.Value + user.Value; // kernel time includes the idle time
        var idleDelta = idleNow - _idle;
        var totalDelta = totalNow - _total;
        var first = _total == 0;
        _idle = idleNow;
        _total = totalNow;
        if (first || totalDelta == 0) return 0;
        return (int)Math.Clamp(Math.Round(100.0 * (totalDelta - idleDelta) / totalDelta), 0, 100);
    }

    /// <summary>Memory in use: percent, and used / total bytes.</summary>
    public static (int Percent, ulong Used, ulong Total) Memory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0) return (0, 0, 0);
        return ((int)status.MemoryLoad, status.TotalPhys - status.AvailPhys, status.TotalPhys);
    }

    /// <summary>The drive Windows is on: free and total bytes, or null when it can't be read.</summary>
    public static (ulong Free, ulong Total)? SystemDrive()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.IsNullOrEmpty(root)) return null;
            var drive = new DriveInfo(root);
            return ((ulong)drive.AvailableFreeSpace, (ulong)drive.TotalSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
        public readonly ulong Value => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
