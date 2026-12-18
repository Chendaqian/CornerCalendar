using CornerCalendar.Core.Services;
using Xunit;

namespace CornerCalendar.Tests;

public class ClockTapCheckScheduleTests
{
    [Fact]
    public void 同一进程每五秒轮询但五分钟才复查一次()
    {
        ClockTapCheckSchedule schedule = new();
        Assert.True(schedule.TryBeginCheck(100, 0, 1000));

        for (int seconds = 5; seconds < 300; seconds += 5)
            Assert.False(schedule.TryBeginCheck(100, 100, 1000 + seconds * 1000));

        Assert.True(schedule.TryBeginCheck(100, 100, 301000));
        Assert.False(schedule.TryBeginCheck(100, 100, 306000));
    }

    [Fact]
    public void 进程变化或上次失败不等待兜底周期()
    {
        ClockTapCheckSchedule schedule = new();
        Assert.True(schedule.TryBeginCheck(100, 0, 1000));
        Assert.False(schedule.TryBeginCheck(0, 100, 6000));
        Assert.True(schedule.TryBeginCheck(200, 100, 11000));
        Assert.True(schedule.TryBeginCheck(200, 0, 16000));
        Assert.False(schedule.TryBeginCheck(200, 200, 21000));
    }

    [Fact]
    public void 检查期间的设置更新保留到下次有效轮询()
    {
        ClockTapCheckSchedule schedule = new();
        Assert.True(schedule.TryBeginCheck(100, 0, 1000));
        schedule.RequestCheck();
        Assert.False(schedule.TryBeginCheck(0, 100, 2000));
        Assert.True(schedule.TryBeginCheck(100, 100, 3000));
        Assert.False(schedule.TryBeginCheck(100, 100, 8000));
    }

    [Theory]
    [InlineData(500, false)]
    [InlineData(4999, false)]
    [InlineData(5000, true)]
    [InlineData(5001, true)]
    public void 心跳恢复仅在间隔达到超时时触发一次检查(int interval, bool expected)
    {
        ClockTapCheckSchedule schedule = new();
        Assert.False(schedule.RecordHeartbeat(0));
        Assert.Equal(expected, schedule.RecordHeartbeat(interval));
        Assert.False(schedule.RecordHeartbeat(interval + 500));
    }
}
