using CornerCalendar.Core.Helpers;
using CornerCalendar.Core.Services;
using Xunit;

namespace CornerCalendar.Tests;

public class TaskbarClockRefreshPolicyTests
{
    [Fact]
    public void 点击刷新周期为缓存预留异步定位余量()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), TaskbarClockService.ClickRefreshInterval);
        Assert.True(TaskbarClockHelper.CacheLifetime > TaskbarClockService.ClickRefreshInterval);
    }
}
