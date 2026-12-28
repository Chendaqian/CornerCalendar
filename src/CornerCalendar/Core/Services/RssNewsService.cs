using CornerCalendar.Core.Helpers;
using CornerCalendar.Core.Models;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CornerCalendar.Core.Services;

internal sealed class RssNewsCache
{
    public RssNewsCache()
    {
    }

    public List<RssCachedFeed> Feeds { get; set; } = new();

    public List<string> ReadLinks { get; set; } = new();
}

internal sealed class RssCachedFeed
{
    public RssCachedFeed()
    {
    }

    public string Url { get; set; } = "";

    public string FeedTitle { get; set; } = "";

    public DateTimeOffset LastUpdatedAt { get; set; }

    public List<RssFeedItem> Items { get; set; } = new();
}

/// <summary>
/// 负责 RSS/Atom 订阅的并发抓取、单源失败回退缓存与整体状态合并。
/// </summary>
public sealed class RssNewsService : IDisposable
{
    public const int DefaultRefreshMinutes = 30;
    public const int MaxSubscriptions = 20;

    private const int MaxConcurrentRequests = 4;
    private const int MaxResponseBytes = 5_000_000;

    private static readonly int[] RefreshOptions = [5, 10, 15, 30, 60, 120, 240];
    private static readonly JsonSerializerOptions CacheJsonOptions = new() { WriteIndented = true };
    private static readonly Regex XmlEncodingPattern = new(
        @"^\s*<\?xml\b[^>]*\bencoding\s*=\s*(?:""(?<name>[^""]+)""|'(?<name>[^']+)')",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly object _sync = new();
    private readonly object _cacheWriteLock = new();
    private readonly HashSet<string> _readLinks = new(StringComparer.Ordinal);
    private readonly HttpClient _httpClient;
    private readonly string _cachePath;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly SemaphoreSlim _downloadSlots = new(MaxConcurrentRequests, MaxConcurrentRequests);
    private readonly Dictionary<string, RssCachedFeed> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _lastErrors = new(StringComparer.Ordinal);
    private List<RssSubscription> _subscriptions = new();
    private CancellationTokenSource? _activeRefreshCts;
    private RssNewsState _state = RssNewsState.Empty;
    private int _configurationVersion;
    private bool _isRefreshing;
    private bool _disposed;

    public RssNewsService(string? cacheDirectory = null, HttpMessageHandler? handler = null)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string directory = cacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CornerCalendar");
        _cachePath = Path.Combine(directory, "rss-cache.json");
        HttpMessageHandler effectiveHandler = handler ?? new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All
        };
        _httpClient = new HttpClient(effectiveHandler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("CornerCalendar/1.0 (RSS Reader)");
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/rss+xml");
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/atom+xml");
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/xml");
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("text/xml");
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("*/*;q=0.8");

        LoadCache();
        lock (_sync)
        {
            _state = BuildStateLocked();
        }
    }

    internal TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public event EventHandler? StateChanged;

    public RssNewsState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public void MarkRead(string link)
    {
        lock (_sync)
        {
            if (string.IsNullOrEmpty(link) || !_state.Items.Any(item => item.Link == link) || !_readLinks.Add(link))
                return;

            _state = BuildStateLocked(_state.RefreshError);
        }

        RaiseStateChanged();
        SaveCache();
    }

    public static IReadOnlyList<int> SupportedRefreshMinutes => RefreshOptions;

    public static int NormalizeRefreshMinutes(int minutes) =>
        RefreshOptions.Contains(minutes) ? minutes : DefaultRefreshMinutes;

