using System.Runtime.InteropServices;

namespace MechrevoModeSwitcher.Core;

/// <summary>
/// 反外挂兼容的进程监测访问：仅使用系统快照（Toolhelp32，不打开目标进程句柄）获取进程名/存在性/镜像路径；
/// 绝不使用 PROCESS_VM_READ / PROCESS_ALL_ACCESS，也不调用 Process.MainModule / Process.WaitForExitAsync，
/// 避免被 ACE 等反作弊判定为读取游戏进程内存。
/// </summary>
public static class SafeProcess
{
    private const uint Th32csSnapProcess = 0x00000002;
    private const uint Th32csSnapModule = 0x00000008;
    private const uint Th32csSnapModule32 = 0x00000010;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ModuleEntry32W
    {
        public uint dwSize;
        public uint th32ModuleID;
        public uint th32ProcessID;
        public uint GlblcntUsage;
        public uint ProccntUsage;
        public IntPtr modBaseAddr;
        public uint modBaseSize;
        public IntPtr hModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExePath;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Module32FirstW(IntPtr hSnapshot, ref ModuleEntry32W lpme);

    /// <summary>通过系统进程快照按 PID 取进程名（含 .exe，不打开目标进程句柄）。</summary>
    public static string? TryGetProcessName(int pid)
    {
        if (pid <= 0)
        {
            return null;
        }
        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == InvalidHandleValue)
        {
            return null;
        }
        try
        {
            var entry = new ProcessEntry32W { dwSize = (uint)Marshal.SizeOf<ProcessEntry32W>() };
            if (!Process32FirstW(snapshot, ref entry))
            {
                return null;
            }
            do
            {
                if (entry.th32ProcessID == (uint)pid)
                {
                    return string.IsNullOrWhiteSpace(entry.szExeFile) ? null : entry.szExeFile;
                }
            } while (Process32NextW(snapshot, ref entry));
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    public static bool IsProcessRunning(int pid)
    {
        return TryGetProcessName(pid) != null;
    }

    /// <summary>通过模块快照读取进程 exe 路径（仅用于用户主动打开进程选择器时的展示，不打开目标进程句柄）。</summary>
    public static string? TryGetImagePath(int pid)
    {
        if (pid <= 4)
        {
            return null;
        }
        var snapshot = CreateToolhelp32Snapshot(Th32csSnapModule | Th32csSnapModule32, (uint)pid);
        if (snapshot == IntPtr.Zero || snapshot == InvalidHandleValue)
        {
            return null;
        }
        try
        {
            var entry = new ModuleEntry32W { dwSize = (uint)Marshal.SizeOf<ModuleEntry32W>() };
            if (Module32FirstW(snapshot, ref entry) && !string.IsNullOrWhiteSpace(entry.szExePath))
            {
                return entry.szExePath;
            }
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    /// <summary>等待进程退出：仅轮询系统进程快照，不向目标进程申请任何句柄或权限。</summary>
    public static async Task WaitForExitAsync(int pid, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!IsProcessRunning(pid))
            {
                return;
            }
            await Task.Delay(300, ct).ConfigureAwait(false);
        }
    }
}
