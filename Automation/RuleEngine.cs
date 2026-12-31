using System.Diagnostics;
using MechrevoModeSwitcher.Core;
using MechrevoModeSwitcher.Gcu;
using MechrevoModeSwitcher.Models;
using MechrevoModeSwitcher.Notifications;

namespace MechrevoModeSwitcher.Automation;

/// <summary>
/// 规则引擎：跟踪所有正在运行的关联软件进程，按性能等级仲裁最高目标模式；
/// 当前模式与目标一致时不切换、不通知；最高优先级应用退出后降级到次高，全部退出后回退默认模式。
/// </summary>
public sealed class RuleEngine : IDisposable
{
    private sealed class TrackedApp
    {
        public string RuleId { get; init; } = "";
        public int Pid { get; init; }
        public string ProcessName { get; init; } = "";
        public CancellationTokenSource Cts { get; init; } = null!;
    }

    private readonly ConfigStore _config;
    private readonly GcuClient _gcu;
    private readonly ForegroundWatcher _watcher;
    private readonly CustomProfileCatalog _catalog;
    private readonly ToastService _toast;
    private readonly SemaphoreSlim _switchLock = new(1, 1);
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<TrackedApp> _tracked = new();

    private CancellationTokenSource? _pendingCts;
    private ModeTarget? _desiredTarget;
    private long _generation;
    private bool _disposed;

    public event Action<string>? ActivityChanged;

    public RuleEngine(
        ConfigStore config, GcuClient gcu, ForegroundWatcher watcher,
        CustomProfileCatalog catalog, ToastService toast)
    {
        _config = config;
        _gcu = gcu;
        _watcher = watcher;
        _catalog = catalog;
        _toast = toast;
    }

    public void Start()
    {
        _config.Changed += OnConfigChanged;
        _watcher.ForegroundChanged += OnForegroundChanged;
        _gcu.ConnectionStateChanged += OnGcuConnectionChanged;

        if (_config.Settings.AutoSwitchEnabled)
        {
            _ = Task.Run(() => ScanRunningRules("启动扫描"));
        }
    }

    private void OnGcuConnectionChanged(GcuConnectionState state)
    {
        if (state != GcuConnectionState.Connected)
        {
            return;
        }
        // 连接后主动拉取一次只读状态，保证 UI/规则判定有基线；并补发断线期间未完成的切换。
        _ = Task.Run(async () =>
        {
            try
            {
                await _gcu.RefreshStatusAsync(_lifetime.Token).ConfigureAwait(false);
            }
            catch
            {
                // ignore
            }

            bool hasTracked;
            lock (_gate)
            {
                hasTracked = _tracked.Count > 0;
                if (hasTracked)
                {
                    _desiredTarget = null;
                }
            }
            if (hasTracked && !_disposed && _config.Settings.AutoSwitchEnabled)
            {
                Reconcile("控制中心已连接", fromExit: false);
            }
        });
    }

    private void OnConfigChanged()
    {
        if (_disposed)
        {
            return;
        }
        var settings = _config.Settings;
        if (!settings.AutoSwitchEnabled)
        {
            List<TrackedApp> toCancel;
            lock (_gate)
            {
                toCancel = _tracked.ToList();
                _tracked.Clear();
                _desiredTarget = null;
                CancelPendingLocked();
            }
            foreach (var app in toCancel)
            {
                CancelQuietly(app.Cts);
            }
            return;
        }

        var removed = PruneTracked(settings);
        _ = Task.Run(() =>
        {
            try
            {
                var added = ScanRunning(settings, "配置变更");
                Reconcile("配置变更", fromExit: removed && !added);
            }
            catch (Exception ex)
            {
                Logger.Warn("配置变更扫描异常: " + ex.Message);
            }
        });
    }

    private void OnForegroundChanged(ForegroundProcessInfo info)
    {
        if (_disposed || info.Pid == Environment.ProcessId)
        {
            return;
        }
        var settings = _config.Settings;
        if (!settings.AutoSwitchEnabled)
        {
            return;
        }

        var rule = FindMatchingRule(settings, info);
        if (rule == null)
        {
            // 切到其他非规则前台（如 Alt-Tab/桌面）不立即回退：等待被跟踪进程真正退出。
            return;
        }
        if (TryTrack(rule, info, "前台"))
        {
            Reconcile($"前台: {rule.DisplayName}", fromExit: false);
        }
    }

