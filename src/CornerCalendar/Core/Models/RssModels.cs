using System.Text.Json.Serialization;

namespace CornerCalendar.Core.Models;

/// <summary>
/// 用户添加的一条 RSS 或 Atom 订阅。
/// </summary>
public sealed class RssSubscription
{
    public string Url { get; set; } = "";

    public string Alias { get; set; } = "";

    public bool HasAlias => !string.IsNullOrWhiteSpace(Alias);

    /// <summary>
    /// 接受绝对 HTTP(S) 地址并返回规范化后的地址。
    /// </summary>
    public static bool TryNormalizeUrl(string? input, out string normalizedUrl)
    {
        normalizedUrl = "";
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string candidate = input.Trim();
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrWhiteSpace(uri.Host))
        {
            return false;
        }

        UriBuilder builder = new(uri)
        {
            Fragment = ""
        };
        normalizedUrl = builder.Uri.AbsoluteUri;
        return true;
    }
}

internal sealed class RssParsedFeed
{
    public string FeedTitle { get; init; } = "";

    public List<RssFeedItem> Items { get; init; } = new();
}

/// <summary>
/// 订阅源中的一条内容，同时也是磁盘缓存使用的结构。
/// </summary>
public sealed class RssFeedItem
{
    public string Title { get; set; } = "";

    public string Link { get; set; } = "";

    public string Summary { get; set; } = "";

    public DateTimeOffset? PublishedAt { get; set; }
}

/// <summary>
/// 供独立新闻浮窗显示的内容，来源名称在合并订阅时写入。
/// </summary>
public sealed class RssNewsItem
{
    public string Title { get; init; } = "";

    public string Link { get; init; } = "";

    public string Summary { get; init; } = "";

    public string SourceName { get; init; } = "";

    public DateTimeOffset? PublishedAt { get; init; }

    [JsonIgnore]
    public string PublishedText => FormatPublishedTime(PublishedAt);

    [JsonIgnore]
    public string MetaText => string.IsNullOrWhiteSpace(PublishedText)
        ? SourceName
        : $"{SourceName} · {PublishedText}";

    public static string FormatPublishedTime(DateTimeOffset? value)
    {
        if (value is null)
        {
            return "";
        }

        DateTimeOffset local = value.Value.ToLocalTime();
        DateTime today = DateTime.Today;
        if (local.Date == today)
        {
            return $"今天 {local:HH:mm}";
        }

        if (local.Date == today.AddDays(-1))
        {
            return $"昨天 {local:HH:mm}";
        }

        return local.Year == today.Year
            ? local.ToString("MM-dd HH:mm")
            : local.ToString("yyyy-MM-dd HH:mm");
    }
}

/// <summary>
/// 单个订阅的刷新结果；失败时保留该订阅上一次成功的缓存。
/// </summary>
public sealed class RssFeedStatus
{
    public string Url { get; init; } = "";

    public string Alias { get; init; } = "";

    public string Name { get; init; } = "";

    public string FeedTitle { get; init; } = "";

    public DateTimeOffset? LastUpdatedAt { get; init; }

    public int ItemCount { get; init; }

    public string? Error { get; init; }
}

public sealed class RssNewsState
{
    public static RssNewsState Empty { get; } = new();

    public IReadOnlyList<RssNewsItem> Items { get; init; } = [];

    public IReadOnlyList<RssFeedStatus> Feeds { get; init; } = [];

    public DateTimeOffset? LastUpdatedAt { get; init; }

    public bool IsRefreshing { get; init; }

    public string? RefreshError { get; init; }
}
