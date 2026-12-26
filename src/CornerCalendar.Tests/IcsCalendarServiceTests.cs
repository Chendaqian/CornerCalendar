using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace CornerCalendar.Tests;

public class IcsCalendarServiceTests
{
    [Fact]
    public async Task ExpiredCacheReturnsImmediatelyThenNotifiesAfterOneSharedDownload()
    {
        const string ics = """
        BEGIN:VCALENDAR
        VERSION:2.0
        PRODID:-//CornerCalendar Tests//EN
        BEGIN:VEVENT
        UID:refresh-test@cornercalendar
        DTSTART;VALUE=DATE:20270310
        DTEND;VALUE=DATE:20270311
        SUMMARY:旧内容
        END:VEVENT
        END:VCALENDAR
        """;
        string url = $"https://example.invalid/{Guid.NewGuid():N}.ics";
        string path = GetCachePath(url);
        DateTime start = new(2027, 3, 10);
        DateTime end = start.AddDays(1);
        using PendingFeed handler = new();
        using IcsCalendarService source = new(url, 30, "测试", "#0078D4", false, handler);
        TaskCompletionSource updated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        source.CacheUpdated += (_, _) => updated.TrySetResult();
        try
        {
            await File.WriteAllTextAsync(path, ics, Encoding.UTF8);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
            Assert.Equal("旧内容", Assert.Single(await source.GetEventsAsync(start, end).WaitAsync(TimeSpan.FromSeconds(3))).Title);
            Assert.Equal("旧内容", Assert.Single(await source.GetEventsAsync(start, end)).Title);
            Assert.False(updated.Task.IsCompleted);
            handler.Content.SetResult(ics.Replace("旧内容", "新内容"));
            await updated.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("新内容", Assert.Single(await source.GetEventsAsync(start, end)).Title);
            Assert.Equal(1, handler.Calls);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class PendingFeed : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public TaskCompletionSource<string> Content { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            string body = await Content.Task.WaitAsync(cancellationToken);

            return new HttpResponseMessage { Content = new StringContent(body) };
        }
    }

    [Fact]
    public async Task 可以直接读取本地ICS文件()
    {
        string filePath = Path.Combine(
            Path.GetTempPath(),
            $"corner-calendar-{Guid.NewGuid():N}.ics");
        string cachePath = GetCachePath(filePath);
        const string ics = """
        BEGIN:VCALENDAR
        VERSION:2.0
        PRODID:-//CornerCalendar Tests//EN
        BEGIN:VEVENT
        UID:local-test-event@cornercalendar
        DTSTART;VALUE=DATE:20260822
        DTEND;VALUE=DATE:20260823
        SUMMARY:本地测试日程
        END:VEVENT
        END:VCALENDAR
        """;

        await File.WriteAllTextAsync(filePath, ics, Encoding.UTF8);
        IcsCalendarService service = new(filePath, 120, "本地测试", "#0078D4");
        try
        {
            List<CornerCalendar.Core.Models.CalendarEvent> events =
                await service.GetEventsAsync(
                    new DateTime(2026, 8, 22),
                    new DateTime(2026, 8, 23));

            Assert.Single(events);
            Assert.Equal("本地测试日程", events[0].Title);
        }
        finally
        {
            service.Dispose();
            File.Delete(filePath);
            File.Delete(cachePath);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("RRULE:FREQ=DAILY;COUNT=4")]
    [InlineData("RDATE;VALUE=DATE:20260825")]
    [InlineData("EXDATE;VALUE=DATE:20260823")]
    public async Task 内置日历缓存与原始解析返回相同事件(string recurrence)
    {
        string filePath = Path.Combine(Path.GetTempPath(), $"corner-calendar-{Guid.NewGuid():N}.ics");
        string cachePath = GetCachePath(filePath);
        string ics = $"""
        BEGIN:VCALENDAR
        VERSION:2.0
        PRODID:-//CornerCalendar Tests//EN
        BEGIN:VEVENT
        UID:all-day@cornercalendar
        DTSTART;VALUE=DATE:20260823
        DTEND;VALUE=DATE:20260825
        {recurrence}
        SUMMARY:跨日事件
        DESCRIPTION:事件详情
        END:VEVENT
        BEGIN:VEVENT
        UID:timed@cornercalendar
        DTSTART:20260825T080000
        DTEND:20260825T100000
        SUMMARY:定时事件
        LOCATION:会议室
        END:VEVENT
        END:VCALENDAR
        """;

        try
        {
            await File.WriteAllTextAsync(filePath, ics, Encoding.UTF8);
            using IcsCalendarService original = new(filePath, 30, "测试日历", "#0078D4");
            using IcsCalendarService compact = new(filePath, 30, "测试日历", "#0078D4", compactFixedEvents: true);
            (DateTime Start, DateTime End)[] ranges =
            [
                (new DateTime(2026, 8, 22), new DateTime(2026, 8, 23)),
                (new DateTime(2026, 8, 24), new DateTime(2026, 8, 25)),
                (new DateTime(2026, 8, 25), new DateTime(2026, 8, 25, 8, 0, 0)),
                (new DateTime(2026, 8, 25, 8, 0, 0), new DateTime(2026, 8, 25, 8, 0, 0)),
                (new DateTime(2026, 8, 22), new DateTime(2026, 8, 29))
            ];

            foreach ((DateTime start, DateTime end) in ranges)
            {
                List<CalendarEvent> expected = await original.GetEventsAsync(start, end);
                List<CalendarEvent> actual = await compact.GetEventsAsync(start, end);
                Assert.Equal(expected, actual);
            }
        }
        finally
        {
            File.Delete(filePath);
            File.Delete(cachePath);
        }
    }

    private static string GetCachePath(string filePath)
    {
        string hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(filePath)))[..16];
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CornerCalendar",
            "cache",
            $"{hash}.ics");
    }
}