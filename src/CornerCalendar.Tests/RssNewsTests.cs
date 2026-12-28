using CornerCalendar.Core.Helpers;
using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security;
using System.Text;
using System.Text.Json;
using Xunit;

namespace CornerCalendar.Tests;

public class RssNewsTests
{
    [Fact]
    public void Rss地址接受Http和Https并移除片段()
    {
        Assert.True(RssSubscription.TryNormalizeUrl("  https://example.com/feed.xml#top  ", out string normalized));
        Assert.Equal("https://example.com/feed.xml", normalized);
        Assert.True(RssSubscription.TryNormalizeUrl("http://example.com/rss", out _));
        Assert.False(RssSubscription.TryNormalizeUrl("ftp://example.com/rss", out _));
        Assert.False(RssSubscription.TryNormalizeUrl("file:///C:/feed.xml", out _));
        Assert.False(RssSubscription.TryNormalizeUrl("javascript:alert(1)", out _));
        Assert.False(RssSubscription.TryNormalizeUrl("/relative/feed.xml", out _));
        Assert.False(RssSubscription.TryNormalizeUrl("   ", out _));
    }

    [Fact]
    public void 解析Rss2并清理摘要和相对链接()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <rss version="2.0">
              <channel>
                <title>示例 &amp; 新闻</title>
                <item>
                  <title><![CDATA[第一条 &amp; 标题]]></title>
                  <link>/news/1</link>
                  <description><![CDATA[<p>摘要<strong>重点</strong></p><script>alert(1)</script><img src=x onerror=alert(1)> &amp; 更多]]></description>
                  <pubDate>Mon, 28 Dec 2026 06:30:00 GMT</pubDate>
                </item>
                <item>
                  <title>   </title>
                  <link>https://example.com/ignored</link>
                </item>
                <item>
                  <title>第二条</title>
                  <guid isPermaLink="false">opaque-id</guid>
                </item>
              </channel>
            </rss>
            """;

        RssParsedFeed feed = RssFeedParser.Parse(xml, "https://example.com/feeds/main.xml");

        Assert.Equal("示例 & 新闻", feed.FeedTitle);
        Assert.Equal(2, feed.Items.Count);
        RssFeedItem first = feed.Items[0];
        Assert.Equal("第一条 & 标题", first.Title);
        Assert.Equal("https://example.com/news/1", first.Link);
        Assert.Equal("摘要 重点 & 更多", first.Summary);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 6, 30, 0, TimeSpan.Zero), first.PublishedAt);
        RssFeedItem second = feed.Items[1];
        Assert.Equal("第二条", second.Title);
        Assert.Equal("", second.Link);
        Assert.Null(second.PublishedAt);
    }

    [Fact]
    public void 解析Atom时跳过非alternate链接并使用更新时间()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <feed xmlns="http://www.w3.org/2005/Atom">
              <title>Atom 测试源</title>
              <entry>
                <title>原子条目</title>
                <link rel="self" href="https://example.org/api/entry/1"/>
                <link rel="alternate" href="/posts/1"/>
                <summary type="html">&lt;p&gt;摘要 &amp;amp; 内容&lt;/p&gt;</summary>
                <updated>2026-12-28T08:00:00+08:00</updated>
              </entry>
            </feed>
            """;

        RssParsedFeed feed = RssFeedParser.Parse(xml, "https://example.org/atom.xml");

