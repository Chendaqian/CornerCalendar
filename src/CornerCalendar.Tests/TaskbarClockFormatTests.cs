using CornerCalendar.Core.Services;
using Xunit;

namespace CornerCalendar.Tests;

public class TaskbarClockFormatTests
{
    private static readonly DateTime Example = new(2016, 8, 22, 18, 6, 3);

    [Theory]
    [InlineData(TaskbarClockTextComposer.DefaultFormat, "2016-08-22 18:06", "猴年 七月二十 周一")]
    [InlineData("  yy/m/d  H:f:s   \r\n dddd  ", "  16/8/22  18:6:3   ", " 星期一  ")]
    [InlineData("  HH:ff:ss  ", "  18:06:03  ", "")]
    public void ExpandsTemplateAndPreservesSpaces(string format, string first, string second)
    {
        Assert.True(TaskbarClockTextComposer.TryFormat(Example, format, out TaskbarClockLines lines, out string error), error);
        Assert.Equal(new TaskbarClockLines(first, second), lines);
    }

    [Theory]
    [InlineData(2023, 3, 22, "闰二月初一")]
    [InlineData(2023, 3, 23, "闰二月初二")]
    public void FormatsLeapMonthAtMidnight(int year, int month, int day, string expected)
    {
        Assert.True(TaskbarClockTextComposer.TryFormat(new DateTime(year, month, day), @"HH:ff:ss\nMD",
            out TaskbarClockLines lines, out string error), error);
        Assert.Equal(new TaskbarClockLines("00:00:00", expected), lines);
    }

