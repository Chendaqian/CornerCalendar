using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace CornerCalendar.Core.Helpers;

/// <summary>
/// 任务栏时钟点击事件参数（屏幕物理像素坐标）。
/// </summary>
public sealed class TaskbarClockClickEventArgs : EventArgs
{
    public TaskbarClockClickEventArgs(int x, int y, nint monitorHandle)
    {
        X = x;
        Y = y;
        MonitorHandle = monitorHandle;
    }

    public int X { get; }

    public int Y { get; }

    /// <summary>点击所在显示器的句柄，用于把面板显示在同一块屏幕上。</summary>
    public nint MonitorHandle { get; }
}

/// <summary>
/// 任务栏时钟左键点击拦截器（WH_MOUSE_LL）。
/// </summary>
/// <remarks>
/// 命中时钟区域时吞掉这次点击，系统日历面板因此不会弹出，改为由应用处理；
/// 其余鼠标事件原样放行，右键菜单和通知中心行为保持不变。
/// 检查坐标和实际命中窗口：不注入 explorer、不创建任何覆盖窗口。
/// 回调运行在安装钩子的 UI 线程上，因此事件必须异步派发，避免阻塞系统钩子。
/// </remarks>
public sealed class TaskbarClockClickInterceptor : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmLeftButtonDown = 0x0201;
    private const int WmLeftButtonUp = 0x0202;
    private const int WmLeftButtonDoubleClick = 0x0203;

    private static readonly object HookSync = new();

    // 低级鼠标钩子是静态回调，需要静态字段找回当前实例
    private static TaskbarClockClickInterceptor? _active;

    private static LowLevelMouseProc? _hookProc;

    private readonly Dispatcher _dispatcher;
    private IntPtr _hookHandle;
    private bool _swallowNextUp;

    public TaskbarClockClickInterceptor()
    {
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
    }

    /// <summary>点击任务栏时钟（已被吞掉，系统不会再弹日历面板）。</summary>
    public event EventHandler<TaskbarClockClickEventArgs>? ClockClicked;

    /// <summary>是否启用拦截。关闭时卸载钩子，开机/切换设置时再安装。</summary>
    public bool Enabled { get; set; } = true;

    public bool IsHooked => Volatile.Read(ref _hookHandle) != IntPtr.Zero;

    public bool Start()
    {
        lock (HookSync)
        {
            if (_hookHandle != IntPtr.Zero)
                return true;

            _hookProc ??= HookCallback;
            _active = this;
            _hookHandle = SetWindowsHookExW(WhMouseLl, _hookProc, GetModuleHandleW(null), 0);
            if (_hookHandle == IntPtr.Zero)
            {
                _active = null;
                Debug.WriteLine($"CornerCalendar: 安装鼠标钩子失败: {Marshal.GetLastWin32Error()}");
                return false;
            }

            return true;
        }
    }

    public void Stop()
    {
        lock (HookSync)
        {
            _swallowNextUp = false;
            if (ReferenceEquals(_active, this))
                _active = null;

            if (_hookHandle != IntPtr.Zero)
            {
                _ = UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
            }
        }
    }

    public void Dispose() => Stop();

    private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        TaskbarClockClickInterceptor? interceptor = _active;
        if (nCode < 0 || interceptor == null || !interceptor.Enabled)
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);

        int message = (int)wParam;
        if (message is not (WmLeftButtonDown or WmLeftButtonUp or WmLeftButtonDoubleClick))
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);

        try
        {
            if (message == WmLeftButtonDown)
            {
                if (interceptor.TryHandleClockDown(lParam))
                    return new IntPtr(1);
            }
            else if (interceptor.TryHandleSwallowedUp(message))
            {
                return new IntPtr(1);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CornerCalendar: 任务栏时钟点击处理失败: {ex.Message}");
        }

        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    /// <summary>
    /// 判断这次按下是否落在时钟上：是则吞掉并触发事件。
    /// 缓存不可用或过期时先刷新、本次放行，宁可让系统弹一次也比误吞别处点击安全。
    /// </summary>
    private bool TryHandleClockDown(IntPtr lParam)
    {
        if (!TaskbarClockHelper.IsCacheFresh)
        {
            TaskbarClockHelper.RefreshInBackground();
            return false;
        }

        MouseHookData data = Marshal.PtrToStructure<MouseHookData>(lParam);
        if (TaskbarClockHelper.CachedTargetAt(data.Point.X, data.Point.Y) is not TaskbarClockTarget target)
            return false;

        if (DisplayMonitorHelper.IsClockHidden(target.MonitorHandle))
            return false;

        if (!TaskbarClockHelper.IsTaskbarExposedAt(target, data.Point.X, data.Point.Y))
            return false;

        _swallowNextUp = true;
        RaiseClockClicked(data.Point.X, data.Point.Y, target.MonitorHandle);
        return true;
    }

    private bool TryHandleSwallowedUp(int message)
    {
        if (!_swallowNextUp)
            return false;

        if (message == WmLeftButtonUp)
            _swallowNextUp = false;

        return true;
    }

    private void RaiseClockClicked(int x, int y, nint monitorHandle)
    {
        EventHandler<TaskbarClockClickEventArgs>? handler = ClockClicked;
        if (handler == null)
            return;

        TaskbarClockClickEventArgs args = new(x, y, monitorHandle);
        _dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() => handler(this, args)));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseHookData
    {
        public NativePoint Point;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelMouseProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);
}