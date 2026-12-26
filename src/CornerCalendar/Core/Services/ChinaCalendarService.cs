using CornerCalendar.Core.Models;
using System.Text.RegularExpressions;

namespace CornerCalendar.Core.Services;

public sealed record BuiltInIcsSource(string Name, string Url);

/// <summary>
/// YangH9/ChinaCalendar 远程 ICS 数据源。
/// 数据地址和类型以其 README 中公开的订阅文件为准，不在程序中内置年度节假日数据。
/// </summary>
public sealed class ChinaCalendarService : ICalendarService, IChinaCalendarDataProvider, ICalendarCacheNotifier, IDisposable
{
    public const string HolidayUrl = "https://yangh9.github.io/ChinaCalendar/cal_holiday.ics";
    public const string FestivalUrl = "https://yangh9.github.io/ChinaCalendar/cal_festival.ics";
    public const string SolarTermUrl = "https://yangh9.github.io/ChinaCalendar/cal_solarTerm.ics";
    public const string LunarUrl = "https://yangh9.github.io/ChinaCalendar/cal_lunar.ics";

    public static IReadOnlyList<BuiltInIcsSource> BuiltInSources { get; } =
    [
        new("中国日历-法定节假日", HolidayUrl),
        new("中国日历-节日纪念日", FestivalUrl),
        new("中国日历-二十四节气", SolarTermUrl),
        new("中国日历-农历", LunarUrl)
    ];

    private const string HolidayCalendarName = "中国日历-法定节假日";
    private const string FestivalCalendarName = "中国日历-节日纪念日";
    private const string SolarTermCalendarName = "中国日历-二十四节气";
    private const string LunarCalendarName = "中国日历-农历";

    private readonly IcsCalendarService _holiday;
    private readonly IcsCalendarService _festival;
    private readonly IcsCalendarService _solarTerm;
    private readonly IcsCalendarService _lunar;

    public ChinaCalendarService(int refreshMinutes = 30)
    {
        _holiday = new IcsCalendarService(HolidayUrl, refreshMinutes, HolidayCalendarName, "#D13438", compactFixedEvents: true);
        _festival = new IcsCalendarService(FestivalUrl, refreshMinutes, FestivalCalendarName, "#E74856", compactFixedEvents: true);
        _solarTerm = new IcsCalendarService(SolarTermUrl, refreshMinutes, SolarTermCalendarName, "#107C10", compactFixedEvents: true);
        _lunar = new IcsCalendarService(LunarUrl, refreshMinutes, LunarCalendarName, "#8764B8", compactFixedEvents: true);
        _holiday.CacheUpdated += OnCacheUpdated;
        _festival.CacheUpdated += OnCacheUpdated;
        _solarTerm.CacheUpdated += OnCacheUpdated;
        _lunar.CacheUpdated += OnCacheUpdated;
    }

    public event EventHandler? CacheUpdated;

    private void OnCacheUpdated(object? sender, EventArgs e) => CacheUpdated?.Invoke(this, e);

    public async Task<List<CalendarEvent>> GetEventsAsync(DateTime start, DateTime end)
    {
        Task<List<CalendarEvent>> holidayTask = GetEventsSafelyAsync(_holiday, start, end);
        Task<List<CalendarEvent>> festivalTask = GetEventsSafelyAsync(_festival, start, end);
        Task<List<CalendarEvent>> solarTermTask = GetEventsSafelyAsync(_solarTerm, start, end);

        await Task.WhenAll(holidayTask, festivalTask, solarTermTask);

        return CleanAndDeduplicateEvents(holidayTask.Result
            .Concat(festivalTask.Result)
            .Concat(solarTermTask.Result));
    }