        Assert.Equal("Atom 测试源", feed.FeedTitle);
        RssFeedItem item = Assert.Single(feed.Items);
        Assert.Equal("原子条目", item.Title);
        Assert.Equal("https://example.org/posts/1", item.Link);
        Assert.Equal("摘要 & 内容", item.Summary);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero), item.PublishedAt);
    }

    [Fact]
    public void 解析Rdf订阅的通道标题与条目()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns="http://purl.org/rss/1.0/">
              <channel><title>RDF 测试源</title></channel>
              <item>
                <title>RDF 条目</title>
                <link>https://example.net/rdf/1</link>
                <description>简单摘要</description>
              </item>
            </rdf:RDF>
            """;

        RssParsedFeed feed = RssFeedParser.Parse(xml, "https://example.net/rdf.xml");

        Assert.Equal("RDF 测试源", feed.FeedTitle);
        RssFeedItem item = Assert.Single(feed.Items);
        Assert.Equal("RDF 条目", item.Title);
        Assert.Equal("https://example.net/rdf/1", item.Link);
        Assert.Equal("简单摘要", item.Summary);
    }

    [Fact]
    public void 解析器拒绝带Dtd的文档和不支持的格式()
    {
        const string dtd = """
            <?xml version="1.0"?>
            <!DOCTYPE rss [<!ENTITY xxe SYSTEM "file:///C:/Windows/win.ini">]>
            <rss version="2.0"><channel><title>&xxe;</title></channel></rss>
            """;

        Assert.Throws<FormatException>(() => RssFeedParser.Parse(dtd, "https://example.com/rss"));
        Assert.Throws<FormatException>(() => RssFeedParser.Parse("<html></html>", "https://example.com/rss"));
        Assert.Throws<FormatException>(() => RssFeedParser.Parse("   ", "https://example.com/rss"));
    }

    [Fact]
    public void 响应未声明字符集时按XML编码声明解码中文订阅()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        const string xml = "<?xml version=\"1.0\" encoding=\"gb2312\"?><rss version=\"2.0\"><channel><title>中文订阅</title>"
            + "<item><title>编码测试</title><link>https://example.com/news/1</link></item></channel></rss>";
        byte[] bytes = Encoding.GetEncoding("GB18030").GetBytes(xml);

        string decoded = RssNewsService.DecodeResponse(bytes, null);
        RssParsedFeed feed = RssFeedParser.Parse(decoded, "https://example.com/rss.xml");

        Assert.Equal("中文订阅", feed.FeedTitle);
        Assert.Equal("编码测试", Assert.Single(feed.Items).Title);
    }

    [Fact]
    public void 响应头字符集优先于XML编码声明()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        const string xml = "<?xml version=\"1.0\" encoding=\"gb2312\"?><rss version=\"2.0\"><channel><title>中文标题</title></channel></rss>";

        string decoded = RssNewsService.DecodeResponse(Encoding.UTF8.GetBytes(xml), "\"utf-8\"");

        Assert.Equal("中文标题", RssFeedParser.Parse(decoded, "https://example.com/rss.xml").FeedTitle);
    }

    [Fact]
    public void 每源最多六十条且摘要限制为四百八十字符()
    {
        StringBuilder builder = new();
        builder.Append("<rss version=\"2.0\"><channel><title>数量限制</title>");
        string longSummary = new('长', 600);
        for (int index = 0; index < 65; index++)
        {
            builder.Append("<item><title>条目")
                .Append(index)
                .Append("</title><link>https://example.com/")
                .Append(index)
                .Append("</link><description>")
                .Append(longSummary)
                .Append("</description></item>");
        }

        builder.Append("</channel></rss>");
        RssParsedFeed feed = RssFeedParser.Parse(builder.ToString(), "https://example.com/rss.xml");

        Assert.Equal(60, feed.Items.Count);
        Assert.Equal("条目0", feed.Items[0].Title);
        Assert.Equal("条目59", feed.Items[^1].Title);
        Assert.Equal(480, feed.Items[0].Summary.Length);
        Assert.EndsWith("…", feed.Items[0].Summary);
    }

    [Fact]
    public async Task 刷新合并多个来源并按时间排序且优先使用别名()
    {
        using TemporaryCacheDirectory cache = new();
        const string firstUrl = "https://news.example/a.xml";
        const string secondUrl = "https://news.example/b.xml";
        DateTimeOffset now = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
        StubHttpMessageHandler handler = new((request, _) =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            string xml = url == firstUrl
                ? BuildRss("来源A", ("A 旧闻", "https://news.example/a/old", now.AddHours(-2)))
                : BuildRss("来源B",
                    ("B 最新", "https://news.example/b/new", now),
                    ("B 次新", "https://news.example/b/mid", now.AddHours(-1)));
            return Task.FromResult(XmlResponse(xml));
        });
        using RssNewsService service = new(cache.DirectoryPath, handler);
        List<RssNewsState> states = new();
        service.StateChanged += (_, _) => states.Add(service.State);
        service.Configure(
        [
            new RssSubscription { Url = firstUrl, Alias = " 我的甲来源 " },
            new RssSubscription { Url = secondUrl }
        ]);

        DateTimeOffset started = DateTimeOffset.UtcNow;
        await service.RefreshAsync();

        RssNewsState state = service.State;
        Assert.False(state.IsRefreshing);
        Assert.Null(state.RefreshError);
        Assert.NotNull(state.LastUpdatedAt);
        Assert.Equal(3, state.Items.Count);
        Assert.Equal(["B 最新", "B 次新", "A 旧闻"], state.Items.Select(item => item.Title));
        Assert.Equal("我的甲来源", state.Items[2].SourceName);
        Assert.Equal("来源B", state.Items[0].SourceName);
        Assert.Equal("我的甲来源", state.Feeds[0].Name);
        Assert.Equal("来源B", state.Feeds[1].Name);
        Assert.All(state.Feeds, feed => Assert.Null(feed.Error));
        Assert.All(state.Feeds, feed => Assert.InRange(feed.LastUpdatedAt!.Value, started, DateTimeOffset.UtcNow));
        Assert.Equal(3, states.Count);
        Assert.Contains(states, item => item.IsRefreshing);
        Assert.False(states[^1].IsRefreshing);
        Assert.True(File.Exists(Path.Combine(cache.DirectoryPath, "rss-cache.json")));
    }

    [Fact]
    public async Task 并发抓取最多同时进行四个请求()
    {
        using TemporaryCacheDirectory cache = new();
        const int sourceCount = 10;
        int active = 0;
        int maxActive = 0;
        DateTimeOffset now = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
        StubHttpMessageHandler handler = new(async (request, cancellationToken) =>
        {
            int current = Interlocked.Increment(ref active);
            int observed = Volatile.Read(ref maxActive);
            while (current > observed
                && Interlocked.CompareExchange(ref maxActive, current, observed) != observed)
            {
                observed = Volatile.Read(ref maxActive);
            }

            try
            {
                await Task.Delay(40, cancellationToken);
                string url = request.RequestUri!.AbsoluteUri;
                return XmlResponse(BuildRss("并发源", ("条目 " + url, url + "/item", now)));
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });
        using RssNewsService service = new(cache.DirectoryPath, handler);
        service.Configure(Enumerable.Range(0, sourceCount)
            .Select(index => new RssSubscription { Url = $"https://concurrent.example/{index}.xml" })
            .ToList());

        await service.RefreshAsync();

        Assert.Equal(sourceCount, service.State.Items.Count);
        Assert.Equal(4, Volatile.Read(ref maxActive));
        Assert.Equal(0, Volatile.Read(ref active));
    }

    [Fact]
    public async Task 刷新失败保留单源缓存并可在重启后离线显示()
    {
        using TemporaryCacheDirectory cache = new();
        const string url = "https://cache.example/rss.xml";
        bool offline = false;
        DateTimeOffset now = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
        StubHttpMessageHandler handler = new((_, _) =>
        {
            if (offline)
            {
                throw new HttpRequestException("offline");
            }

            return Task.FromResult(XmlResponse(BuildRss("缓存来源", ("缓存新闻", "https://cache.example/1", now))));
        });

        using (RssNewsService online = new(cache.DirectoryPath, handler))
        {
            online.Configure([new RssSubscription { Url = url, Alias = "我的缓存" }]);
            await online.RefreshAsync();
            Assert.Single(online.State.Items);
        }

        offline = true;
        using RssNewsService restored = new(cache.DirectoryPath, handler);
        restored.Configure([new RssSubscription { Url = url }]);
        RssNewsState cachedState = restored.State;
        Assert.Single(cachedState.Items);
        Assert.Equal("缓存新闻", cachedState.Items[0].Title);
        Assert.Equal("缓存来源", cachedState.Items[0].SourceName);
        Assert.Null(Assert.Single(cachedState.Feeds).Error);

        await restored.RefreshAsync();

        RssNewsState failedState = restored.State;
        RssFeedStatus status = Assert.Single(failedState.Feeds);
        Assert.Equal("无法连接订阅源", status.Error);
        Assert.Equal(1, status.ItemCount);
        Assert.NotNull(status.LastUpdatedAt);
        RssNewsItem retained = Assert.Single(failedState.Items);
        Assert.Equal("缓存新闻", retained.Title);
        Assert.Equal("缓存来源", retained.SourceName);
    }

    [Fact]
    public async Task 取消全部订阅后刷新会清除缓存且重新订阅不复活旧内容()
    {
        using TemporaryCacheDirectory cache = new();
        const string url = "https://clear.example/rss.xml";
        DateTimeOffset now = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
        StubHttpMessageHandler handler = new((_, _) =>
            Task.FromResult(XmlResponse(BuildRss("待清除来源", ("旧内容", "https://clear.example/1", now)))));
        using RssNewsService service = new(cache.DirectoryPath, handler);
        service.Configure([new RssSubscription { Url = url }]);
        await service.RefreshAsync();
        Assert.Single(service.State.Items);
        string cachePath = Path.Combine(cache.DirectoryPath, "rss-cache.json");

        service.Configure([]);
        await service.RefreshAsync();

        Assert.Empty(service.State.Items);
        Assert.Empty(service.State.Feeds);
        RssNewsCache? diskCache = JsonSerializer.Deserialize<RssNewsCache>(await File.ReadAllTextAsync(cachePath));
        Assert.NotNull(diskCache);
        Assert.Empty(diskCache!.Feeds);
        service.Configure([new RssSubscription { Url = url }]);
        Assert.Empty(service.State.Items);
        RssFeedStatus status = Assert.Single(service.State.Feeds);
        Assert.Equal("clear.example", status.Name);
        Assert.Null(status.LastUpdatedAt);
        Assert.Equal(0, status.ItemCount);
    }

    [Fact]
    public async Task 刷新期间更改订阅会取消旧刷新并只提交新配置()
    {
        using TemporaryCacheDirectory cache = new();
        const string oldUrl = "https://race.example/old.xml";
        const string newUrl = "https://race.example/new.xml";
        TaskCompletionSource<bool> oldStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int oldRequests = 0;
        int newRequests = 0;
        DateTimeOffset now = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
        StubHttpMessageHandler handler = new(async (request, cancellationToken) =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url == oldUrl)
            {
                Interlocked.Increment(ref oldRequests);
                oldStarted.TrySetResult(true);
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return XmlResponse(BuildRss("旧来源", ("旧内容", "https://race.example/old/1", now)));
            }

            if (url == newUrl)
            {
                Interlocked.Increment(ref newRequests);
                return XmlResponse(BuildRss("新来源", ("新内容", "https://race.example/new/1", now)));
            }

            throw new InvalidOperationException("不应请求未配置的地址：" + url);
        });
        using RssNewsService service = new(cache.DirectoryPath, handler);
        service.Configure([new RssSubscription { Url = oldUrl }]);
        Task oldRefresh = service.RefreshAsync();
        await oldStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        service.Configure([new RssSubscription { Url = newUrl }]);
        Task newRefresh = service.RefreshAsync();
        await Task.WhenAll(oldRefresh, newRefresh).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, Volatile.Read(ref oldRequests));
        Assert.Equal(1, Volatile.Read(ref newRequests));
        RssNewsState state = service.State;
        Assert.False(state.IsRefreshing);
        Assert.Null(state.RefreshError);
        RssNewsItem item = Assert.Single(state.Items);
        Assert.Equal("新内容", item.Title);
        Assert.Equal("新来源", item.SourceName);
        RssFeedStatus feed = Assert.Single(state.Feeds);
        Assert.Equal(newUrl, feed.Url);
        Assert.Null(feed.Error);
        Assert.Equal(1, feed.ItemCount);
    }

    [Fact]
    public async Task 不响应取消的旧刷新结束后不会复活已清空的缓存()
    {
        using TemporaryCacheDirectory cache = new();
        const string oldUrl = "https://race.example/stale.xml";
        TaskCompletionSource<bool> oldStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> releaseOld = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DateTimeOffset now = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
        StubHttpMessageHandler handler = new(async (request, _) =>
        {
            if (request.RequestUri!.AbsoluteUri == oldUrl)
            {
                oldStarted.TrySetResult(true);
                await releaseOld.Task;
                return XmlResponse(BuildRss("旧来源", ("旧内容", "https://race.example/stale/1", now)));
            }

            throw new InvalidOperationException("清空订阅后不应再发出请求");
        });
        using RssNewsService service = new(cache.DirectoryPath, handler);
        service.Configure([new RssSubscription { Url = oldUrl }]);
        Task oldRefresh = service.RefreshAsync();
        await oldStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        service.Configure([]);
        Task refreshAfterClear = service.RefreshAsync();
        Assert.False(refreshAfterClear.IsCompleted);

        releaseOld.SetResult(true);
        await Task.WhenAll(oldRefresh, refreshAfterClear).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(service.State.Items);
        Assert.Empty(service.State.Feeds);
        service.Configure([new RssSubscription { Url = oldUrl }]);
        Assert.Empty(service.State.Items);
        RssFeedStatus status = Assert.Single(service.State.Feeds);
        Assert.Null(status.LastUpdatedAt);
        Assert.Equal(0, status.ItemCount);
    }

    [Fact]
    public async Task 订阅路径区分大小写而协议和主机名不区分()
    {
        using TemporaryCacheDirectory cache = new();
        DateTimeOffset now = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
        StubHttpMessageHandler handler = new((request, _) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            string title = path == "/Feed.xml" ? "大写路径" : "小写路径";
            return Task.FromResult(XmlResponse(BuildRss(
                "来源 " + title,
                (title, "https://case.example/item/" + title, now))));
        });
        using RssNewsService service = new(cache.DirectoryPath, handler);
        service.Configure(
        [
            new RssSubscription { Url = "https://Case.Example/Feed.xml" },
            new RssSubscription { Url = "https://case.example/feed.xml" },
            new RssSubscription { Url = "HTTPS://CASE.EXAMPLE/Feed.xml" }
        ]);

        await service.RefreshAsync();

        RssNewsState state = service.State;
        Assert.Equal(2, state.Feeds.Count);
        Assert.Equal(2, state.Items.Count);
        Assert.Contains(state.Items, item => item.Title == "大写路径" && item.SourceName == "来源 大写路径");
        Assert.Contains(state.Items, item => item.Title == "小写路径" && item.SourceName == "来源 小写路径");
        Assert.All(state.Feeds, feed =>
        {
            Assert.Equal(1, feed.ItemCount);
            Assert.Null(feed.Error);
        });
        Assert.Contains(state.Feeds, feed => feed.Url == "https://case.example/Feed.xml");
        Assert.Contains(state.Feeds, feed => feed.Url == "https://case.example/feed.xml");
    }

    [Fact]
    public void 新闻浮窗在矮屏幕上限制到工作区并保持左侧间距()
    {
        ScreenRect workArea = new(0, 0, 1280, 560);
        ScreenRect anchor = new(780, 0, 1266, 560);

        ScreenRect bounds = WindowPositionHelper.GetLeftBounds(anchor, workArea, 480, 640, 10);

        Assert.Equal(new ScreenRect(290, 0, 770, 560), bounds);
    }

    [Fact]
    public void 先按发布时间排序再取最新六十条()
    {
        DateTimeOffset start = DateTimeOffset.UtcNow;
        string xml = BuildRss("乱序", Enumerable.Range(0, 65)
            .Select(index => ($"新闻{index}", $"https://example.org/{index}", start.AddMinutes(index)))
            .ToArray());

        RssParsedFeed feed = RssFeedParser.Parse(xml, "https://example.org/rss");

        Assert.Equal(60, feed.Items.Count);
        Assert.Equal("新闻64", feed.Items[0].Title);
        Assert.Equal("新闻5", feed.Items[^1].Title);
    }

    [Fact]
    public void 来源筛选按地址区分同名订阅且不受总榜上限影响()
    {
        RssNewsState state = new()
        {
            Items = Enumerable.Range(0, 180).Select(index => new RssNewsItem
            {
                Title = index.ToString(),
                SourceName = "同名",
                SourceUrl = $"https://example.org/{index / 60}"
            }).ToArray()
        };

        Assert.Equal(150, state.GetDisplayItems(null).Count());
        Assert.Equal(60, state.GetDisplayItems("https://example.org/2").Count());
        Assert.Empty(state.GetDisplayItems("https://example.org/3"));
    }

    [Fact]
    public async Task 同一链接已读状态在刷新和重启后保留且取消订阅后清除()
    {
        using TemporaryCacheDirectory cache = new();
        const string link = "https://example.org/A";
        RssSubscription subscription = new() { Url = "https://example.org/rss" };
        StubHttpMessageHandler handler = new((_, _) => Task.FromResult(XmlResponse(BuildRss(
            "来源", ("标题", link, DateTimeOffset.UtcNow), ("另一篇", "https://example.org/a", DateTimeOffset.UtcNow)))));
        using (RssNewsService service = new(cache.DirectoryPath, handler))
        {
            service.Configure([subscription]);
            await service.RefreshAsync();
            service.MarkRead(link);
            await service.RefreshAsync();
            Assert.Equal(link, Assert.Single(service.State.Items, item => item.IsRead).Link);
        }

        using RssNewsService restored = new(cache.DirectoryPath);
        restored.Configure([subscription]);
        Assert.Equal(link, Assert.Single(restored.State.Items, item => item.IsRead).Link);
        restored.Configure([]);
        await restored.RefreshAsync();
        string json = await File.ReadAllTextAsync(Path.Combine(cache.DirectoryPath, "rss-cache.json"));
        Assert.Empty(JsonSerializer.Deserialize<RssNewsCache>(json)!.ReadLinks);
    }

    [Fact]
    public async Task 响应头到达后正文超时不阻塞正常来源()
    {
        using TemporaryCacheDirectory cache = new();
        StubHttpMessageHandler handler = new((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/slow"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledBody()) }
                : XmlResponse(BuildRss("正常", ("快讯", "https://example.org/1", DateTimeOffset.Now)))));
        using RssNewsService service = new(cache.DirectoryPath, handler) { RequestTimeout = TimeSpan.FromMilliseconds(150) };
        service.Configure([new RssSubscription { Url = "https://example.org/slow" },
            new RssSubscription { Url = "https://example.org/fast" }]);

        await service.RefreshAsync().WaitAsync(TimeSpan.FromSeconds(3));

        Assert.False(service.State.IsRefreshing);
        Assert.Equal("请求超时", service.State.Feeds[0].Error);
        Assert.Equal("快讯", Assert.Single(service.State.Items).Title);
    }

    private sealed class StalledBody : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

            return 0;
        }
    }

    [Fact]
    public void 支持短刷新间隔且无效值回退到三十分钟()
    {
        Assert.Equal([5, 10, 15, 30, 60, 120, 240], RssNewsService.SupportedRefreshMinutes);
        Assert.All(RssNewsService.SupportedRefreshMinutes, value => Assert.Equal(value, RssNewsService.NormalizeRefreshMinutes(value)));
        Assert.Equal(30, RssNewsService.NormalizeRefreshMinutes(0));
    }

    [Theory]
    [InlineData(0, "刚刚")]
    [InlineData(5, "5 分钟前")]
    [InlineData(60, "1 小时前")]
    [InlineData(1439, "23 小时前")]
    public void 近期新闻使用相对发布时间(int minutes, string expected)
    {
        DateTimeOffset now = DateTimeOffset.Now;

        Assert.Equal(expected, RssNewsItem.FormatPublishedTime(now.AddMinutes(-minutes), now));
        Assert.Equal(string.Empty, RssNewsItem.FormatPublishedTime(null, now));
    }

    private static string BuildRss(
        string title,
        params (string Title, string Link, DateTimeOffset PublishedAt)[] items)
    {
        StringBuilder builder = new();
        builder.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?><rss version=\"2.0\"><channel><title>")
            .Append(SecurityElement.Escape(title))
            .Append("</title>");
        foreach ((string itemTitle, string link, DateTimeOffset publishedAt) in items)
        {
            builder.Append("<item><title>")
                .Append(SecurityElement.Escape(itemTitle))
                .Append("</title><link>")
                .Append(SecurityElement.Escape(link))
                .Append("</link><pubDate>")
                .Append(publishedAt.ToString("R", CultureInfo.InvariantCulture))
                .Append("</pubDate></item>");
        }

        builder.Append("</channel></rss>");
        return builder.ToString();
    }

    private static HttpResponseMessage XmlResponse(string xml)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(xml, Encoding.UTF8, "application/rss+xml")
        };
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return send(request, cancellationToken);
        }
    }

    private sealed class TemporaryCacheDirectory : IDisposable
    {
        public TemporaryCacheDirectory()
        {
            DirectoryPath = Path.Combine(Path.GetTempPath(), "CornerCalendar-Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
        }

        public string DirectoryPath { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
