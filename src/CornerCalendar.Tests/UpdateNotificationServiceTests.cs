using System.Xml.Linq;
using CornerCalendar.Core.Services;
using Xunit;

namespace CornerCalendar.Tests;

public class UpdateNotificationServiceTests
{
    [Fact]
    public void 通知通过协议直接打开对应版本页面()
    {
        const string releaseUrl = "https://github.com/Chendaqian/CornerCalendar/releases/tag/v1.5.0";
        UpdateInfo update = new("v1.5.0", releaseUrl);

        XElement toast = XElement.Parse(UpdateNotificationService.CreateContentBuilder(update).GetToastContent().GetContent());

        Assert.Equal("protocol", toast.Attribute("activationType")?.Value);
        Assert.Equal(releaseUrl, toast.Attribute("launch")?.Value);
        Assert.Contains(toast.Descendants("text"), element => element.Value.Contains("v1.5.0", StringComparison.Ordinal));
    }

    [Fact]
    public void 版本标签与链接中的特殊字符正确转义()
    {
        const string releaseUrl = "https://github.com/Chendaqian/CornerCalendar/releases/latest?test=1&source=notification";
        UpdateInfo update = new("v1.5.0 & <preview>", releaseUrl);

        XElement toast = XElement.Parse(UpdateNotificationService.CreateContentBuilder(update).GetToastContent().GetContent());

        Assert.Equal(releaseUrl, toast.Attribute("launch")?.Value);
        Assert.Contains(toast.Descendants("text"), element => element.Value.Contains(update.Tag, StringComparison.Ordinal));
    }
}
