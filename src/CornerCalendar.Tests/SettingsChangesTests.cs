using CornerCalendar.Core.Services;
using Xunit;

namespace CornerCalendar.Tests;

public class SettingsChangesTests
{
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
}