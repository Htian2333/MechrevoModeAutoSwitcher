using System.Diagnostics;
using System.Text;
using MechrevoModeSwitcher.Core;
using MechrevoModeSwitcher.Models;

namespace MechrevoModeSwitcher.Gcu;

/// <summary>只读自检入口（--probe）：读取 GCU 状态与自定义档目录，不切换模式、不写 GCU 配置。</summary>
public static class ProbeRunner
{
    public static async Task<int> RunAsync()
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch
        {
            // ignore
        }

        var lines = new List<string>();
        try
        {
            lines.Add("=== Mechrevo GCU 探测 ===");

            var catalog = new CustomProfileCatalog();
            catalog.Refresh();
            lines.Add($"GCU 配置目录: {(catalog.HasGcuConfig ? @"C:\Program Files\OEM\机械革命控制中心\AiStoneService\MyControlCenter" : "未找到")}");
            foreach (var p in catalog.Profiles)
            {
                lines.Add($"自定义[{p.Index}] {p.AliasName} ({p.InternalName}){(p.DataLoaded ? "" : " [无数据]")}: {p.DetailLine}");
            }

            using var gcu = new GcuClient();
            var connectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stateTcs = new TaskCompletionSource<GcuStateSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);

            gcu.ConnectionStateChanged += state =>
            {
                if (state == GcuConnectionState.Connected)
                {
                    connectedTcs.TrySetResult(true);
                }
            };
            gcu.StateChanged += snapshot => stateTcs.TrySetResult(snapshot);

            gcu.Start();
            var connected = await Task.WhenAny(connectedTcs.Task, Task.Delay(4000)).ConfigureAwait(false) == connectedTcs.Task;
            if (connected && gcu.ConnectionState == GcuConnectionState.Connected)
            {
                lines.Add("GCU MQTT 连接: 已连接 (127.0.0.1:13688)");
                try
                {
                    await gcu.RefreshStatusAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    lines.Add("请求 GETSTATUS 失败: " + ex.Message);
                }
                var got = await Task.WhenAny(stateTcs.Task, Task.Delay(3000)).ConfigureAwait(false) == stateTcs.Task;
                if (got)
                {
                    var s = await stateTcs.Task.ConfigureAwait(false);
                    var display = GcuDisplay.DisplayName(s, catalog.Profiles);
                    lines.Add($"当前模式: {display} (OperatingMode={s.OperatingMode}, CustomProfileIndex={s.CustomProfileIndex}, ProfileName={s.ProfileName})");
                    lines.Add($"状态: PL1={s.CpuPl1}W PL2={s.CpuPl2}W PL4={s.CpuPl4}W TCC={s.CpuTccOffset} TGP={s.GpuTgp}W DB={s.GpuDynamicBoost}W Table={s.FanTableName} Silent={s.Silent} Extreme={s.Extreme} 狂暴子模式支持={GcuProtocol.TurboSubModeSupported}");
                }
                else
                {
                    lines.Add("未在 3 秒内收到 Fan/Status");
                }
            }
            else
            {
                lines.Add("GCU MQTT 连接: 未连接");
            }

            lines.Add("探测完成：未切换模式。");
        }
        catch (Exception ex)
        {
            lines.Add("探测异常: " + ex);
        }

        var report = string.Join(Environment.NewLine, lines);
        try
        {
            Console.WriteLine(report);
        }
        catch
        {
            // WinExe 无控制台时忽略。
        }
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(Path.Combine(AppPaths.DataDir, "probe.txt"), report, Encoding.UTF8);
        }
        catch
        {
            // ignore
        }
        return 0;
    }
}
