using CornerCalendar.Core.Models;
using System.Diagnostics;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 聚合日历服务 —— 合并多个数据源的事件
/// </summary>
public class AggregateCalendarService : ICalendarService, IChinaCalendarDataProvider, ICalendarCacheNotifier, IDisposable
{
    private readonly List<ICalendarService> _services;

    public AggregateCalendarService(params ICalendarService[] services)
    {
        _services = services.ToList();
        foreach (ICalendarCacheNotifier source in _services.OfType<ICalendarCacheNotifier>())
            source.CacheUpdated += OnCacheUpdated;
    }

    public event EventHandler? CacheUpdated;

    private void OnCacheUpdated(object? sender, EventArgs e) => CacheUpdated?.Invoke(this, e);

    public async Task<List<CalendarEvent>> GetEventsAsync(DateTime start, DateTime end)
    {
        List<CalendarEvent>?[] results = new List<CalendarEvent>?[_services.Count];
        await RunBoundedAsync(async (service, index) =>
        {
            results[index] = await service.GetEventsAsync(start, end);
        });
        if (results.Length > 0 && results.All(result => result == null))
            throw new InvalidOperationException("所有日历数据源均加载失败");

        return results.OfType<List<CalendarEvent>>()
            .SelectMany(events => events)
            .OrderBy(item => item.StartTime)
            .ToList();
    }

    private async Task RunBoundedAsync(Func<ICalendarService, int, Task> query)
    {
        using SemaphoreSlim slots = new(3);
        async Task QueryOneAsync(ICalendarService service, int index)
        {
            await slots.WaitAsync();
            try
            {
                await query(service, index);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"CornerCalendar: Service {service.GetType().Name} failed: {ex.Message}");
            }
            finally
            {
                slots.Release();
            }
        }

        await Task.WhenAll(_services.Select(QueryOneAsync));
    }

    public async Task<IReadOnlyDictionary<DateTime, ChinaCalendarDayInfo>> GetDayInfoAsync(
        DateTime start,
        DateTime end)
    {
        IChinaCalendarDataProvider[] providers = _services
            .OfType<IChinaCalendarDataProvider>()
            .ToArray();

        if (providers.Length == 0)
            return new Dictionary<DateTime, ChinaCalendarDayInfo>();

        Task<IReadOnlyDictionary<DateTime, ChinaCalendarDayInfo>>[] tasks = providers
            .Select(provider => provider.GetDayInfoAsync(start, end))
            .ToArray();
        IReadOnlyDictionary<DateTime, ChinaCalendarDayInfo>[] results = await Task.WhenAll(tasks);

        Dictionary<DateTime, ChinaCalendarDayInfo> merged = new();
        foreach (IReadOnlyDictionary<DateTime, ChinaCalendarDayInfo> result in results)
        {
            foreach ((DateTime date, ChinaCalendarDayInfo info) in result)
            {
                if (!merged.TryGetValue(date, out ChinaCalendarDayInfo? existing))
                {
                    merged[date] = info;
                    continue;
                }

                merged[date] = new ChinaCalendarDayInfo(
                    string.IsNullOrWhiteSpace(existing.LunarDate) ? info.LunarDate : existing.LunarDate,
                    string.IsNullOrWhiteSpace(existing.LunarFestival) ? info.LunarFestival : existing.LunarFestival,
                    string.IsNullOrWhiteSpace(existing.SolarTerm) ? info.SolarTerm : existing.SolarTerm,
                    string.IsNullOrWhiteSpace(existing.LegalHoliday) ? info.LegalHoliday : existing.LegalHoliday,
                    existing.IsWorkday || info.IsWorkday,
                    existing.HolidayDayIndex == 0 ? info.HolidayDayIndex : existing.HolidayDayIndex,
                    string.IsNullOrWhiteSpace(existing.SuitableActivities)
                        ? info.SuitableActivities
                        : existing.SuitableActivities,
                    string.IsNullOrWhiteSpace(existing.AvoidActivities)
                        ? info.AvoidActivities
                        : existing.AvoidActivities);
            }
        }

        return merged;
    }

    public Task ForceRefreshAsync() => RunBoundedAsync((service, _) => service.ForceRefreshAsync());

    public void Dispose()
    {
        // 释放各数据源持有的资源（如 ICS 服务的 HttpClient）
        foreach (ICalendarService service in _services)
        {
            if (service is ICalendarCacheNotifier source)
                source.CacheUpdated -= OnCacheUpdated;
            (service as IDisposable)?.Dispose();
        }
    }
}