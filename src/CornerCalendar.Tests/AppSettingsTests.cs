using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace CornerCalendar.Tests;

public class AppSettingsTests
{
    [Fact]
    public void 旧配置和出厂配置默认开启自动更新检查()
    {
        AppSettings legacy = JsonSerializer.Deserialize<AppSettings>("{}", JsonOptions)!;

        Assert.True(legacy.AutoCheckUpdates);
        Assert.True(AppSettings.CreateDefaults().AutoCheckUpdates);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void 自动更新开关保存后保留且不改变跳过版本(bool enabled)
    {
        AppSettings settings = new() { AutoCheckUpdates = enabled, SkippedUpdateVersion = "v1.5.0" };
        string json = JsonSerializer.Serialize(settings, JsonOptions);

        AppSettings restored = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)!;

        Assert.Equal(enabled, restored.AutoCheckUpdates);
        Assert.Equal("v1.5.0", restored.SkippedUpdateVersion);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void 森日程总开关与展示状态独立保存(bool enabled, bool visible)
    {
        AppSettings settings = new()
        {
            SenScheduleEnabled = enabled,
            ShowSenSchedule = visible
        };
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        AppSettings restored = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)!;

        Assert.Equal(enabled, restored.SenScheduleEnabled);
        Assert.Equal(visible, restored.ShowSenSchedule);
    }

    [Fact]
    public void 旧配置和恢复默认均默认展示森日程但不改总开关()
    {
        AppSettings legacy = JsonSerializer.Deserialize<AppSettings>(
            "{\"SenScheduleEnabled\":false}", JsonOptions)!;

        Assert.True(legacy.ShowSenSchedule);
        Assert.False(legacy.SenScheduleEnabled);
        Assert.True(AppSettings.CreateDefaults().ShowSenSchedule);
    }

    // 与 AppSettings 内部序列化配置一致（枚举序列化为字符串）
    [Fact]
    public void WeatherDefaultsToEnabledAndPersistsDisabledState()
    {
        AppSettings legacy = JsonSerializer.Deserialize<AppSettings>("{}", JsonOptions)!;
        Assert.True(legacy.WeatherEnabled);
        AppSettings settings = AppSettings.CreateDefaults();
        Assert.True(settings.WeatherEnabled);

        settings.WeatherEnabled = false;
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        AppSettings restored = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)!;

        Assert.False(restored.WeatherEnabled);
        Assert.Equal(settings.WeatherLocations, restored.WeatherLocations);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public void 旧配置保留原有动画时长且出厂配置使用当前快照()
    {
        AppSettings legacy = JsonSerializer.Deserialize<AppSettings>("{}", JsonOptions)!;
        Assert.True(legacy.PopupAnimationEnabled);
        Assert.Equal(200, legacy.PopupOpenAnimationMilliseconds);
        Assert.Equal(150, legacy.PopupCloseAnimationMilliseconds);
        AppSettings defaults = AppSettings.CreateDefaults();

        Assert.True(defaults.PopupAnimationEnabled);
        Assert.Equal(600, defaults.PopupOpenAnimationMilliseconds);
        Assert.Equal(600, defaults.PopupCloseAnimationMilliseconds);
    }

    [Fact]
    public void 动画开关与两种时长可独立保存()
    {
        AppSettings settings = new AppSettings
        {
            PopupAnimationEnabled = false,
            PopupOpenAnimationMilliseconds = 0,
            PopupCloseAnimationMilliseconds = 2000
        };
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        AppSettings restored = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)!;

