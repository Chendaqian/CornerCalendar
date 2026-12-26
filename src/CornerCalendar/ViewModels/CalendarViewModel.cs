using CornerCalendar.Core.Helpers;
using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;

namespace CornerCalendar.ViewModels;

/// <summary>
/// 日历主 ViewModel：月份导航、日期网格生成、事件聚合
/// </summary>
public class CalendarViewModel : INotifyPropertyChanged, IDisposable
{
    private const int GridSize = 42;
    private readonly DayCollection _days = new();
    private ICalendarService _calendarService;
    private SenScheduleService _senScheduleService;

    private int _year;
    private int _month;
    private string _monthDisplay = string.Empty;
    private DateTime _selectedDate = DateTime.Today;
    private bool _isLoading;
    private string? _errorText;

    private IReadOnlyDictionary<DateTime, ChinaCalendarDayInfo> _chinaCalendarInfo =
        new Dictionary<DateTime, ChinaCalendarDayInfo>();

    private DateTime _renderedToday = DateTime.Today;
    private int _refreshVersion;
    private int? _pendingCacheVersion;
    private DateTime _lastQueryUtc;
    private bool _disposed;
    private int _upcomingEventsVersion;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// 当前显示的年份
    /// </summary>
    public int Year
    {
        get => _year;
        set { _year = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 当前显示的月份（1~12）
    /// </summary>
    public int Month
    {
        get => _month;
        set { _month = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 月份显示文本，如 "2025年5月"
    /// </summary>
    public string MonthDisplay
    {
        get => _monthDisplay;
        set { _monthDisplay = value; OnPropertyChanged(); }
    }

    private int _selectedDayIndex = -1;

    /// <summary>
    /// 当前选中日期
    /// </summary>
    public DateTime SelectedDate
    {
        get => _selectedDate;
        set { _selectedDate = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 选中日期在 CalendarDays 中的索引（-1 表示无选中）
    /// </summary>
    public int SelectedDayIndex
    {
        get => _selectedDayIndex;
        set { _selectedDayIndex = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 是否正在加载
    /// </summary>
    public bool IsLoading
    {
        get => _isLoading;
        set { _isLoading = value; OnPropertyChanged(); }
    }

    private const string LoadErrorMessage = "日程加载失败，请检查网络或数据源设置";

    /// <summary>
    /// 数据加载失败的错误提示（加载成功时为 null）
    /// </summary>
    public string? ErrorText
    {
        get => _errorText;
        set { _errorText = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 日历网格数据（6行7列 = 42天，含上下月补位）
    /// </summary>
    public ObservableCollection<CalendarDay> CalendarDays => _days;

    private sealed class DayCollection : ObservableCollection<CalendarDay>
    {
        public void ReplaceAll(CalendarDay[] days)
        {
            CheckReentrancy();
            Items.Clear();
            foreach (CalendarDay day in days)
                Items.Add(day);

            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    /// <summary>
    /// 近期事件列表
    /// </summary>
    public ObservableCollection<CalendarEvent> UpcomingEvents { get; } = new();

    /// <summary>
    /// 周起始日（0=周日, 1=周一）
    /// </summary>
    public int WeekStartDay { get; set; } = 1; // 默认周一开始

    /// <summary>
    /// 近期事件天数范围
    /// </summary>
    public int UpcomingDays { get; set; } = 7;

    public CalendarViewModel() : this(
        CreateDefaultService(),
        new SenScheduleService(AppSettings.Load().SenSchedules))
    {
    }

    public CalendarViewModel(
        ICalendarService calendarService,
        SenScheduleService? senScheduleService = null)
    {
        _calendarService = calendarService;
        if (_calendarService is ICalendarCacheNotifier source)
            source.CacheUpdated += OnCacheUpdated;
        _senScheduleService = senScheduleService
            ?? new SenScheduleService(AppSettings.Load().SenSchedules);

        // 首次刷新前加载全部影响渲染的设置（周起始日 / 近期事件天数），
        // 保证第一次生成网格就用正确的周起始日，避免首屏双重刷新
        AppSettings settings = AppSettings.Load();
        UpcomingDays = settings.UpcomingDays;
        WeekStartDay = settings.WeekStartDay == Core.Services.WeekStartDay.Monday ? 1 : 0;

        NavigateToToday();
    }

    /// <summary>
    /// 根据用户设置创建日历服务
    /// </summary>
    private static ICalendarService CreateDefaultService()
    {
        AppSettings settings = AppSettings.Load();

        List<ICalendarService> services = new()
        {
            new ChinaCalendarService(settings.IcsRefreshMinutes)
        };

        // 中国日历和普通用户订阅来自 ICS，森日程由独立的 Markdown 数据流提供。
        services.Add(CreateIcsService(settings));

        return new AggregateCalendarService(services.ToArray());
    }

    private static readonly string[] SubscriptionColors = {
        "#FF6D00", "#0078D4", "#E91E63", "#00897B", "#7B1FA2", "#C62828", "#2E7D32", "#F57F17"
    };

    private static ICalendarService CreateIcsService(AppSettings settings)
    {
        List<(string Url, string Alias)> subscriptions = (settings.IcsUrls ?? new List<string>())
            .Select((url, index) => (
                Url: url,
                Alias: settings.IcsAliases != null && index < settings.IcsAliases.Count
                    ? settings.IcsAliases[index]
                    : string.Empty))
            .Where(subscription => !string.IsNullOrWhiteSpace(subscription.Url)
                && !ChinaCalendarService.BuiltInSources.Any(source =>
                    string.Equals(source.Url, subscription.Url, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (subscriptions.Count == 0)
            return new EmptyCalendarService();

        if (subscriptions.Count == 1)
        {
            string name = GetAlias(subscriptions[0].Alias, 0, subscriptions[0].Url);
            return new IcsCalendarService(
                subscriptions[0].Url,
                settings.IcsRefreshMinutes,
                name,
                SubscriptionColors[0]);
        }

        // 多个 URL：创建多个服务并用 AggregateCalendarService 聚合
        List<ICalendarService> services = new List<ICalendarService>();
        for (int i = 0; i < subscriptions.Count; i++)
        {
            string name = GetAlias(subscriptions[i].Alias, i, subscriptions[i].Url);
            services.Add(new IcsCalendarService(
                subscriptions[i].Url,
                settings.IcsRefreshMinutes,
                name,
                SubscriptionColors[i % SubscriptionColors.Length]));
        }

        return new AggregateCalendarService(services.ToArray());
    }

    /// <summary>
    /// 获取订阅别名：优先使用用户设置的别名，否则从 URL 域名推断
    /// </summary>
    private static string GetAlias(string alias, int index, string url)
    {
        if (!string.IsNullOrWhiteSpace(alias))
            return alias;

        if (Path.IsPathRooted(url))
            return Path.GetFileNameWithoutExtension(url);

        // 从 URL 推断默认名称
        try
        {
            string host = new Uri(url).Host;
            // 移除常见前缀
            if (host.StartsWith("calendar.")) host = host["calendar.".Length..];
            if (host.StartsWith("www.")) host = host["www.".Length..];
            if (host.StartsWith("cal.")) host = host["cal.".Length..];

            return host;
        }
        catch
        {
            return $"订阅 {index + 1}";
        }
    }

    /// <summary>
    /// 导航到今天
    /// </summary>
    public void NavigateToToday()
    {
        Year = DateTime.Today.Year;
        Month = DateTime.Today.Month;
        SelectedDate = DateTime.Today;
        UpdateMonthDisplay();
        _ = RefreshDataAsync();
    }

    public void NavigateToMonth(int year, int month)
    {
        if (month is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(month));

        int day = Math.Min(SelectedDate.Day, DateTime.DaysInMonth(year, month));
        NavigateToDate(new DateTime(year, month, day));
    }

    /// <summary>
    /// 导航到指定日期，并将该日期设为选中日期。
    /// </summary>
    public void NavigateToDate(DateTime date)
    {
        date = date.Date;
        Year = date.Year;
        Month = date.Month;
        SelectedDate = date;
        UpdateMonthDisplay();
        _ = RefreshDataAsync();
    }

    /// <summary>
    /// 上一月（不改变 SelectedDate，事件列表保持不变）
    /// </summary>
    public void NavigatePreviousMonth()
    {
        Month--;
        if (Month < 1)
        {
            Month = 12;
            Year--;
        }
        UpdateMonthDisplay();
        _ = RefreshDataAsync();
    }

    /// <summary>
    /// 下一月（不改变 SelectedDate，事件列表保持不变）
    /// </summary>
    public void NavigateNextMonth()
    {
        Month++;
        if (Month > 12)
        {
            Month = 1;
            Year++;
        }
        UpdateMonthDisplay();
        _ = RefreshDataAsync();
    }

    /// <summary>
    /// 选中某个日期
    /// </summary>
    public void SelectDate(DateTime date)
    {
        SelectedDate = date;

        UpdateSelectedDayIndex();

        // 刷新事件列表，显示选中日期起的事件
        _ = UpdateUpcomingEventsFromDateAsync(date);
    }

    /// <summary>
    /// 从指定日期开始更新近期事件列表（直接从服务获取，不受 CalendarDays 范围限制）
    /// </summary>
    private async Task UpdateUpcomingEventsFromDateAsync(DateTime fromDate)
    {
        int version = ++_upcomingEventsVersion;
        UpcomingEvents.Clear();

        DateTime endDate = fromDate.Date.AddDays(UpcomingDays);

        List<CalendarEvent> events;
        try
        {
            events = await GetCalendarEventsAsync(fromDate.Date, endDate);
            if (version != _upcomingEventsVersion)
                return;

            ErrorText = null;
        }
        catch
        {
            if (version == _upcomingEventsVersion)
                ErrorText = LoadErrorMessage;
            return;
        }

        foreach (CalendarEvent evt in events.Take(100))
            UpcomingEvents.Add(evt);
    }

    /// <summary>
    /// 强制刷新（忽略缓存，重新拉取）。
    /// 刷新失败不向调用方抛错：设置 ErrorText 由界面提示（单个 ICS 服务无缓存断网时，
    /// 服务层会抛异常，若不管在这里会变成事件处理器里的未处理异常）。
    /// </summary>
    public async Task ForceRefreshAsync()
    {
        try
        {
            await _calendarService.ForceRefreshAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CornerCalendar: ForceRefreshAsync failed: {ex.Message}");
            ErrorText = LoadErrorMessage;
        }

        await RefreshDataAsync();
    }

    private void OnCacheUpdated(object? sender, EventArgs e)
    {
        if (_disposed || !ReferenceEquals(sender, _calendarService))
            return;

        bool queued = _pendingCacheVersion.HasValue;
        _pendingCacheVersion = _refreshVersion;
        if (!queued)
            _ = RefreshUpdatedCacheAsync();
    }

    private async Task RefreshUpdatedCacheAsync()
    {
        await Task.Delay(100); // 合并多个订阅在短时间内完成的后台刷新
        int? version = _pendingCacheVersion;
        _pendingCacheVersion = null;
        if (!_disposed && version == _refreshVersion)
            await RefreshDataAsync();
    }

    public async Task ReloadSettingsAsync(bool reloadSubscriptions = true)
    {
        AppSettings settings = AppSettings.Current;
        UpcomingDays = settings.UpcomingDays;
        WeekStartDay = (int)settings.WeekStartDay;
        _senScheduleService = new SenScheduleService(settings.SenSchedules);
        if (reloadSubscriptions)
        {
            ICalendarService previous = _calendarService;
            _calendarService = CreateDefaultService();
            if (_calendarService is ICalendarCacheNotifier source)
                source.CacheUpdated += OnCacheUpdated;
            DisposeService(previous);
        }

        await RefreshDataAsync();
    }

    public async Task SetSenScheduleVisibleAsync(bool visible)
    {
        AppSettings.Current.ShowSenSchedule = visible;
        AppSettings.Current.Save();
        await RefreshDataAsync();
    }

    /// <summary>
    /// 跨天后更新今日标记，同一天内按订阅间隔检查缓存
    /// </summary>
    public async Task RefreshForNewDayAsync()
    {
        DateTime today = DateTime.Today;
        if (today == _renderedToday)
        {
            if (!IsLoading && DateTime.UtcNow - _lastQueryUtc >= TimeSpan.FromMinutes(AppSettings.Current.IcsRefreshMinutes))
                await RefreshDataAsync();
            return;
        }

        if (SelectedDate.Date == _renderedToday)
        {
            Year = today.Year;
            Month = today.Month;
            SelectedDate = today;
            UpdateMonthDisplay();
        }

        await RefreshDataAsync();
    }

    /// <summary>
    /// 刷新所有数据：日历网格立即渲染，事件异步加载
    /// </summary>
    public async Task RefreshDataAsync()
    {
        // 并发刷新时只允许最后一次结果落地，避免较慢的旧请求覆盖新设置或新日期。
        int refreshVersion = ++_refreshVersion;
        DateTime today = DateTime.Today;
        _renderedToday = today;
        _lastQueryUtc = DateTime.UtcNow;

        DateTime first = new(Year, Month, 1);
        int offset = ((int)first.DayOfWeek - WeekStartDay + 7) % 7;
        DateTime rangeStart = first.AddDays(-offset);
        DateTime rangeEnd = rangeStart.AddDays(GridSize);

        void ShowDatesWhileLoading(Task task)
        {
            if (!task.IsCompleted && (_days.Count == 0 || _days[0].Date != rangeStart))
                GenerateCalendarGrid(rangeStart, [], [], today);
        }

        IsLoading = true;
        try
        {
            List<CalendarEvent> events;
            List<SenScheduleOccurrence> senOccurrences = GetSenOccurrences(rangeStart, rangeEnd);
            try
            {
                Task<List<CalendarEvent>> loading = GetCalendarEventsAsync(rangeStart, rangeEnd, senOccurrences);
                ShowDatesWhileLoading(loading);
                events = await loading;
                if (refreshVersion != _refreshVersion)
                    return;

                ErrorText = null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"CornerCalendar: RefreshDataAsync failed: {ex.Message}");
                if (refreshVersion != _refreshVersion)
                    return;

                events = new List<CalendarEvent>();
                ErrorText = LoadErrorMessage;
            }

            IReadOnlyDictionary<DateTime, ChinaCalendarDayInfo> chinaCalendarInfo;
            if (_calendarService is IChinaCalendarDataProvider chinaCalendarProvider)
            {
                try
                {
                    Task<IReadOnlyDictionary<DateTime, ChinaCalendarDayInfo>> loading =
                        chinaCalendarProvider.GetDayInfoAsync(rangeStart, rangeEnd);
                    ShowDatesWhileLoading(loading);
                    chinaCalendarInfo = await loading;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"CornerCalendar: ChinaCalendar info refresh failed: {ex.Message}");
                    chinaCalendarInfo = new Dictionary<DateTime, ChinaCalendarDayInfo>();
                }
            }
            else
            {
                chinaCalendarInfo = new Dictionary<DateTime, ChinaCalendarDayInfo>();
            }

            if (refreshVersion != _refreshVersion)
                return;

            _chinaCalendarInfo = CalendarEventFilter.FilterDayInfo(
                chinaCalendarInfo,
                AppSettings.Current.HiddenHolidayNames);

            SenScheduleService.ApplyChinaWorkdays(senOccurrences, _chinaCalendarInfo);

            // 用事件数据重新生成网格（更新事件点标记）
            GenerateCalendarGrid(rangeStart, events, senOccurrences, today);

            if (refreshVersion != _refreshVersion)
                return;

            // 生成近期事件列表（await 统一的 Task 方法，替代原 async void 实现）
            await UpdateUpcomingEventsFromDateAsync(SelectedDate);
        }
        finally
        {
            if (refreshVersion == _refreshVersion)
                IsLoading = false;
        }
    }

    private async Task<List<CalendarEvent>> GetCalendarEventsAsync(
        DateTime start, DateTime end, List<SenScheduleOccurrence>? senOccurrences = null)
    {
        List<CalendarEvent> events = await _calendarService.GetEventsAsync(start, end);
        events = CalendarEventFilter.FilterBuiltInEvents(
            events,
            AppSettings.Current.HiddenHolidayNames);

        foreach (SenScheduleOccurrence occurrence in senOccurrences ?? GetSenOccurrences(start, end))
            events.Add(CreateSenCalendarEvent(occurrence));

        return events
            .OrderBy(calendarEvent => calendarEvent.StartTime)
            .ThenBy(calendarEvent => calendarEvent.Title, StringComparer.Ordinal)
            .ToList();
    }

    private List<SenScheduleOccurrence> GetSenOccurrences(DateTime start, DateTime end)
    {
        if (!SenScheduleFeatureGate.IsUnlocked
            || !AppSettings.Current.SenScheduleEnabled
            || !AppSettings.Current.ShowSenSchedule)
            return new List<SenScheduleOccurrence>();

        return _senScheduleService.GetOccurrences(start, end);
    }

    private static CalendarEvent CreateSenCalendarEvent(SenScheduleOccurrence occurrence)
    {
        (string? badge, string? badgeName, string? badgeColorKey) =
            SenScheduleRules.GetBadge(occurrence, occurrence.StartDate);
        string description = string.Join(
            Environment.NewLine,
            $"迭代：{occurrence.IterationName}",
            occurrence.PhaseId is null
                ? $"活动自然日：{occurrence.NaturalDays} 天"
                : $"{occurrence.PhaseId}（{occurrence.PhaseName}）：阶段总天数 {occurrence.PhaseTotalDays} 天",
            $"活动：{occurrence.Title}",
            occurrence.WorkloadDays is int workload
                ? $"工作量：{workload} 天"
                : string.Empty,
            badgeName is null ? string.Empty : $"角标：{badge}（{badgeName}）");

        return new CalendarEvent(
            Title: $"{occurrence.IterationName}：{occurrence.Title}",
            StartTime: occurrence.StartDate,
            EndTime: occurrence.EndDate.AddDays(1),
            IsAllDay: true,
            CalendarName: $"森日程 · {occurrence.IterationName}",
            Color: GetSenColorHex(badgeColorKey ?? occurrence.CircleColorKey),
            Description: description)
        {
            ShowDayIndicator = false
        };
    }

    private static string GetSenColorHex(string? colorKey)
        => colorKey switch
        {
            SenScheduleRules.Tr1CircleColorKey => "#D83B01",
            SenScheduleRules.Tr2CircleColorKey => "#0078D4",
            SenScheduleRules.Tr3CircleColorKey => "#008272",
            SenScheduleRules.Tr4CircleColorKey => "#8764B8",
            SenScheduleRules.Tr5CircleColorKey => "#C239B3",
            SenScheduleRules.CodingCircleColorKey => "#CA5010",
            SenScheduleRules.TestingCircleColorKey => "#107C10",
            SenScheduleRules.ReleaseCircleColorKey => "#B7791F",
            "SenBadgeBriefingBrush" => "#A4262C",
            "SenBadgeReverseBrush" => "#5C2D91",
            "SenBadgeSubmitBrush" => "#038387",
            "SenBadgePatrolBrush" => "#986F0B",
            "SenBadgeSummaryBrush" => "#605E5C",
            _ => "#0078D4"
        };

    private void GenerateCalendarGrid(
        DateTime gridStart,
        List<CalendarEvent> events,
        IReadOnlyList<SenScheduleOccurrence> senOccurrences,
        DateTime today)
    {
        List<CalendarEvent>?[] eventsByDay = new List<CalendarEvent>?[GridSize];
        foreach (CalendarEvent item in events)
        {
            int start = (item.StartTime.Date - gridStart).Days;
            int end = item.IsAllDay
                ? Math.Max(start + 1, (item.EndTime.Date - gridStart).Days)
                : start + 1;
            for (int i = Math.Max(0, start); i < Math.Min(GridSize, end); i++)
                (eventsByDay[i] ??= new List<CalendarEvent>(1)).Add(item);
        }

        List<SenScheduleOccurrence>?[] schedulesByDay = new List<SenScheduleOccurrence>?[GridSize];
        foreach (SenScheduleOccurrence item in senOccurrences)
        {
            int start = Math.Max(0, (item.StartDate.Date - gridStart).Days);
            int end = Math.Min(GridSize, (item.EndDate.Date - gridStart).Days + 1);
            for (int i = start; i < end; i++)
                (schedulesByDay[i] ??= new List<SenScheduleOccurrence>(1)).Add(item);
        }

        CalendarDay[] days = new CalendarDay[GridSize];
        for (int i = 0; i < days.Length; i++)
        {
            DateTime date = gridStart.AddDays(i);
            _chinaCalendarInfo.TryGetValue(date, out ChinaCalendarDayInfo? info);
            days[i] = new CalendarDay(
                Date: date,
                IsCurrentMonth: date.Month == Month && date.Year == Year,
                IsToday: date == today,
                HasEvents: eventsByDay[i] != null,
                LunarDate: info?.LunarDate ?? string.Empty,
                LunarFestival: info?.LunarFestival ?? string.Empty,
                SolarTerm: info?.SolarTerm ?? string.Empty,
                LegalHoliday: info?.LegalHoliday ?? string.Empty,
                IsWorkday: info?.IsWorkday ?? false,
                HolidayDayIndex: info?.HolidayDayIndex ?? 0,
                Events: eventsByDay[i] ?? [],
                SuitableActivities: info?.SuitableActivities ?? string.Empty,
                AvoidActivities: info?.AvoidActivities ?? string.Empty,
                SenEvents: schedulesByDay[i] ?? []);
        }

        _days.ReplaceAll(days);
        UpdateSelectedDayIndex();
    }

    /// <summary>
    /// 更新选中日期在可见网格中的索引，超出范围时返回 -1
    /// </summary>
    private void UpdateSelectedDayIndex()
    {
        int index = (SelectedDate.Date - CalendarDays[0].Date).Days;
        SelectedDayIndex = index >= 0 && index < CalendarDays.Count
            ? index
            : -1;
    }

    private void UpdateMonthDisplay()
    {
        MonthDisplay = $"{Year}年{Month}月";
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    /// <summary>
    /// 释放持有的日历服务（如 ICS 服务的 HttpClient / 信号量）
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
        _refreshVersion++;
        _upcomingEventsVersion++;
        DisposeService(_calendarService);
    }

    private void DisposeService(ICalendarService service)
    {
        if (service is ICalendarCacheNotifier source)
            source.CacheUpdated -= OnCacheUpdated;
        (service as IDisposable)?.Dispose();
    }
}