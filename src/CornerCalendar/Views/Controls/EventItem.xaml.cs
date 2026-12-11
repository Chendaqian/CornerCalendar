using CornerCalendar.Core.Models;
using CornerCalendar.ViewModels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CornerCalendar.Views.Controls;

public partial class EventItem : UserControl
{
    public EventItem()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 事件数据
    /// </summary>
    public static readonly DependencyProperty EventDataProperty =
        DependencyProperty.Register(
            nameof(EventData), typeof(CalendarEvent), typeof(EventItem),
            new PropertyMetadata(null, OnEventDataChanged));

    public CalendarEvent? EventData
    {
        get => (CalendarEvent?)GetValue(EventDataProperty);
        set => SetValue(EventDataProperty, value);
    }

    private static void OnEventDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        EventItem item = (EventItem)d;
        if (e.NewValue is not CalendarEvent evt) return;

        // 标题独占一行；时间、日期和所属日历收进第二行的浅色小字，
        // 避免长标题被最右侧的“全天”挤压成省略号。
        string datePart;
        DateTime startDate = evt.StartTime.Date;
        DateTime endDate = evt.IsAllDay ? evt.EndTime.Date.AddDays(-1) : evt.EndTime.Date;
        // 防止日期倒挂（无 DTEND 的全天事件 EndTime==StartTime，减一天后倒挂）
        if (endDate < startDate) endDate = startDate;
        if (startDate != endDate)
        {
            // 跨天事件：显示起止日期范围
            if (startDate.Year != endDate.Year)
                datePart = $"{startDate.Year}/{startDate.Month}/{startDate.Day}-{endDate.Year}/{endDate.Month}/{endDate.Day}";
            else
                datePart = $"{startDate.Month}月{startDate.Day}日-{endDate.Month}月{endDate.Day}日";
        }
        else
        {
            datePart = $"{startDate.Month}月{startDate.Day}日 {WeekdayText(startDate)}";
        }
        item.TitleText.Text = evt.Title;

        string meta = $"{EventListViewModel.FormatEventSummary(evt)} · {datePart}";
        if (!string.IsNullOrWhiteSpace(evt.CalendarName))
            meta += $" · {evt.CalendarName}";
        item.MetaText.Text = meta;

        // 判断事件是否已结束
        DateTime now = DateTime.Now;
        bool isPast = evt.IsAllDay
            ? evt.EndTime.Date <= DateTime.Today
            : evt.EndTime <= now;

        if (isPast)
        {
            // 已结束：灰色文字 + 删除线 + 降低不透明度
            item.TitleText.SetResourceReference(
                TextBlock.ForegroundProperty, "TextSecondaryBrush");
            item.TitleText.TextDecorations = TextDecorations.Strikethrough;
            item.MetaText.SetResourceReference(
                TextBlock.ForegroundProperty, "TextSecondaryBrush");
            item.MetaText.TextDecorations = TextDecorations.Strikethrough;
            item.Opacity = 0.5;
        }
        else
        {
            // 未结束：正常样式
            item.TitleText.SetResourceReference(
                TextBlock.ForegroundProperty, "TextPrimaryBrush");
            item.TitleText.TextDecorations = null;
            item.MetaText.SetResourceReference(
                TextBlock.ForegroundProperty, "TextSecondaryBrush");
            item.MetaText.TextDecorations = null;
            item.Opacity = 1.0;
        }
    }

    private static string WeekdayText(DateTime date)
    {
        return "星期" + "日一二三四五六"[(int)date.DayOfWeek];
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        HoverBorder.SetResourceReference(
            Border.BackgroundProperty, "HoverBrush");
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        HoverBorder.ClearValue(Border.BackgroundProperty);
    }
}