    [Fact]
    public void SettingsRoundTripPreservesTheFormat()
    {
        Assert.Equal(@"mm-dd  HH:ff:ss\n MD   ddd ", AppSettings.CreateDefaults().TaskbarClockFormat);
        AppSettings settings = new() { TaskbarClockFormat = "  HH:ff:ss  \r\n MD " };
        string json = System.Text.Json.JsonSerializer.Serialize(settings);
        AppSettings restored = Assert.IsType<AppSettings>(System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json));
        Assert.Equal(settings.TaskbarClockFormat, restored.TaskbarClockFormat);
        Assert.True(TaskbarClockTextComposer.UsesSeconds(restored.TaskbarClockFormat));
        Assert.False(TaskbarClockTextComposer.UsesSeconds(TaskbarClockTextComposer.DefaultFormat));
    }

    [Fact]
    public void NewAndDefaultSettingsUseCustomTimeOnEveryDisplay()
    {
        foreach (AppSettings settings in new[] { new AppSettings(), AppSettings.CreateDefaults() })
        {
            Assert.Equal(TaskbarClockDisplayMode.AllCustom, settings.TaskbarClockDisplayMode);
            Assert.True(settings.UsesCustomClock("new-monitor"));
            settings.TaskbarClockMonitorModes["old-monitor"] = TaskbarClockMonitorMode.Hidden;
            Assert.True(settings.UsesCustomClock("old-monitor"));
        }
    }

    [Fact]
    public void SelectedDisplaysRememberTheirChoicesAndDefaultNewDisplaysToCustom()
    {
        AppSettings settings = new()
        {
            TaskbarClockDisplayMode = TaskbarClockDisplayMode.SelectedDisplays,
            TaskbarClockMonitorModes = new(StringComparer.OrdinalIgnoreCase)
            {
                ["primary"] = TaskbarClockMonitorMode.Custom,
                ["secondary"] = TaskbarClockMonitorMode.System,
                ["hidden"] = TaskbarClockMonitorMode.Hidden
            }
        };
        string json = System.Text.Json.JsonSerializer.Serialize(settings);
        AppSettings restored = Assert.IsType<AppSettings>(System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json));
        Assert.True(restored.UsesCustomClock("primary"));
        Assert.False(restored.UsesCustomClock("secondary"));
        Assert.True(restored.UsesCustomClock("new-monitor"));
        Assert.Equal(TaskbarClockMonitorMode.Hidden, restored.GetClockMode("hidden"));
        restored.TaskbarClockMonitorModes = null!;
        Assert.True(restored.UsesCustomClock("primary"));
    }

    [Theory]
    [InlineData(false, TaskbarClockDisplayMode.AllCustom)]
    [InlineData(true, TaskbarClockDisplayMode.System)]
    public void SystemModeAndLegacyOffSwitchDisableCustomTime(bool enabled, TaskbarClockDisplayMode mode)
    {
        AppSettings settings = new() { TaskbarClockReplaceText = enabled, TaskbarClockDisplayMode = mode };
        Assert.False(settings.UsesCustomClock("primary"));
        Assert.False(settings.UsesCustomClock("new-monitor"));
    }

    [Fact]
    public void DateChangesAcrossMidnight()
    {
        DateTime before = new(2024, 12, 31, 23, 59, 59);
        AppSettings settings = new() { TaskbarClockFormat = @"HH:ff:ss\nyyyy-mm-dd" };
        Assert.Equal(new TaskbarClockLines("23:59:59", "2024-12-31"), TaskbarClockTextComposer.Compose(before, settings));
        Assert.Equal(new TaskbarClockLines("00:00:00", "2025-01-01"), TaskbarClockTextComposer.Compose(before.AddSeconds(1), settings));
    }

    [Fact]
    public void ClockCacheFollowsTemplatePrecisionAndHandlesTimeGoingBack()
    {
        AppSettings settings = new() { TaskbarClockFormat = @"HH:ff\nMD ddd" };
        TaskbarClockLines first = TaskbarClockTextComposer.Compose(Example, settings);
        TaskbarClockLines same = TaskbarClockTextComposer.Compose(Example.AddSeconds(30), settings);
        Assert.Same(first.TimeLine, same.TimeLine);
        Assert.Equal("18:07", TaskbarClockTextComposer.Compose(Example.AddMinutes(1), settings).TimeLine);
        settings.TaskbarClockFormat = "HH:ff:ss";
        TaskbarClockLines precise = TaskbarClockTextComposer.Compose(Example, settings);
        Assert.Equal("18:06:03", precise.TimeLine);
        Assert.Same(precise.TimeLine, TaskbarClockTextComposer.Compose(Example.AddMilliseconds(500), settings).TimeLine);
        Assert.Equal("18:06:04", TaskbarClockTextComposer.Compose(Example.AddSeconds(1), settings).TimeLine);
        Assert.Equal(precise, TaskbarClockTextComposer.Compose(Example, settings));
    }

    [Fact]
    public void CachedMinuteAndLunarDateRollOverIndependentlyOfHeartbeat()
    {
        AppSettings settings = new() { TaskbarClockFormat = @"HH:ff\nMD ddd" };
        DateTime now = new(2023, 3, 22, 23, 59, 59, 500);
        (TaskbarClockLines current, TaskbarClockLines fallback) = TaskbarClockTextComposer.ComposeForDisplay(now, settings);
        Assert.Equal(new TaskbarClockLines("23:59", "闰二月初一 周三"), current);
        Assert.Equal(new TaskbarClockLines("00:00", "闰二月初二 周四"), fallback);
        Assert.Equal(current, TaskbarClockTextComposer.Compose(now, settings));
    }

    [Fact]
    public void OnlyFallbackUsesNextMinuteAtMidnight()
    {
        DateTime now = new(2024, 12, 31, 23, 59, 59, 500);
        AppSettings settings = new() { TaskbarClockFormat = @"HH:ff:ss\nyyyy-mm-dd" };
        (TaskbarClockLines current, TaskbarClockLines fallback) = TaskbarClockTextComposer.ComposeForDisplay(now, settings);
        Assert.Equal(new TaskbarClockLines("23:59:59", "2024-12-31"), current);
        Assert.Equal(new TaskbarClockLines("00:00:00", "2025-01-01"), fallback);
        Assert.Equal((current, current), TaskbarClockTextComposer.ComposeForDisplay(now.AddMilliseconds(-101), settings));
        Assert.Equal(5020, ClockTapLayout.FallbackTimeOffset);
        Assert.Equal(5276, ClockTapLayout.FallbackDateOffset);
        Assert.Equal(5532, ClockTapLayout.TotalSize);
    }

    [Fact]
    public void EnforcesNativeLineLimits()
    {
        Assert.True(TaskbarClockTextComposer.TryFormat(Example, new string('字', 127), out _, out _));
        Assert.False(TaskbarClockTextComposer.TryFormat(Example, new string('字', 126) + "yyyy", out _, out _));
        Assert.False(TaskbarClockTextComposer.TryFormat(Example, "a\nb\\nc", out _, out _));
    }
}