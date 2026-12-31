using System.Runtime.InteropServices;
using MechrevoModeSwitcher;

namespace MechrevoModeSwitcher.Core;

/// <summary>
/// 启动最早阶段把进程默认 CPU Sets 与主线程限制到 E-core（EfficiencyClass 最大的一类），
/// 并开启 EcoQoS 与低于正常的优先级；任何一步失败静默降级。
/// </summary>
public static class CpuPlacement
{
    private const int ProcessPowerThrottling = 4;
    private const uint ProcessPowerThrottlingExecutionSpeed = 0x1;
    private const uint BelowNormalPriorityClass = 0x00004000;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemCpuSetInformation(
        IntPtr information, uint bufferLength, out uint returnedLength, IntPtr process, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessDefaultCpuSets(IntPtr process, uint[] cpuSetIds, uint cpuSetIdCount);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetThreadSelectedCpuSets(IntPtr thread, uint[] cpuSetIds, uint cpuSetIdCount);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr process, int infoClass, ref ProcessPowerThrottlingState state, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(IntPtr process, uint priorityClass);

    public static bool Apply()
    {
        var affinityApplied = false;
        try
        {
            affinityApplied = ApplyEfficiencyCoreAffinity();
        }
        catch (Exception ex)
        {
            Logger.Warn("E-core 亲和性设置失败（已降级）: " + ex.Message);
        }

        try
        {
            var state = new ProcessPowerThrottlingState
            {
                Version = 1,
                ControlMask = ProcessPowerThrottlingExecutionSpeed,
                StateMask = ProcessPowerThrottlingExecutionSpeed
            };
            SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, Marshal.SizeOf<ProcessPowerThrottlingState>());
            SetPriorityClass(GetCurrentProcess(), BelowNormalPriorityClass);
        }
        catch
        {
            // 忽略。
        }

        return affinityApplied;
    }

    private static bool ApplyEfficiencyCoreAffinity()
    {
        GetSystemCpuSetInformation(IntPtr.Zero, 0, out var required, IntPtr.Zero, 0);
        if (required == 0)
        {
            return false;
        }

        var buffer = Marshal.AllocHGlobal((int)required);
        try
        {
            if (!GetSystemCpuSetInformation(buffer, required, out var returned, IntPtr.Zero, 0) || returned == 0)
            {
                return false;
            }

            var sets = new List<(uint Id, byte Efficiency)>();
            var offset = 0;
            var length = (int)returned;
            while (offset + 8 <= length)
            {
                var size = Marshal.ReadInt32(buffer, offset);
                if (size < 24 || offset + size > length)
                {
                    break;
                }
                var type = Marshal.ReadInt32(buffer, offset + 4); // 0 = CpuSetInformation
                if (type == 0)
                {
                    var id = unchecked((uint)Marshal.ReadInt32(buffer, offset + 8));
                    var efficiency = Marshal.ReadByte(buffer, offset + 18);
                    sets.Add((id, efficiency));
                }
                offset += size;
            }

            if (sets.Count == 0)
            {
                return false;
            }

            var maxEfficiency = sets.Max(s => s.Efficiency);
            if (maxEfficiency == 0)
            {
                // 无混合架构或全部同类，不限制。
                return false;
            }

            var preferredIds = sets.Where(s => s.Efficiency == maxEfficiency).Select(s => s.Id).Distinct().ToArray();
            if (preferredIds.Length == 0)
            {
                return false;
            }

            var process = GetCurrentProcess();
            var thread = GetCurrentThread();
            var okProcess = SetProcessDefaultCpuSets(process, preferredIds, (uint)preferredIds.Length);
            var okThread = SetThreadSelectedCpuSets(thread, preferredIds, (uint)preferredIds.Length);
            Logger.Info($"E-core 放置: 全部 {sets.Count} 核, EfficiencyClass={maxEfficiency} 共 {preferredIds.Length} 核, " +
                        $"process={okProcess}, thread={okThread}");
            return okProcess || okThread;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