        Assert.False(restored.PopupAnimationEnabled);
        Assert.Equal(0, restored.PopupOpenAnimationMilliseconds);
        Assert.Equal(2000, restored.PopupCloseAnimationMilliseconds);
    }

    [Fact]
    public void 新建设置默认值来自内置默认配置文件()
    {
        AppSettings settings = AppSettings.CreateDefaults();

        Assert.Equal("icosahedron-frames", settings.RunnerName);
        Assert.True(settings.ShowRunnerInTray);
        Assert.False(settings.AutoStartup);
        Assert.False(settings.SenScheduleFeatureVisible);
        Assert.True(settings.SenScheduleEnabled);   // 属性初始化器为 false，只有内置 default-settings.json 能提供 true
        Assert.Equal(0, settings.HistoryMaxItems);
        Assert.Empty(settings.SenSchedules);        // 迭代不内置，首次启动从 SenOnlineUrl 下载
        Assert.Empty(settings.TaskbarClockMonitorModes);
        Assert.Equal(WeatherProviderKind.OpenMeteo, settings.WeatherProvider);
        Assert.Equal("https://api.open-meteo.com/v1/forecast", settings.WeatherApiUrl);
        Assert.Equal(string.Empty, settings.QWeatherApiHost);
        Assert.Equal(string.Empty, settings.QWeatherDeveloperId);
        Assert.Equal(string.Empty, settings.QWeatherProjectId);
        Assert.Equal(string.Empty, settings.QWeatherKeyId);
        Assert.Equal(string.Empty, settings.QWeatherPrivateKey);
    }

    [Fact]
    public void 森日程功能显示状态可序列化()
    {
        AppSettings settings = AppSettings.CreateDefaults();
        settings.SenScheduleFeatureVisible = true;

        string json = JsonSerializer.Serialize(settings, JsonOptions);
        AppSettings restored = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)!;

        Assert.True(restored.SenScheduleFeatureVisible);
    }

    [Fact]
    public void 新建设置默认关闭森日程阶段圆圈()
    {
        AppSettings settings = AppSettings.CreateDefaults();

        Assert.False(settings.ShowSenPhaseCircles);
    }

    [Fact]
    public void 新建设置默认森日程在线地址指向Gitee仓库()
    {
        AppSettings settings = AppSettings.CreateDefaults();

        Assert.Equal(
            "https://raw.giteeusercontent.com/LuckBUBU/CornerCalendar/raw/master",
            settings.SenOnlineUrl);
    }

    [Fact]
    public void 旧配置中的任务栏时间格式字段被忽略()
    {
        // 旧版 settings.json 含 TaskbarTimeFormat 字段：加载时应静默忽略、其余字段正常读取
        const string legacyJson = """
        {
            "ThemeMode": "Dark",
            "TaskbarTimeFormat": "HH:mm:ss\\nyyyy/MM/dd",
            "RunnerName": "frog-frames"
        }
        """;

        AppSettings? settings = JsonSerializer.Deserialize<AppSettings>(legacyJson, JsonOptions);

        Assert.NotNull(settings);
        Assert.Equal(ThemeMode.Dark, settings!.ThemeMode);
        Assert.Equal("frog-frames", settings.RunnerName);
        Assert.DoesNotContain(
            "TaskbarTimeFormat",
            typeof(AppSettings).GetProperties().Select(property => property.Name));
    }

    [Fact]
    public void 缺少跑者字段的旧配置回退默认值()
    {
        const string legacyJson = """
        {
            "ThemeMode": "Light"
        }
        """;

        AppSettings? settings = JsonSerializer.Deserialize<AppSettings>(legacyJson, JsonOptions);

        Assert.NotNull(settings);
        Assert.Equal("cat", settings!.RunnerName);
    }

    [Fact]
    public void 旧配置和出厂配置默认不订阅新闻且每三十分钟刷新()
    {
        AppSettings legacy = JsonSerializer.Deserialize<AppSettings>("{}", JsonOptions)!;
        AppSettings defaults = AppSettings.CreateDefaults();

        Assert.True(legacy.ShowRssNewsToolTips);
        Assert.True(defaults.ShowRssNewsToolTips);
        Assert.Empty(legacy.RssSubscriptions);
        Assert.Equal(30, legacy.RssRefreshMinutes);
        Assert.Empty(defaults.RssSubscriptions);
        Assert.Equal(30, defaults.RssRefreshMinutes);
    }

    [Fact]
    public void Rss订阅与刷新间隔可序列化并保留()
    {
        AppSettings settings = new()
        {
            RssRefreshMinutes = 60,
            ShowRssNewsToolTips = false,
            RssSubscriptions =
            [
                new RssSubscription { Url = "https://example.com/rss.xml", Alias = "示例新闻" }
            ]
        };

        string json = JsonSerializer.Serialize(settings, JsonOptions);
        AppSettings restored = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)!;

        Assert.Equal(60, restored.RssRefreshMinutes);
        Assert.False(restored.ShowRssNewsToolTips);
        RssSubscription subscription = Assert.Single(restored.RssSubscriptions);
        Assert.Equal("https://example.com/rss.xml", subscription.Url);
        Assert.Equal("示例新闻", subscription.Alias);
    }
}
