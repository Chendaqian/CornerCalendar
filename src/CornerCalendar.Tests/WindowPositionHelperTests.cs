using CornerCalendar.Core.Helpers;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Xunit;

namespace CornerCalendar.Tests;

public class WindowPositionHelperTests
{
    [Fact]
    public void 托盘打开复用窗口时回到主屏且时钟仍可指定副屏()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            Window window = new() { Width = 160, Height = 100, ShowInTaskbar = false };
            try
            {
                nint hwnd = new WindowInteropHelper(window).EnsureHandle();
                nint primary = TaskbarClockHelper.MonitorAt(0, 0);
                List<nint> monitors = new(4);
                Assert.True(EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
                {
                    monitors.Add(monitor);
                    return true;
                }, 0));
                Assert.Contains(primary, monitors);
                foreach (nint monitor in monitors)
                {
                    WindowPositionHelper.PositionNearTaskbar(window, monitor);
                    Assert.Equal(monitor, MonitorFromWindow(hwnd, 0));

                    WindowPositionHelper.PositionNearTaskbar(window);
                    Assert.Equal(primary, MonitorFromWindow(hwnd, 0));
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                window.Close();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private delegate bool MonitorCallback(nint monitor, nint dc, nint rect, nint data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);
}
