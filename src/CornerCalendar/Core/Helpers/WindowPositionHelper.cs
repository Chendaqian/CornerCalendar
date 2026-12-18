using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace CornerCalendar.Core.Helpers;

/// <summary>
/// 弹出窗口定位工具：使用 Win32 API 获取正确的显示器工作区，处理 DPI 缩放
/// </summary>
public static class WindowPositionHelper
{
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoSize = 0x0001;

    private enum TaskbarEdge
    {
        Bottom,
        Top,
        Left,
        Right
    }

    // XAML 配置的 MaxHeight 与每次定位临时收缩的值必须分开，否则从矮屏回到高屏后无法恢复。
    private static readonly ConditionalWeakTable<Window, StrongBox<double>> ConfiguredMaxHeights = new();

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(POINT point, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(nint hwnd, out RECT rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);

    /// <summary>显示器逻辑 DPI（96 表示 100%）。取不到时按 100%。</summary>
    private static double GetMonitorScale(nint hMonitor)
    {
        try
        {
            if (GetDpiForMonitor(hMonitor, 0 /* MDT_EFFECTIVE_DPI */, out uint dpiX, out _) == 0 && dpiX > 0)
                return dpiX / 96.0;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
        }

        return 1.0;
    }

    /// <summary>
    /// 将窗口定位到任务栏右下角上方，同时限制最大高度不超出屏幕。
    /// 必须在窗口 Show() 之后调用（需要窗口句柄）。
    /// </summary>
    public static void PositionNearTaskbar(Window window)
    {
        PositionNearTaskbar(window, nint.Zero);
    }

    /// <summary>
    /// 将窗口定位到指定显示器的任务栏附近，未指定或显示器已断开时使用当前主屏
    /// 直接用物理像素调用 SetWindowPos，避免混合 DPI 下 WPF 的 DIP 坐标换算错位。
    /// </summary>
    public static void PositionNearTaskbar(Window window, nint monitorHandle)
    {
        using TaskbarClockHelper.PerMonitorDpiScope scope = TaskbarClockHelper.PerMonitorDpiScope.Enter();
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
            return;

        nint hMonitor = monitorHandle;
        MONITORINFO monitorInfo = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (hMonitor == nint.Zero || !GetMonitorInfo(hMonitor, ref monitorInfo))
        {
            hMonitor = MonitorFromPoint(default, 1 /* MONITOR_DEFAULTTOPRIMARY */);
            if (!GetMonitorInfo(hMonitor, ref monitorInfo))
                return;
        }

        double scale = GetMonitorScale(hMonitor);
        const double margin = 8;
        const int horizontalMargin = 12;

        // 每次定位先把 MaxHeight 恢复成 XAML 配置值，再按目标显示器重新收缩；
        // 否则从矮屏切到高屏后会一直沿用上一次算出的矮屏上限。
        double configuredMaxHeight = GetConfiguredMaxHeight(window);
        window.MaxHeight = configuredMaxHeight;

        double workHeightDips = (monitorInfo.rcWork.Bottom - monitorInfo.rcWork.Top) / scale;
        double maxHeight = workHeightDips - margin;
        if (configuredMaxHeight > 0 && configuredMaxHeight < maxHeight)
            maxHeight = configuredMaxHeight;
        window.MaxHeight = maxHeight;

        // 面板可能刚在另一块 DPI 不同的屏幕上显示过；按逻辑尺寸乘目标缩放重算，
        // 不能复用旧物理矩形，否则跨屏后右/下边缘可能超出工作区。
        double logicalWidth = window.Width;
        double logicalHeight = window.Height;
        if (!double.IsFinite(logicalWidth) || logicalWidth <= 0)
            logicalWidth = window.ActualWidth;
        if (!double.IsFinite(logicalHeight) || logicalHeight <= 0)
            logicalHeight = window.ActualHeight;

        int width;
        int height;
        if (double.IsFinite(logicalWidth) && logicalWidth > 0
            && double.IsFinite(logicalHeight) && logicalHeight > 0)
        {
            width = (int)Math.Ceiling(logicalWidth * scale);
            height = (int)Math.Ceiling(logicalHeight * scale);
        }
        else if (GetWindowRect(hwnd, out RECT native) && native.Right > native.Left && native.Bottom > native.Top)
        {
            width = native.Right - native.Left;
            height = native.Bottom - native.Top;
        }
        else
        {
            window.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            width = (int)Math.Ceiling(window.DesiredSize.Width * scale);
            height = (int)Math.Ceiling(window.DesiredSize.Height * scale);
        }

        if (width <= 0 || height <= 0)
            return;

        int workWidth = monitorInfo.rcWork.Right - monitorInfo.rcWork.Left;
        if (width > workWidth)
            width = workWidth;

        int maxHeightPhysical = (int)Math.Round(maxHeight * scale);
        if (maxHeightPhysical > 0 && height > maxHeightPhysical)
            height = maxHeightPhysical;

        TaskbarEdge edge = DetectTaskbarEdge(monitorInfo);
        int left;
        int top;
        switch (edge)
        {
            case TaskbarEdge.Top:
                left = monitorInfo.rcWork.Right - width - horizontalMargin;
                top = monitorInfo.rcWork.Top + (int)Math.Round(margin);
                break;

            case TaskbarEdge.Left:
                left = monitorInfo.rcWork.Left + (int)Math.Round(margin);
                top = monitorInfo.rcWork.Bottom - height - (int)Math.Round(margin);
                break;

            case TaskbarEdge.Right:
                left = monitorInfo.rcWork.Right - width - (int)Math.Round(margin);
                top = monitorInfo.rcWork.Bottom - height - (int)Math.Round(margin);
                break;

            default:
                left = monitorInfo.rcWork.Right - width - horizontalMargin;
                top = monitorInfo.rcWork.Bottom - height - (int)Math.Round(margin);
                break;
        }

        // 贴边内缩只在剩余空间够用时生效：窗口宽度已占满工作区时再加 4px 会把右/下边缘顶出屏幕。
        int slackX = Math.Max(0, workWidth - width);
        int slackY = Math.Max(0, (monitorInfo.rcWork.Bottom - monitorInfo.rcWork.Top) - height);
        int insetX = Math.Min(4, slackX);
        int insetY = Math.Min(4, slackY);
        int minLeft = monitorInfo.rcWork.Left + insetX;
        int maxLeft = monitorInfo.rcWork.Right - width - insetX;
        int minTop = monitorInfo.rcWork.Top + insetY;
        int maxTop = monitorInfo.rcWork.Bottom - height - insetY;
        left = Math.Clamp(left, minLeft, maxLeft);
        top = Math.Clamp(top, minTop, maxTop);

        // 显式传宽高：跨 DPI 后旧物理尺寸不能原样保留，否则会越过工作区边缘。
        _ = SetWindowPos(hwnd, nint.Zero, left, top, width, height, SwpNoZOrder | SwpNoActivate);
    }

    private static double GetConfiguredMaxHeight(Window window)
    {
        StrongBox<double> box = ConfiguredMaxHeights.GetValue(
            window,
            static w => new StrongBox<double>(w.MaxHeight));
        return box.Value;
    }

    /// <summary>通过工作区与显示器矩形的差值判断任务栏在哪条边。</summary>
    private static TaskbarEdge DetectTaskbarEdge(in MONITORINFO info)
    {
        int topGap = info.rcWork.Top - info.rcMonitor.Top;
        int bottomGap = info.rcMonitor.Bottom - info.rcWork.Bottom;
        int leftGap = info.rcWork.Left - info.rcMonitor.Left;
        int rightGap = info.rcMonitor.Right - info.rcWork.Right;
        int maxGap = Math.Max(Math.Max(topGap, bottomGap), Math.Max(leftGap, rightGap));
        if (maxGap <= 0)
            return TaskbarEdge.Bottom;
        if (topGap == maxGap)
            return TaskbarEdge.Top;
        if (bottomGap == maxGap)
            return TaskbarEdge.Bottom;
        if (leftGap == maxGap)
            return TaskbarEdge.Left;
        return TaskbarEdge.Right;
    }

    /// <summary>
    /// 按物理像素间隔将窗口放到主窗口左侧并底部对齐，空间不足时限制在同屏工作区内。
    /// </summary>
    public static void PositionToLeft(Window popup, Window anchor, int gap)
    {
        using TaskbarClockHelper.PerMonitorDpiScope scope = TaskbarClockHelper.PerMonitorDpiScope.Enter();
        nint popupHandle = new WindowInteropHelper(popup).Handle;
        nint anchorHandle = new WindowInteropHelper(anchor).Handle;
        if (popupHandle == nint.Zero || anchorHandle == nint.Zero
            || !GetWindowRect(anchorHandle, out RECT anchorRect))
            return;

        nint monitor = MonitorFromWindow(anchorHandle, 2);
        MONITORINFO info = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info))
            return;

