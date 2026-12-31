using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MechrevoModeSwitcher.Automation;
using MechrevoModeSwitcher.Core;
using MechrevoModeSwitcher.Gcu;
using MechrevoModeSwitcher.Models;
using MechrevoModeSwitcher.SystemServices;

namespace MechrevoModeSwitcher.UI;

public partial class MainWindow : Window
{
    private enum Page
    {
        Main,
        ProcessPicker,
        Profiles,
        ProfileDetail,
        Settings
    }

    private sealed class RuleCardView
    {
        public string Id { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string ProcessLine { get; init; } = "";
        public bool Enabled { get; init; }
        public Bitmap? Icon { get; init; }
        public bool HasIcon => Icon != null;
        public bool NoIcon => Icon == null;
        public string Initial { get; init; } = "";
        public IReadOnlyList<object> TargetOptions { get; init; } = Array.Empty<object>();
        public ModeOption? SelectedTarget { get; init; }
    }

    private sealed class ModeOption
    {
        public string Label { get; init; } = "";
        public int Mode { get; init; }
        public int ProfileIndex { get; init; }
        public int TurboMode { get; init; }
        public bool IsNoAction { get; init; }
        public bool IsHeader => false;
        public bool ShowDivider => false;
        public override string ToString() => Label;
    }

    private sealed class ModeSectionHeader
    {
        public string Label { get; init; } = "";
        public bool ShowDivider { get; init; }
        public bool IsHeader => true;
    }

    private readonly ConfigStore _config;
    private readonly GcuClient _gcu;
    private readonly CustomProfileCatalog _catalog;
    private readonly RuleEngine _rules;
    private List<ModeOption> _modeOptions = new();
    private List<object> _modeItems = new();
    private List<object> _defaultModeItems = new();
    private ModeOption? _noActionOption;
    private bool _loading = true;
    private bool _isAcPower = true;
    private bool _opened;
    private CancellationTokenSource? _hideCts;
    private int _showGeneration;
    private string _rulesUiSignature = "";
    private Page _page = Page.Main;

    public bool AllowClose { get; set; }

    public MainWindow(ConfigStore config, GcuClient gcu, CustomProfileCatalog catalog, RuleEngine rules)
    {
        _config = config;
        _gcu = gcu;
        _catalog = catalog;
        _rules = rules;
        InitializeComponent();
        DefaultModeCombo.TemplateApplied += OnDefaultModeComboTemplateApplied;

        _loading = true;
        AutoSwitchCheck.IsChecked = _config.Settings.AutoSwitchEnabled;
        _loading = false;
        UpdateAutoSwitchUi(_config.Settings.AutoSwitchEnabled);

        ProcessPickerPage.Confirmed += OnProcessPickedForRule;
        ProcessPickerPage.Cancelled += () => ShowMainPage();
        ProfilesPage.ProfileSelected += OnProfileSelected;
        SettingsPage.ProfilesRequested += ShowProfilesPage;
        SettingsPage.ExportRulesRequested += () =>
        {
            _ = ExportRulesAsync();
        };
        SettingsPage.ImportRulesRequested += () =>
        {
            _ = ImportRulesAsync();
        };
        SettingsPage.NotificationsChanged += enabled =>
        {
            _config.Update(s => s.NotificationsEnabled = enabled);
            UpdateActivity(enabled ? "通知已开启" : "通知已关闭");
        };
        SettingsPage.NotificationHoldChanged += ms =>
        {
            _config.Update(s => s.NotificationHoldMs = ms);
        };
        SettingsPage.FilterSystemProcessesChanged += enabled =>
        {
            _config.Update(s => s.FilterSystemProcesses = enabled);
        };
        SettingsPage.StartupChanged += enabled =>
        {
            StartupService.SetEnabled(enabled);
            _config.Update(s => s.StartWithWindows = enabled);
            UpdateActivity(enabled ? "开机自启已开启" : "开机自启已关闭");
        };

        RefreshRules();
        RefreshProfiles();
        UpdateGcuUi();
        UpdateActivity(_config.Settings.AutoSwitchEnabled ? "自动切换运行中" : "自动切换已暂停");

        _config.Changed += OnConfigChanged;
        _catalog.Changed += OnCatalogChanged;
        _gcu.ConnectionStateChanged += OnGcuConnectionChanged;
        _gcu.StateChanged += OnGcuStateChanged;
        _rules.ActivityChanged += OnActivityChanged;

        Opened += OnWindowOpened;
        Deactivated += OnWindowDeactivated;
    }

