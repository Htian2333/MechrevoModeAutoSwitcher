using Avalonia.Threading;
using MechrevoModeSwitcher.Core;

namespace MechrevoModeSwitcher.Notifications;

/// <summary>通知文字语义色调。</summary>
public enum NotificationTone
{
    Default,
    Success,
    Danger
}

/// <summary>应用自绘通知服务：始终复用同一个右下角小窗，新通知覆盖旧通知并重新计时，不堆积。</summary>
public sealed class ToastService : IDisposable
{
    private readonly object _gate = new();
    private NotificationWindow? _window;
    private bool _disposed;

    /// <summary>通知完整展示停留时长（毫秒），由设置项同步。</summary>
    public int HoldDurationMs { get; set; } = 1500;

    public void ShowModeSwitched(string modeDisplayName, string subtitle = "自动切换")
    {
        ShowMessage($"已切换至 {modeDisplayName}", subtitle, NotificationTone.Default);
    }

    /// <summary>通用通知；subtitle 为空时仅显示主文案。</summary>
    public void ShowMessage(string message, string? subtitle = null, NotificationTone tone = NotificationTone.Default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(message))
        {
            return;
        }
        if (Dispatcher.UIThread.CheckAccess())
        {
            ShowOnUiThread(message, subtitle, tone);
            return;
        }
        try
        {
            Dispatcher.UIThread.Post(() => ShowOnUiThread(message, subtitle, tone));
        }
        catch
        {
            // 应用关闭阶段忽略。
        }
    }

    private void ShowOnUiThread(string message, string? subtitle, NotificationTone tone)
    {
        if (_disposed)
        {
            return;
        }
        try
        {
            NotificationWindow window;
            lock (_gate)
            {
                _window ??= new NotificationWindow();
                window = _window;
            }
            window.HoldDurationMs = HoldDurationMs;
            window.ShowNotification(message, subtitle, tone);
            Logger.Info("通知已显示: " + message);
        }
        catch (Exception ex)
        {
            Logger.Warn("通知显示失败（已忽略）: " + ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        NotificationWindow? window;
        lock (_gate)
        {
            window = _window;
            _window = null;
        }
        if (window == null)
        {
            return;
        }
        try
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                window.CloseSafely();
            }
            else
            {
                Dispatcher.UIThread.Post(window.CloseSafely);
            }
        }
        catch
        {
            // ignore
        }
    }
}
