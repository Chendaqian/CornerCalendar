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
/// 钩子独占消息循环，只有命中时钟的点击才异步派发到 UI 线程。
/// </remarks>
public sealed class TaskbarClockClickInterceptor : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmLeftButtonDown = 0x0201;
    private const int WmLeftButtonUp = 0x0202;
    private const int WmLeftButtonDoubleClick = 0x0203;

    private readonly object _hookSync = new();
    private readonly LowLevelMouseProc _hookProc;
    private readonly Dispatcher _dispatcher;
    private volatile Dispatcher? _hookDispatcher;
    private volatile bool _enabled = true;
    private bool _swallowNextUp;

    public TaskbarClockClickInterceptor()
    {
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _hookProc = HookCallback;
    }

    /// <summary>点击任务栏时钟（已被吞掉，系统不会再弹日历面板）。</summary>
    public event EventHandler<TaskbarClockClickEventArgs>? ClockClicked;

    /// <summary>是否启用拦截。关闭时卸载钩子，开机/切换设置时再安装。</summary>
    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    public bool IsHooked => _hookDispatcher != null;

    internal int InstallError { get; private set; }

    public bool Start()
    {
        lock (_hookSync)
        {
            if (IsHooked)
                return true;

            TaskCompletionSource<bool> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Thread thread = new(() => RunHook(ready))
            {
                IsBackground = true,
                Name = "CornerCalendar.ClockClick"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            return ready.Task.GetAwaiter().GetResult();
        }
    }

    private void RunHook(TaskCompletionSource<bool> ready)
    {
        IntPtr hook = IntPtr.Zero;
        try
        {
            // Windows 将每次鼠标移动同步送到安装线程，不能让它等待主窗口初始化或定时任务。
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            hook = SetWindowsHookExW(WhMouseLl, _hookProc, GetModuleHandleW(null), 0);
            if (hook == IntPtr.Zero)
            {
                InstallError = Marshal.GetLastWin32Error();
                dispatcher.InvokeShutdown();
                ready.SetResult(false);
                return;
            }

            InstallError = 0;
            _hookDispatcher = dispatcher;
            ready.SetResult(true);
            Dispatcher.Run();
        }
        catch (Exception ex)
        {
            if (!ready.TrySetException(ex))
                ErrorLog.Write("任务栏时钟鼠标钩子", ex);
        }
        finally
        {
            if (hook != IntPtr.Zero)
            {
                _ = UnhookWindowsHookEx(hook);
                _swallowNextUp = false;
                _hookDispatcher = null;
            }
        }
    }

    public void Stop()
    {
        lock (_hookSync)
        {
            Dispatcher? dispatcher = _hookDispatcher;
            if (dispatcher == null)
                return;

            dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            dispatcher.Thread.Join();
        }
    }

    public void Dispose() => Stop();

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0 || !Enabled)
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);

        int message = (int)wParam;
        if (message is not (WmLeftButtonDown or WmLeftButtonUp or WmLeftButtonDoubleClick))
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);

        try
        {
            if (message == WmLeftButtonDown)
            {
                if (TryHandleClockDown(lParam))
                    return new IntPtr(1);
            }
            else if (TryHandleSwallowedUp(message))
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
        Dispatcher? source = _hookDispatcher;
        TaskbarClockClickEventArgs args = new(x, y, monitorHandle);
        _dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() =>
            {
                if (Enabled && source != null && source == _hookDispatcher)
                    ClockClicked?.Invoke(this, args);
            }));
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