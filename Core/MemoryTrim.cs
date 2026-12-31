using System.Runtime.InteropServices;

namespace MechrevoModeSwitcher.Core;

/// <summary>空闲时压缩工作集，保证常驻内存远低于 150MB。</summary>
public static class MemoryTrim
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimumWorkingSetSize, IntPtr maximumWorkingSetSize);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    private static readonly object Gate = new();

    public static void Trim()
    {
        lock (Gate)
        {
            try
            {
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
            }
            catch
            {
                // 忽略。
            }
        }
    }
}
