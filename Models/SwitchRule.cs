using System.Text.Json.Serialization;

namespace MechrevoModeSwitcher.Models;

/// <summary>一条自动切换规则：匹配进程/可执行文件，切换到目标模式。</summary>
public sealed class SwitchRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public string? ExePath { get; set; }
    public int TargetMode { get; set; } = (int)OperatingMode.Turbo;
    public int TargetProfileIndex { get; set; }
    public int TargetTurboMode { get; set; } = (int)TurboSubMode.HighEnergy;
    public bool Enabled { get; set; } = true;

    [JsonIgnore]
    public ModeTarget Target => new((OperatingMode)TargetMode, TargetProfileIndex, (TurboSubMode)TargetTurboMode);
}
