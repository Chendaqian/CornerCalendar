using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace CornerCalendar.Core.Helpers;

/// <summary>
/// 一块任务栏上的时钟区域（屏幕物理像素）。
/// </summary>
/// <param name="Bounds">时钟可点击区域。</param>
/// <param name="MonitorBounds">该任务栏所在显示器的完整区域。</param>
/// <param name="MonitorHandle">该任务栏所在显示器的句柄。</param>
public readonly record struct TaskbarClockTarget(ScreenRect Bounds, ScreenRect MonitorBounds, nint MonitorHandle)
{
    public nint TaskbarWindow { get; init; }
}

/// <summary>
/// 定位各显示器任务栏上的系统时钟区域（物理像素）。
/// </summary>
/// <remarks>
/// 主任务栏是 Shell_TrayWnd，副屏任务栏是 Shell_SecondaryTrayWnd，各有一个时钟。
/// Win11 的任务栏时钟是 XAML 内容，没有独立子窗口，只能用 UI Automation 读取时钟按钮的真实边界；
/// Win10 及部分版本仍是 TrayClockWClass 子窗口，可直接取窗口矩形；
/// 两者都拿不到时放弃接管，不做几何估算——估出的矩形会把旁边的空白区域一起吞掉。
/// 定位结果带短期缓存，供低延迟的鼠标钩子回调使用。
/// </remarks>
public static class TaskbarClockHelper
{
    private const string TaskbarClassName = "Shell_TrayWnd";
    private const string SecondaryTaskbarClassName = "Shell_SecondaryTrayWnd";
    private const string TrayNotifyClassName = "TrayNotifyWnd";
    private const string LegacyClockClassName = "TrayClockWClass";
    private const string XamlClockClassName = "SystemTray.OmniButton";
    private const string XamlClockAutomationId = "SystemTrayIcon";

    private const uint MonitorDefaultToNearest = 2;

    // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2：临时按物理像素读取窗口矩形
    private static readonly IntPtr PerMonitorAwareV2Context = new(-4);