    public async Task<IReadOnlyDictionary<DateTime, ChinaCalendarDayInfo>> GetDayInfoAsync(
        DateTime start,
        DateTime end)
    {
        Task<List<CalendarEvent>> holidayTask = GetEventsSafelyAsync(_holiday, start, end);
        Task<List<CalendarEvent>> festivalTask = GetEventsSafelyAsync(_festival, start, end);
        Task<List<CalendarEvent>> solarTermTask = GetEventsSafelyAsync(_solarTerm, start, end);
        Task<List<CalendarEvent>> lunarTask = GetEventsSafelyAsync(_lunar, start, end);

        await Task.WhenAll(holidayTask, festivalTask, solarTermTask, lunarTask);

        Dictionary<DateTime, ChinaCalendarDayInfoBuilder> builders = new();
        AddHolidayInfo(builders, holidayTask.Result);
        AddFestivalInfo(builders, festivalTask.Result);
        AddSolarTermInfo(builders, solarTermTask.Result);
        AddLunarInfo(builders, lunarTask.Result);

        return builders.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Build());
    }

    public async Task ForceRefreshAsync()
    {
        Task holidayTask = _holiday.ForceRefreshAsync();
        Task festivalTask = _festival.ForceRefreshAsync();
        Task solarTermTask = _solarTerm.ForceRefreshAsync();
        Task lunarTask = _lunar.ForceRefreshAsync();
        await Task.WhenAll(holidayTask, festivalTask, solarTermTask, lunarTask);
    }

    public void Dispose()
    {
        _holiday.Dispose();
        _festival.Dispose();
        _solarTerm.Dispose();
        _lunar.Dispose();
    }

    internal static void AddHolidayInfo(
        Dictionary<DateTime, ChinaCalendarDayInfoBuilder> builders,
        IEnumerable<CalendarEvent> events)
    {
        foreach (CalendarEvent calendarEvent in events)
        {
            int holidayDayIndex = ParseHolidayDayIndex(calendarEvent.Title);
            string title = RemoveBrackets(calendarEvent.Title);
            int detailIndex = title.IndexOf(" 第", StringComparison.Ordinal);
            if (detailIndex >= 0)
                title = title[..detailIndex];

            int suffixIndex = title.IndexOf(" 补班", StringComparison.Ordinal);
            bool isWorkday = suffixIndex >= 0;
            string name = isWorkday
                ? title[..suffixIndex]
                : RemoveSuffix(title, " 假期");
            name = CleanHolidayName(name);

            ChinaCalendarDayInfoBuilder builder = GetBuilder(builders, calendarEvent.StartTime.Date);
            if (isWorkday)
            {
                builder.IsWorkday = true;
                builder.LegalHoliday = string.IsNullOrWhiteSpace(name) ? "补班" : name + "补班";
            }
            else if (!string.IsNullOrWhiteSpace(name))
            {
                builder.LegalHoliday = name;
                if (holidayDayIndex > 0
                    && (builder.HolidayDayIndex == 0 || holidayDayIndex < builder.HolidayDayIndex))
                {
                    builder.HolidayDayIndex = holidayDayIndex;
                }
            }
        }
    }

    internal static void AddFestivalInfo(
        Dictionary<DateTime, ChinaCalendarDayInfoBuilder> builders,
        IEnumerable<CalendarEvent> events)
    {
        foreach (CalendarEvent calendarEvent in events)
        {
            string title = ExtractFestivalName(calendarEvent.Title);
            if (string.IsNullOrWhiteSpace(title))
                continue;

            ChinaCalendarDayInfoBuilder builder = GetBuilder(builders, calendarEvent.StartTime.Date);
            int priority = GetFestivalPriority(title, calendarEvent.Description);
            // 同一天常同时出现“国家公祭日”和“南京大屠杀遇难者国家公祭日”两条 ICS 记录，
            // 日期格里放不下全称，同级时保留更短的名称。
            if (priority > builder.LunarFestivalPriority
                || (priority == builder.LunarFestivalPriority
                    && builder.LunarFestival is { Length: > 0 } existing
                    && title.Length < existing.Length))
            {
                builder.LunarFestival = title;
                builder.LunarFestivalPriority = priority;
            }
        }
    }

    /// <summary>
    /// 节日名称优先取括号内的简短形式，并去掉“·89周年”这类缀在标题后面的注记，
    /// 避免日期格只能用省略号截断。
    /// </summary>
    internal static string ExtractFestivalName(string rawTitle)
    {
        string title = RemoveBrackets(rawTitle);

        // “[中国人的平安夜]”这类前缀是订阅源的分类标签，日期格只放名称本身。
        title = FestivalLabelPrefixPattern.Replace(title, string.Empty).Trim();

        int annotation = title.IndexOf('·');
        if (annotation > 0)
            title = title[..annotation];

        title = CleanHolidayName(title);
        if (FestivalDisplayNames.TryGetValue(title, out string? displayName))
            return displayName;

        // “长津湖战役胜利76周年纪念日”这类标题的周年数逐年变化，用模式匹配保持简称稳定。
        foreach ((Regex pattern, string name) in FestivalDisplayNamePatterns)
        {
            if (pattern.IsMatch(title))
                return name;
        }

        return title;
    }

    private static readonly Regex FestivalLabelPrefixPattern = new(@"^[「『]?[\[［][^\]］]*[\]］]", RegexOptions.Compiled);

    /// <summary>
    /// 日期格宽度有限，少数全长名称改用通用简称展示；日期和节日定义仍全部来自 ICS。
    /// </summary>
    private static readonly Dictionary<string, string> FestivalDisplayNames = new(StringComparer.Ordinal)
    {
        ["南京大屠杀死难者国家公祭日"] = "国家公祭日",
        ["澳门回归纪念日"] = "澳门回归",
    };

    private static readonly (Regex Pattern, string DisplayName)[] FestivalDisplayNamePatterns =
    [
        (new Regex(@"^长津湖战役胜利\d+周年纪念日$", RegexOptions.Compiled), "长津湖战役"),
    ];

    /// <summary>
    /// 传统农历节日优先于纪念日。优先级只用于同一天“至多显示一个”标签，
    /// 不改变 ICS 数据本身，也不新增本地年度节日数据。
    /// </summary>
    private static int GetFestivalPriority(string title, string? description)
    {
        if (description is not null
            && (description.Contains("传统节日", StringComparison.Ordinal)
                || description.Contains("农历", StringComparison.Ordinal))
            || title.Contains("七夕", StringComparison.Ordinal)
            || title.Contains("元宵", StringComparison.Ordinal)
            || title.Contains("重阳", StringComparison.Ordinal)
            || title.Contains("除夕", StringComparison.Ordinal))
        {
            return 2;
        }

        return 1;
    }

    internal static void AddSolarTermInfo(
        Dictionary<DateTime, ChinaCalendarDayInfoBuilder> builders,
        IEnumerable<CalendarEvent> events)
    {
        foreach (CalendarEvent calendarEvent in events)
        {
            string title = RemoveBrackets(calendarEvent.Title);
            if (!string.IsNullOrWhiteSpace(title))
                GetBuilder(builders, calendarEvent.StartTime.Date).SolarTerm = title;
        }
    }

    internal static void AddLunarInfo(
        Dictionary<DateTime, ChinaCalendarDayInfoBuilder> builders,
        IEnumerable<CalendarEvent> events)
    {
        foreach (CalendarEvent calendarEvent in events)
        {
            string lunarDate = ExtractLunarDate(calendarEvent.Title);
            if (string.IsNullOrWhiteSpace(lunarDate))
                continue;

            ChinaCalendarDayInfoBuilder builder = GetBuilder(builders, calendarEvent.StartTime.Date);
            builder.LunarDate = lunarDate;

            (string suitableActivities, string avoidActivities) =
                ParseSuitableAvoid(calendarEvent.Description);
            if (!string.IsNullOrWhiteSpace(suitableActivities))
                builder.SuitableActivities = suitableActivities;
            if (!string.IsNullOrWhiteSpace(avoidActivities))
                builder.AvoidActivities = avoidActivities;
        }
    }

    /// <summary>
    /// 从 ICS 标题提取农历“月名 + 日名”：新格式形如“『丙辰日 庚子月 丙午[马]年』 十月三十”，
    /// 只取“』”之后的“十月三十”，不再把干支月带进每一天；旧格式“『七月 初七 2026年』”
    /// 没有后缀，回退为括号内前两个分词。
    /// </summary>
    internal static string ExtractLunarDate(string rawTitle)
    {
        string text = rawTitle.Trim();
        int marker = Math.Max(text.LastIndexOf('』'), text.LastIndexOf('」'));
        string suffix = marker >= 0 && marker + 1 < text.Length
            ? text[(marker + 1)..]
            : string.Empty;

        // 订阅源把月名和日名连写成“十月三十”，拆开后才好按“初一显示月名”的规则展示。
        Match match = LunarSuffixPattern.Match(suffix.Trim());
        if (match.Success)
            return $"{match.Groups[1].Value} {match.Groups[2].Value}";

        string[] legacy = RemoveBrackets(rawTitle)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return legacy.Length >= 2 && legacy[0].EndsWith('月')
            ? $"{legacy[0]} {legacy[1]}"
            : string.Empty;
    }

    private static readonly Regex LunarSuffixPattern = new(
        "^(闰?[正一二三四五六七八九十冬腊]月)(初[一二三四五六七八九十]|十[一二三四五六七八九]|二十|廿[一二三四五六七八九]|三十)$",
        RegexOptions.Compiled);

    /// <summary>
    /// 解析订阅源 DESCRIPTION 中的宜忌信息；没有宜忌字段时由 ViewModel 使用公开规则库补齐。
    /// </summary>
    internal static (string SuitableActivities, string AvoidActivities) ParseSuitableAvoid(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return (string.Empty, string.Empty);

        string text = description
            .Replace("\\r", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("\\n", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);
        return (
            ExtractAlmanacPart(text, "宜", "忌"),
            ExtractAlmanacPart(text, "忌", "宜"));
    }

    private static string ExtractAlmanacPart(string text, string label, string otherLabel)
    {
        int labelIndex = text.IndexOf(label, StringComparison.Ordinal);
        if (labelIndex < 0)
            return string.Empty;

        int valueStart = labelIndex + label.Length;
        while (valueStart < text.Length &&
               (char.IsWhiteSpace(text[valueStart]) || text[valueStart] is ':' or '：'))
        {
            valueStart++;
        }

        int valueEnd = text.IndexOf(otherLabel, valueStart, StringComparison.Ordinal);
        if (valueEnd < 0)
            valueEnd = text.Length;

        return NormalizeActivityText(text[valueStart..valueEnd]);
    }

    private static string NormalizeActivityText(string value)
    {
        string[] activities = value
            .Replace("馀", "余", StringComparison.Ordinal)
            .Split(new[] { ' ', '\t', ',', '，', '、', ';', '；' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(activity => !string.Equals(activity, "无", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return string.Join("、", activities);
    }

    private static ChinaCalendarDayInfoBuilder GetBuilder(
        Dictionary<DateTime, ChinaCalendarDayInfoBuilder> builders,
        DateTime date)
    {
        if (!builders.TryGetValue(date, out ChinaCalendarDayInfoBuilder? builder))
        {
            builder = new ChinaCalendarDayInfoBuilder();
            builders[date] = builder;
        }

        return builder;
    }

    private static string RemoveBrackets(string value)
    {
        string trimmed = value.Trim();
        if ((trimmed.StartsWith('「') && trimmed.Contains('」'))
            || (trimmed.StartsWith('『') && trimmed.Contains('』')))
        {
            int closingIndex = trimmed.IndexOfAny(new[] { '」', '』' });
            return trimmed[1..closingIndex];
        }

        return trimmed.Trim('「', '」', '『', '』');
    }

    private static string RemoveSuffix(string value, string suffix)
    {
        return value.EndsWith(suffix, StringComparison.Ordinal)
            ? value[..^suffix.Length]
            : value;
    }

    private static string CleanHolidayName(string value)
    {
        Match label = FestivalLabelPrefixPattern.Match(value);
        string cleaned = value[label.Length..];
        string[] redundantWords =
        {
            "中华人民共和国",
            "法定节假日",
            "节假日",
            "中华",
            "全国",
            "中国",
            "国际",
            "世界"
        };

        foreach (string word in redundantWords)
            cleaned = cleaned.Replace(word, string.Empty, StringComparison.Ordinal);

        return (label.Value + cleaned).Trim(' ', '\t', '、', '，', ',', ':', '：', '-', '_');
    }

    internal static CalendarEvent CleanEventTitle(CalendarEvent calendarEvent)
    {
        string title = CleanHolidayName(calendarEvent.Title);
        return string.IsNullOrWhiteSpace(title)
            ? calendarEvent
            : calendarEvent with { Title = title };
    }

    /// <summary>
    /// 清理中国日历各订阅源的标题，并合并同日重复的全天节日事件。
    /// 法定节假日源和节日源可能同时提供“中秋节”，应只在日程中展示一次。
    /// </summary>
    internal static List<CalendarEvent> CleanAndDeduplicateEvents(IEnumerable<CalendarEvent> events)
    {
        List<CalendarEvent> cleaned = events.Select(CleanEventTitle).ToList();
        return IcsCalendarService.DeduplicateAllDayEvents(cleaned)
            .OrderBy(e => e.StartTime)
            .ToList();
    }

    private static int ParseHolidayDayIndex(string value)
    {
        int start = value.IndexOf('第');
        if (start < 0)
            return 0;

        int end = value.IndexOf('天', start + 1);
        if (end <= start + 1)
            return 0;

        return int.TryParse(value[(start + 1)..end], out int index) ? index : 0;
    }

    private static async Task<List<CalendarEvent>> GetEventsSafelyAsync(
        ICalendarService service,
        DateTime start,
        DateTime end)
    {
        try
        {
            return await service.GetEventsAsync(start, end);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"CornerCalendar: ChinaCalendar feed failed ({service.GetType().Name}): {ex.Message}");
            return new List<CalendarEvent>();
        }
    }

    internal sealed class ChinaCalendarDayInfoBuilder
    {
        public string LunarDate { get; set; } = "";
        public string LunarFestival { get; set; } = "";
        public string SolarTerm { get; set; } = "";
        public string LegalHoliday { get; set; } = "";
        public bool IsWorkday { get; set; }
        public int HolidayDayIndex { get; set; }
        public string SuitableActivities { get; set; } = "";
        public string AvoidActivities { get; set; } = "";
        public int LunarFestivalPriority { get; set; }

        public ChinaCalendarDayInfo Build() => new(
            LunarDate,
            LunarFestival,
            SolarTerm,
            LegalHoliday,
            IsWorkday,
            HolidayDayIndex,
            SuitableActivities,
            AvoidActivities);
    }
}