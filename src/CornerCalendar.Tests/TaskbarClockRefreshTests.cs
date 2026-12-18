using CornerCalendar.Core.Helpers;
using CornerCalendar.Core.Services;
using Xunit;

namespace CornerCalendar.Tests;

public class TaskbarClockRefreshGateTests
{
    [Fact]
    public void 等待中的重复刷新请求合并为一次()
    {
        int version = 0;
        List<int> refreshed = new();
        List<Action> scheduled = new();
        TaskbarClockRefreshGate gate = new(refreshed.Add, () => Volatile.Read(ref version), scheduled.Add);

        gate.Request(version);
        gate.Request(version);
        gate.Request(version);

        Assert.Single(scheduled);
        Assert.Empty(refreshed);

        scheduled[0]();

        Assert.Equal(new[] { 0 }, refreshed);
    }

    [Fact]
    public void 刷新期间的新请求在当前循环内继续执行()
    {
        int version = 0;
        List<int> refreshed = new();
        List<Action> scheduled = new();
        TaskbarClockRefreshGate gate = null!;
        gate = new(
            refreshedVersion =>
            {
                refreshed.Add(refreshedVersion);
                if (refreshed.Count == 1)
                {
                    version++;
                    gate.Request(version);
                }
            },
            () => Volatile.Read(ref version),
            scheduled.Add);

        gate.Request(version);
        scheduled[0]();

        Assert.Single(scheduled);
        Assert.Equal(new[] { 0, 1 }, refreshed);
    }

    [Fact]
    public void 失效前尚未开始的旧刷新请求被丢弃()
    {
        int version = 0;
        List<int> refreshed = new();
        List<Action> scheduled = new();
        TaskbarClockRefreshGate gate = new(refreshed.Add, () => Volatile.Read(ref version), scheduled.Add);

        gate.Request(version);
        version++;
        gate.Request(version);
        scheduled[0]();

        Assert.Single(scheduled);
        Assert.Equal(new[] { 1 }, refreshed);
    }

    [Fact]
    public void 刷新异常不会阻塞后续请求()
    {
        int version = 0;
        int calls = 0;
        List<Action> scheduled = new();
        TaskbarClockRefreshGate gate = new(
            refreshedVersion =>
            {
                calls++;
                if (calls == 1)
                    throw new InvalidOperationException("模拟 UIA 异常");
            },
            () => Volatile.Read(ref version),
            scheduled.Add);

        gate.Request(version);
        scheduled[0]();
        gate.Request(version);

        Assert.Equal(2, scheduled.Count);
        scheduled[1]();
        Assert.Equal(2, calls);
    }
}

public class TaskbarClockRefreshPolicyTests
{
    [Fact]
    public void 点击刷新周期为缓存预留异步定位余量()
    {
        Assert.True(TaskbarClockService.ClickRefreshInterval >= TimeSpan.FromSeconds(15));
        Assert.True(TaskbarClockHelper.CacheLifetime > TaskbarClockService.ClickRefreshInterval);
    }
}