    private static readonly Regex ClockTextPattern = new(
        @"^\s*(?:时钟|clock)?\s*\d{1,2}:\d{2}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // 系统为时钟按钮添加本地化前缀，其后是用户可自由编辑的显示文本。
    private static readonly Regex ClockNamePrefix = new(
        @"^\s*(?:时钟|clock)(?:\s|[:：]|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly object Sync = new();

    private static TaskbarClockTarget[] _cachedTargets = [];
    private static Dictionary<nint, AutomationElement> _cachedClockElements = new();
    private static DateTime _cachedAtUtc = DateTime.MinValue;
    private static uint _cachedExplorerPid;
    private static int _cacheVersion;
    private static bool _refreshQueued;
    private static bool _refreshPending;

    /// <summary>
    /// 缓存寿命。必须明显长于刷新周期：刷新是异步的，寿命与周期相同会让每次刷新前后的点击落到"过期"分支而被放行。
    /// </summary>
    public static TimeSpan CacheLifetime { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>最近一次定位结果：可能为空，也可能已过期。</summary>
    public static IReadOnlyList<TaskbarClockTarget> CachedTargets
    {
        get
        {
            lock (Sync)
                return _cachedTargets;
        }
    }

    /// <summary>缓存是否仍新鲜（非空、在有效期内且仍属于当前 explorer 实例）。</summary>
    public static bool IsCacheFresh
    {
        get
        {
            uint explorerPid = GetExplorerProcessId();
            lock (Sync)
            {
                return _cachedTargets.Length > 0
                    && explorerPid != 0
                    && explorerPid == _cachedExplorerPid
                    && DateTime.UtcNow - _cachedAtUtc <= CacheLifetime;
            }
        }
    }

    /// <summary>
    /// 取某点（物理像素）命中的任务栏时钟；缓存过期、未命中或 explorer 已重建时返回 null。
    /// </summary>
    public static TaskbarClockTarget? CachedTargetAt(int x, int y)
    {
        uint explorerPid = GetExplorerProcessId();
        lock (Sync)
        {
            if (explorerPid == 0 || explorerPid != _cachedExplorerPid)
                return null;

            foreach (TaskbarClockTarget target in _cachedTargets)
            {
                if (target.Bounds.Contains(x, y))
                    return target;
            }
        }

        return null;
    }

    /// <summary>
    /// 取全部任务栏时钟区域；缓存有效且属于同一个 explorer 实例时直接返回缓存。
    /// </summary>
    public static IReadOnlyList<TaskbarClockTarget> TryGetTargets(bool forceRefresh = false)
        => TryGetTargets(forceRefresh, Volatile.Read(ref _cacheVersion));

    private static IReadOnlyList<TaskbarClockTarget> TryGetTargets(bool forceRefresh, int cacheVersion)
    {
        uint explorerPid = GetExplorerProcessId();
        Dictionary<nint, AutomationElement> previousElements;
        bool sameExplorer;

        lock (Sync)
        {
            if (cacheVersion != _cacheVersion)
                return _cachedTargets;

            sameExplorer = explorerPid != 0 && explorerPid == _cachedExplorerPid;
            if (!forceRefresh
                && _cachedTargets.Length > 0
                && sameExplorer
                && DateTime.UtcNow - _cachedAtUtc <= CacheLifetime)
            {
                return _cachedTargets;
            }

            previousElements = _cachedClockElements;
        }

        Dictionary<nint, AutomationElement> currentElements = new();
        TaskbarClockTarget[] located = explorerPid != 0
            ? Locate(sameExplorer ? previousElements : null, currentElements)
            : [];

        lock (Sync)
        {
            // 查询在锁外执行。停止接管或 Explorer 重建后，丢弃已失效的结果。
            if (!ReferenceEquals(previousElements, _cachedClockElements)
                || explorerPid != GetExplorerProcessId())
            {
                return _cachedTargets;
            }

            _cachedTargets = located;
            _cachedClockElements = currentElements;
            _cachedExplorerPid = explorerPid;
            _cachedAtUtc = DateTime.UtcNow;
        }

        return located;
    }

    /// <summary>
    /// 在后台线程刷新缓存（UIA 调用可能耗时，不放在钩子回调里）。
    /// </summary>
    public static void RefreshInBackground()
    {
        lock (Sync)
        {
            _refreshPending = true;
            if (_refreshQueued)
                return;

            _refreshQueued = true;
        }

        _ = Task.Run(RefreshPendingTargets);
    }

    private static void RefreshPendingTargets()
    {
        while (true)
        {
            int cacheVersion;
            lock (Sync)
            {
                if (!_refreshPending)
                {
                    _refreshQueued = false;
                    return;
                }

                // 取任务时再读版本，避免迟到的旧请求覆盖显示器变化后的新请求。
                _refreshPending = false;
                cacheVersion = _cacheVersion;
            }

            try
            {
                TryGetTargets(forceRefresh: true, cacheVersion);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"CornerCalendar: 任务栏时钟定位失败: {ex.Message}");
            }
        }
    }

    public static void Invalidate()
    {
        lock (Sync)
        {
            _cachedTargets = [];
            _cachedClockElements = new();
            _cachedExplorerPid = 0;
            _cachedAtUtc = DateTime.MinValue;
            _refreshPending = false;
            Interlocked.Increment(ref _cacheVersion);
        }
    }

    /// <summary>某点（物理像素）所在显示器的句柄。</summary>
    public static nint MonitorAt(int x, int y)
        => MonitorFromPoint(new NativePoint { X = x, Y = y }, MonitorDefaultToNearest);

    /// <summary>
    /// 确认点击位置实际属于目标任务栏，避免拦截遮挡任务栏的全屏视频或其他窗口。
    /// </summary>
    internal static bool IsTaskbarExposedAt(TaskbarClockTarget target, int x, int y)
    {
        if (target.TaskbarWindow == IntPtr.Zero)
            return false;

        using PerMonitorDpiScope scope = PerMonitorDpiScope.Enter();
        IntPtr window = WindowFromPoint(new NativePoint { X = x, Y = y });

        return window != IntPtr.Zero && GetAncestor(window, 2) == target.TaskbarWindow;
    }

    /// <summary>
    /// 时钟的可访问名称：Win11 形如「时钟 11:14 / 2026/12/10」，Win10 形如「11:14:53」。
    /// 用于在同 ClassName 的托盘按钮中区分时钟与其它图标。
    /// </summary>
    public static bool LooksLikeClockText(string? name)
        => !string.IsNullOrWhiteSpace(name) && ClockTextPattern.IsMatch(name);

    internal static bool IsClockCandidate(string className, string? name)
    {
        if (className == LegacyClockClassName)
            return true;

        if (className == XamlClockClassName && name != null && ClockNamePrefix.IsMatch(name))
            return true;

        return LooksLikeClockText(name);
    }

    private static TaskbarClockTarget[] Locate(
        Dictionary<nint, AutomationElement>? previousElements,
        Dictionary<nint, AutomationElement> currentElements)
    {
        // UIA 的时钟边界和 Win32 的任务栏矩形必须在同一逐屏 DPI 上下文中读取。
        using PerMonitorDpiScope scope = PerMonitorDpiScope.Enter();
        List<TaskbarClockTarget> targets = [];

        foreach (IntPtr taskbar in EnumerateTaskbarWindows())
        {
            ScreenRect? taskbarRect = TryGetWindowRect(taskbar);
            if (taskbarRect is not ScreenRect bar || bar.IsEmpty)
                continue;

            AutomationElement? previous = previousElements?.GetValueOrDefault(taskbar);
            ScreenRect? bounds = LocateFromAutomation(taskbar, bar, previous, out AutomationElement? clockElement)
                ?? LocateFromLegacyWindow(taskbar, bar);
            if (bounds is not ScreenRect clock || clock.IsEmpty)
                continue;

            nint monitor = MonitorFromWindow(taskbar, MonitorDefaultToNearest);
            ScreenRect? monitorRect = TryGetMonitorRect(monitor);
            if (monitorRect is not ScreenRect area)
                continue;

            // 定位结果必须落在所属显示器内，避免把桌面其它区域当成时钟吞掉点击。
            if (clock.Left < area.Left || clock.Top < area.Top
                || clock.Right > area.Right || clock.Bottom > area.Bottom)
            {
                continue;
            }

            targets.Add(new TaskbarClockTarget(clock, area, monitor) { TaskbarWindow = taskbar });
            if (clockElement != null)
                currentElements.Add(taskbar, clockElement);
        }

        return [.. targets];
    }

    /// <summary>
    /// 通知所有任务栏重新读取并显示时钟文本。
    /// </summary>
    public static void RefreshClockDisplay()
    {
        foreach (IntPtr taskbar in EnumerateTaskbarWindows())
        {
            _ = SendMessageTimeoutW(taskbar, 0x001A, IntPtr.Zero, "TraySettings", 0x0002, 250, out _);
            _ = SendMessageTimeoutW(taskbar, 0x001E, IntPtr.Zero, null, 0x0002, 250, out _);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr wParam,
        string? lParam, uint flags, uint timeout, out IntPtr result);

    /// <summary>枚举主任务栏与各副屏任务栏窗口。</summary>
    private static List<IntPtr> EnumerateTaskbarWindows()
    {
        List<IntPtr> taskbars = [];

        IntPtr primary = FindWindowW(TaskbarClassName, null);
        if (primary != IntPtr.Zero)
            taskbars.Add(primary);

        _ = EnumWindows((hwnd, _) =>
        {
            var className = new System.Text.StringBuilder(256);
            if (GetClassNameW(hwnd, className, className.Capacity) > 0
                && className.ToString() == SecondaryTaskbarClassName)
                taskbars.Add(hwnd);

            return true;
        }, IntPtr.Zero);

        return taskbars;
    }

    /// <summary>
    /// UI Automation：在该任务栏元素树里找时钟按钮，取其 BoundingRectangle（物理像素）。
    /// </summary>
    private static ScreenRect? LocateFromAutomation(
        IntPtr taskbarHandle,
        ScreenRect taskbarRect,
        AutomationElement? previous,
        out AutomationElement? clockElement)
    {
        clockElement = null;
        if (previous != null && ReadClockBounds(previous, taskbarRect) is ScreenRect currentBounds)
        {
            clockElement = previous;
            return currentBounds;
        }

        try
        {
            AutomationElement? taskbar;
            try
            {
                taskbar = AutomationElement.FromHandle(taskbarHandle);
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException or ArgumentException)
            {
                return null;
            }

            if (taskbar == null)
                return null;

            Condition clockCondition = new OrCondition(
                new PropertyCondition(AutomationElement.AutomationIdProperty, XamlClockAutomationId),
                new PropertyCondition(AutomationElement.ClassNameProperty, LegacyClockClassName),
                new PropertyCondition(AutomationElement.ClassNameProperty, XamlClockClassName));

            AutomationElementCollection candidates = taskbar.FindAll(TreeScope.Descendants, clockCondition);

            foreach (AutomationElement candidate in candidates)
            {
                if (ReadClockBounds(candidate, taskbarRect) is ScreenRect bounds)
                {
                    clockElement = candidate;
                    return bounds;
                }
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
        {
            Debug.WriteLine($"CornerCalendar: UIA 定位任务栏时钟失败: {ex.Message}");
        }

        return null;
    }

    private static ScreenRect? ReadClockBounds(AutomationElement element, ScreenRect taskbarRect)
    {
        try
        {
            AutomationElement.AutomationElementInformation info = element.Current;
            if (!IsClockCandidate(info.ClassName, info.Name))
                return null;

            System.Windows.Rect rect = info.BoundingRectangle;
            if (rect.IsEmpty || rect.Width < 8 || rect.Height < 8)
                return null;

            ScreenRect bounds = ScreenRect.FromBounds(rect.X, rect.Y, rect.Width, rect.Height);

            return taskbarRect.IntersectsWith(bounds) ? bounds : null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Win10 路径：TrayNotifyWnd 下的 TrayClockWClass 子窗口即时钟。
    /// </summary>
    private static ScreenRect? LocateFromLegacyWindow(IntPtr taskbar, ScreenRect taskbarRect)
    {
        IntPtr notify = FindWindowExW(taskbar, IntPtr.Zero, TrayNotifyClassName, null);
        IntPtr clock = FindWindowExW(
            notify == IntPtr.Zero ? taskbar : notify,
            IntPtr.Zero,
            LegacyClockClassName,
            null);
        if (clock == IntPtr.Zero)
            clock = FindWindowW(LegacyClockClassName, null);

        ScreenRect? rect = TryGetWindowRect(clock);
        if (rect is not ScreenRect bounds || bounds.IsEmpty || !taskbarRect.IntersectsWith(bounds))
            return null;

        return bounds;
    }

    /// <summary>
    /// 取显示器矩形（物理像素），用于把定位结果限制在所属显示器内。
    /// </summary>
    private static ScreenRect? TryGetMonitorRect(nint monitor)
    {
        if (monitor == IntPtr.Zero)
            return null;

        MonitorInfo info = new() { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(monitor, ref info))
            return null;

        return new ScreenRect(
            info.rcMonitor.Left,
            info.rcMonitor.Top,
            info.rcMonitor.Right,
            info.rcMonitor.Bottom);
    }

    private static ScreenRect? TryGetWindowRect(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return null;

        if (!GetWindowRect(hwnd, out NativeRect rect))
            return null;

        return new ScreenRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    /// <summary>
    /// 任务栏所属 explorer 进程 ID，用于在 explorer 重启后丢弃失效缓存。
    /// </summary>
    private static uint GetExplorerProcessId()
    {
        IntPtr taskbar = FindWindowW(TaskbarClassName, null);
        if (taskbar == IntPtr.Zero)
            return 0;

        _ = GetWindowThreadProcessId(taskbar, out uint processId);
        return processId;
    }

    /// <summary>
    /// 临时切到 Per-Monitor V2 感知，保证 GetWindowRect / GetMonitorInfo 返回物理像素。
    /// 进程本身已感知时仍一致，只是冗余。
    /// </summary>
    internal readonly struct PerMonitorDpiScope : IDisposable
    {
        private readonly IntPtr _previous;
        private readonly bool _applied;

        private PerMonitorDpiScope(IntPtr previous, bool applied)
        {
            _previous = previous;
            _applied = applied;
        }

        public static PerMonitorDpiScope Enter()
        {
            try
            {
                IntPtr previous = SetThreadDpiAwarenessContext(PerMonitorAwareV2Context);
                return new PerMonitorDpiScope(previous, previous != IntPtr.Zero);
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
            {
                return default;
            }
        }

        public void Dispose()
        {
            if (!_applied)
                return;

            try
            {
                _ = SetThreadDpiAwarenessContext(_previous);
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
            {
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowW(string? className, string? windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr childAfter, string? className, string? windowName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassNameW(IntPtr hwnd, System.Text.StringBuilder className, int maxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);
}
