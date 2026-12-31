using System.Text.Json.Serialization;

namespace MechrevoModeSwitcher.Models;

/// <summary>持久化配置；默认无规则，未添加规则前不会触发任何模式切换。</summary>
public sealed class AppSettings
{
    public bool AutoSwitchEnabled { get; set; } = true;
    public bool NotificationsEnabled { get; set; } = true;
    /// <summary>通知完整展示停留时长（毫秒）：1000/1500/2000/3000/5000，默认 1500。</summary>
    public int NotificationHoldMs { get; set; } = 1500;
    public bool StartWithWindows { get; set; } = true;
    /// <summary>在“选择运行中的软件”中屏蔽系统相关进程（Windows 系统进程/路径与黑名单）。</summary>
    public bool FilterSystemProcesses { get; set; } = true;
    public int DefaultMode { get; set; } = (int)OperatingMode.Customize;
    public int DefaultProfileIndex { get; set; } = 0;
    public int DefaultTurboMode { get; set; } = (int)TurboSubMode.HighEnergy;
    public bool DefaultNoAction { get; set; } = false;
    /// <summary>自动切换因电池供电被锁定关闭（插电后自动恢复开启）。</summary>
    public bool PowerLockedOff { get; set; } = false;
    public int EnterDebounceMs { get; set; } = 500;
    public int RevertDelayMs { get; set; } = 1000;
    public List<SwitchRule> Rules { get; set; } = new();

    [JsonIgnore]
    public ModeTarget DefaultTarget =>
        new((OperatingMode)DefaultMode, DefaultProfileIndex, (TurboSubMode)DefaultTurboMode);
}
