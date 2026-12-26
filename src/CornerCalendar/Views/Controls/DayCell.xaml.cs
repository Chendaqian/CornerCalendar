using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CornerCalendar.Views.Controls;

public partial class DayCell : UserControl
{
    public DayCell()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 绑定的日历日数据
    /// </summary>
    public static readonly DependencyProperty DayDataProperty =
        DependencyProperty.Register(
            nameof(DayData), typeof(CalendarDay), typeof(DayCell),
            new PropertyMetadata(null, OnDayDataChanged));

    public CalendarDay? DayData
    {
        get => (CalendarDay?)GetValue(DayDataProperty);
        set => SetValue(DayDataProperty, value);
    }

    /// <summary>
    /// 当前月历选中的日期
    /// </summary>
    public static readonly DependencyProperty SelectedDateProperty =
        DependencyProperty.Register(
            nameof(SelectedDate), typeof(DateTime), typeof(DayCell),
            new PropertyMetadata(DateTime.MinValue, OnSelectedDateChanged));

    public DateTime SelectedDate
    {
        get => (DateTime)GetValue(SelectedDateProperty);
        set => SetValue(SelectedDateProperty, value);
    }

    private bool IsSelected => DayData?.Date.Date == SelectedDate.Date;

    /// <summary>
    /// 日期被点击时触发的事件
    /// </summary>
    public event RoutedEventHandler? DayClicked;

    private static void OnDayDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        DayCell cell = (DayCell)d;
        if (e.NewValue is not CalendarDay day) return;

        // 日期数字
        cell.DayText.Text = day.Date.Day.ToString();

        // 今日高亮、选中态与文字颜色统一走同一套状态刷新
        UpdateDayState(cell, day);

        cell.HolidayBadge.Visibility = Visibility.Collapsed;
        if (day.IsWorkday)
        {
            cell.HolidayBadgeText.Text = "班";
            cell.HolidayBadge.SetResourceReference(
                Border.BackgroundProperty, "WorkdayBadgeBrush");
            cell.HolidayBadgeText.SetResourceReference(
                TextBlock.ForegroundProperty, "WorkdayBadgeTextBrush");
            cell.HolidayBadge.Visibility = Visibility.Visible;
        }
        else if (!string.IsNullOrEmpty(day.LegalHoliday))
        {
            cell.HolidayBadgeText.Text = "休";
            cell.HolidayBadge.SetResourceReference(
                Border.BackgroundProperty, "RestDayBadgeBrush");
            cell.HolidayBadgeText.SetResourceReference(
                TextBlock.ForegroundProperty, "RestDayBadgeTextBrush");
            cell.HolidayBadge.Visibility = Visibility.Visible;
        }

        // 每天只显示一个附加标签：法定节假日/补班 > 传统节日 > 节气 > 农历日。
        // 没有节日时只显示“初几”等农历日名，避免农历月和节日叠加挤在同一格。
        string infoText = GetCalendarInfoText(day);

        cell.CalendarInfoText.Text = infoText;
        cell.CalendarInfoText.Visibility = !day.IsCurrentMonth || string.IsNullOrEmpty(infoText)
            ? Visibility.Collapsed
            : Visibility.Visible;
        cell.CalendarInfoText.SetResourceReference(
            TextBlock.ForegroundProperty, "TodayAccentBrush");

        List<string> tooltipLines = new() { day.Date.ToString("yyyy年M月d日") };
        if (!string.IsNullOrEmpty(day.LunarDate))
            tooltipLines.Add($"农历 {day.LunarDate}");
        if (!string.IsNullOrEmpty(day.SolarTerm))
            tooltipLines.Add($"节气 {day.SolarTerm}");
        if (!string.IsNullOrEmpty(day.LunarFestival))
            tooltipLines.Add($"节日 {day.LunarFestival}");
        if (!string.IsNullOrEmpty(day.LegalHoliday))
            tooltipLines.Add($"法定节假日 {day.LegalHoliday}");
        if (day.IsWorkday)
            tooltipLines.Add("调休补班");

        AppendSenTooltips(tooltipLines, day);
        cell.ToolTip = string.Join(Environment.NewLine, tooltipLines);

