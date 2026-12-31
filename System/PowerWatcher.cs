using System.Runtime.InteropServices;
using MechrevoModeSwitcher.Core;

namespace MechrevoModeSwitcher.SystemServices;

/// <summary>监听笔记本 AC/DC 供电状态（GetSystemPowerStatus + 隐藏顶层窗口接收 WM_POWERBROADCAST）。</summary>
public sealed class PowerWatcher : IDisposable
{
    private const uint WmPowerBroadcast = 0x0218;
    private const uint WmQuit = 0x0012;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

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

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WndClassEx lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClass(string lpClassName, IntPtr hInstance);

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

    private readonly WndProcDelegate _wndProc;
    private readonly object _gate = new();
    private Thread? _thread;
    private uint _threadId;
    private volatile bool _isAcPower;
    private bool _started;
    private volatile bool _disposed;

    /// <summary>true = 已连接电源（AC）；false = 电池供电（DC）。无法识别的状态按 AC 处理。</summary>
    public bool IsAcPower => _isAcPower;

    public event Action<bool>? PowerStateChanged;

    public PowerWatcher()
    {
        _wndProc = WndProc;
        _isAcPower = QueryAcPower();
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed)
            {
                return;
            }
            _started = true;
        }
        _thread = new Thread(MessageThread)
        {
            IsBackground = true,
            Name = "PowerWatcher"
        };
        _thread.Start();
    }

    private static bool QueryAcPower()
    {
        try
        {
            if (GetSystemPowerStatus(out var status))
            {
                // 0 = Offline（电池），1 = Online（AC），255 = Unknown（按 AC 处理避免误锁）。
                return status.ACLineStatus != 0;
            }
        }
        catch
        {
            // ignore
        }
        return true;
    }

    private void MessageThread()
    {
        _threadId = GetCurrentThreadId();
        var className = "MechrevoPowerWatcher_" + Guid.NewGuid().ToString("N");
        var hInstance = GetModuleHandle(null);
        var wc = new WndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            lpszClassName = className
        };
        ushort atom = 0;
        IntPtr hwnd = IntPtr.Zero;
        try
        {
            atom = RegisterClassEx(ref wc);
            if (atom != 0)
            {
                // 不可见的顶层窗口，用于接收 WM_POWERBROADCAST 广播（消息专用窗口收不到广播）。
                hwnd = CreateWindowEx(
                    0, className, "", 0,
                    0, 0, 0, 0,
                    IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            }
            if (hwnd == IntPtr.Zero)
            {
                Logger.Warn("电源监听窗口创建失败，无法接收 AC/DC 切换事件: " + Marshal.GetLastWin32Error());
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("电源监听初始化异常: " + ex.Message);
        }

        // 补偿构造与线程启动之间的状态变化。
        RefreshState();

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
            if (hwnd != IntPtr.Zero)
            {
                DestroyWindow(hwnd);
            }
            if (atom != 0)
            {
                UnregisterClass(className, hInstance);
            }
        }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmPowerBroadcast)
        {
            RefreshState();
            return IntPtr.Zero;
        }
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void RefreshState()
    {
        var isAc = QueryAcPower();
        if (isAc == _isAcPower)
        {
            return;
        }
        _isAcPower = isAc;
        Logger.Info($"电源状态变化: {(isAc ? "AC（插电）" : "DC（电池）")}");
        try
        {
            PowerStateChanged?.Invoke(isAc);
        }
        catch (Exception ex)
        {
            Logger.Warn("PowerStateChanged 事件异常: " + ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        var tid = _threadId;
        if (tid != 0)
        {
            try
            {
                PostThreadMessage(tid, WmQuit, IntPtr.Zero, IntPtr.Zero);
            }
            catch
            {
                // ignore
            }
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