    /// <summary>
    /// 替换订阅列表并立即用已有缓存重建界面状态；旧配置的刷新会取消，
    /// 其结果不再写入缓存，下一次刷新会移除不再订阅的缓存。
    /// </summary>
    public void Configure(IReadOnlyList<RssSubscription> subscriptions)
    {
        List<RssSubscription> normalized = new();
        HashSet<string> urls = new(StringComparer.Ordinal);
        foreach (RssSubscription subscription in subscriptions)
        {
            if (normalized.Count >= MaxSubscriptions)
                break;
            if (subscription is null || !RssSubscription.TryNormalizeUrl(subscription.Url, out string url) || !urls.Add(url))
            {
                continue;
            }

            normalized.Add(new RssSubscription
            {
                Url = url,
                Alias = subscription.Alias?.Trim() ?? ""
            });
        }

        CancellationTokenSource? activeRefresh;
        lock (_sync)
        {
            _configurationVersion++;
            _subscriptions = normalized;
            _lastErrors.Clear();
            activeRefresh = _activeRefreshCts;
            _activeRefreshCts = null;
            _state = BuildStateLocked();
        }

        if (activeRefresh is not null)
        {
            try
            {
                activeRefresh.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            activeRefresh.Dispose();
        }

        RaiseStateChanged();
    }

    /// <summary>
    /// 刷新所有订阅。刷新会排队等待前一轮释放，并使用开始执行时的最新配置；
    /// 配置变更会取消旧刷新，旧结果不会写入缓存。调用取消时立即退出并保留缓存。
    /// </summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        CancellationTokenSource? refreshCts = null;
        CancellationToken refreshToken = cancellationToken;
        int configurationVersion = -1;
        try
        {
            if (_disposed)
            {
                return;
            }

            List<RssSubscription> subscriptions;
            lock (_sync)
            {
                if (_subscriptions.Count == 0 && _cache.Count == 0)
                    return;

                configurationVersion = _configurationVersion;
                subscriptions = _subscriptions
                    .Select(subscription => new RssSubscription
                    {
                        Url = subscription.Url,
                        Alias = subscription.Alias
                    })
                    .ToList();
                _lastErrors.Clear();
                _isRefreshing = true;
                _state = BuildStateLocked();
                refreshCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                refreshToken = refreshCts.Token;
                _activeRefreshCts = refreshCts;
            }

            RaiseStateChanged();

            if (subscriptions.Count == 0)
            {
                bool cacheCleared = false;
                lock (_sync)
                {
                    if (configurationVersion == _configurationVersion)
                    {
                        cacheCleared = _cache.Count > 0;
                        _cache.Clear();
                        _readLinks.Clear();
                    }

                    _isRefreshing = false;
                    _state = BuildStateLocked();
                }

                if (cacheCleared)
                {
                    SaveCache();
                }

                RaiseStateChanged();
                return;
            }

            Task<FeedFetchResult>[] tasks = subscriptions
                .Select(subscription => FetchSafeAsync(subscription, refreshToken))
                .ToArray();
            FeedFetchResult[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
            refreshToken.ThrowIfCancellationRequested();

            bool cacheChanged = false;
            lock (_sync)
            {
                if (configurationVersion == _configurationVersion)
                {
                    for (int index = 0; index < subscriptions.Count; index++)
                    {
                        RssSubscription subscription = subscriptions[index];
                        FeedFetchResult result = results[index];
                        if (result.Feed is not null)
                        {
                            _cache[subscription.Url] = new RssCachedFeed
                            {
                                Url = subscription.Url,
                                FeedTitle = result.Feed.FeedTitle,
                                LastUpdatedAt = DateTimeOffset.UtcNow,
                                Items = result.Feed.Items
                            };
                            cacheChanged = true;
                        }
                        else
                        {
                            _lastErrors[subscription.Url] = result.Error ?? "刷新失败";
                        }
                    }

                    HashSet<string> activeUrls = subscriptions
                        .Select(subscription => subscription.Url)
                        .ToHashSet(StringComparer.Ordinal);
                    List<string> removed = _cache.Keys
                        .Where(url => !activeUrls.Contains(url))
                        .ToList();
                    foreach (string url in removed)
                    {
                        _cache.Remove(url);
                        cacheChanged = true;
                    }

                    RetainCachedReadLinks();
                }

                _isRefreshing = false;
                _state = BuildStateLocked();
            }

            if (cacheChanged)
            {
                SaveCache();
            }

            RaiseStateChanged();
        }
        catch (OperationCanceledException) when (refreshToken.IsCancellationRequested)
        {
            lock (_sync)
            {
                _isRefreshing = false;
                _state = BuildStateLocked();
            }

            RaiseStateChanged();
        }
        catch (Exception ex)
        {
            ErrorLog.Write("RSS", ex);
            lock (_sync)
            {
                _isRefreshing = false;
                _state = BuildStateLocked(
                    configurationVersion == _configurationVersion
                        ? "刷新新闻时发生错误，请稍后重试"
                        : null);
            }

            RaiseStateChanged();
        }
        finally
        {
            bool disposeRefreshCts = false;
            if (refreshCts is not null)
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_activeRefreshCts, refreshCts))
                    {
                        _activeRefreshCts = null;
                        disposeRefreshCts = true;
                    }
                }

