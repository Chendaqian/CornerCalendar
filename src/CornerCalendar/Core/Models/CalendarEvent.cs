namespace CornerCalendar.Core.Models;

/// <summary>
/// 日历事件数据模型
/// </summary>
public record CalendarEvent(
    string Title,
    DateTime StartTime,
    DateTime EndTime,
    bool IsAllDay,
    string CalendarName,
    string Color,
    string? Location = null,
    string? Description = null
)
{
    /// <summary>
    /// 是否在月历日期底部显示事件标记。
    /// </summary>
    public bool ShowDayIndicator { get; init; } = true;
}