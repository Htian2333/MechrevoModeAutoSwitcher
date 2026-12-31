using MechrevoModeSwitcher.Models;

namespace MechrevoModeSwitcher.Gcu;

public static class GcuDisplay
{
    public static string TurboLabel(bool silent) => silent ? "静音狂暴" : "高能狂暴";

    public static string ModeLabel(OperatingMode mode) => mode switch
    {
        OperatingMode.Office => "办公模式",
        OperatingMode.Gaming => "均衡模式",
        OperatingMode.Turbo => GcuProtocol.TurboSubModeSupported ? TurboLabel(false) : "狂暴模式",
        OperatingMode.Customize => "自定义模式",
        _ => "未知模式"
    };

    public static string DisplayName(ModeTarget target, IReadOnlyList<CustomProfileInfo> profiles)
    {
        if (target.Mode == OperatingMode.Turbo)
        {
            return GcuProtocol.TurboSubModeSupported
                ? TurboLabel(target.TurboMode == TurboSubMode.Silent)
                : "狂暴模式";
        }
        if (target.Mode != OperatingMode.Customize)
        {
            return ModeLabel(target.Mode);
        }
        var index = Math.Clamp(target.ProfileIndex, 0, 4);
        var alias = index < profiles.Count ? profiles[index].AliasName : null;
        return CustomName(alias, index);
    }

    public static string DisplayName(GcuStateSnapshot state, IReadOnlyList<CustomProfileInfo> profiles)
    {
        if (!state.IsValid)
        {
            return "未连接";
        }
        var mode = (OperatingMode)state.OperatingMode;
        if (mode == OperatingMode.Turbo)
        {
            return GcuProtocol.TurboSubModeSupported
                ? TurboLabel(state.IsSilentTurbo)
                : "狂暴模式";
        }
        if (mode != OperatingMode.Customize)
        {
            return ModeLabel(mode);
        }
        var index = Math.Clamp(state.CustomProfileIndex, 0, 4);
        var alias = index < profiles.Count ? profiles[index].AliasName : null;
        return CustomName(alias, index);
    }

    public static string CustomModeLabel(string? alias, int index)
    {
        var text = alias?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return $"自定义模式 {index + 1}";
        }
        if (text.StartsWith("自定义", StringComparison.Ordinal))
        {
            return text;
        }
        return $"自定义 · {text}";
    }

    private static string CustomName(string? alias, int index) => CustomModeLabel(alias, index);
}
