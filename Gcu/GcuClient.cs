using MechrevoModeSwitcher.Core;
using MechrevoModeSwitcher.Models;

namespace MechrevoModeSwitcher.Gcu;

public enum GcuConnectionState
{
    Disconnected,
    Connecting,
    Connected
}

public enum ModeSwitchOutcome
{
    Confirmed,
    AlreadyInTarget,
    Failed
}

/// <summary>
/// GCU 客户端：后台连接/重连、只订阅 Fan/Status、接收只读状态；唯一允许发布的写操作是四个模式切换 Action。
/// </summary>
public sealed class GcuClient : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _switchLock = new(1, 1);
    private readonly object _stateGate = new();
    private Task? _runTask;
    private volatile MqttConnection? _connection;
    private GcuStateSnapshot _state = GcuStateSnapshot.Empty;
    private GcuConnectionState _connectionState = GcuConnectionState.Disconnected;
    private long _lastInvalidStatusRefreshTick;

    public GcuConnectionState ConnectionState => _connectionState;

    public GcuStateSnapshot State
    {
        get
        {
            lock (_stateGate)
            {
                return _state;
            }
        }
    }

    public event Action<GcuConnectionState>? ConnectionStateChanged;
    public event Action<GcuStateSnapshot>? StateChanged;

    public void Start()
    {
        if (_runTask != null)
        {
            return;
        }
        _runTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public async Task RefreshStatusAsync(CancellationToken ct = default)
    {
        var conn = _connection ?? throw new InvalidOperationException("GCU 未连接");
        await conn.PublishAsync(GcuProtocol.TopicFanControl, GcuProtocol.GetStatusJson, 1, ct).ConfigureAwait(false);
    }

    /// <summary>执行模式切换并等待 Fan/Status 回读确认；仅使用白名单内的 OPERATING_* 与狂暴子模式载荷。</summary>
    public async Task<ModeSwitchOutcome> SwitchModeAsync(ModeTarget target, TimeSpan? timeout = null)
    {
        await _switchLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var conn = _connection;
            if (conn == null || !conn.IsConnected || _connectionState != GcuConnectionState.Connected)
            {
                Logger.Warn("切换模式失败：GCU 未连接");
                return ModeSwitchOutcome.Failed;
            }

            var current = State;
            if (current.IsValid && IsTarget(current, target))
            {
                Logger.Info($"模式已在目标状态: {TargetSummary(target)}");
                return ModeSwitchOutcome.AlreadyInTarget;
            }

            var started = System.Diagnostics.Stopwatch.StartNew();
            var total = timeout ?? TimeSpan.FromMilliseconds(2600);

            if (!current.IsValid || !target.MatchesBaseMode(current.OperatingMode, current.CustomProfileIndex))
            {
                var payloads = GcuProtocol.BuildModeSwitchPayloads(target);
                try
                {
                    foreach (var (topic, json) in payloads)
                    {
                        await conn.PublishAsync(topic, json, 2, _cts.Token).ConfigureAwait(false);
                    }
                    Logger.Info($"已下发模式切换: {TargetSummary(target)} action={GcuProtocol.ModeAction(target.Mode)}");
                }
                catch (Exception ex)
                {
                    Logger.Warn("下发模式切换失败: " + ex.Message);
                    return ModeSwitchOutcome.Failed;
                }

                var baseConfirmed = await PublishAndConfirmAsync(
                    conn,
                    s => s.IsValid && target.MatchesBaseMode(s.OperatingMode, s.CustomProfileIndex),
                    total).ConfigureAwait(false);
                if (!baseConfirmed)
                {
                    var cur = State;
                    Logger.Warn($"模式切换未确认: 目标 {TargetSummary(target)}，" +
                                $"当前 {cur.OperatingMode}/{cur.CustomProfileIndex} ({cur.ProfileName})");
                    return ModeSwitchOutcome.Failed;
                }
            }

            if (target.IsTurbo && GcuProtocol.TurboSubModeSupported)
            {
                var wantSilent = target.TurboMode == TurboSubMode.Silent;
                var afterBase = State;
                if (!afterBase.IsValid || afterBase.IsSilentTurbo != wantSilent)
                {
                    var (topic, json) = GcuProtocol.BuildTurboSubModePayload(target.TurboMode);
                    try
                    {
                        await conn.PublishAsync(topic, json, 2, _cts.Token).ConfigureAwait(false);
                        Logger.Info($"已下发狂暴子模式切换: {GcuDisplay.TurboLabel(wantSilent)} action={(wantSilent ? "SET_CPU_CORE_OFFSET_SILENT" : "SET_CPU_CORE_OFFSET_EXTREME")}");
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn("下发狂暴子模式切换失败: " + ex.Message);
                        return ModeSwitchOutcome.Failed;
                    }

                    var subConfirmed = await PublishAndConfirmAsync(
                        conn,
                        s => s.IsValid && IsTarget(s, target),
                        TimeSpan.FromMilliseconds(2000)).ConfigureAwait(false);
                    if (!subConfirmed)
                    {
                        var cur = State;
                        Logger.Warn($"狂暴子模式未确认: 目标 {TargetSummary(target)}，" +
                                    $"当前 {cur.OperatingMode}/{cur.CustomProfileIndex} Silent={cur.Silent} Extreme={cur.Extreme}");
                        return ModeSwitchOutcome.Failed;
                    }
                }
            }

            var final = State;
            Logger.Info($"模式切换已确认: {TargetSummary(target)} 用时 {started.ElapsedMilliseconds}ms，" +
                        $"当前 {final.OperatingMode}/{final.CustomProfileIndex} ({final.ProfileName}) Silent={final.Silent} Extreme={final.Extreme}");
            return ModeSwitchOutcome.Confirmed;
        }
        finally
        {
            _switchLock.Release();
        }
    }

    private static string TargetSummary(ModeTarget target)
    {
        var profile = target.IsCustom ? target.ProfileIndex : 0;
        return $"mode={(int)target.Mode} profile={profile} turbo={(int)target.TurboMode}";
    }

    private async Task<bool> PublishAndConfirmAsync(
        MqttConnection conn,
        Func<GcuStateSnapshot, bool> predicate,
        TimeSpan total)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var confirmed = await WaitForAsync(predicate, TimeSpan.FromMilliseconds(350)).ConfigureAwait(false);
        if (!confirmed)
        {
            await TryRefreshStatusAsync(conn).ConfigureAwait(false);
            var remaining = total - started.Elapsed;
            if (remaining > TimeSpan.Zero)
            {
                confirmed = await WaitForAsync(predicate, remaining).ConfigureAwait(false);
            }
        }
        if (!confirmed)
        {
            await TryRefreshStatusAsync(conn).ConfigureAwait(false);
            confirmed = await WaitForAsync(predicate, TimeSpan.FromMilliseconds(900)).ConfigureAwait(false);
        }
        return confirmed;
    }

    private async Task TryRefreshStatusAsync(MqttConnection conn)
    {
        try
        {
            await conn.PublishAsync(GcuProtocol.TopicFanControl, GcuProtocol.GetStatusJson, 1, _cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // ignore
        }
    }

    private async Task<bool> WaitForAsync(Func<GcuStateSnapshot, bool> predicate, TimeSpan timeout)
    {
        if (predicate(State))
        {
            return true;
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(GcuStateSnapshot snapshot)
        {
            if (predicate(snapshot))
            {
                tcs.TrySetResult(true);
            }
        }

        StateChanged += Handler;
        try
        {
            if (predicate(State))
            {
                return true;
            }
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            cts.CancelAfter(timeout);
            try
            {
                await tcs.Task.WaitAsync(cts.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }
        finally
        {
            StateChanged -= Handler;
        }
    }

    private static bool IsTarget(GcuStateSnapshot state, ModeTarget target)
    {
        return state.IsValid && target.Matches(state.OperatingMode, state.CustomProfileIndex, state.IsSilentTurbo);
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var backoffMs = 1000;
        var slotIndex = 0;
        var slots = GcuProtocol.ClientSlots;

        while (!ct.IsCancellationRequested)
        {
            var slot = slots[slotIndex % slots.Length];
            var conn = new MqttConnection();
            var closedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            conn.Disconnected += () => closedTcs.TrySetResult(true);
            conn.MessageReceived += OnMessage;

            try
            {
                SetConnectionState(GcuConnectionState.Connecting);
                await conn.ConnectAsync(
                    GcuProtocol.Host, GcuProtocol.Port, slot.ClientId, slot.User, slot.Password, 30, ct).ConfigureAwait(false);
                await conn.SubscribeAsync(GcuProtocol.TopicFanStatus, 0, ct).ConfigureAwait(false);
                _connection = conn;
                SetConnectionState(GcuConnectionState.Connected);
                Logger.Info($"GCU MQTT 已连接: clientId={slot.ClientId}");
                backoffMs = 1000;

                try
                {
                    await conn.PublishAsync(GcuProtocol.TopicSystemControl, GcuProtocol.SystemOnJson, 1, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Logger.Warn("发送 System_ON 失败: " + ex.Message);
                }
                await conn.PublishAsync(GcuProtocol.TopicFanControl, GcuProtocol.GetStatusJson, 1, ct).ConfigureAwait(false);

                using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var pingTask = Task.Run(async () =>
                {
                    while (!pingCts.IsCancellationRequested)
                    {
                        try
                        {
                            await Task.Delay(TimeSpan.FromSeconds(20), pingCts.Token).ConfigureAwait(false);
                            await conn.PingAsync(pingCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        catch
                        {
                            break;
                        }
                    }
                }, pingCts.Token);

                try
                {
                    await closedTcs.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                finally
                {
                    pingCts.Cancel();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 正常退出。
            }
            catch (Exception ex)
            {
                Logger.Warn($"GCU MQTT 连接失败({slot.ClientId}): {ex.Message}");
                slotIndex++;
            }
            finally
            {
                if (ReferenceEquals(_connection, conn))
                {
                    _connection = null;
                }
                try
                {
                    await conn.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                    // ignore
                }
                SetConnectionState(GcuConnectionState.Disconnected);
            }

            if (ct.IsCancellationRequested)
            {
                break;
            }
            try
            {
                await Task.Delay(backoffMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            backoffMs = Math.Min(backoffMs * 2, 30_000);
        }

        SetConnectionState(GcuConnectionState.Disconnected);
    }

    private void SetConnectionState(GcuConnectionState state)
    {
        if (_connectionState == state)
        {
            return;
        }
        _connectionState = state;
        try
        {
            ConnectionStateChanged?.Invoke(state);
        }
        catch (Exception ex)
        {
            Logger.Warn("ConnectionStateChanged 事件异常: " + ex.Message);
        }
    }

    private void OnMessage(string topic, string payload)
    {
        if (!string.Equals(topic, GcuProtocol.TopicFanStatus, StringComparison.Ordinal))
        {
            return;
        }
        try
        {
            var snapshot = GcuStateParser.Parse(payload, DateTimeOffset.Now);
            if (snapshot.OperatingMode < 0)
            {
                // GCU 在模式切换前后会短暂上报 OperatingMode=-1；不能用它覆盖最后一次有效状态，否则界面会卡在“读取中”。
                bool hadValid;
                lock (_stateGate)
                {
                    hadValid = _state.IsValid;
                }
                Logger.Info($"[Fan/Status] 忽略瞬时无效状态 OperatingMode={snapshot.OperatingMode}（{(hadValid ? "保留上次有效状态" : "当前无有效状态")}），稍后重查");
                ScheduleStatusRefresh();
                return;
            }

            bool changed;
            lock (_stateGate)
            {
                changed = !_state.SameContentAs(snapshot);
                _state = snapshot;
            }
            if (changed)
            {
                Logger.Info($"[Fan/Status] OperatingMode={snapshot.OperatingMode} CustomProfileIndex={snapshot.CustomProfileIndex} " +
                            $"ProfileName={snapshot.ProfileName} Table={snapshot.FanTableName} PL={snapshot.CpuPl1}/{snapshot.CpuPl2}/{snapshot.CpuPl4} " +
                            $"TCC={snapshot.CpuTccOffset} TGP={snapshot.GpuTgp} DB={snapshot.GpuDynamicBoost} " +
                            $"Silent={snapshot.Silent} Extreme={snapshot.Extreme}");
                try
                {
                    StateChanged?.Invoke(snapshot);
                }
                catch (Exception ex)
                {
                    Logger.Warn("StateChanged 事件异常: " + ex.Message);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("解析 Fan/Status 失败: " + ex.Message);
        }
    }

    private void ScheduleStatusRefresh()
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastInvalidStatusRefreshTick);
        if (now - last < 1200)
        {
            return;
        }
        Interlocked.Exchange(ref _lastInvalidStatusRefreshTick, now);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, _cts.Token).ConfigureAwait(false);
                var conn = _connection;
                if (conn != null && conn.IsConnected && _connectionState == GcuConnectionState.Connected)
                {
                    await conn.PublishAsync(GcuProtocol.TopicFanControl, GcuProtocol.GetStatusJson, 1, _cts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // 重查失败由后续状态或重连恢复。
            }
        });
    }

    public void Dispose()
    {
        try
        {
            _cts.Cancel();
        }
        catch
        {
            // ignore
        }
        var conn = _connection;
        _connection = null;
        if (conn != null)
        {
            try
            {
                conn.DisposeAsync().AsTask().Wait(800);
            }
            catch
            {
                // ignore
            }
        }
        _cts.Dispose();
        _switchLock.Dispose();
    }
}
