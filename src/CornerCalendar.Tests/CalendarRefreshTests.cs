using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using CornerCalendar.ViewModels;
using Xunit;

namespace CornerCalendar.Tests;

public class CalendarRefreshTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void EveryVisibleDateIsQueried(int weekStart)
    {
        DailyService service = new();
        using CalendarViewModel calendar = new(service, new SenScheduleService(null));
        calendar.WeekStartDay = weekStart;
        for (int month = 1; month <= 12; month++)
        {
            calendar.NavigateToDate(new DateTime(2027, month, 1));
            Assert.Equal(42, calendar.CalendarDays.Count);
            Assert.Equal((DayOfWeek)weekStart, calendar.CalendarDays[0].Date.DayOfWeek);
            Assert.All(calendar.CalendarDays, day => Assert.Single(day.Events));
            Assert.Equal(calendar.CalendarDays[0].Date, service.InfoStart);
            Assert.Equal(calendar.CalendarDays[^1].Date.AddDays(1), service.InfoEnd);
        }
    }

    [Fact]
    public void NavigationPublishesOnlyCompleteGrids()
    {
        using CalendarViewModel calendar = new(new EmptyCalendarService(), new SenScheduleService(null));
        List<int> counts = new(2);
        calendar.CalendarDays.CollectionChanged += (_, _) => counts.Add(calendar.CalendarDays.Count);
        calendar.NavigateNextMonth();
        Assert.Equal([42], counts);
    }

    [Fact]
    public async Task PendingQueryShowsDatesThenClipsEventsToVisibleDays()
    {
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CalendarViewModel calendar = new(new DelayedService(() => gate.Task, 0), new SenScheduleService(null));
        Assert.True(calendar.IsLoading);
        Assert.Equal(42, calendar.CalendarDays.Count);
        Assert.All(calendar.CalendarDays, day => Assert.False(day.HasEvents));
        TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        calendar.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(calendar.IsLoading) && !calendar.IsLoading)
                finished.TrySetResult();
        };
        gate.SetResult();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.All(calendar.CalendarDays, day =>
        {
            Assert.True(day.HasEvents);
            Assert.Single(day.Events);
        });
    }

    [Fact]
    public async Task NestedCacheUpdatesRefreshTheVisibleMonthOnce()
    {
        DailyService source = new();
        AggregateCalendarService service = new(new AggregateCalendarService(source));
        using CalendarViewModel calendar = new(service, new SenScheduleService(null));
        TaskCompletionSource updated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int resets = 0;
        calendar.CalendarDays.CollectionChanged += (_, _) =>
        {
            resets++;
            updated.TrySetResult();
        };
        source.Notify();
        source.Notify();
        await updated.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, resets);
        Assert.All(calendar.CalendarDays, day => Assert.Equal("已更新", Assert.Single(day.Events).Title));
    }

    [Fact]
    public async Task AggregateBoundsParallelQueriesAndPreservesOrderOnPartialFailure()
    {
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        ICalendarService[] services = Enumerable.Range(0, 6).Select(index =>
            new DelayedService(async () =>
            {
                Interlocked.Increment(ref started);
                await gate.Task;
                if (index == 1)
                    throw new InvalidOperationException();
            }, index)).ToArray();
        using AggregateCalendarService aggregate = new(services);
        Task<List<CalendarEvent>> loading = aggregate.GetEventsAsync(DateTime.Today, DateTime.Today.AddDays(1));
        int initial = started;
        gate.SetResult();
        List<CalendarEvent> events = await loading;
        Assert.Equal(3, initial);
        Assert.Equal(6, started);
        Assert.Equal(["0", "2", "3", "4", "5"], events.Select(item => item.Title));
        await aggregate.ForceRefreshAsync();
        Assert.Equal(12, started);

        using AggregateCalendarService failing = new(services[1]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.GetEventsAsync(DateTime.Today, DateTime.Today));
    }

    private sealed class DelayedService(Func<Task> load, int id) : ICalendarService
    {
        public async Task<List<CalendarEvent>> GetEventsAsync(DateTime start, DateTime end)
        {
            await load();

            return [new CalendarEvent(id.ToString(), start.AddDays(-1), end.AddDays(1), true, "测试", "#0078D4")];
        }

        public Task ForceRefreshAsync() => load();
    }

    private sealed class DailyService : ICalendarService, IChinaCalendarDataProvider, ICalendarCacheNotifier
    {
        private string _title = "边界测试";

        public event EventHandler? CacheUpdated;

        public void Notify()
        {
            _title = "已更新";
            CacheUpdated?.Invoke(this, EventArgs.Empty);
        }

        public DateTime InfoStart { get; private set; }
        public DateTime InfoEnd { get; private set; }

        public Task<List<CalendarEvent>> GetEventsAsync(DateTime start, DateTime end)
        {
            List<CalendarEvent> events = new(42);
            for (DateTime day = start; day < end; day = day.AddDays(1))
                events.Add(new CalendarEvent(_title, day, day.AddDays(1), true, "测试", "#0078D4"));

            return Task.FromResult(events);
        }

        public Task<IReadOnlyDictionary<DateTime, ChinaCalendarDayInfo>> GetDayInfoAsync(DateTime start, DateTime end)
        {
            InfoStart = start;
            InfoEnd = end;

            return Task.FromResult<IReadOnlyDictionary<DateTime, ChinaCalendarDayInfo>>(
                new Dictionary<DateTime, ChinaCalendarDayInfo>());
        }

        public Task ForceRefreshAsync() => Task.CompletedTask;
    }
}