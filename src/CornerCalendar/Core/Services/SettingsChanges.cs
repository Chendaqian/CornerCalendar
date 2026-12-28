using CornerCalendar.Core.Models;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 保存设置前记录会触发运行时刷新的值，列表和字典由设置页整体替换
/// </summary>
internal sealed class SettingsChanges(AppSettings settings)
{
    private readonly ThemeMode _theme = settings.ThemeMode;
    private readonly (int, bool) _appearance = (settings.FontSizeOffset, settings.ShowWeekNumbers);
    private readonly (string, bool) _runner = (settings.RunnerName, settings.ShowRunnerInTray);

    private readonly (bool, bool, TaskbarClockDisplayMode, string) _clock =
        (settings.TaskbarClockTakeover, settings.TaskbarClockReplaceText, settings.TaskbarClockDisplayMode, settings.TaskbarClockFormat);

    private readonly Dictionary<string, TaskbarClockMonitorMode> _monitors = settings.TaskbarClockMonitorModes ?? [];
    private readonly bool _weatherEnabled = settings.WeatherEnabled;
    private readonly WeatherProviderOptions _weather = WeatherProviderOptions.FromSettings(settings);
    private readonly int _weatherMinutes = settings.WeatherRefreshMinutes;
    private readonly List<string> _locations = settings.WeatherLocations ?? [];
    private readonly int _icsMinutes = settings.IcsRefreshMinutes;
    private readonly List<string> _urls = settings.IcsUrls ?? [];
    private readonly List<string> _aliases = settings.IcsAliases ?? [];
    private readonly int _rssMinutes = settings.RssRefreshMinutes;
    private readonly List<(string Url, string Alias)> _rssSubscriptions = SnapshotRss(settings.RssSubscriptions);

    private readonly (WeekStartDay, int, bool, bool, bool) _calendar = (settings.WeekStartDay, settings.UpcomingDays,
        settings.SenScheduleEnabled, settings.ShowSenSchedule, settings.ShowSenPhaseCircles);

    private readonly List<SenScheduleIteration> _schedules = settings.SenSchedules ?? [];
    private readonly List<string> _hidden = settings.HiddenHolidayNames ?? [];

    public bool Theme => _theme != settings.ThemeMode;
    public bool Appearance => Theme || _appearance != (settings.FontSizeOffset, settings.ShowWeekNumbers);
    public bool Runner => _runner != (settings.RunnerName, settings.ShowRunnerInTray);

    public bool Clock => _clock != (settings.TaskbarClockTakeover, settings.TaskbarClockReplaceText,
            settings.TaskbarClockDisplayMode, settings.TaskbarClockFormat)
        || (settings.TaskbarClockDisplayMode == TaskbarClockDisplayMode.SelectedDisplays
            && (_monitors.Any(entry => settings.GetClockMode(entry.Key) != entry.Value)
                || settings.TaskbarClockMonitorModes.Any(entry =>
                    !_monitors.ContainsKey(entry.Key) && entry.Value != TaskbarClockMonitorMode.Custom)));

    public bool Weather => _weatherEnabled != settings.WeatherEnabled
        || _weather != WeatherProviderOptions.FromSettings(settings)
        || _weatherMinutes != settings.WeatherRefreshMinutes
        || !_locations.SequenceEqual(settings.WeatherLocations);

    public bool Subscriptions => _icsMinutes != settings.IcsRefreshMinutes
        || !_urls.SequenceEqual(settings.IcsUrls)
        || !_aliases.SequenceEqual(settings.IcsAliases);

    public bool RssNews => _rssMinutes != settings.RssRefreshMinutes
        || !_rssSubscriptions.SequenceEqual(SnapshotRss(settings.RssSubscriptions));

    public bool Calendar => Subscriptions || _calendar != (settings.WeekStartDay, settings.UpcomingDays,
            settings.SenScheduleEnabled, settings.ShowSenSchedule, settings.ShowSenPhaseCircles)
        || !_schedules.SequenceEqual(settings.SenSchedules)
        || !_hidden.ToHashSet(StringComparer.Ordinal).SetEquals(settings.HiddenHolidayNames ?? []);

    private static List<(string Url, string Alias)> SnapshotRss(List<RssSubscription>? subscriptions)
    {
        return (subscriptions ?? [])
            .Select(subscription => (subscription.Url ?? "", subscription.Alias ?? ""))
            .ToList();
    }
}
