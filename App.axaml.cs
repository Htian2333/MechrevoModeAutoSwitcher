using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using MechrevoModeSwitcher.Automation;
using MechrevoModeSwitcher.Core;
using MechrevoModeSwitcher.Gcu;
using MechrevoModeSwitcher.Notifications;
using MechrevoModeSwitcher.SystemServices;
using MechrevoModeSwitcher.UI;

namespace MechrevoModeSwitcher;

public partial class App : Application
{
    private ConfigStore? _config;
    private PowerWatcher? _power;
    private GcuClient? _gcu;
    private CustomProfileCatalog? _catalog;
    private ForegroundWatcher? _watcher;
    private RuleEngine? _rules;
    private ToastService? _toast;
    private MainWindow? _mainWindow;
    private TrayIcon? _tray;
    private NativeMenuItem? _autoSwitchMenuItem;
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private System.Threading.Timer? _idleTrimTimer;
    private bool _exiting;

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            var startHidden = desktop.Args?.Any(a =>
                string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase)) == true;

            _config = new ConfigStore();
            _config.Load();
            StartupService.Ensure(_config.Settings.StartWithWindows);
            _power = new PowerWatcher();
            var recoveredOnAc = false;
            if (!_power.IsAcPower)
            {
                if (_config.Settings.AutoSwitchEnabled || !_config.Settings.PowerLockedOff)
                {
                    _config.Update(s =>
                    {
                        s.AutoSwitchEnabled = false;
                        s.PowerLockedOff = true;
                    });
                }
                Logger.Info("电池供电，自动切换已关闭并锁定");
            }
            else if (_config.Settings.PowerLockedOff)
            {
                _config.Update(s =>
                {
                    s.AutoSwitchEnabled = true;
                    s.PowerLockedOff = false;
                });
                recoveredOnAc = true;
            }
            _catalog = new CustomProfileCatalog();
            _catalog.Refresh();
            _gcu = new GcuClient();
            _toast = new ToastService { HoldDurationMs = _config.Settings.NotificationHoldMs };
            _watcher = new ForegroundWatcher();
            _rules = new RuleEngine(_config, _gcu, _watcher, _catalog, _toast);
            _mainWindow = new MainWindow(_config, _gcu, _catalog, _rules);
            _mainWindow.SetPowerState(_power.IsAcPower);
            // 生命周期会在 StartCore 中自动 Show(MainWindow)；--tray 启动不指定 MainWindow，避免自启时弹出主界面。
            desktop.MainWindow = startHidden ? null : _mainWindow;

            try
            {
                _tray = new TrayIcon
                {
                    Icon = new WindowIcon(AssetLoader.Open(
                        new Uri("avares://MechrevoModeSwitcher/Assets/appicon.ico"))),
                    ToolTipText = "Mechrevo 模式切换",
                    IsVisible = true
                };
                var menu = new NativeMenu();
                var autoItem = new NativeMenuItem("自动切换性能模式")
                {
                    ToggleType = NativeMenuItemToggleType.CheckBox,
                    IsChecked = _config.Settings.AutoSwitchEnabled,
                    IsEnabled = _power.IsAcPower
                };
                autoItem.Click += (_, _) =>
                {
                    if (_config == null)
                    {
                        return;
                    }
                    if (_power is { IsAcPower: false })
                    {
                        autoItem.IsChecked = false;
                        Logger.Info("电池供电，已阻止开启自动切换");
                        return;
                    }
                    var enabled = !_config.Settings.AutoSwitchEnabled;
                    _config.Update(s =>
                    {
                        s.AutoSwitchEnabled = enabled;
                        s.PowerLockedOff = false;
                    });
                    Logger.Info(enabled ? "托盘菜单开启自动切换" : "托盘菜单关闭自动切换");
                };
                _autoSwitchMenuItem = autoItem;
                menu.Items.Add(autoItem);
                menu.Items.Add(new NativeMenuItemSeparator());
                var showItem = new NativeMenuItem("显示主界面");
                showItem.Click += (_, _) => ShowMainWindow();
                menu.Items.Add(showItem);
                var exitItem = new NativeMenuItem("退出");
                exitItem.Click += (_, _) => ExitApplication();
                menu.Items.Add(exitItem);
                _tray.Menu = menu;
                _tray.Clicked += (_, _) => ShowMainWindow();
                TrayIcon.SetIcons(this, new TrayIcons { _tray });
            }
            catch (Exception ex)
            {
                Logger.Warn("托盘创建失败: " + ex.Message);
            }

            _config.Changed += OnConfigChangedForTray;
            _power.PowerStateChanged += OnPowerStateChanged;
            SyncPowerStateUi(_power.IsAcPower);
            if (recoveredOnAc)
            {
                const string recoveredMessage = "AC状态，已开启自动模式切换";
                Logger.Info(recoveredMessage);
                if (_config.Settings.NotificationsEnabled)
                {
                    _toast.ShowMessage(recoveredMessage, null, NotificationTone.Success);
                }
            }
            _gcu.StateChanged += snapshot =>
                Dispatcher.UIThread.Post(() => UpdateTray(snapshot));
            _gcu.ConnectionStateChanged += state =>
                Dispatcher.UIThread.Post(() =>
                {
                    if (state == GcuConnectionState.Disconnected)
                    {
                        SetTrayText("Mechrevo 模式切换");
                    }
                    else if (state == GcuConnectionState.Connected && _gcu?.State.IsValid == true)
                    {
                        UpdateTray(_gcu.State);
                    }
                });

            _watcher.Start();
            _power.Start();
            _gcu.Start();
            _rules.Start();

            if (startHidden)
            {
                Logger.Info("后台托盘启动 (--tray)");
            }
            else
            {
                ShowMainWindow();
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1500).ConfigureAwait(false);
                    MemoryTrim.Trim();
                }
                catch
                {
                    // ignore
                }
            });
            StartIdleTrimTimer();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void StartIdleTrimTimer()
    {
        _idleTrimTimer = new System.Threading.Timer(_ =>
        {
            try
            {
                if (_mainWindow == null || !_mainWindow.IsActive)
                {
                    MemoryTrim.Trim();
                }
            }
            catch
            {
                // ignore
            }
        }, null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
    }

    public void ShowMainWindowFromOtherInstance()
    {
        ShowMainWindow();
    }

    private void ShowMainWindow()
    {
        if (_mainWindow == null)
        {
            return;
        }
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(ShowMainWindow);
            return;
        }
        _desktop!.MainWindow ??= _mainWindow;
        _mainWindow.ShowFromTray();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2500).ConfigureAwait(false);
                MemoryTrim.Trim();
            }
            catch
            {
                // ignore
            }
        });
    }

    private void OnConfigChangedForTray()
    {
        if (_config == null)
        {
            return;
        }
        if (_toast != null)
        {
            _toast.HoldDurationMs = _config.Settings.NotificationHoldMs;
        }
        var isAc = _power?.IsAcPower ?? true;
        var enabled = _config.Settings.AutoSwitchEnabled;
        if (!isAc && enabled)
        {
            // 电池供电期间强制保持自动切换关闭。
            _config.Update(s =>
            {
                s.AutoSwitchEnabled = false;
                s.PowerLockedOff = true;
            });
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (_autoSwitchMenuItem != null)
            {
                _autoSwitchMenuItem.IsEnabled = isAc;
                if (_autoSwitchMenuItem.IsChecked != enabled)
                {
                    _autoSwitchMenuItem.IsChecked = enabled;
                }
            }
            if (_gcu?.State.IsValid == true && _catalog != null)
            {
                UpdateTray(_gcu.State);
            }
            else
            {
                SetTrayText("Mechrevo 模式切换" + (enabled ? "" : " · 自动切换已暂停"));
            }
        });
    }

    private void OnPowerStateChanged(bool isAc)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_exiting || _config == null)
            {
                return;
            }
            if (isAc)
            {
                _config.Update(s =>
                {
                    s.AutoSwitchEnabled = true;
                    s.PowerLockedOff = false;
                });
            }
            else
            {
                _config.Update(s =>
                {
                    s.AutoSwitchEnabled = false;
                    s.PowerLockedOff = true;
                });
            }
            SyncPowerStateUi(isAc);

            var message = isAc ? "AC状态，已开启自动模式切换" : "DC状态，已关闭自动模式切换";
            Logger.Info(message);
            if (_config.Settings.NotificationsEnabled)
            {
                _toast?.ShowMessage(message, null, isAc ? NotificationTone.Success : NotificationTone.Danger);
            }
            else
            {
                Logger.Info("通知已在设置中关闭，跳过电源状态通知");
            }
        });
    }

    private void SyncPowerStateUi(bool isAc)
    {
        if (_autoSwitchMenuItem != null)
        {
            _autoSwitchMenuItem.IsEnabled = isAc;
        }
        _mainWindow?.SetPowerState(isAc);
    }

    private void UpdateTray(GcuStateSnapshot snapshot)
    {
        if (_catalog == null)
        {
            return;
        }
        var name = GcuDisplay.DisplayName(snapshot, _catalog.Profiles);
        var paused = _config?.Settings.AutoSwitchEnabled == false ? " · 自动切换已暂停" : "";
        SetTrayText($"Mechrevo 模式切换 · {name}{paused}");
    }

    private void SetTrayText(string text)
    {
        if (_tray == null)
        {
            return;
        }
        try
        {
            _tray.ToolTipText = text;
        }
        catch
        {
            // ignore
        }
    }

    private void ExitApplication()
    {
        if (_exiting)
        {
            return;
        }
        _exiting = true;
        Logger.Info("应用退出");
        try
        {
            _tray?.Dispose();
        }
        catch
        {
            // ignore
        }
        try
        {
            _rules?.Dispose();
            _watcher?.Dispose();
            _power?.Dispose();
            _gcu?.Dispose();
            _toast?.Dispose();
        }
        catch (Exception ex)
        {
            Logger.Warn("退出清理异常: " + ex.Message);
        }
        try
        {
            if (_mainWindow != null)
            {
                _mainWindow.AllowClose = true;
                _mainWindow.Close();
            }
        }
        catch
        {
            // ignore
        }
        _idleTrimTimer?.Dispose();
        _desktop?.Shutdown();
    }
}
