using System.Text.Json.Serialization;

namespace MechrevoModeSwitcher.Models;

/// <summary>狂暴模式子类型：官方控制台分为高能狂暴（EXTREME）与静音狂暴（SILENT）。</summary>
public enum TurboSubMode
{
    HighEnergy = 0,
    Silent = 1
}

/// <summary>模式目标：内置模式忽略 ProfileIndex，自定义模式使用 0..4 档位索引，狂暴模式使用子类型。</summary>
public readonly record struct ModeTarget(
    OperatingMode Mode,
    int ProfileIndex = 0,
    TurboSubMode TurboMode = TurboSubMode.HighEnergy)
{
    [JsonIgnore]
    public bool IsCustom => Mode == OperatingMode.Customize;

    [JsonIgnore]
    public bool IsTurbo => Mode == OperatingMode.Turbo;

    /// <summary>性能高低：高能狂暴 &gt; 静音狂暴 &gt; 均衡 &gt; 全部自定义 &gt; 办公。</summary>
    [JsonIgnore]
    public int PerformanceRank => Mode switch
    {
        OperatingMode.Turbo => TurboMode == TurboSubMode.Silent ? 4 : 5,
        OperatingMode.Gaming => 3,
        OperatingMode.Customize => 2,
        OperatingMode.Office => 1,
        _ => 0
    };

    public bool MatchesBaseMode(int operatingMode, int customProfileIndex)
    {
        if (operatingMode != (int)Mode)
        {
            return false;
        }
        return !IsCustom || customProfileIndex == ProfileIndex;
    }

    public bool Matches(int operatingMode, int customProfileIndex, bool silentTurbo)
    {
        if (!MatchesBaseMode(operatingMode, customProfileIndex))
        {
            return false;
        }
        if (IsTurbo)
        {
            return silentTurbo == (TurboMode == TurboSubMode.Silent);
        }
        return true;
    }
}
