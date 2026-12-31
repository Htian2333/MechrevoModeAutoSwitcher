using System.Text.Json;

namespace MechrevoModeSwitcher.Gcu;

/// <summary>Fan/Status 的不可变快照，仅保留本软件需要的关键字段。</summary>
public sealed record GcuStateSnapshot(
    int OperatingMode,
    int CustomProfileIndex,
    string ProfileName,
    string FanTableName,
    int CpuPl1,
    int CpuPl2,
    int CpuPl4,
    int CpuTccOffset,
    bool CpuTccOffsetSwitch,
    int GpuTgp,
    int GpuDynamicBoost,
    bool GpuDynamicBoostSwitch,
    int GpuCoreOffset,
    int GpuMemoryOffset,
    int GamingProfileIndex,
    int OfficeProfileIndex,
    int TurboProfileIndex,
    bool IsAmdPlatform,
    bool Silent,
    bool Extreme,
    DateTimeOffset UpdatedAt)
{
    public static readonly GcuStateSnapshot Empty = new(
        -1, -1, "", "", 0, 0, 0, 0, false, 0, 0, false, 0, 0, 0, 0, 0, false, false, false, DateTimeOffset.MinValue);

    public bool IsValid => OperatingMode >= 0;

    /// <summary>当前狂暴子模式是否为静音狂暴；否则为高能狂暴。</summary>
    public bool IsSilentTurbo => Silent;

    public bool SameContentAs(GcuStateSnapshot other) =>
        OperatingMode == other.OperatingMode &&
        CustomProfileIndex == other.CustomProfileIndex &&
        ProfileName == other.ProfileName &&
        FanTableName == other.FanTableName &&
        CpuPl1 == other.CpuPl1 &&
        CpuPl2 == other.CpuPl2 &&
        CpuPl4 == other.CpuPl4 &&
        CpuTccOffset == other.CpuTccOffset &&
        CpuTccOffsetSwitch == other.CpuTccOffsetSwitch &&
        GpuTgp == other.GpuTgp &&
        GpuDynamicBoost == other.GpuDynamicBoost &&
        GpuDynamicBoostSwitch == other.GpuDynamicBoostSwitch &&
        GpuCoreOffset == other.GpuCoreOffset &&
        GpuMemoryOffset == other.GpuMemoryOffset &&
        GamingProfileIndex == other.GamingProfileIndex &&
        OfficeProfileIndex == other.OfficeProfileIndex &&
        TurboProfileIndex == other.TurboProfileIndex &&
        IsAmdPlatform == other.IsAmdPlatform &&
        Silent == other.Silent &&
        Extreme == other.Extreme;
}

public static class GcuStateParser
{
    public static GcuStateSnapshot Parse(string json, DateTimeOffset now)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        return new GcuStateSnapshot(
            GetInt(root, "OperatingMode", -1),
            GetInt(root, "CustomProfileIndex", -1),
            GetString(root, "ProfileName"),
            GetString(root, "FAN_TableName"),
            GetInt(root, "CPU_PL1"),
            GetInt(root, "CPU_PL2"),
            GetInt(root, "CPU_PL4"),
            GetInt(root, "CPU_TccOffset"),
            GetBool(root, "CPU_TccOffsetSwitch"),
            GetInt(root, "GPU_ConfigurableTGPTarget"),
            GetInt(root, "GPU_DynamicBoost"),
            GetBool(root, "GPU_DynamicBoostSwitch"),
            GetInt(root, "GPU_CoreClockOffsetOC"),
            GetInt(root, "GPU_MemoryClockOffsetOC"),
            GetInt(root, "GamingProfileIndex"),
            GetInt(root, "OfficeProfileIndex"),
            GetInt(root, "TurboProfileIndex"),
            GetBool(root, "IsAMDPlatform"),
            GetBool(root, "Silent"),
            GetBool(root, "Extreme"),
            now);
    }

    private static string GetString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var prop))
        {
            return "";
        }
        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString() ?? "",
            JsonValueKind.Number => prop.ToString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => ""
        };
    }

    private static int GetInt(JsonElement root, string name, int fallback = 0)
    {
        if (!root.TryGetProperty(name, out var prop))
        {
            return fallback;
        }
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var n))
        {
            return n;
        }
        if (prop.ValueKind == JsonValueKind.String &&
            int.TryParse(prop.GetString(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return fallback;
    }

    private static bool GetBool(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var prop))
        {
            return false;
        }
        if (prop.ValueKind == JsonValueKind.True)
        {
            return true;
        }
        if (prop.ValueKind == JsonValueKind.False)
        {
            return false;
        }
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var n))
        {
            return n != 0;
        }
        if (prop.ValueKind == JsonValueKind.String)
        {
            var s = prop.GetString();
            return s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }
}
