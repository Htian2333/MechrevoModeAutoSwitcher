using System.Text.Json;
using MechrevoModeSwitcher.Models;

namespace MechrevoModeSwitcher.Gcu;

/// <summary>
/// GCU 本地 MQTT 协议常量与只读/切档载荷构造。
/// 仅允许：只读命令、四个 OPERATING_*_MODE、LCHWOC/Control 伴随消息，
/// 以及本机型狂暴子模式切换（高能狂暴 / 静音狂暴，与官方控制台一致的两个固定载荷）。
/// 禁止修改自定义档与风扇曲线等任何 SET_*/RESTORE_* 命令。
/// </summary>
public static class GcuProtocol
{
    public const string Host = "127.0.0.1";
    public const int Port = 13688;

    public const string TopicSystemControl = "System/Control";
    public const string TopicFanControl = "Fan/Control";
    public const string TopicFanStatus = "Fan/Status";
    public const string TopicLchwocControl = "LCHWOC/Control";
    public const string TopicLchwocStatus = "LCHWOC/Status";

    public const string SystemOnJson = "{\"Action\":\"System_ON\"}";
    public const string GetStatusJson = "{\"Action\":\"GETSTATUS\"}";

    /// <summary>本机型是否支持狂暴子模式（高能狂暴 / 静音狂暴），依据 OEM 能力注册表。</summary>
    public static readonly bool TurboSubModeSupported = DetectTurboSubModeSupport();

    public static readonly (string ClientId, string User, string Password)[] ClientSlots =
    {
        ("UWPClient_2", "UWPClient_User_2", "UWPClient_Pwd888881772688_2"),
        ("UWPClient_3", "UWPClient_User_3", "UWPClient_Pwd888881772688_3")
    };

    public static string ModeAction(OperatingMode mode) => mode switch
    {
        OperatingMode.Office => "OPERATING_OFFICE_MODE",
        OperatingMode.Gaming => "OPERATING_GAMING_MODE",
        OperatingMode.Turbo => "OPERATING_TURBO_MODE",
        OperatingMode.Customize => "OPERATING_CUSTOM_MODE",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static IReadOnlyList<(string Topic, string Json)> BuildModeSwitchPayloads(ModeTarget target)
    {
        var profileIndex = target.IsCustom ? Math.Clamp(target.ProfileIndex, 0, 4) : 0;
        var fanPayload = JsonSerializer.Serialize(new
        {
            Action = ModeAction(target.Mode),
            ProfileIndex = profileIndex
        });

        var overclockPayload = target.IsCustom
            ? "{\"IsCustomRun\":true}"
            : JsonSerializer.Serialize(new { IsNormalRun = (int)target.Mode });

        return new[]
        {
            (TopicFanControl, fanPayload),
            (TopicLchwocControl, overclockPayload)
        };
    }

    /// <summary>狂暴子模式切换载荷（与官方 CCUWinUI TturboSubModeSwitchCommand 一致）。</summary>
    public static (string Topic, string Json) BuildTurboSubModePayload(TurboSubMode subMode)
    {
        var json = subMode == TurboSubMode.Silent
            ? JsonSerializer.Serialize(new { Action = "SET_CPU_CORE_OFFSET_SILENT", SILENT = 1 })
            : JsonSerializer.Serialize(new { Action = "SET_CPU_CORE_OFFSET_EXTREME", EXTREME = 1 });
        return (TopicFanControl, json);
    }

    private static bool DetectTurboSubModeSupport()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\OEM\GamingCenter2\ItemSupport");
            if (key == null)
            {
                return false;
            }
            var raw = key.GetValue("IsTurboSubModeSupport");
            if (raw is int value)
            {
                return value == 1;
            }
            if (raw != null && int.TryParse(raw.ToString(), out var parsed))
            {
                return parsed == 1;
            }
            return key.GetValue("SilentPerformanceModeSwitch") != null;
        }
        catch
        {
            return false;
        }
    }
}
