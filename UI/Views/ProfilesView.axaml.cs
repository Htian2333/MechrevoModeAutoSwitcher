using Avalonia.Controls;
using Avalonia.Input;
using MechrevoModeSwitcher.Gcu;
using MechrevoModeSwitcher.Models;

namespace MechrevoModeSwitcher.UI.Views;

public partial class ProfilesView : UserControl
{
    private sealed class ProfileCardView
    {
        public int Index { get; init; }
        public string Title { get; init; } = "";
        public bool IsCurrent { get; init; }
    }

    public event Action<int>? ProfileSelected;

    public ProfilesView()
    {
        InitializeComponent();
    }

    public void Begin(IReadOnlyList<CustomProfileInfo> profiles, GcuStateSnapshot state)
    {
        var views = new List<ProfileCardView>();
        foreach (var p in profiles)
        {
            var isCurrent = state.IsValid && state.OperatingMode == (int)OperatingMode.Customize &&
                            state.CustomProfileIndex == p.Index;
            views.Add(new ProfileCardView
            {
                Index = p.Index,
                Title = $"{p.Index + 1}. {p.AliasName}",
                IsCurrent = isCurrent
            });
        }
        ProfilesList.ItemsSource = views;
    }

    private void ProfileCard_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control control || control.Tag == null)
        {
            return;
        }
        int index;
        try
        {
            index = Convert.ToInt32(control.Tag);
        }
        catch
        {
            return;
        }
        ProfileSelected?.Invoke(index);
    }
}
