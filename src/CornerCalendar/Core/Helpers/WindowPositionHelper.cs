using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace CornerCalendar.Core.Helpers;

/// <summary>
/// 弹出窗口定位工具：使用 Win32 API 获取正确的显示器工作区，处理 DPI 缩放
/// </summary>
public static class WindowPositionHelper
{
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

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
    /// 将窗口定位到指定显示器（未指定时取窗口所在显示器）任务栏右下角上方。
    /// 直接用物理像素调用 SetWindowPos，避免混合 DPI 下 WPF 的 DIP 坐标换算错位。
    /// </summary>
    public static void PositionNearTaskbar(Window window, nint monitorHandle)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
            return;

        // 触发来源显示器优先：点击哪块任务栏就显示在哪块屏幕
        nint hMonitor = monitorHandle != nint.Zero
            ? monitorHandle
            : MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        if (hMonitor == nint.Zero)
            hMonitor = MonitorFromPoint(new POINT { X = 0, Y = 0 }, 2 /* MONITOR_DEFAULTTONEAREST */);

        MONITORINFO monitorInfo = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(hMonitor, ref monitorInfo))
            return;

        double scale = GetMonitorScale(hMonitor);
        const double margin = 8;
        const int horizontalMargin = 12;

        // MaxHeight 是 DIP：按目标显示器缩放换算成物理像素再比较
        double workHeightDips = (monitorInfo.rcWork.Bottom - monitorInfo.rcWork.Top) / scale;
        double maxHeight = workHeightDips - margin;
        if (window.MaxHeight > 0 && window.MaxHeight < maxHeight)
            maxHeight = window.MaxHeight; // XAML 中设置的 MaxHeight 更小则尊重它
        window.MaxHeight = maxHeight;

        // 物理尺寸：优先取窗口外框，尚未布局时用布局尺寸按目标缩放换算
        int width;
        int height;
        if (GetWindowRect(hwnd, out RECT native) && native.Right > native.Left && native.Bottom > native.Top)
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

        int maxHeightPhysical = (int)Math.Round(maxHeight * scale);
        if (maxHeightPhysical > 0 && height > maxHeightPhysical)
            height = maxHeightPhysical;

        int left = monitorInfo.rcWork.Right - width - horizontalMargin;
        int top = monitorInfo.rcWork.Bottom - height - (int)Math.Round(margin);
        if (left < monitorInfo.rcWork.Left)
            left = monitorInfo.rcWork.Left + 4;
        if (top < monitorInfo.rcWork.Top)
            top = monitorInfo.rcWork.Top;

        _ = SetWindowPos(hwnd, nint.Zero, left, top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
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
