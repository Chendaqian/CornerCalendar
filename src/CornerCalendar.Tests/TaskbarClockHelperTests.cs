using CornerCalendar.Core.Helpers;
using CornerCalendar.Core.Services;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace CornerCalendar.Tests;

public class ScreenRectTests
{
    [Fact]
    public void 点命中判定不包含右下边界()
    {
        ScreenRect rect = new(100, 200, 300, 400);

        Assert.True(rect.Contains(100, 200));
        Assert.True(rect.Contains(299, 399));
        Assert.False(rect.Contains(300, 399));
        Assert.False(rect.Contains(299, 400));
        Assert.False(rect.Contains(99, 399));
    }

    [Fact]
    public void 内缩后不再命中贴边点击()
    {
        ScreenRect rect = new ScreenRect(0, 0, 100, 50).Inflate(-2, -2);

        Assert.Equal(new ScreenRect(2, 2, 98, 48), rect);
        Assert.False(rect.Contains(1, 25));
        Assert.True(rect.Contains(50, 25));
    }

    [Fact]
    public void 相交判断排除仅相邻的矩形()
    {
        ScreenRect monitor = new(0, 0, 1440, 900);

        Assert.True(monitor.IntersectsWith(new ScreenRect(1200, 850, 1440, 900)));
        Assert.False(monitor.IntersectsWith(new ScreenRect(1440, 850, 2880, 900)));
        Assert.False(monitor.IntersectsWith(new ScreenRect(0, 900, 100, 1000)));
    }

    [Fact]
    public void 由UI自动化矩形构造时四舍五入到整数像素()
    {
        ScreenRect rect = ScreenRect.FromBounds(2711.4, 1704.6, 137.2, 96.0);

        Assert.Equal(2711, rect.Left);
        Assert.Equal(1705, rect.Top);
        Assert.Equal(2849, rect.Right);
        Assert.Equal(1801, rect.Bottom);
    }

    [Fact]
    public void 空矩形可通过尺寸判断()
    {
        Assert.True(default(ScreenRect).IsEmpty);
        Assert.False(new ScreenRect(0, 0, 1, 1).IsEmpty);
    }
}

public class TaskbarClockHelperTests
{
    [Theory]
    [InlineData("SystemTray.OmniButton", "时钟 12-11  19:09:42\n 冬月初三   周五 ", true)]
    [InlineData("SystemTray.OmniButton", "时钟 冬月初三", true)]
    [InlineData("SystemTray.OmniButton", "Clock  Friday", true)]
    [InlineData("SystemTray.OmniButton", "通知中心", false)]
    [InlineData("SystemTray.NormalButton", "时钟 提醒", false)]
    [InlineData("SystemTray.ShowDesktopButton", "显示桌面", false)]
    [InlineData("TrayClockWClass", "", true)]
    public void 自定义文本仍能定位时钟并排除相邻按钮(string className, string name, bool expected)
    {
        Assert.Equal(expected, TaskbarClockHelper.IsClockCandidate(className, name));
    }

    [Theory]
    [InlineData("时钟 11:14\n‎2026/‎12/‎10", true)]
    [InlineData("11:14:53", true)]
    [InlineData("Clock 09:05", true)]
    [InlineData(" 09:05", true)]
    [InlineData("2026/12/10", false)]
    [InlineData("控制中心", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void 通过可访问名称识别时钟按钮(string? name, bool expected)
    {
        Assert.Equal(expected, TaskbarClockHelper.LooksLikeClockText(name));
    }
}

public class AppSettingsTaskbarClockTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public void 新建设置默认不接管任务栏时钟点击()
    {
        AppSettings settings = AppSettings.CreateDefaults();

        // Windows 11 时钟左键是通知中心/日历入口，默认不能吞掉它，需要用户显式开启。
        Assert.False(settings.TaskbarClockTakeover);
    }

    [Fact]
    public void 任务栏时钟接管开关可序列化()
    {
        AppSettings settings = AppSettings.CreateDefaults();
        settings.TaskbarClockTakeover = false;

        string json = JsonSerializer.Serialize(settings, JsonOptions);
        AppSettings restored = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)!;

        Assert.False(restored.TaskbarClockTakeover);
    }
}
