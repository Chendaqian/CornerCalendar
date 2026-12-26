using CornerCalendar.Core.Helpers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 按自定义格式生成任务栏和预览使用的文字。
/// </summary>
public static partial class TaskbarClockTextComposer
{
    public const string DefaultFormat = @"yyyy-mm-dd HH:ff\nnn MD ddd";

    [GeneratedRegex("(yyyy|yy|dddd|ddd|dd|d|mm|m|HH|H|ff|f|ss|s|nn|M|D)", RegexOptions.CultureInvariant)]
    private static partial Regex Variables();

    [ThreadStatic]
    private static FormatCache? _lastFormat;

    private sealed class FormatCache(string format, string[] rows)
    {
        public string Format { get; } = format;
        public string[][] Tokens { get; } = rows.Select(row => Variables().Split(row)).ToArray();
        public long Resolution { get; } = UsesSeconds(format) ? TimeSpan.TicksPerSecond : TimeSpan.TicksPerMinute;
        public long LastPeriod { get; set; } = -1;
        public TaskbarClockLines Lines { get; set; }
        public DateTime? Date { get; set; }
        public (string Month, string Day, string Zodiac) Lunar { get; set; }
        public string Weekday { get; set; } = string.Empty;
    }

    public static bool UsesSeconds(string? format) => format?.Contains('s') == true;

    internal static (TaskbarClockLines Current, TaskbarClockLines Fallback) ComposeForDisplay(DateTime now, AppSettings settings)
    {
        TaskbarClockLines current = Compose(now, settings);
        // 整分钩子可能先于下一次心跳读取文本，仅在跨分钟时预备下一分钟。
        TaskbarClockLines fallback = now.Second == 59 && now.Millisecond >= 400
            ? Compose(now.AddMilliseconds(600), settings)
            : current;

        return (current, fallback);
    }

    public static TaskbarClockLines Compose(DateTime now, AppSettings settings)
    {
        if (TryFormat(now, settings.TaskbarClockFormat, out TaskbarClockLines lines, out _))
            return lines;

        TryFormat(now, DefaultFormat, out lines, out _);
        return lines;
    }

    public static bool TryFormat(DateTime now, string? format, out TaskbarClockLines lines, out string error)
    {
        lines = new TaskbarClockLines(string.Empty, string.Empty);
        format ??= string.Empty;
        if (_lastFormat?.Format != format)
        {
            string[] rows = format.ReplaceLineEndings("\n").Replace(@"\n", "\n").Split('\n');
            if (rows.Length > 2 || rows[0].Length == 0 || format.Contains('\0'))
            {
                error = "请输入一至两行格式，第一行不能为空。";
                return false;
            }

            _lastFormat = new FormatCache(format, rows);
        }

        FormatCache cache = _lastFormat;
        long period = now.Ticks / cache.Resolution;
        if (cache.LastPeriod == period)
        {
            lines = cache.Lines;
            error = string.Empty;
            return true;
        }

        if (cache.Date != now.Date)
        {
            cache.Date = now.Date;
            cache.Lunar = LunarCalendarHelper.GetLunarParts(now.Date);
            cache.Weekday = "日一二三四五六"[(int)now.DayOfWeek].ToString();
        }

        string Expand(string token) => token switch
        {
            "yyyy" or "yy" or "HH" or "dd" or "ss" => now.ToString(token, CultureInfo.InvariantCulture),
            "H" or "d" or "s" => now.ToString("%" + token, CultureInfo.InvariantCulture),
            "mm" => now.ToString("MM", CultureInfo.InvariantCulture),
            "m" => now.ToString("%M", CultureInfo.InvariantCulture),
            "ff" => now.ToString("mm", CultureInfo.InvariantCulture),
            "f" => now.ToString("%m", CultureInfo.InvariantCulture),
            "ddd" => "周" + cache.Weekday,
            "dddd" => "星期" + cache.Weekday,
            "M" => cache.Lunar.Month,
            "D" => cache.Lunar.Day,
            "nn" => cache.Lunar.Zodiac,
            _ => token
        };

        string Render(string[] tokens)
        {
            StringBuilder result = new(format.Length);
            for (int i = 0; i < tokens.Length; i++)
                result.Append(i % 2 == 0 ? tokens[i] : Expand(tokens[i])); // 捕获组保留在奇数位置

            return result.ToString();
        }

        string first = Render(cache.Tokens[0]);
        string second = cache.Tokens.Length == 2 ? Render(cache.Tokens[1]) : string.Empty;
        if (first.Length >= ClockTapLayout.LineCapacity || second.Length >= ClockTapLayout.LineCapacity)
        {
            error = $"每行展开后最多可显示 {ClockTapLayout.LineCapacity - 1} 个 UTF-16 字符。";
            return false;
        }

        lines = new TaskbarClockLines(first, second);
        cache.LastPeriod = period;
        cache.Lines = lines;
        error = string.Empty;
        return true;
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

        if (value.Length < ClockTapLayout.LineCapacity && value.AsSpan().IndexOfAny('\r', '\n', '\0') < 0)
            return value;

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
    public const int MonitorCountOffset = 664;
    public const int MonitorsOffset = 668;
    public const int MonitorEntrySize = 68;
    public const int MaxMonitors = 64;
    public const int FallbackTimeOffset = MonitorsOffset + MonitorEntrySize * MaxMonitors;
    public const int FallbackDateOffset = FallbackTimeOffset + LineCapacity * sizeof(char);
    public const int TotalSize = FallbackDateOffset + LineCapacity * sizeof(char);
}