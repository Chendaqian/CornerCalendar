using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CornerCalendar.Core.Models;
using CornerCalendar.Views.Controls;
using Xunit;

namespace CornerCalendar.Tests;

public class DayCellIndicatorTests
{
    [Fact]
    public void 森事件不占标记名额且刷新后清除旧标记()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                DateTime date = new(2026, 8, 25);
                CalendarEvent sen = new("编码", date, date.AddDays(1), true, "森日程", "#0078D4")
                {
                    ShowDayIndicator = false
                };
                CalendarEvent first = new("会议", date, date.AddDays(1), true, "个人", "#FF0000");
                CalendarEvent second = new("提醒", date, date.AddDays(1), true, "森日程 · 自定义订阅", "#008000");
                DayCell cell = new();
                CalendarDay day = new(date, true, false, true, string.Empty, string.Empty,
                    string.Empty, string.Empty, false, 0, new List<CalendarEvent> { sen, sen, first, second });
                cell.DayData = day;

                StackPanel indicators = (StackPanel)cell.FindName("EventDots");
                Rectangle dot1 = (Rectangle)cell.FindName("Dot1");
                Rectangle dot2 = (Rectangle)cell.FindName("Dot2");
                Assert.Equal(Visibility.Visible, indicators.Visibility);
                Assert.Equal(Colors.Red, ((SolidColorBrush)dot1.Fill).Color);
                Assert.Equal(Colors.Green, ((SolidColorBrush)dot2.Fill).Color);
                Assert.Equal(4, cell.DayData.Events.Count);

                cell.DayData = day with { Events = new List<CalendarEvent> { sen } };
                Assert.Equal(Visibility.Collapsed, indicators.Visibility);
                Assert.Equal(Visibility.Collapsed, dot1.Visibility);
                Assert.Equal(Visibility.Collapsed, dot2.Visibility);
                Assert.True(cell.DayData.HasEvents);

                cell.DayData = day with { Events = new List<CalendarEvent> { first } };
                Assert.Equal(Visibility.Visible, indicators.Visibility);
                Assert.Equal(Visibility.Visible, dot1.Visibility);
                Assert.Equal(Visibility.Collapsed, dot2.Visibility);

                cell.DayData = day with { HasEvents = false, Events = new List<CalendarEvent>() };
                Assert.Equal(Visibility.Collapsed, indicators.Visibility);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
