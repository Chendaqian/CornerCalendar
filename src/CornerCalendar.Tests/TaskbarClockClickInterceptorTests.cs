using System.Reflection;
using System.Windows.Threading;
using CornerCalendar.Core.Helpers;
using Xunit;

namespace CornerCalendar.Tests;

public class TaskbarClockClickInterceptorTests
{
    [Fact]
    public void 主线程不处理消息时钩子仍能响应且停用后可重启()
    {
        // 安装真实钩子，但放行测试期间的所有鼠标输入。
        using TaskbarClockClickInterceptor interceptor = new() { Enabled = false };
        FieldInfo dispatcherField = typeof(TaskbarClockClickInterceptor).GetField(
            "_hookDispatcher", BindingFlags.NonPublic | BindingFlags.Instance)!;

        for (int cycle = 0; cycle < 2; cycle++)
        {
            Assert.True(interceptor.Start(), $"安装失败，Win32Error={interceptor.InstallError}");
            Dispatcher dispatcher = Assert.IsType<Dispatcher>(dispatcherField.GetValue(interceptor));
            Assert.NotSame(Thread.CurrentThread, dispatcher.Thread);
            Assert.True(interceptor.Start());
            Assert.Same(dispatcher, dispatcherField.GetValue(interceptor));

            using ManualResetEventSlim responded = new();
            dispatcher.BeginInvoke(new Action(responded.Set));
            Assert.True(responded.Wait(TimeSpan.FromSeconds(2)));

            interceptor.Stop();
            Assert.False(interceptor.IsHooked);
            Assert.False(dispatcher.Thread.IsAlive);
        }
    }
}
