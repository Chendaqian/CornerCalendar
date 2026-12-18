using CornerCalendar.Core.Services;
using Xunit;

namespace CornerCalendar.Tests;

public class ClockTapInjectionStateTests
{
    [Fact]
    public void 尚未确认注入时立即审计()
    {
        ClockTapInjectionState state = new();

        Assert.True(state.ShouldAudit(100));
    }

    [Fact]
    public void 同一explorer在常规轮询中不再重复枚举模块()
    {
        ClockTapInjectionState state = new();
        state.RecordSuccess(100);

        Assert.False(state.ShouldAudit(100));
        Assert.False(state.ShouldAudit(100));
    }

    [Fact]
    public void explorer进程变化时立即重新审计()
    {
        ClockTapInjectionState state = new();
        state.RecordSuccess(100);

        Assert.True(state.ShouldAudit(200));
    }

    [Fact]
    public void 强制检查忽略确认状态但仍要求有效进程号()
    {
        ClockTapInjectionState state = new();
        state.RecordSuccess(100);

        Assert.True(state.ShouldAudit(100, force: true));
        Assert.False(state.ShouldAudit(0, force: true));
        Assert.False(state.ShouldAudit(-1, force: true));
    }

    [Fact]
    public void 清除状态后同一进程也必须重新审计()
    {
        ClockTapInjectionState state = new();
        state.RecordSuccess(100);
        state.Clear();

        Assert.Equal(0, state.ProcessId);
        Assert.True(state.ShouldAudit(100));
    }

    [Fact]
    public void 首次心跳和正常间隔不请求审计()
    {
        ClockTapInjectionState state = new();
        state.RecordSuccess(100);
        state.RecordHeartbeat(10_000);
        state.RecordHeartbeat(10_500);
        state.RecordHeartbeat(14_999);

        Assert.False(state.ShouldAudit(100));
    }

    [Fact]
    public void 相邻心跳中断超过五秒时请求一次审计()
    {
        ClockTapInjectionState state = new();
        state.RecordSuccess(100);
        state.RecordHeartbeat(10_000);
        state.RecordHeartbeat(15_001);

        Assert.True(state.ShouldAudit(100));
        Assert.False(state.ShouldAudit(100));
    }

    [Fact]
    public void 成功审计后消费心跳中断请求()
    {
        ClockTapInjectionState state = new();
        state.RecordSuccess(100);
        state.RecordHeartbeat(10_000);
        state.RecordHeartbeat(16_000);
        state.RecordHeartbeat(16_500);
        state.RecordSuccess(100);

        Assert.False(state.ShouldAudit(100));
    }

    [Fact]
    public void 清除状态后重新开始心跳不会把旧时间误判为中断()
    {
        ClockTapInjectionState state = new();
        state.RecordSuccess(100);
        state.RecordHeartbeat(10_000);
        state.Clear();
        state.RecordHeartbeat(30_000);
        state.RecordSuccess(100);

        Assert.False(state.ShouldAudit(100));
    }
}