    private bool PruneTracked(AppSettings settings)
    {
        List<TrackedApp> removed = new();
        lock (_gate)
        {
            for (var i = _tracked.Count - 1; i >= 0; i--)
            {
                var app = _tracked[i];
                var rule = settings.Rules.FirstOrDefault(r =>
                    r.Id == app.RuleId && r.Enabled && !string.IsNullOrWhiteSpace(r.ProcessName));
                if (rule == null)
                {
                    _tracked.RemoveAt(i);
                    removed.Add(app);
                }
            }
        }
        foreach (var app in removed)
        {
            CancelQuietly(app.Cts);
        }
        return removed.Count > 0;
    }

    private bool TryTrack(SwitchRule rule, ForegroundProcessInfo info, string source)
    {
        if (_disposed)
        {
            return false;
        }
        var settings = _config.Settings;
        if (!settings.AutoSwitchEnabled)
        {
            return false;
        }

        TrackedApp app;
        lock (_gate)
        {
            if (_tracked.Any(a => a.RuleId == rule.Id && a.Pid == info.Pid))
            {
                return false;
            }
            app = new TrackedApp
            {
                RuleId = rule.Id,
                Pid = info.Pid,
                ProcessName = info.ProcessName,
                Cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token)
            };
            _tracked.Add(app);
        }

