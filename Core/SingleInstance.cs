namespace MechrevoModeSwitcher.Core;

/// <summary>单实例互斥；第二个实例通过命名事件唤起第一个实例的窗口后退出。</summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\MechrevoModeSwitcher.Instance.v1";
    private const string EventName = @"Local\MechrevoModeSwitcher.ShowWindow.v1";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private CancellationTokenSource? _listenCts;

    public bool IsFirstInstance { get; }

    public SingleInstance()
    {
        _mutex = new Mutex(true, MutexName, out var createdNew);
        IsFirstInstance = createdNew;
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
    }

    public void SignalShow()
    {
        try
        {
            _showEvent.Set();
        }
        catch
        {
            // 忽略跨会话信号失败。
        }
    }

    public void StartShowListener(Action onShow)
    {
        _listenCts = new CancellationTokenSource();
        var ct = _listenCts.Token;
        Task.Run(() =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (_showEvent.WaitOne(500))
                    {
                        onShow();
                    }
                }
                catch
                {
                    break;
                }
            }
        }, ct);
    }

    public void Dispose()
    {
        try
        {
            _listenCts?.Cancel();
        }
        catch
        {
            // ignore
        }
        _listenCts?.Dispose();
        _showEvent.Dispose();
        if (IsFirstInstance)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // ignore
            }
        }
        _mutex.Dispose();
    }
}