    public void ShowFromOtherInstance()
    {
        ShowFromTray();
    }

    /// <summary>
    /// 从托盘/第二实例显示主界面：隐藏状态下先预置透明初态再 Show，
    /// 等透明首帧完成布局合成后再播放入场动画，避免系统先呈现旧画面或首帧闪烁。
    /// </summary>
    public void ShowFromTray()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(ShowFromTray);
            return;
        }
        var pendingHide = _hideCts != null;
        CancelPendingHide();
        if (!IsVisible || pendingHide)
        {
            SpringAnimations.PrepareEntrance(RootBorder, 0.95, 10);
            if (!IsVisible)
            {
                Show();
            }
            var generation = ++_showGeneration;
            _ = StartEntranceAfterFirstFrameAsync(generation);
        }
        else if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
    }

    private async Task StartEntranceAfterFirstFrameAsync(int generation)
    {
        try
        {
            await Task.Delay(40).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (generation != _showGeneration || !IsVisible || _hideCts != null)
                {
                    return;
                }
                SpringAnimations.StartPreparedEntrance(RootBorder, 340);
            });
        }
        catch
        {
            // ignore
        }
    }

    private void CancelPendingHide()
    {
        var old = _hideCts;
        _hideCts = null;
        if (old == null)
        {
            return;
        }
        try
        {
            old.Cancel();
        }
        catch
        {
            // ignore
        }
    }

    private void HideToTray()
    {
        if (!IsVisible)
        {
            return;
        }
        CancelPendingHide();
        try
        {
            RootBorder.Transitions = null;
            RootBorder.Opacity = 0;
        }
        catch
        {
            // ignore
        }
        var cts = new CancellationTokenSource();
        _hideCts = cts;
        _ = FinishHideAsync(cts);
    }

    private async Task FinishHideAsync(CancellationTokenSource cts)
    {
        try
        {
            // 先把全透明内容实际渲染若干帧再原生 Hide，使系统缓存的末帧为透明，
            // 下次 Show 时不会先闪出上一次的完整窗口画面。
            await Task.Delay(60, cts.Token).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (cts.IsCancellationRequested || !ReferenceEquals(_hideCts, cts))
                {
                    return;
                }
                _hideCts = null;
                if (IsVisible)
                {
                    Hide();
                }
            });
            if (!cts.IsCancellationRequested)
            {
                await Task.Run(MemoryTrim.Trim).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // ignore
        }
        finally
        {
            cts.Dispose();
        }
    }

    /// <summary>同步电源状态：电池供电时锁定主开关为关闭且不可开启。</summary>
    public void SetPowerState(bool isAcPower)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetPowerState(isAcPower));
            return;
        }
        _isAcPower = isAcPower;
        _loading = true;
        AutoSwitchCheck.IsEnabled = isAcPower;
        AutoSwitchCheck.IsChecked = _config.Settings.AutoSwitchEnabled;
        _loading = false;
        UpdateAutoSwitchUi(_config.Settings.AutoSwitchEnabled);
        if (!isAcPower)
        {
            UpdateActivity("电池供电，自动切换已关闭");
        }
        else
        {
            UpdateActivity(_config.Settings.AutoSwitchEnabled ? "自动切换运行中" : "自动切换已暂停");
        }
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        if (!_opened)
        {
            _opened = true;
            _ = Task.Run(async () =>
            {
                await Task.Delay(2200).ConfigureAwait(false);
                MemoryTrim.Trim();
            });
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(1200).ConfigureAwait(false);
            MemoryTrim.Trim();
        });
    }

    // ---------- 统一窗口页面切换 ----------

    private void ShowMainPage()
    {
        _page = Page.Main;
        MainContainer.IsVisible = true;
        ProcessPickerPage.IsVisible = false;
        ProfilesPage.IsVisible = false;
        ProfileDetailPage.IsVisible = false;
        SettingsPage.IsVisible = false;
        BackButton.IsVisible = false;
        TitleText.Text = "Mechrevo 模式切换";
        SpringAnimations.PlaySlide(MainContainer, 10);
    }

    private void ShowProcessPickerPage()
    {
        _page = Page.ProcessPicker;
        MainContainer.IsVisible = false;
        ProfilesPage.IsVisible = false;
        ProfileDetailPage.IsVisible = false;
        SettingsPage.IsVisible = false;
        ProcessPickerPage.IsVisible = true;
        BackButton.IsVisible = true;
        TitleText.Text = "选择运行中的软件";
        ProcessPickerPage.Begin(_config.Settings.FilterSystemProcesses);
        SpringAnimations.PlaySlide(ProcessPickerPage, 10);
    }

    private void ShowProfilesPage()
    {
        _page = Page.Profiles;
        MainContainer.IsVisible = false;
        ProcessPickerPage.IsVisible = false;
        ProfileDetailPage.IsVisible = false;
        SettingsPage.IsVisible = false;
        ProfilesPage.IsVisible = true;
        BackButton.IsVisible = true;
        TitleText.Text = "自定义模式";
        ProfilesPage.Begin(_catalog.Profiles, _gcu.State);
        SpringAnimations.PlaySlide(ProfilesPage, 10);
    }

    private void ShowProfileDetailPage(CustomProfileInfo profile)
    {
        _page = Page.ProfileDetail;
        MainContainer.IsVisible = false;
        ProcessPickerPage.IsVisible = false;
        ProfilesPage.IsVisible = false;
        SettingsPage.IsVisible = false;
        ProfileDetailPage.IsVisible = true;
        BackButton.IsVisible = true;
        TitleText.Text = "自定义模式详情";
        var state = _gcu.State;
        var isCurrent = state.IsValid && state.OperatingMode == (int)OperatingMode.Customize &&
                        state.CustomProfileIndex == profile.Index;
        ProfileDetailPage.Begin(profile, isCurrent);
        SpringAnimations.PlaySlide(ProfileDetailPage, 10);
    }

    private void ShowSettingsPage()
    {
        _page = Page.Settings;
        MainContainer.IsVisible = false;
        ProcessPickerPage.IsVisible = false;
        ProfilesPage.IsVisible = false;
        ProfileDetailPage.IsVisible = false;
        SettingsPage.IsVisible = true;
        BackButton.IsVisible = true;
        TitleText.Text = "设置";
        SettingsPage.ClearRulesIoMessage();
        SettingsPage.Begin(_config.Settings.NotificationsEnabled, StartupService.IsEnabled(), _config.Settings.NotificationHoldMs, _config.Settings.FilterSystemProcesses);
        SpringAnimations.PlaySlide(SettingsPage, 10);
    }

    private void BackButton_Click(object? sender, RoutedEventArgs e)
    {
        switch (_page)
        {
            case Page.ProcessPicker:
                ShowMainPage();
                break;
            case Page.Profiles:
                ShowSettingsPage();
                break;
            case Page.ProfileDetail:
                ShowProfilesPage();
                break;
            case Page.Settings:
                ShowMainPage();
                break;
        }
    }

    // ---------- 事件订阅 ----------

    private void OnConfigChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnConfigChanged);
            return;
        }
        _loading = true;
        AutoSwitchCheck.IsChecked = _config.Settings.AutoSwitchEnabled;
        _loading = false;
        UpdateAutoSwitchUi(_config.Settings.AutoSwitchEnabled);
        if (!_isAcPower)
        {
            UpdateActivity("电池供电，自动切换已关闭");
        }
        // 仅当规则/回退档配置变化时才重建列表，避免切换自动开关时重置列表阻塞过渡动画。
        var signature = ComputeRulesUiSignature(_config.Settings);
        if (!string.Equals(signature, _rulesUiSignature, StringComparison.Ordinal))
        {
            RefreshRules();
        }
        if (_page == Page.Settings)
        {
            SettingsPage.Begin(_config.Settings.NotificationsEnabled, StartupService.IsEnabled(), _config.Settings.NotificationHoldMs, _config.Settings.FilterSystemProcesses);
        }
    }

    private static string ComputeRulesUiSignature(AppSettings settings)
    {
        var sb = new System.Text.StringBuilder(128);
        sb.Append(settings.DefaultMode).Append(',')
            .Append(settings.DefaultProfileIndex).Append(',')
            .Append(settings.DefaultTurboMode).Append(',')
            .Append(settings.DefaultNoAction);
        foreach (var rule in settings.Rules)
        {
            sb.Append('|').Append(rule.Id).Append(',')
                .Append(rule.DisplayName).Append(',')
                .Append(rule.ProcessName).Append(',')
                .Append(rule.ExePath).Append(',')
                .Append(rule.TargetMode).Append(',')
                .Append(rule.TargetProfileIndex).Append(',')
                .Append(rule.TargetTurboMode);
        }
        return sb.ToString();
    }

    private void OnCatalogChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnCatalogChanged);
            return;
        }
        RefreshRules();
        RefreshProfiles();
    }

    private void OnGcuConnectionChanged(GcuConnectionState state)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnGcuConnectionChanged(state));
            return;
        }
        UpdateGcuUi();
    }

    private void OnGcuStateChanged(GcuStateSnapshot snapshot)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnGcuStateChanged(snapshot));
            return;
        }
        UpdateGcuUi();
        RefreshProfiles();
    }

    private void OnActivityChanged(string message)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnActivityChanged(message));
            return;
        }
        UpdateActivity(message);
    }

    private void UpdateActivity(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            ActivityText.Text = message;
        }
    }

    private static IBrush Brush(string key)
    {
        return Application.Current?.Resources[key] as IBrush ?? Brushes.White;
    }

    // ---------- 视图数据构建 ----------

    private List<ModeOption> BuildModeOptions()
    {
        var options = new List<ModeOption>();
        if (GcuProtocol.TurboSubModeSupported)
        {
            options.Add(new ModeOption
            {
                Label = GcuDisplay.TurboLabel(false),
                Mode = (int)OperatingMode.Turbo,
                TurboMode = (int)TurboSubMode.HighEnergy
            });
            options.Add(new ModeOption
            {
                Label = GcuDisplay.TurboLabel(true),
                Mode = (int)OperatingMode.Turbo,
                TurboMode = (int)TurboSubMode.Silent
            });
        }
        else
        {
            options.Add(new ModeOption { Label = "狂暴模式", Mode = (int)OperatingMode.Turbo });
        }
        options.Add(new ModeOption { Label = "均衡模式", Mode = (int)OperatingMode.Gaming });
        options.Add(new ModeOption { Label = "办公模式", Mode = (int)OperatingMode.Office });
        var profiles = _catalog.Profiles;
        for (var i = 0; i < profiles.Count && i < 5; i++)
        {
            options.Add(new ModeOption
            {
                Label = GcuDisplay.CustomModeLabel(profiles[i].AliasName, i),
                Mode = (int)OperatingMode.Customize,
                ProfileIndex = i
            });
        }
        return options;
    }

    private static List<object> BuildModeItems(List<ModeOption> options, ModeOption? firstPresetOption = null)
    {
        var items = new List<object>
        {
            new ModeSectionHeader { Label = "预设模式" }
        };
        if (firstPresetOption != null)
        {
            items.Add(firstPresetOption);
        }
        foreach (var option in options)
        {
            if (option.Mode != (int)OperatingMode.Customize)
            {
                items.Add(option);
            }
        }
        items.Add(new ModeSectionHeader { Label = "自定义模式", ShowDivider = true });
        foreach (var option in options)
        {
            if (option.Mode == (int)OperatingMode.Customize)
            {
                items.Add(option);
            }
        }
        return items;
    }

    private void UpdateGcuUi()
    {
        var state = _gcu.State;
        var connection = _gcu.ConnectionState;
        var connected = connection == GcuConnectionState.Connected;

        GcuStatusText.Text = connection switch
        {
            GcuConnectionState.Connected => "控制中心已连接",
            GcuConnectionState.Connecting => "正在连接控制中心…",
            _ => "控制中心未连接"
        };

        GcuDot.Fill = connection switch
        {
            GcuConnectionState.Connected => Brush("SuccessBrush"),
            GcuConnectionState.Connecting => Brush("WarningBrush"),
            _ => Brush("DangerBrush")
        };

        if (state.IsValid)
        {
            CurrentModeText.Text = GcuDisplay.DisplayName(state, _catalog.Profiles);
        }
        else
        {
            CurrentModeText.Text = connected ? "读取中…" : "未连接";
        }
    }

    private void RefreshRules()
    {
        var settings = _config.Settings;
        _modeOptions = BuildModeOptions();
        _modeItems = BuildModeItems(_modeOptions);
        _noActionOption = new ModeOption { Label = "无操作", Mode = -1, IsNoAction = true };
        _defaultModeItems = BuildModeItems(_modeOptions, _noActionOption);

        var views = new List<RuleCardView>();
        foreach (var rule in settings.Rules)
        {
            var display = string.IsNullOrWhiteSpace(rule.DisplayName)
                ? Path.GetFileNameWithoutExtension(rule.ProcessName)
                : rule.DisplayName;
            if (string.IsNullOrWhiteSpace(display))
            {
                display = rule.ProcessName;
            }
            var icon = string.IsNullOrWhiteSpace(rule.ExePath)
                ? null
                : AppIcons.FromExePath(rule.ExePath);
            var selected = _modeOptions.FirstOrDefault(o =>
                o.Mode == rule.TargetMode && o.ProfileIndex == rule.TargetProfileIndex &&
                o.TurboMode == rule.TargetTurboMode);

            views.Add(new RuleCardView
            {
                Id = rule.Id,
                DisplayName = display,
                ProcessLine = rule.ProcessName,
                Enabled = rule.Enabled,
                Icon = icon,
                Initial = GetInitial(display),
                TargetOptions = _modeItems,
                SelectedTarget = selected
            });
        }

        _loading = true;
        RulesList.ItemsSource = views;
        EmptyRulesHint.IsVisible = views.Count == 0;

        DefaultModeCombo.ItemsSource = _defaultModeItems;
        DefaultModeCombo.SelectedItem = settings.DefaultNoAction
            ? _noActionOption
            : _modeOptions.FirstOrDefault(o =>
                o.Mode == settings.DefaultMode && o.ProfileIndex == settings.DefaultProfileIndex &&
                o.TurboMode == settings.DefaultTurboMode);
        _loading = false;
        _rulesUiSignature = ComputeRulesUiSignature(settings);
    }

    private void RefreshProfiles()
    {
        ProfilesPage.Begin(_catalog.Profiles, _gcu.State);
    }

    private static string GetInitial(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "?";
        }
        var trimmed = text.Trim();
        return char.IsHighSurrogate(trimmed[0]) && trimmed.Length > 1
            ? trimmed[..2]
            : trimmed[..1].ToUpperInvariant();
    }

    // ---------- 直接添加关联应用 ----------

    private static string ResolveDisplayName(string? exePath, string processName)
    {
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(info.ProductName))
                {
                    return info.ProductName!.Trim();
                }
            }
            catch
            {
                // ignore
            }
            return Path.GetFileNameWithoutExtension(exePath);
        }
        var name = Path.GetFileNameWithoutExtension(processName);
        return string.IsNullOrWhiteSpace(name) ? processName : name;
    }

    private void AddRuleForApp(string processName, string? exePath)
    {
        var normalized = ConfigStore.NormalizeProcessName(processName);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return;
        }
        var path = string.IsNullOrWhiteSpace(exePath) ? null : exePath;
        var exists = _config.Settings.Rules.Any(r =>
            string.Equals(r.ProcessName, normalized, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(r.ExePath) &&
             string.Equals(r.ExePath, path, StringComparison.OrdinalIgnoreCase)));
        if (exists)
        {
            return;
        }

        var displayName = ResolveDisplayName(path, normalized);
        _config.Update(s => s.Rules.Add(new SwitchRule
        {
            Id = Guid.NewGuid().ToString("N"),
            DisplayName = displayName,
            ProcessName = normalized,
            ExePath = path,
            TargetMode = (int)OperatingMode.Turbo,
            TargetProfileIndex = 0,
            TargetTurboMode = (int)TurboSubMode.HighEnergy,
            Enabled = true
        }));
    }

    private async void PickExeForCandidate_Click(object? sender, RoutedEventArgs e)
    {
        var storage = StorageProvider;
        if (storage == null)
        {
            return;
        }
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择应用",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("可执行文件") { Patterns = new[] { "*.exe" } },
                FilePickerFileTypes.All
            }
        });
        if (files.Count == 0)
        {
            return;
        }
        var path = files[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        AddRuleForApp(Path.GetFileName(path), path);
    }

    private void PickProcessFromCurrent_Click(object? sender, RoutedEventArgs e)
    {
        ShowProcessPickerPage();
    }

    private void OnProcessPickedForRule(ProcessListItem item)
    {
        AddRuleForApp(item.Name, item.ExePath);
        ShowMainPage();
    }

    // ---------- 主界面控件事件 ----------

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            try
            {
                BeginMoveDrag(e);
            }
            catch
            {
                // ignore
            }
        }
    }

    private void HideButton_Click(object? sender, RoutedEventArgs e)
    {
        HideToTray();
    }

    private void SettingsButton_Click(object? sender, RoutedEventArgs e)
    {
        ShowSettingsPage();
    }

    private void OnProfileSelected(int index)
    {
        var profile = _catalog.Profiles.FirstOrDefault(p => p.Index == index);
        if (profile != null)
        {
            ShowProfileDetailPage(profile);
        }
    }

    // ---------- 预设规则导出/导入 ----------

    private async Task ExportRulesAsync()
    {
        var storage = StorageProvider;
        if (storage == null)
        {
            return;
        }
        try
        {
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出预设规则",
                SuggestedFileName = "mechrevo-rules.json",
                DefaultExtension = "json",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("预设规则") { Patterns = new[] { "*.json" } }
                }
            });
            if (file == null)
            {
                return;
            }
            var preset = RulePresetIO.FromSettings(_config.Settings);
            var json = RulePresetIO.Serialize(preset);
            await using (var stream = await file.OpenWriteAsync())
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                await writer.WriteAsync(json);
            }
            SettingsPage.ShowRulesIoMessage($"已导出 {preset.Rules.Count} 条规则");
            Logger.Info($"导出预设规则：{preset.Rules.Count} 条");
        }
        catch (Exception ex)
        {
            Logger.Warn("导出预设规则失败: " + ex.Message);
            SettingsPage.ShowRulesIoMessage("导出失败", true);
        }
    }

    private async Task ImportRulesAsync()
    {
        var storage = StorageProvider;
        if (storage == null)
        {
            return;
        }
        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入预设规则",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("预设规则") { Patterns = new[] { "*.json" } },
                    FilePickerFileTypes.All
                }
            });
            if (files.Count == 0)
            {
                return;
            }
            string json;
            await using (var stream = await files[0].OpenReadAsync())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                json = await reader.ReadToEndAsync();
            }
            var preset = RulePresetIO.Deserialize(json);
            if (preset == null)
            {
                SettingsPage.ShowRulesIoMessage("导入失败：文件格式无效", true);
                return;
            }
            var rules = RulePresetIO.SanitizeRules(preset.Rules);
            if (rules.Count == 0)
            {
                SettingsPage.ShowRulesIoMessage("导入失败：未找到有效规则", true);
                return;
            }
            _config.Update(s =>
            {
                s.DefaultMode = preset.DefaultMode;
                s.DefaultProfileIndex = preset.DefaultProfileIndex;
                s.DefaultTurboMode = preset.DefaultTurboMode;
                s.DefaultNoAction = preset.DefaultNoAction;
                s.Rules.Clear();
                s.Rules.AddRange(rules);
            });
            SettingsPage.ShowRulesIoMessage($"已导入 {rules.Count} 条规则");
            Logger.Info($"导入预设规则：{rules.Count} 条");
        }
        catch (Exception ex)
        {
            Logger.Warn("导入预设规则失败: " + ex.Message);
            SettingsPage.ShowRulesIoMessage("导入失败", true);
        }
    }

    private void OnDefaultModeComboTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        if (e.NameScope.Find<Popup>("PART_Popup") is { } popup)
        {
            popup.Placement = PlacementMode.TopEdgeAlignedLeft;
        }
    }

    private void ModeCombo_ContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (e.Container is not ComboBoxItem item)
        {
            return;
        }
        var isHeader = item.DataContext is ModeSectionHeader;
        item.Classes.Set("modeHeader", isHeader);
        item.IsEnabled = !isHeader;
        item.Focusable = !isHeader;
        item.IsHitTestVisible = !isHeader;
    }

    private void RuleTarget_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || sender is not ComboBox combo || combo.Tag is not string id ||
            combo.SelectedItem is not ModeOption option)
        {
            return;
        }
        var rule = _config.Settings.Rules.FirstOrDefault(r => r.Id == id);
        if (rule == null ||
            (rule.TargetMode == option.Mode && rule.TargetProfileIndex == option.ProfileIndex &&
             rule.TargetTurboMode == option.TurboMode))
        {
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            _config.Update(s =>
            {
                var target = s.Rules.FirstOrDefault(r => r.Id == id);
                if (target != null)
                {
                    target.TargetMode = option.Mode;
                    target.TargetProfileIndex = option.ProfileIndex;
                    target.TargetTurboMode = option.TurboMode;
                }
            });
        });
    }

    private void RuleEnabled_Click(object? sender, RoutedEventArgs e)
    {
        if (_loading || sender is not ToggleSwitch toggle || toggle.Tag is not string id)
        {
            return;
        }
        var enabled = toggle.IsChecked == true;
        _config.Update(s =>
        {
            var rule = s.Rules.FirstOrDefault(r => r.Id == id);
            if (rule != null)
            {
                rule.Enabled = enabled;
            }
        });
    }

    private void RuleDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string id)
        {
            return;
        }
        _config.Update(s => s.Rules.RemoveAll(r => r.Id == id));
    }

    private void DefaultModeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || DefaultModeCombo.SelectedItem is not ModeOption option)
        {
            return;
        }
        if (option.IsNoAction)
        {
            if (!_config.Settings.DefaultNoAction)
            {
                _config.Update(s => s.DefaultNoAction = true);
            }
            return;
        }
        _config.Update(s =>
        {
            s.DefaultNoAction = false;
            s.DefaultMode = option.Mode;
            s.DefaultProfileIndex = option.ProfileIndex;
            s.DefaultTurboMode = option.TurboMode;
        });
    }

    private void AutoSwitchCheck_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var enabled = AutoSwitchCheck.IsChecked == true;
        if (enabled && !_isAcPower)
        {
            _loading = true;
            AutoSwitchCheck.IsChecked = false;
            _loading = false;
            UpdateAutoSwitchUi(false);
            UpdateActivity("电池供电，自动切换已关闭");
            return;
        }
        UpdateAutoSwitchUi(enabled);
        _config.Update(s =>
        {
            s.AutoSwitchEnabled = enabled;
            s.PowerLockedOff = false;
        });
        UpdateActivity(enabled ? "自动切换运行中" : "自动切换已暂停");
    }

    private void UpdateAutoSwitchUi(bool enabled)
    {
        AutoSwitchCard.Classes.Set("on", enabled);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        CancelPendingHide();
        _config.Changed -= OnConfigChanged;
        _catalog.Changed -= OnCatalogChanged;
        _gcu.ConnectionStateChanged -= OnGcuConnectionChanged;
        _gcu.StateChanged -= OnGcuStateChanged;
        _rules.ActivityChanged -= OnActivityChanged;
        base.OnClosing(e);
    }
}
