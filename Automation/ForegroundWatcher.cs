using System.Runtime.InteropServices;
using MechrevoModeSwitcher.Core;

namespace MechrevoModeSwitcher.Automation;

/// <summary>前台进程只保留 PID 与进程名（进程名由系统低权限查询，不读取目标进程内存/模块）。</summary>
public sealed record ForegroundProcessInfo(int Pid, string ProcessName);

/// <summary>事件驱动的前台窗口监听（SetWinEventHook EVENT_SYSTEM_FOREGROUND，WINEVENT_OUTOFCONTEXT 无注入），无轮询。</summary>
public sealed class ForegroundWatcher : IDisposable
{
    private const uint EventSystemForeground = 0x0003;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WmQuit = 0x0012;

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint dwEventThread, uint dwmsEventTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PtX;
        public int PtY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc,
        uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private readonly WinEventDelegate _callback;
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hook;
    private volatile bool _disposed;

    public event Action<ForegroundProcessInfo>? ForegroundChanged;

    public ForegroundWatcher()
    {
        _callback = OnWinEvent;
    }

    public void Start()
    {
        if (_thread != null)
        {
            return;
        }
        _thread = new Thread(HookThread)
        {
            IsBackground = true,
            Name = "ForegroundHook"
        };
        _thread.Start();
    }

    public ForegroundProcessInfo? GetForeground()
    {
        var hwnd = GetForegroundWindow();
        return hwnd == IntPtr.Zero ? null : DescribeWindow(hwnd);
    }

    private void HookThread()
    {
        _threadId = GetCurrentThreadId();
        _hook = SetWinEventHook(
            EventSystemForeground, EventSystemForeground, IntPtr.Zero, _callback, 0, 0, WineventOutOfContext);
        if (_hook == IntPtr.Zero)
        {
            Logger.Warn("SetWinEventHook 失败: " + Marshal.GetLastWin32Error());
            return;
        }
        try
        {
            while (!_disposed && GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        finally
        {
            if (_hook != IntPtr.Zero)
            {
                UnhookWinEvent(_hook);
                _hook = IntPtr.Zero;
            }
        }
    }

    private void OnWinEvent(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint dwEventThread, uint dwmsEventTime)
    {
        if (eventType != EventSystemForeground)
        {
            return;
        }
        var info = DescribeWindow(hwnd);
        if (info == null)
        {
            return;
        }
        try
        {
            ForegroundChanged?.Invoke(info);
        }
        catch (Exception ex)
        {
            Logger.Warn("ForegroundChanged 事件异常: " + ex.Message);
        }
    }

    public static ForegroundProcessInfo? DescribeWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return null;
        }
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
        {
            return null;
        }
        try
        {
            // 通过系统进程快照取进程名：不打开目标进程句柄、不读取模块/内存，避免触发 ACE 等反作弊检测。
            var rawName = SafeProcess.TryGetProcessName((int)pid);
            if (string.IsNullOrWhiteSpace(rawName))
            {
                return null;
            }
            var name = ConfigStore.NormalizeProcessName(rawName);
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }
            return new ForegroundProcessInfo((int)pid, name);
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        if (_threadId != 0)
        {
            PostThreadMessage(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
        }
        try
        {
            _thread?.Join(500);
        }
        catch
        {
            // ignore
        }
    }
}
