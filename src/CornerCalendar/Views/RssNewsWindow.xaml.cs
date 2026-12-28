using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CornerCalendar.Core.Helpers;
using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;

namespace CornerCalendar.Views;

/// <summary>
/// 单条新闻浮窗的显示项；摘要只以纯文本展示，不加载远程图片或 HTML。
/// </summary>
internal sealed class RssNewsDisplayItem
{
    public string Title { get; init; } = "";
    public string Link { get; init; } = "";
    public string Summary { get; init; } = "";
    public Visibility SummaryVisibility { get; init; }
    public string MetaText { get; init; } = "";
    public bool CanOpenLink { get; init; }
}

/// <summary>
/// 订阅来源标签；刷新失败时保留缓存并在标签和提示中标记。
/// </summary>
internal sealed class RssFeedChip
{
    public string Label { get; init; } = "";
    public string ToolTip { get; init; } = "";
    public bool IsError { get; init; }
}

/// <summary>
/// 独立新闻浮窗；由 App 持有，不随主月历面板隐藏或销毁。
/// </summary>
public partial class RssNewsWindow : Window
{
    private readonly RssNewsService _service;
    private readonly ObservableCollection<RssNewsDisplayItem> _items = new();
    private readonly ObservableCollection<RssFeedChip> _feeds = new();
    private volatile bool _subscribed;
    private string _itemsSignature = "";

    public RssNewsWindow(RssNewsService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        InitializeComponent();
        NewsList.ItemsSource = _items;
        FeedStatusList.ItemsSource = _feeds;
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            return;
        }

        _subscribed = true;
        _service.StateChanged += OnServiceStateChanged;
        Render(_service.State);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _subscribed = false;
        _service.StateChanged -= OnServiceStateChanged;
    }

    private void OnServiceStateChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            if (_subscribed)
            {
                Render(_service.State);
            }

            return;
        }

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_subscribed)
            {
                Render(_service.State);
            }
        }));
    }

    private void Render(RssNewsState state)
    {
        if (state.IsRefreshing)
        {
            LastUpdatedText.Text = "正在刷新…";
        }
        else if (state.LastUpdatedAt is DateTimeOffset updatedAt)
        {
            LastUpdatedText.Text = $"最近更新 {updatedAt.ToLocalTime():MM-dd HH:mm}";
        }
        else
        {
            LastUpdatedText.Text = "尚未更新";
        }

        RefreshButton.IsEnabled = !state.IsRefreshing;
        RefreshButton.ToolTip = state.IsRefreshing ? "正在刷新新闻" : "刷新新闻";

        List<string> errors = new();
        if (!string.IsNullOrWhiteSpace(state.RefreshError))
        {
            errors.Add(state.RefreshError);
        }

        foreach (RssFeedStatus status in state.Feeds)
        {
            if (!string.IsNullOrWhiteSpace(status.Error))
            {
                errors.Add($"{status.Name}：{status.Error}");
            }
        }

        ErrorBanner.Visibility = errors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ErrorText.Text = errors.Count > 0
            ? "刷新遇到问题：\n" + string.Join("\n", errors.Select(error => "• " + error))
            : "";

        string signature = BuildItemsSignature(state.Items);
        if (!string.Equals(signature, _itemsSignature, StringComparison.Ordinal))
        {
            _itemsSignature = signature;
            _items.Clear();
            foreach (RssNewsItem item in state.Items)
            {
                bool canOpen = TryGetHttpUri(item.Link, out _);
                _items.Add(new RssNewsDisplayItem
                {
                    Title = item.Title,
                    Link = item.Link,
                    Summary = item.Summary,
                    SummaryVisibility = string.IsNullOrWhiteSpace(item.Summary)
                        ? Visibility.Collapsed
                        : Visibility.Visible,
                    MetaText = item.MetaText,
                    CanOpenLink = canOpen
                });
            }
        }

        RebuildFeedChips(state.Feeds);

        bool hasItems = state.Items.Count > 0;
        NewsScrollViewer.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        if (hasItems)
        {
            return;
        }

        if (state.Feeds.Count == 0)
        {
            EmptyTitleText.Text = "还没有新闻订阅";
            EmptyHintText.Text = "打开设置，在“新闻”中添加 RSS 或 Atom 订阅。";
        }
        else if (state.IsRefreshing)
        {
            EmptyTitleText.Text = "正在获取新闻…";
            EmptyHintText.Text = "请稍候，获取完成后会显示在这里。";
        }
        else
        {
            EmptyTitleText.Text = "暂时没有可显示的新闻";
            EmptyHintText.Text = "请检查订阅地址，或点击右上角刷新。";
        }
    }

    private void RebuildFeedChips(IReadOnlyList<RssFeedStatus> feeds)
    {
        _feeds.Clear();
        foreach (RssFeedStatus status in feeds)
        {
            bool isError = !string.IsNullOrWhiteSpace(status.Error);
            string updatedText = status.LastUpdatedAt is null
                ? "尚未成功刷新"
                : $"上次更新 {RssNewsItem.FormatPublishedTime(status.LastUpdatedAt)}";
            string tooltip = isError
                ? $"{status.Name}\n刷新失败：{status.Error}\n"
                    + (status.ItemCount > 0
                        ? $"正在显示上次缓存的 {status.ItemCount} 条内容\n{updatedText}"
                        : "暂无缓存内容")
                : $"{status.Name}\n{status.ItemCount} 条内容 · {updatedText}";
            _feeds.Add(new RssFeedChip
            {
                Label = isError ? $"{status.Name} · 刷新失败" : status.Name,
                ToolTip = tooltip,
                IsError = isError
            });
        }
    }

    private static string BuildItemsSignature(IReadOnlyList<RssNewsItem> items)
    {
        return string.Join("\u001e", items.Select(item =>
            $"{item.Title}\u001f{item.Link}\u001f{item.SourceName}\u001f{item.MetaText}\u001f{item.Summary}"));
    }

    private static bool TryGetHttpUri(string? value, out Uri? uri)
    {
        if (Uri.TryCreate(value?.Trim(), UriKind.Absolute, out Uri? parsed)
            && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps))
        {
            uri = parsed;
            return true;
        }

        uri = null;
        return false;
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        _ = RefreshNewsAsync();
    }

    private async Task RefreshNewsAsync()
    {
        try
        {
            await _service.RefreshAsync();
        }
        catch (Exception ex)
        {
            ErrorLog.Write("RssNewsWindow.Refresh", ex);
        }
    }

    private void OnNewsLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string link)
        {
            return;
        }

        if (!TryGetHttpUri(link, out Uri? uri) || uri is null)
        {
            MessageBox.Show(this, "这条新闻的链接无效，无法打开。", "新闻",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ErrorLog.Write("RssNewsWindow.OpenLink", ex);
            MessageBox.Show(this, "无法打开默认浏览器，请稍后重试。", "新闻",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnWindowMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }
}
