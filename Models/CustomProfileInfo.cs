namespace MechrevoModeSwitcher.Models;

/// <summary>自定义档快照：别名来自 CCUWinUI LocalSettings，数值来自 UserPofiles。</summary>
public sealed class CustomProfileInfo
{
    public int Index { get; init; }
    public string AliasName { get; init; } = "";
    public string InternalName { get; init; } = "";
    public bool DataLoaded { get; init; }
    public int CpuPl1 { get; init; }
    public int CpuPl2 { get; init; }
    public int CpuPl4 { get; init; }
    public bool CpuTccOffsetEnabled { get; init; }
    public int CpuTccOffset { get; init; }
    public int GpuTgp { get; init; }
    public int GpuDynamicBoost { get; init; }
    public int GpuCoreOffset { get; init; }
    public int GpuMemoryOffset { get; init; }
    public bool OverClockingEnabled { get; init; }
    public bool MemoryOverClockSwitch { get; init; }

    public string SummaryLine => DataLoaded
        ? $"PL {CpuPl1}/{CpuPl2}/{CpuPl4}W · TCC {CpuTccOffset} · TGP {GpuTgp}W · DB {GpuDynamicBoost}W"
        : "未读取到配置";

    public string DetailLine => DataLoaded
        ? $"PL1 {CpuPl1}W · PL2 {CpuPl2}W · PL4 {CpuPl4}W · TCC {CpuTccOffset}{(CpuTccOffsetEnabled ? "" : "(关)")} · " +
          $"TGP {GpuTgp}W · DB {GpuDynamicBoost}W · 超频 {(OverClockingEnabled ? "开" : "关")}"
        : "未读取到配置";
}