        double scale = GetMonitorScale(monitor);
        double logicalWidth = double.IsFinite(popup.Width) ? popup.Width : popup.ActualWidth;
        double logicalHeight = double.IsFinite(popup.Height) ? popup.Height : popup.ActualHeight;
        int width = (int)Math.Ceiling(logicalWidth * scale);
        int height = (int)Math.Ceiling(logicalHeight * scale);
        ScreenRect bounds = GetLeftBounds(
            new ScreenRect(anchorRect.Left, anchorRect.Top, anchorRect.Right, anchorRect.Bottom),
            new ScreenRect(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom),
            width, height, gap);
        _ = SetWindowPos(popupHandle, nint.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
            SwpNoZOrder | SwpNoActivate);
        // 跨屏时 WPF 会响应 DPI 变化并调整尺寸，按最终物理矩形再校正间距。
        if (GetWindowRect(popupHandle, out RECT actual))
        {
            bounds = GetLeftBounds(
                new ScreenRect(anchorRect.Left, anchorRect.Top, anchorRect.Right, anchorRect.Bottom),
                new ScreenRect(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom),
                actual.Right - actual.Left, actual.Bottom - actual.Top, gap);
            _ = SetWindowPos(popupHandle, nint.Zero, bounds.Left, bounds.Top, 0, 0,
                SwpNoSize | SwpNoZOrder | SwpNoActivate);
        }
    }

    internal static ScreenRect GetLeftBounds(ScreenRect anchor, ScreenRect workArea, int width, int height, int gap)
    {
        width = Math.Min(width, workArea.Width);
        height = Math.Min(height, workArea.Height);
        int left = Math.Clamp(anchor.Left - width - gap, workArea.Left, workArea.Right - width);
        int top = Math.Clamp(anchor.Bottom - height, workArea.Top, workArea.Bottom - height);

        return new ScreenRect(left, top, left + width, top + height);
    }

    public static void PositionBeside(Window popup, Window anchor)
    {
        PresentationSource? source = PresentationSource.FromVisual(popup);
        if (source?.CompositionTarget == null)
            return;

        nint anchorHandle = new WindowInteropHelper(anchor).Handle;
        nint monitor = MonitorFromWindow(anchorHandle, 2);
        MONITORINFO monitorInfo = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
            return;

        double scaleX = source.CompositionTarget.TransformFromDevice.M11;
        double scaleY = source.CompositionTarget.TransformFromDevice.M22;
        double workLeft = monitorInfo.rcWork.Left * scaleX;
        double workRight = monitorInfo.rcWork.Right * scaleX;
        double workTop = monitorInfo.rcWork.Top * scaleY;
        double workBottom = monitorInfo.rcWork.Bottom * scaleY;
        double left = anchor.Left - popup.ActualWidth - 8;
        if (left < workLeft)
            left = anchor.Left + anchor.ActualWidth + 8;

        popup.Left = Math.Max(workLeft, Math.Min(left, workRight - popup.ActualWidth));
        // 与主窗口底部对齐；空间不足时再向工作区内收拢。
        double top = anchor.Top + anchor.ActualHeight - popup.ActualHeight;
        popup.Top = Math.Max(workTop, Math.Min(top, workBottom - popup.ActualHeight));
    }

    public static void PositionAbove(Window popup, Window anchor)
    {
        PresentationSource? source = PresentationSource.FromVisual(popup);
        if (source?.CompositionTarget == null)
            return;

        nint anchorHandle = new WindowInteropHelper(anchor).Handle;
        nint monitor = MonitorFromWindow(anchorHandle, 2);
        MONITORINFO monitorInfo = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
            return;

        double scaleX = source.CompositionTarget.TransformFromDevice.M11;
        double scaleY = source.CompositionTarget.TransformFromDevice.M22;
        double workLeft = monitorInfo.rcWork.Left * scaleX;
        double workRight = monitorInfo.rcWork.Right * scaleX;
        double workTop = monitorInfo.rcWork.Top * scaleY;
        double workBottom = monitorInfo.rcWork.Bottom * scaleY;
        double popupWidth = popup.ActualWidth;
        double popupHeight = popup.ActualHeight;

        double left = anchor.Left + (anchor.ActualWidth - popupWidth) / 2;
        left = Math.Max(workLeft, Math.Min(left, workRight - popupWidth));

        double top = anchor.Top - popupHeight - 8;
        if (top < workTop)
            top = anchor.Top + anchor.ActualHeight + 8;
        top = Math.Max(workTop, Math.Min(top, workBottom - popupHeight));

        popup.Left = left;
        popup.Top = top;
    }

    public static void PositionLeftAligned(Window popup, Window anchor)
    {
        PresentationSource? source = PresentationSource.FromVisual(popup);
        if (source?.CompositionTarget == null)
            return;

        nint anchorHandle = new WindowInteropHelper(anchor).Handle;
        nint monitor = MonitorFromWindow(anchorHandle, 2);
        MONITORINFO monitorInfo = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
            return;

        double scaleX = source.CompositionTarget.TransformFromDevice.M11;
        double scaleY = source.CompositionTarget.TransformFromDevice.M22;
        double workLeft = monitorInfo.rcWork.Left * scaleX;
        double workRight = monitorInfo.rcWork.Right * scaleX;
        double workTop = monitorInfo.rcWork.Top * scaleY;
        double workBottom = monitorInfo.rcWork.Bottom * scaleY;
        double popupWidth = popup.ActualWidth;
        double popupHeight = popup.ActualHeight;

        double left = anchor.Left - popupWidth - 8;
        if (left < workLeft)
            left = anchor.Left + anchor.ActualWidth + 8;
        left = Math.Max(workLeft, Math.Min(left, workRight - popupWidth));

        double top = Math.Max(workTop, Math.Min(anchor.Top, workBottom - popupHeight));
        popup.Left = left;
        popup.Top = top;
    }

    [DllImport("Shcore.dll")]
    private static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}