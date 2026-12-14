using CornerCalendar.Core.Services;
using Xunit;

namespace CornerCalendar.Tests;

public class UpdateCheckServiceTests
{
    [Fact]
    public void 解析最新版本的标签与页面地址()
    {
        const string json = "{\"tag_name\": \"v1.5.0\", \"html_url\": \"https://github.com/Chendaqian/CornerCalendar/releases/tag/v1.5.0\"}";

        UpdateInfo? info = UpdateCheckService.ParseLatestRelease(json);

        Assert.NotNull(info);
        Assert.Equal("v1.5.0", info!.Tag);
        Assert.Equal("https://github.com/Chendaqian/CornerCalendar/releases/tag/v1.5.0", info.ReleaseUrl);
    }

    [Fact]
    public void 缺少页面地址时回退到Releases页面()
    {
        UpdateInfo? info = UpdateCheckService.ParseLatestRelease("{\"tag_name\": \"1.5.0\"}");

        Assert.NotNull(info);
        Assert.Equal(UpdateCheckService.GitHubReleasesUrl, info!.ReleaseUrl);
    }

    [Theory]
    [InlineData("{\"html_url\": \"https://example.com\"}")]
    [InlineData("{\"tag_name\": \"\"}")]
    [InlineData("{\"tag_name\": \"   \"}")]
    public void 缺少标签时视为检查失败(string json)
    {
        Assert.Null(UpdateCheckService.ParseLatestRelease(json));
    }

    [Theory]
    [InlineData("v1.4.1", "1.4.0", true)]
    [InlineData("1.4.1", "1.4.0", true)]
    [InlineData("v1.5.0", "1.4.9", true)]
    [InlineData("v1.4.0", "1.4.0", false)]
    [InlineData("1.4.0", "v1.4.0", false)]
    [InlineData("v1.3.9", "1.4.0", false)]
    [InlineData("V1.4.1", "1.4.0", true)]
    public void 最新版本高于当前版本才算有更新(string latestTag, string currentVersion, bool expected)
    {
        Assert.Equal(expected, UpdateCheckService.IsNewer(latestTag, currentVersion));
    }

    [Theory]
    [InlineData("1.5.0-beta", "1.4.0")]
    [InlineData("release-2026", "1.4.0")]
    [InlineData("v1.5.0", "unknown")]
    public void 版本号无法解析时按有新版本处理(string latestTag, string currentVersion)
    {
        Assert.True(UpdateCheckService.IsNewer(latestTag, currentVersion));
    }

    [Theory]
    [InlineData("v1.4.1", "v1.4.1", true)]
    [InlineData("v1.4.1", "1.4.1", true)]
    [InlineData(" 1.4.1 ", "V1.4.1", true)]
    [InlineData("v1.4.2", "v1.4.1", false)]
    [InlineData("v1.4.1", "", false)]
    [InlineData("1.5.0-beta", "1.5.0-beta", true)]
    public void 标签写法不同但版本相同视为同一版本(string left, string right, bool expected)
    {
        Assert.Equal(expected, UpdateCheckService.IsSameTag(left, right));
    }

    [Fact]
    public void 有新版本且未跳过时提醒()
    {
        Assert.True(UpdateCheckService.ShouldNotify("v1.4.1", "1.4.0", ""));
    }

    [Fact]
    public void 跳过的版本不再提醒()
    {
        Assert.False(UpdateCheckService.ShouldNotify("v1.4.1", "1.4.0", "v1.4.1"));
    }

    [Fact]
    public void 出现更新的版本后恢复提醒()
    {
        Assert.True(UpdateCheckService.ShouldNotify("v1.4.2", "1.4.0", "v1.4.1"));
    }

    [Theory]
    [InlineData("1.4.0")]
    [InlineData("1.3.0")]
    public void 没有新版本时不提醒(string latestTag)
    {
        Assert.False(UpdateCheckService.ShouldNotify(latestTag, "1.4.0", ""));
    }
}
