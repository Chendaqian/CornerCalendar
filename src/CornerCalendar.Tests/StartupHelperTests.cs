using CornerCalendar.Core.Helpers;
using Xunit;

namespace CornerCalendar.Tests;

public class StartupHelperTests
{
    [Fact]
    public void BuildCommandLine_用引号包裹路径()
    {
        Assert.Equal("\"C:\\Program Files\\CornerCalendar\\CornerCalendar.exe\"",
            StartupHelper.BuildCommandLine("C:\\Program Files\\CornerCalendar\\CornerCalendar.exe"));
    }

    [Fact]
    public void BuildCommandLine_去除路径两端空白和多余引号()
    {
        Assert.Equal("\"C:\\CornerCalendar\\CornerCalendar.exe\"",
            StartupHelper.BuildCommandLine("  \"C:\\CornerCalendar\\CornerCalendar.exe\"  "));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\CornerCalendar\\CornerCalendar.exe\"",
        "C:\\Program Files\\CornerCalendar\\CornerCalendar.exe")]
    [InlineData("C:\\CornerCalendar\\CornerCalendar.exe",
        "C:\\CornerCalendar\\CornerCalendar.exe")]
    [InlineData("C:\\CornerCalendar\\CornerCalendar.exe --minimized",
        "C:\\CornerCalendar\\CornerCalendar.exe")]
    [InlineData("  \"C:\\CornerCalendar\\CornerCalendar.exe\"  ",
        "C:\\CornerCalendar\\CornerCalendar.exe")]
    public void GetExecutablePath_解析注册表命令中的路径(string commandLine, string expected)
    {
        Assert.Equal(expected, StartupHelper.GetExecutablePath(commandLine));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GetExecutablePath_空命令返回null(string? commandLine)
    {
        Assert.Null(StartupHelper.GetExecutablePath(commandLine));
    }
}
