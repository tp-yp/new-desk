using System.Runtime.InteropServices;

namespace NewDesk.Platform;

/// <summary>Small facts about processes and the user's input, for telling apart what the user asked for.</summary>
public static partial class ProcessFacts
{
    /// <summary>The process that owns a window.</summary>
    public static uint ProcessOf(nint hwnd)
    {
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        return pid;
    }

    /// <summary>How long ago the user last pressed a key, clicked or moved the mouse.</summary>
    public static TimeSpan SinceLastInput()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.MaxValue;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time));
    }

    /// <summary>The parent of a process (its id and program name), or (0, "") when unknown.</summary>
    public static (uint Id, string Name) ParentOf(uint pid)
    {
        var snapshot = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snapshot == -1 || snapshot == 0) return (0, "");
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            uint parent = 0;
            var names = new Dictionary<uint, string>();
            if (Process32First(snapshot, ref entry))
            {
                do
                {
                    names[entry.ProcessId] = entry.ExeFile;
                    if (entry.ProcessId == pid) parent = entry.ParentProcessId;
                } while (Process32Next(snapshot, ref entry));
            }
            return (parent, parent != 0 && names.TryGetValue(parent, out var name) ? name : "");
        }
        finally { CloseHandle(snapshot); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { public uint Size; public uint Time; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public nint DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInputInfo info);

    [LibraryImport("kernel32.dll")]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint pid);

#pragma warning disable SYSLIB1054 // the struct has a string
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
    private static extern bool Process32First(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
    private static extern bool Process32Next(nint snapshot, ref ProcessEntry entry);
#pragma warning restore SYSLIB1054

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