                if (disposeRefreshCts)
                {
                    refreshCts.Dispose();
                }
            }

            _refreshGate.Release();
        }
    }

    private async Task<FeedFetchResult> FetchSafeAsync(
        RssSubscription subscription,
        CancellationToken cancellationToken)
    {
        try
        {
            await _downloadSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(RequestTimeout);
                RssParsedFeed feed = await DownloadFeedAsync(subscription.Url, timeout.Token).ConfigureAwait(false);
                return new FeedFetchResult(feed, null);
            }
            finally
            {
                _downloadSlots.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CornerCalendar RSS: failed to refresh {subscription.Url}: {ex}");
            return new FeedFetchResult(null, DescribeError(ex));
        }
    }

    private async Task<RssParsedFeed> DownloadFeedAsync(string url, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _httpClient.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new FormatException($"服务器返回 HTTP {(int)response.StatusCode}");
        }

        long? contentLength = response.Content.Headers.ContentLength;
        if (contentLength > MaxResponseBytes)
        {
            throw new FormatException("订阅源内容超过 5 MB 限制");
        }

        await using Stream stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using MemoryStream buffer = new();
        byte[] chunk = new byte[16 * 1024];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > MaxResponseBytes)
            {
                throw new FormatException("订阅源内容超过 5 MB 限制");
            }

            buffer.Write(chunk, 0, read);
        }

        string? charset = response.Content.Headers.ContentType?.CharSet;
        string xml = DecodeResponse(buffer.ToArray(), charset);
        return RssFeedParser.Parse(xml, url);
    }

    internal static string DecodeResponse(byte[] bytes, string? charset)
    {
        Encoding? encoding = TryGetEncoding(charset);
        if (encoding == null && bytes.Length > 0)
        {
            int prefixLength = Math.Min(bytes.Length, 512);
            string prefix = Encoding.Latin1.GetString(bytes, 0, prefixLength);
            Match match = XmlEncodingPattern.Match(prefix);
            if (match.Success)
            {
                encoding = TryGetEncoding(match.Groups["name"].Value);
            }
        }

        encoding ??= Encoding.UTF8;
        using MemoryStream stream = new(bytes, writable: false);
        using StreamReader reader = new(stream, encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static Encoding? TryGetEncoding(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        try
        {
            return Encoding.GetEncoding(name.Trim().Trim('"', '\''));
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static string DescribeError(Exception exception)
    {
        return exception switch
        {
            OperationCanceledException or TimeoutException => "请求超时",
            FormatException format => format.Message,
            HttpRequestException => "无法连接订阅源",
            IOException => "读取响应失败",
            _ => "刷新失败"
        };
    }

    private RssNewsState BuildStateLocked(string? refreshError = null)
    {
        List<RssFeedStatus> feeds = new();
        List<(RssNewsItem Item, int SourceOrder, int ItemOrder)> items = new();
        DateTimeOffset? lastUpdatedAt = null;

        for (int sourceIndex = 0; sourceIndex < _subscriptions.Count; sourceIndex++)
        {
            RssSubscription subscription = _subscriptions[sourceIndex];
            _cache.TryGetValue(subscription.Url, out RssCachedFeed? cached);
            string feedTitle = cached?.FeedTitle ?? "";
            string name = !string.IsNullOrWhiteSpace(subscription.Alias)
                ? subscription.Alias
                : !string.IsNullOrWhiteSpace(feedTitle)
                    ? feedTitle
                    : GetHost(subscription.Url);
            _lastErrors.TryGetValue(subscription.Url, out string? error);

            feeds.Add(new RssFeedStatus
            {
                Url = subscription.Url,
                Alias = subscription.Alias,
                Name = name,
                FeedTitle = feedTitle,
                LastUpdatedAt = cached?.LastUpdatedAt,
                ItemCount = cached?.Items.Count ?? 0,
                Error = error
            });

            if (cached is null)
            {
                continue;
            }

            if (lastUpdatedAt is null || cached.LastUpdatedAt > lastUpdatedAt)
            {
                lastUpdatedAt = cached.LastUpdatedAt;
            }

            for (int itemIndex = 0; itemIndex < cached.Items.Count; itemIndex++)
            {
                RssFeedItem item = cached.Items[itemIndex];
                items.Add((
                    new RssNewsItem
                    {
                        Title = item.Title,
                        Link = item.Link,
                        Summary = item.Summary,
                        SourceName = name,
                        SourceUrl = subscription.Url,
                        IsRead = _readLinks.Contains(item.Link),
                        PublishedAt = item.PublishedAt
                    },
                    sourceIndex,
                    itemIndex));
            }
        }

        List<RssNewsItem> displayItems = items
            .OrderByDescending(entry => entry.Item.PublishedAt ?? DateTimeOffset.MinValue)
            .ThenBy(entry => entry.SourceOrder)
            .ThenBy(entry => entry.ItemOrder)
            .Select(entry => entry.Item)
            .ToList();

        return new RssNewsState
        {
            Items = displayItems,
            Feeds = feeds,
            LastUpdatedAt = lastUpdatedAt,
            IsRefreshing = _isRefreshing,
            RefreshError = refreshError
        };
    }

    private void RetainCachedReadLinks()
    {
        if (_readLinks.Count > 0)
            _readLinks.IntersectWith(_cache.Values.SelectMany(feed => feed.Items).Select(item => item.Link));
    }

    private void LoadCache()
    {
        try
        {
            if (!File.Exists(_cachePath))
            {
                return;
            }

            string json = File.ReadAllText(_cachePath, Encoding.UTF8);
            RssNewsCache? cache = JsonSerializer.Deserialize<RssNewsCache>(json);
            if (cache?.Feeds is null)
            {
                return;
            }

            foreach (RssCachedFeed feed in cache.Feeds)
            {
                if (string.IsNullOrWhiteSpace(feed.Url) || feed.Items is null)
                {
                    continue;
                }

                feed.FeedTitle ??= "";
                feed.Items = feed.Items
                    .Where(item => item is not null)
                    .Select(item => new RssFeedItem
                    {
                        Title = item.Title ?? "",
                        Link = item.Link ?? "",
                        Summary = item.Summary ?? "",
                        PublishedAt = item.PublishedAt
                    })
                    .Where(item => !string.IsNullOrWhiteSpace(item.Title))
                    .Take(RssFeedParser.MaxItemsPerFeed)
                    .ToList();
                _cache[feed.Url.Trim()] = feed;
            }

            _readLinks.UnionWith(cache.ReadLinks ?? []);
            RetainCachedReadLinks();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CornerCalendar RSS: failed to load cache: {ex}");
            _cache.Clear();
            _readLinks.Clear();
        }
    }

    private void SaveCache()
    {
        lock (_cacheWriteLock)
            WriteCacheSnapshot();
    }

    private void WriteCacheSnapshot()
    {
        try
        {
            RssNewsCache snapshot;
            lock (_sync)
            {
                snapshot = new RssNewsCache
                {
                    Feeds = _cache.Values.ToList(),
                    ReadLinks = _readLinks.ToList()
                };
            }

            string? directory = Path.GetDirectoryName(_cachePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string json = JsonSerializer.Serialize(snapshot, CacheJsonOptions);
            string tempPath = _cachePath + ".tmp";
            File.WriteAllText(tempPath, json, new UTF8Encoding(false));
            File.Move(tempPath, _cachePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CornerCalendar RSS: failed to save cache: {ex}");
        }
    }

    private void RaiseStateChanged()
    {
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string GetHost(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            && !string.IsNullOrWhiteSpace(uri.Host)
                ? uri.Host
                : "RSS";
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _httpClient.Dispose();
    }

    private sealed class FeedFetchResult
    {
        public FeedFetchResult(RssParsedFeed? feed, string? error)
        {
            Feed = feed;
            Error = error;
        }

        public RssParsedFeed? Feed { get; }

        public string? Error { get; }
    }
}