        Logger.Info($"规则命中（{source}）: {rule.DisplayName} ({info.ProcessName}, PID {info.Pid}) → {GcuDisplay.DisplayName(rule.Target, _catalog.Profiles)}");
        var token = app.Cts.Token;
        _ = Task.Run(() => WatchProcessExitAsync(app, token));
        return true;
    }

    /// <summary>扫描当前已经在运行的进程，把所有命中的关联软件实例加入跟踪。</summary>
    private void ScanRunningRules(string source)
    {
        if (_disposed)
        {
            return;
        }
        try
        {
            var settings = _config.Settings;
            if (!settings.AutoSwitchEnabled)
            {
                return;
            }
            if (ScanRunning(settings, source))
            {
                Reconcile(source, fromExit: false);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("扫描已运行关联软件异常: " + ex.Message);
        }
    }

    private bool ScanRunning(AppSettings settings, string source)
    {
        var added = false;
        var selfPid = Environment.ProcessId;

        var foreground = _watcher.GetForeground();
        if (foreground != null && foreground.Pid != selfPid)
        {
            var fgRule = FindMatchingRule(settings, foreground);
            if (fgRule != null)
            {
                added |= TryTrack(fgRule, foreground, source);
            }
        }

        var wantedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in settings.Rules)
        {
            if (rule.Enabled && !string.IsNullOrWhiteSpace(rule.ProcessName))
            {
                wantedNames.Add(ConfigStore.NormalizeProcessName(rule.ProcessName));
            }
        }
        if (wantedNames.Count == 0)
        {
            return added;
        }

        // 仅按规则中的进程名查询系统进程快照，避免遍历所有进程并逐个打开句柄。
        foreach (var wantedName in wantedNames)
        {
            var bareName = Path.GetFileNameWithoutExtension(wantedName);
            if (string.IsNullOrWhiteSpace(bareName))
            {
                continue;
            }
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(bareName);
            }
            catch
            {
                continue;
            }
            foreach (var process in processes)
            {
                try
                {
                    var pid = process.Id;
                    if (pid <= 4 || pid == selfPid)
                    {
                        continue;
                    }
                    var info = new ForegroundProcessInfo(pid, wantedName);
                    var rule = FindMatchingRule(settings, info);
                    if (rule == null)
                    {
                        continue;
                    }
                    added |= TryTrack(rule, info, source);
                }
                catch
                {
                    // ignore
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        return added;
    }

    private async Task WatchProcessExitAsync(TrackedApp app, CancellationToken token)
    {
        try
        {
            try
            {
                await SafeProcess.WaitForExitAsync(app.Pid, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                // 进程访问异常按退出处理。
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            bool removed;
            lock (_gate)
            {
                removed = _tracked.Remove(app);
            }
            if (!removed || _disposed)
            {
                return;
            }

            var settings = _config.Settings;
            if (!settings.AutoSwitchEnabled)
            {
                return;
            }
            var rule = settings.Rules.FirstOrDefault(r => r.Id == app.RuleId);
            var label = string.IsNullOrWhiteSpace(rule?.DisplayName) ? app.ProcessName : rule!.DisplayName;
            Logger.Info($"被监测进程已退出: {label} (PID {app.Pid})，重新评估最高优先级模式");
            Reconcile($"应用退出: {label}", fromExit: true);
        }
        catch (Exception ex)
        {
            Logger.Warn("监听进程退出异常: " + ex.Message);
        }
        finally
        {
            try
            {
                app.Cts.Dispose();
            }
            catch
            {
                // ignore
            }
        }
    }

    /// <summary>重算当前所有运行中关联软件的最高性能目标；目标不变时不做任何动作。</summary>
    private void Reconcile(string source, bool fromExit)
    {
        if (_disposed)
        {
            return;
        }
        var settings = _config.Settings;
        if (!settings.AutoSwitchEnabled)
        {
            return;
        }

        ModeTarget? next;
        string? nextName;
        ModeTarget? target = null;
        long generation = 0;
        CancellationToken token = default;
        var noAction = false;
        lock (_gate)
        {
            next = ResolveDesiredTargetLocked(settings, out nextName);
            if (SameTarget(_desiredTarget, next))
            {
                return;
            }
            _desiredTarget = next;
            CancelPendingLocked();
            if (next == null && settings.DefaultNoAction)
            {
                noAction = true;
            }
            else
            {
                generation = _generation;
                _pendingCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                token = _pendingCts.Token;
                target = next ?? settings.DefaultTarget;
            }
        }

        if (noAction)
        {
            Logger.Info($"模式仲裁（{source}）: 软件退出后无操作，不切换也不通知");
            return;
        }

        var applyTarget = target.GetValueOrDefault();
        var delay = fromExit ? settings.RevertDelayMs : settings.EnterDebounceMs;
        var reason = next != null ? $"规则: {nextName}" : (fromExit ? "回退默认模式" : "无匹配规则");
        Logger.Info($"模式仲裁（{source}）: 目标 {GcuDisplay.DisplayName(applyTarget, _catalog.Profiles)}（{reason}），延迟 {delay}ms");
        _ = Task.Run(() => ApplyAfterDelayAsync(applyTarget, reason, delay, generation, token));
    }

    private ModeTarget? ResolveDesiredTargetLocked(AppSettings settings, out string? ruleName)
    {
        if (_tracked.Count == 0)
        {
            ruleName = null;
            return null;
        }

        var current = _gcu.State;
        ModeTarget? best = null;
        var bestRank = int.MinValue;
        var bestMatchesCurrent = false;
        string? bestName = null;

        // 按配置顺序遍历，保证同等级目标的稳定顺序；同等级优先保留与当前模式一致的目标。
        foreach (var rule in settings.Rules)
        {
            if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.ProcessName))
            {
                continue;
            }
            if (!_tracked.Any(a => a.RuleId == rule.Id))
            {
                continue;
            }
            var target = rule.Target;
            var rank = target.PerformanceRank;
            var matchesCurrent = current.IsValid &&
                                 target.Matches(current.OperatingMode, current.CustomProfileIndex, current.IsSilentTurbo);
            if (best == null || rank > bestRank || (rank == bestRank && matchesCurrent && !bestMatchesCurrent))
            {
                best = target;
                bestRank = rank;
                bestMatchesCurrent = matchesCurrent;
                bestName = rule.DisplayName;
            }
        }
        ruleName = bestName;
        return best;
    }

    private async Task ApplyAfterDelayAsync(
        ModeTarget target, string reason, int delayMs, long generation, CancellationToken token)
    {
        try
        {
            if (delayMs > 0)
            {
                await Task.Delay(delayMs, token).ConfigureAwait(false);
            }
            if (token.IsCancellationRequested || !IsGenerationActive(generation))
            {
                return;
            }
            await ApplyTargetAsync(target, reason, generation, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Logger.Warn("延迟切换异常: " + ex.Message);
        }
    }

    private async Task ApplyTargetAsync(ModeTarget target, string reason, long generation, CancellationToken token)
    {
        try
        {
            await _switchLock.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            if (token.IsCancellationRequested || !IsGenerationActive(generation))
            {
                return;
            }
            if (!_config.Settings.AutoSwitchEnabled)
            {
                return;
            }
            if (_gcu.ConnectionState != GcuConnectionState.Connected)
            {
                Logger.Warn($"跳过切换（GCU 未连接）: {reason}");
                ActivityChanged?.Invoke("GCU 未连接，未执行切换");
                return;
            }

            var current = _gcu.State;
            if (current.IsValid &&
                target.Matches(current.OperatingMode, current.CustomProfileIndex, current.IsSilentTurbo))
            {
                Logger.Info($"当前模式与目标一致，不切换也不通知: {GcuDisplay.DisplayName(target, _catalog.Profiles)}（{reason}）");
                return;
            }

            var outcome = await _gcu.SwitchModeAsync(target).ConfigureAwait(false);
            if (outcome == ModeSwitchOutcome.Confirmed)
            {
                var name = GcuDisplay.DisplayName(target, _catalog.Profiles);
                Logger.Info($"自动切换成功: 已切换至 {name}（{reason}）");
                if (_config.Settings.NotificationsEnabled)
                {
                    _toast.ShowModeSwitched(name, "自动切换");
                }
                else
                {
                    Logger.Info("通知已在设置中关闭，跳过通知");
                }
                ActivityChanged?.Invoke($"已切换至 {name}");
            }
            else if (outcome == ModeSwitchOutcome.Failed)
            {
                Logger.Warn($"自动切换未确认: 目标 {target.Mode}/{target.ProfileIndex}/{(int)target.TurboMode}（{reason}）");
                ActivityChanged?.Invoke("模式切换未确认");
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("自动切换异常: " + ex.Message);
        }
        finally
        {
            _switchLock.Release();
        }
    }

    private static bool SameTarget(ModeTarget? a, ModeTarget? b)
    {
        return a.HasValue == b.HasValue && (!a.HasValue || a.GetValueOrDefault().Equals(b.GetValueOrDefault()));
    }

    private bool IsGenerationActive(long generation)
    {
        lock (_gate)
        {
            return _generation == generation;
        }
    }

    private void CancelPendingLocked()
    {
        try
        {
            _pendingCts?.Cancel();
        }
        catch
        {
            // ignore
        }
        _pendingCts?.Dispose();
        _pendingCts = null;
        _generation++;
    }

    private static void CancelQuietly(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch
        {
            // ignore
        }
    }

    private static SwitchRule? FindMatchingRule(AppSettings settings, ForegroundProcessInfo info)
    {
        // 仅按进程名匹配，不打开目标进程读取模块/路径（避免触发反作弊的进程访问检测）。
        foreach (var rule in settings.Rules)
        {
            if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.ProcessName))
            {
                continue;
            }
            var ruleName = ConfigStore.NormalizeProcessName(rule.ProcessName);
            if (string.Equals(ruleName, info.ProcessName, StringComparison.OrdinalIgnoreCase))
            {
                return rule;
            }
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _config.Changed -= OnConfigChanged;
        _watcher.ForegroundChanged -= OnForegroundChanged;
        _gcu.ConnectionStateChanged -= OnGcuConnectionChanged;
        try
        {
            _lifetime.Cancel();
        }
        catch
        {
            // ignore
        }
        List<TrackedApp> toCancel;
        lock (_gate)
        {
            toCancel = _tracked.ToList();
            _tracked.Clear();
            CancelPendingLocked();
        }
        foreach (var app in toCancel)
        {
            CancelQuietly(app.Cts);
        }
        _lifetime.Dispose();
        _switchLock.Dispose();
    }
}