        // 事件指示 - 最多两条胶囊，颜色对应事件本身；同一数据源的多个事件也分别显示。
        List<string> eventColors = day.Events
            .Where(e => e.ShowDayIndicator)
            .Take(2)
            .Select(e => e.Color)
            .ToList();
        if (eventColors.Count > 0)
        {
            cell.EventDots.Visibility = Visibility.Visible;
            System.Windows.Shapes.Shape[] dots = new[] { cell.Dot1, cell.Dot2 };
            for (int i = 0; i < dots.Length; i++)
            {
                if (i < eventColors.Count)
                {
                    dots[i].Visibility = Visibility.Visible;
                    try
                    {
                        SolidColorBrush brush = new SolidColorBrush(
                            (Color)ColorConverter.ConvertFromString(eventColors[i]));
                        brush.Freeze();
                        dots[i].Fill = brush;
                    }
                    catch
                    {
                        dots[i].SetResourceReference(
                            System.Windows.Shapes.Shape.FillProperty, "EventDotBrush");
                    }
                }
                else
                {
                    dots[i].Visibility = Visibility.Collapsed;
                }
            }
        }
        else
        {
            cell.EventDots.Visibility = Visibility.Collapsed;
            cell.Dot1.Visibility = Visibility.Collapsed;
            cell.Dot2.Visibility = Visibility.Collapsed;
        }
    }

    private static void OnSelectedDateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        DayCell cell = (DayCell)d;
        if (cell.DayData is not { } day || (day.Date != ((DateTime)e.OldValue).Date && !cell.IsSelected))
            return;

        UpdateDayState(cell, day);
    }

    /// <summary>
    /// 统一刷新今日、选中、今天+选中三种互斥状态以及日期数字颜色。
    /// </summary>
    private static void UpdateDayState(DayCell cell, CalendarDay day)
    {
        bool isToday = day.IsToday;
        bool isSelected = cell.IsSelected;

        // 今日实心圆、普通选中描边圆、今天+选中的同心环三者互斥，避免叠成两层实心蓝。
        cell.TodayCircle.Visibility = isToday ? Visibility.Visible : Visibility.Collapsed;
        cell.SelectedCircle.Visibility = isSelected && !isToday
            ? Visibility.Visible
            : Visibility.Collapsed;
        cell.TodaySelectedRing.Visibility = isSelected && isToday
            ? Visibility.Visible
            : Visibility.Collapsed;

        // 选中态优先于周末色：选中周六、周日时数字统一变品牌蓝，避免红字配蓝框。
        SetDayTextBrush(cell, day, isSelected);
        cell.DayText.FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal;

        UpdateSenVisuals(cell, day);
    }

    private void OnDayClick(object sender, MouseButtonEventArgs e)
    {
        DayClicked?.Invoke(this, new RoutedEventArgs { Source = this });
    }

    private static void SetDayTextBrush(DayCell cell, CalendarDay day, bool isSelected)
    {
        string resourceKey = day.IsToday
            ? "TextOnAccentBrush"
            : isSelected
                ? "TodayAccentBrush"
                : day.IsCurrentMonth
                    ? day.Date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday
                        ? "WeekendTextBrush"
                        : "TextPrimaryBrush"
                    : "TextDisabledBrush";

        // 必须使用动态资源，否则切换主题后代码设置的旧画刷会继续覆盖 XAML 主题。
        cell.DayText.SetResourceReference(TextBlock.ForegroundProperty, resourceKey);
    }

    private static string GetCalendarInfoText(CalendarDay day)
    {
        // 调休补班只通过右上角“班”角标表达，主标签仍显示当天的节日或农历日。
        if (!day.IsWorkday && !string.IsNullOrWhiteSpace(day.LegalHoliday))
            return day.LegalHoliday;

        if (!string.IsNullOrWhiteSpace(day.LunarFestival))
            return day.LunarFestival;

        if (!string.IsNullOrWhiteSpace(day.SolarTerm))
            return day.SolarTerm;

        if (string.IsNullOrWhiteSpace(day.LunarDate))
            return string.Empty;

        string[] lunarParts = day.LunarDate.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string lunarDay = lunarParts.Length > 0 ? lunarParts[^1] : day.LunarDate;

        // 农历初一显示月份（如“冬月”），其余日期显示“初二”这类日名：
        // 旧 ICS 标题里每天都带着“庚子月”，逐格重复既占空间又打断阅读。
        return lunarDay == "初一" && lunarParts.Length > 1 ? lunarParts[0] : lunarDay;
    }

    private static void UpdateSenVisuals(DayCell cell, CalendarDay day)
    {
        SenScheduleOccurrence? primary = day.SenEvents is { Count: > 0 }
            ? SenScheduleService.SelectPrimary(day.SenEvents, day.Date)
            : null;

        cell.SenBadge.Visibility = Visibility.Collapsed;
        cell.SenCircle.Visibility = Visibility.Collapsed;
        if (primary is null)
            return;

        // 角标和阶段圆圈共用森日程工作日判定：周末、法定节假日和“休”日隐藏，调休补班日显示。
        bool showSenVisuals = SenScheduleRules.IsSenScheduleWorkday(day);
        if (showSenVisuals)
        {
            (string? badge, _, string? badgeColorKey) = SenScheduleRules.GetBadge(primary, day.Date);
            if (!string.IsNullOrWhiteSpace(badge) && !string.IsNullOrWhiteSpace(badgeColorKey))
            {
                cell.SenBadgeText.Text = badge;
                cell.SenBadgeText.SetResourceReference(
                    TextBlock.ForegroundProperty,
                    badgeColorKey);
                cell.SenBadgeBackground.SetResourceReference(
                    Border.BackgroundProperty,
                    badgeColorKey);
                cell.SenBadge.Visibility = Visibility.Visible;
            }
        }

        // 阶段圆圈与角标同日显隐；另有独立开关控制圆圈，今日/选中态仍优先。
        if (showSenVisuals
            && !day.IsToday
            && !cell.IsSelected
            && AppSettings.Current.ShowSenPhaseCircles
            && !string.IsNullOrWhiteSpace(primary.CircleColorKey))
        {
            cell.SenCircle.SetResourceReference(
                System.Windows.Shapes.Shape.StrokeProperty,
                primary.CircleColorKey);
            cell.SenCircle.Visibility = Visibility.Visible;
        }
    }

    private static void AppendSenTooltips(List<string> tooltipLines, CalendarDay day)
    {
        if (day.SenEvents is not { Count: > 0 })
            return;

        foreach (IGrouping<string, SenScheduleOccurrence> group in day.SenEvents
                     .OrderBy(occurrence => occurrence.IterationName, StringComparer.Ordinal)
                     .GroupBy(occurrence => occurrence.IterationName, StringComparer.Ordinal))
        {
            tooltipLines.Add($"森日程 · {group.Key}");
            foreach (SenScheduleOccurrence occurrence in group.OrderBy(item => item.Sequence))
            {
                (string? badge, string? badgeName, _) = SenScheduleRules.GetBadge(occurrence, day.Date);
                string phaseText = occurrence.PhaseId is null
                    ? $"{occurrence.Title} 自然 {occurrence.NaturalDays} 天，工作 {occurrence.WorkDays} 天"
                    : $"{occurrence.PhaseId}（{occurrence.PhaseName}）自然 {occurrence.PhaseTotalDays} 天，工作 {occurrence.PhaseWorkDays} 天";
                tooltipLines.Add(phaseText);

                if (occurrence.PhaseId is not null
                    && !IsPhaseTitle(occurrence))
                {
                    string badgeText = badge is null
                        ? string.Empty
                        : $"，角标 {badge}{(badgeName is null ? string.Empty : $"（{badgeName}）")}";
                    tooltipLines.Add($"当前活动：{occurrence.Title}{badgeText}");
                }
            }
        }
    }

    private static bool IsPhaseTitle(SenScheduleOccurrence occurrence)
    {
        if (occurrence.PhaseId is null || occurrence.PhaseName is null)
            return false;

        return string.Equals(occurrence.Title, occurrence.PhaseName, StringComparison.Ordinal)
            || string.Equals(
                occurrence.Title,
                $"{occurrence.PhaseName}({occurrence.PhaseId})",
                StringComparison.Ordinal);
    }
}