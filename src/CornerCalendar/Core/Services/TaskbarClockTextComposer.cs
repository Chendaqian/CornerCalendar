using System.Globalization;
using System.Text;
using CornerCalendar.Core.Helpers;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 任务栏时钟两行文本的组装规则：第一行时间（可选秒、星期），第二行日期（可选农历）。
/// </summary>
public static class TaskbarClockTextComposer
{
    private static readonly string[] WeekdayNames = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };

    /// <summary>按设置组装当前时间对应的两行文本。</summary>
    public static TaskbarClockLines Compose(DateTime now, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string time = now.ToString(
            settings.TaskbarClockShowSeconds ? "HH:mm:ss" : "HH:mm",
            CultureInfo.InvariantCulture);

        if (settings.TaskbarClockShowWeekday)
            time = $"{time} {WeekdayNames[(int)now.DayOfWeek]}";

        string date = $"{now.Month}月{now.Day}日";
        if (settings.TaskbarClockShowLunar)
        {
            string lunar = LunarCalendarHelper.GetLunarMonthDayText(now);
            if (!string.IsNullOrEmpty(lunar))
                date = $"{date} {lunar}";
        }

        return new TaskbarClockLines(time, date);
    }
}

/// <summary>任务栏时钟的两行文本。</summary>
public readonly record struct TaskbarClockLines(string TimeLine, string DateLine)
{
    /// <summary>把两行文本编码为共享内存需要的形式（裁剪到容量上限、去掉换行）。</summary>
    public TaskbarClockLines Sanitize()
    {
        return new TaskbarClockLines(SanitizeLine(TimeLine), SanitizeLine(DateLine));
    }

    private static string SanitizeLine(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        StringBuilder builder = new(value.Length);
        foreach (char ch in value)
        {
            if (ch is '\r' or '\n' or '\0')
                continue;
            builder.Append(ch);
            if (builder.Length >= ClockTapLayout.LineCapacity - 1)
                break;
        }

        return builder.ToString();
    }
}

/// <summary>与原生 ClockTap.dll 共享内存布局一致的偏移定义。</summary>
public static class ClockTapLayout
{
    public const int VersionOffset = 0;
    public const int EnabledOffset = 4;
    public const int FontSizeOffset = 8;
    public const int TextAlignOffset = 12;
    public const int TextColorOffset = 16;
    public const int VisibleOffset = 20;
    public const int FontFamilyOffset = 24;
    public const int TimeLineOffset = 152;
    public const int DateLineOffset = 408;

    public const int LineCapacity = 128;
    public const int FontCapacity = 64;
    public const int TotalSize = 664;
}
