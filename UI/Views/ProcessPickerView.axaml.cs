using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MechrevoModeSwitcher.Automation;

namespace MechrevoModeSwitcher.UI.Views;

public partial class ProcessPickerView : UserControl
{
    private List<ProcessListItem> _all = new();
    private bool _initialized;
    private bool _filterSystemProcesses = true;

    public event Action<ProcessListItem>? Confirmed;
    public event Action? Cancelled;

    public ProcessPickerView()
    {
        InitializeComponent();
    }

    public void Begin(bool filterSystemProcesses = true)
    {
        _initialized = true;
        _filterSystemProcesses = filterSystemProcesses;
        SearchBox.Text = "";
        StatusText.Text = "正在读取运行中的软件…";
        SelectButton.IsEnabled = false;
        ProcessList.ItemsSource = null;
        Dispatcher.UIThread.Post(() => SearchBox.Focus());
        _ = LoadProcessesAsync();
    }

    private async Task LoadProcessesAsync()
    {
        StatusText.Text = "正在读取运行中的软件…";
        SelectButton.IsEnabled = false;
        try
        {
            var filter = _filterSystemProcesses;
            _all = await Task.Run(() => ProcessCatalog.GetProcesses(filter));
        }
        catch (Exception ex)
        {
            _all = new List<ProcessListItem>();
            StatusText.Text = "读取运行中的软件失败: " + ex.Message;
            return;
        }
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text?.Trim() ?? "";
        IEnumerable<ProcessListItem> source = _all;
        if (!string.IsNullOrWhiteSpace(query))
        {
            source = source.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(p.ExePath) && p.ExePath!.Contains(query, StringComparison.OrdinalIgnoreCase)));
        }
        var filtered = source.ToList();
        ProcessList.ItemsSource = filtered;
        ProcessList.SelectedItem = null;
        StatusText.Text = string.IsNullOrWhiteSpace(query)
            ? $"共 {_all.Count} 个运行中的软件"
            : $"匹配 {filtered.Count} / {_all.Count} 个软件";
        SelectButton.IsEnabled = false;
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_initialized)
        {
            ApplyFilter();
        }
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        await LoadProcessesAsync();
    }

    private void ProcessList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        SelectButton.IsEnabled = ProcessList.SelectedItem is ProcessListItem;
    }

    private void ProcessList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ProcessList.SelectedItem is ProcessListItem item)
        {
            Confirmed?.Invoke(item);
        }
    }

    private void Select_Click(object? sender, RoutedEventArgs e)
    {
        if (ProcessList.SelectedItem is ProcessListItem item)
        {
            Confirmed?.Invoke(item);
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        Cancelled?.Invoke();
    }
}
