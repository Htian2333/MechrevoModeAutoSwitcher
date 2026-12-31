using Avalonia.Controls;
using MechrevoModeSwitcher.Models;

namespace MechrevoModeSwitcher.UI.Views;

public partial class ProfileDetailView : UserControl
{
    public ProfileDetailView()
    {
        InitializeComponent();
    }

    public void Begin(CustomProfileInfo profile, bool isCurrent)
    {
        NameText.Text = $"{profile.Index + 1}. {profile.AliasName}";
        InternalText.Text = $"自定义配置 {profile.Index + 1}";
        CurrentBadge.IsVisible = isCurrent;
        EmptyCard.IsVisible = !profile.DataLoaded;
        Sections.IsVisible = profile.DataLoaded;

        if (!profile.DataLoaded)
        {
            return;
        }

        Pl1Text.Text = $"{profile.CpuPl1} W";
        Pl2Text.Text = $"{profile.CpuPl2} W";
        Pl4Text.Text = $"{profile.CpuPl4} W";
        TccText.Text = profile.CpuTccOffsetEnabled ? $"{profile.CpuTccOffset} ℃" : "已关闭";
        TgpText.Text = $"{profile.GpuTgp} W";
        DbText.Text = $"{profile.GpuDynamicBoost} W";
        CoreOffsetText.Text = profile.GpuCoreOffset.ToString("+0;-0;0") + " MHz";
        MemoryOffsetText.Text = profile.GpuMemoryOffset.ToString("+0;-0;0") + " MHz";
    }
}
