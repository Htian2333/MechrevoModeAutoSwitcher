namespace MechrevoModeSwitcher.Models;

/// <summary>预设规则文件：包含回退档与关联软件规则，用于导出/导入。</summary>
public sealed class RulePreset
{
    public int Version { get; set; } = 1;
    public int DefaultMode { get; set; } = (int)OperatingMode.Customize;
    public int DefaultProfileIndex { get; set; }
    public int DefaultTurboMode { get; set; } = (int)TurboSubMode.HighEnergy;
    public bool DefaultNoAction { get; set; }
    public List<SwitchRule> Rules { get; set; } = new();
}
