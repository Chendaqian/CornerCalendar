using CornerCalendar.Core.Helpers;
using System.Runtime.InteropServices;
using Xunit;

namespace CornerCalendar.Tests;

public class TaskbarClockOcclusionTests
{
    [Fact]
    public void 时钟被其他窗口遮挡时不接管且移除遮挡后恢复()
    {
        using TaskbarClockHelper.PerMonitorDpiScope scope = TaskbarClockHelper.PerMonitorDpiScope.Enter();
        nint taskbar = CreateWindowExW(0x08000088, "BUTTON", string.Empty,
            0x90000000, 100, 100, 80, 60, 0, 0, 0, 0);
        Assert.NotEqual(0, taskbar);
        nint overlay = 0;
        try
        {
            nint child = CreateWindowExW(0, "BUTTON", string.Empty,
                0x50000000, 0, 0, 80, 60, taskbar, 0, 0, 0);
            Assert.NotEqual(0, child);
            TaskbarClockTarget target = new(new ScreenRect(100, 100, 180, 160), default, 0)
            {
                TaskbarWindow = taskbar
            };

            Assert.True(TaskbarClockHelper.IsTaskbarExposedAt(target, 120, 120));

            overlay = CreateWindowExW(0x08000088, "BUTTON", string.Empty,
                0x90000000, 100, 100, 80, 60, 0, 0, 0, 0);
            Assert.NotEqual(0, overlay);
            Assert.False(TaskbarClockHelper.IsTaskbarExposedAt(target, 120, 120));

            Assert.True(DestroyWindow(overlay));
            overlay = 0;
            Assert.True(TaskbarClockHelper.IsTaskbarExposedAt(target, 120, 120));
            Assert.False(TaskbarClockHelper.IsTaskbarExposedAt(target with { TaskbarWindow = 0 }, 120, 120));
        }
        finally
        {
            if (overlay != 0)
                DestroyWindow(overlay);
            DestroyWindow(taskbar);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint extendedStyle, string className, string windowName,
        uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);
}