using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using Xunit;

namespace CornerCalendar.Tests;

public class SettingsChangesTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WeatherToggleRefreshesWeatherOnly(bool enabled)
    {
        AppSettings settings = AppSettings.CreateDefaults();
        settings.WeatherEnabled = enabled;
        SettingsChanges changes = new(settings);

        settings.WeatherEnabled = !enabled;

        Assert.True(changes.Weather);
        Assert.False(changes.Clock);
        Assert.False(changes.Calendar);
        Assert.False(changes.RssNews);
    }

    [Fact]
    public void FontOnlyChangeKeepsAllServices()
    {
        AppSettings settings = AppSettings.CreateDefaults();
        SettingsChanges changes = new(settings);
        settings.FontSizeOffset--;
        settings.WeatherLocations = [.. settings.WeatherLocations];
        settings.TaskbarClockMonitorModes = new() { ["new"] = TaskbarClockMonitorMode.Custom };
        settings.IcsUrls = [.. settings.IcsUrls];

        Assert.True(changes.Appearance);
        Assert.False(changes.Runner);
        Assert.False(changes.Clock);
        Assert.False(changes.Weather);
        Assert.False(changes.Calendar);
    }

    [Fact]
    public void CalendarOptionsDoNotRebuildSubscriptions()
    {
        AppSettings settings = AppSettings.CreateDefaults();
        SettingsChanges changes = new(settings);
        settings.UpcomingDays = 1;
        settings.HiddenHolidayNames = ["测试"];
        Assert.True(changes.Calendar);
        Assert.False(changes.Subscriptions);
        settings.IcsUrls = ["test.ics"];
        Assert.True(changes.Subscriptions);
    }

    [Fact]
    public void MonitorChangesAndRestoringDefaultsApplyIndependently()
    {
        AppSettings settings = AppSettings.CreateDefaults();
        settings.TaskbarClockDisplayMode = TaskbarClockDisplayMode.SelectedDisplays;
        SettingsChanges changes = new(settings);
        settings.TaskbarClockMonitorModes = new() { ["monitor"] = TaskbarClockMonitorMode.Custom };
        Assert.False(changes.Clock);
        settings.TaskbarClockMonitorModes["monitor"] = TaskbarClockMonitorMode.Hidden;
        Assert.True(changes.Clock);
        SettingsChanges reset = new(settings);
        settings.TaskbarClockMonitorModes = [];
        settings.WeatherLocations = ["测试"];
        settings.RunnerName = "test";
        Assert.True(reset.Clock);
        Assert.True(reset.Weather);
        Assert.True(reset.Runner);
        Assert.False(reset.Subscriptions);
    }

    [Fact]
    public void RssChangesApplyIndependentlyFromIcsAndCalendarOptions()
    {
        AppSettings settings = AppSettings.CreateDefaults();
        SettingsChanges intervalChange = new(settings);
        settings.RssRefreshMinutes = 60;
        Assert.True(intervalChange.RssNews);
        Assert.False(intervalChange.Subscriptions);
        Assert.False(intervalChange.Calendar);
        Assert.False(intervalChange.Weather);

        SettingsChanges subscriptionChange = new(settings);
        settings.RssSubscriptions = [new RssSubscription { Url = "https://example.com/rss.xml" }];
        Assert.True(subscriptionChange.RssNews);
        Assert.False(subscriptionChange.Subscriptions);
        Assert.False(subscriptionChange.Calendar);

        SettingsChanges aliasChange = new(settings);
        settings.RssSubscriptions[0].Alias = "示例新闻";
        Assert.True(aliasChange.RssNews);

        SettingsChanges unchanged = new(settings);
        settings.RssSubscriptions = [new RssSubscription { Url = "https://example.com/rss.xml", Alias = "示例新闻" }];
        Assert.False(unchanged.RssNews);
    }
}
