using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace MechrevoModeSwitcher.UI.Views;

public partial class SettingsView : UserControl
{
    private sealed class HoldOption
    {
        public int Ms { get; init; }
        public string Label { get; init; } = "";
        public override string ToString() => Label;
    }

    private static readonly HoldOption[] HoldOptions = BuildHoldOptions();
    private bool _loading;

    public event Action<bool>? NotificationsChanged;
    public event Action<bool>? StartupChanged;
    public event Action<bool>? FilterSystemProcessesChanged;
    public event Action<int>? NotificationHoldChanged;
    public event Action? ProfilesRequested;
    public event Action? ExportRulesRequested;
    public event Action? ImportRulesRequested;

    public SettingsView()
    {
        InitializeComponent();
        HoldCombo.ItemsSource = HoldOptions;
    }

    private static HoldOption[] BuildHoldOptions()
    {
        int[] values = { 1000, 1500, 2000, 3000, 5000 };
        var options = new HoldOption[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var ms = values[i];
            options[i] = new HoldOption
            {
                Ms = ms,
                Label = ms % 1000 == 0 ? $"{ms / 1000} 秒" : $"{ms / 1000.0:0.#} 秒"
            };
        }
        return options;
    }

    public void Begin(bool notificationsEnabled, bool startupEnabled, int notificationHoldMs, bool filterSystemProcesses)
    {
        _loading = true;
        NotificationsCheck.IsChecked = notificationsEnabled;
        StartupCheck.IsChecked = startupEnabled;
        FilterSystemProcessesCheck.IsChecked = filterSystemProcesses;
        HoldOption? hold = null;
        foreach (var option in HoldOptions)
        {
            if (option.Ms == notificationHoldMs)
            {
                hold = option;
                break;
            }
        }
        HoldCombo.SelectedItem = hold ?? HoldOptions[1];
        _loading = false;
    }

    public void ClearRulesIoMessage()
    {
        RulesIoStatusText.Text = "";
        RulesIoStatusText.IsVisible = false;
    }

    public void ShowRulesIoMessage(string? message, bool isError = false)
    {
        RulesIoStatusText.IsVisible = !string.IsNullOrWhiteSpace(message);
        RulesIoStatusText.Text = message ?? "";
        RulesIoStatusText.Foreground = isError ? Brush("DangerBrush") : Brush("TextMutedBrush");
    }

    private static IBrush Brush(string key) => Application.Current?.Resources[key] as IBrush ?? Brushes.White;

    private void ProfilesRow_Tapped(object? sender, TappedEventArgs e)
    {
        ProfilesRequested?.Invoke();
    }

    private void ExportRules_Click(object? sender, RoutedEventArgs e)
    {
        ExportRulesRequested?.Invoke();
    }

    private void ImportRules_Click(object? sender, RoutedEventArgs e)
    {
        ImportRulesRequested?.Invoke();
    }

    private void NotificationsCheck_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        NotificationsChanged?.Invoke(NotificationsCheck.IsChecked == true);
    }

    private void HoldCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        if (HoldCombo.SelectedItem is HoldOption option)
        {
            NotificationHoldChanged?.Invoke(option.Ms);
        }
    }

    private void StartupCheck_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        StartupChanged?.Invoke(StartupCheck.IsChecked == true);
    }

    private void FilterSystemProcessesCheck_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        FilterSystemProcessesChanged?.Invoke(FilterSystemProcessesCheck.IsChecked == true);
    }
}
