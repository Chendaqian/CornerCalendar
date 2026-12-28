using CornerCalendar.Core.Helpers;
using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CornerCalendar.Views;

/// <summary>
/// ICS URL 列表项
/// </summary>
public class IcsUrlItem
{
    public int Index { get; set; }
    public string FullUrl { get; set; } = "";
    public string DisplayUrl { get; set; } = "";
    public string Color { get; set; } = "#FF6D00";
    public string Alias { get; set; } = "";
}

/// <summary>
/// 新闻订阅列表项；别名可直接编辑，地址在添加时已完成规范化。
/// </summary>
public class RssSubscriptionItem
{
    public string Url { get; set; } = "";
    public string Alias { get; set; } = "";
}

/// <summary>
/// 天气位置设置项。City 为空时表示使用当前公网 IP 自动定位。
/// </summary>
public class WeatherLocationItem
{
    public int Index { get; set; }
    public string City { get; set; } = "";
}

public sealed class ClockMonitorOption
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public int FormatIndex { get; set; }
}

public enum HolidayFilterCategory
{
    Gregorian,
    Lunar,
    Dynamic
}

public sealed class HolidayFilterOption : INotifyPropertyChanged
{
    private bool _isEnabled = true;

    public string Name { get; init; } = "";
    public string TimeText { get; init; } = "";
    public string DetailText { get; init; } = "";
    public DateTime SortDate { get; init; }
    public HolidayFilterCategory Category { get; init; }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value)
                return;

            _isEnabled = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private bool? _resetShowSenSchedule;
    private string? _resetSkippedUpdateVersion;
    private readonly List<ClockMonitorOption> _clockMonitors = new(4);
    private Dictionary<string, TaskbarClockMonitorMode> _clockMonitorFormats = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _clockPreviewTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _initialized = false;
    private readonly List<IcsUrlItem> _icsUrls = new();
    private IcsUrlItem? _selectedIcsUrl;
    private readonly ObservableCollection<RssSubscriptionItem> _rssSubscriptions = new();
    private readonly List<SenScheduleIteration> _senSchedules = new();
    private SenScheduleIteration? _senDragItem;
    private Point _senDragStartPoint;
    private readonly List<WeatherLocationItem> _weatherLocations = new();
    private readonly ObservableCollection<HolidayFilterOption> _holidayFilterOptions = new();
    private WeatherLocationItem? _weatherDragItem;
    private Point _weatherDragStartPoint;
    private bool _holidayFiltersLoaded;
    private bool _holidayDetailMode = true;
    private int _settingsTitleClickCount;
    private const int SenScheduleUnlockClickCount = 5;

    private static readonly string[] FontSizeLabels = { "最小", "较小", "标准", "较大", "最大" };
    private static readonly int[] IcsRefreshValues = { 10, 30, 60, 120 };
    private static readonly int[] WeatherRefreshValues = { 30, 60, 120, 240 };

    private static readonly string[] SubscriptionColors = {
        "#FF6D00", "#0078D4", "#E91E63", "#00897B", "#7B1FA2", "#C62828", "#2E7D32", "#F57F17"
    };

    public SettingsWindow()
    {
        _settings = AppSettings.Load();

        InitializeComponent();
        RssSubscriptionList.ItemsSource = _rssSubscriptions;
        foreach (int interval in RssNewsService.SupportedRefreshMinutes)
            RssRefreshCombo.Items.Add(new ComboBoxItem { Content = $"{interval} 分钟", Tag = interval });

        _clockPreviewTimer.Tick += (_, _) => UpdateClockPreview();
        ClockFormatPreview.IsVisibleChanged += (_, _) =>
        {
            _clockPreviewTimer.IsEnabled = ClockFormatPreview.IsVisible;
            if (ClockFormatPreview.IsVisible)
                UpdateClockPreview();
        };

        SenScheduleCategoryItem.Visibility = SenScheduleFeatureGate.IsUnlocked
            ? Visibility.Visible
            : Visibility.Collapsed;

        // 底部版本信息：版本号读取自程序集（构建时由 CornerCalendar.csproj 的 <Version> 注入）
        FooterVersionText.Text = $"v{UpdateCheckService.CurrentVersion}";
        AboutVersionText.Text = $"版本：v{UpdateCheckService.CurrentVersion}";

        InitializeRunnerGallery();
        LoadSettings();
        _initialized = true;
        UpdateCategoryVisibility();
        _ = LoadHolidayFiltersAsync();
    }

    /// <summary>
    /// 将保存的设置值加载到 UI 控件
    /// </summary>
    private void LoadSettings()
    {
        AutoCheckUpdatesToggle.IsChecked = _settings.AutoCheckUpdates;
        // #1 颜色主题
        ThemeComboBox.SelectedIndex = (int)_settings.ThemeMode;

        // #2 字体大小
        FontSizeSlider.Value = _settings.FontSizeOffset;
        PopupAnimationToggle.IsChecked = _settings.PopupAnimationEnabled;
        PopupOpenDurationBox.Text = Math.Clamp(_settings.PopupOpenAnimationMilliseconds, 0, 2000).ToString();
        PopupCloseDurationBox.Text = Math.Clamp(_settings.PopupCloseAnimationMilliseconds, 0, 2000).ToString();
        UpdateFontSizeLabel();

        // #3 开机自启动：以注册表实际状态为准；设置开启但项被第三方启动管理工具移除时立即尝试恢复。
        // 恢复失败也不改写勾选：一次失败不应把用户保存的偏好覆盖成关闭（下次保存就会持久化 false）。
        bool autoStartupRegistered = StartupHelper.IsEnabled();
        if (_settings.AutoStartup && !autoStartupRegistered)
        {
            _ = StartupHelper.Enable();
            autoStartupRegistered = StartupHelper.IsEnabled();
        }
        AutoStartupCheckBox.IsChecked = _settings.AutoStartup || autoStartupRegistered;

        // 加载 ICS URL 列表（含别名）；旧配置为空时展示一条默认数据地址。
        List<string> icsUrls = _settings.IcsUrls ?? new List<string>();
        List<string> icsAliases = _settings.IcsAliases ?? new List<string>();
        List<int> userSubscriptionIndices = icsUrls
            .Select((url, index) => (url, index))
            .Where(item => !ChinaCalendarService.BuiltInSources.Any(source =>
                string.Equals(source.Url, item.url, StringComparison.OrdinalIgnoreCase)))
            .Select(item => item.index)
            .ToList();
        SetIcsUrlItems(
            userSubscriptionIndices.Select(index => icsUrls[index]),
            userSubscriptionIndices
                .Select(index => index < icsAliases.Count ? icsAliases[index] : string.Empty)
                .ToList());
        BuiltInIcsList.ItemsSource = ChinaCalendarService.BuiltInSources;

        int refreshIdx = Array.IndexOf(IcsRefreshValues, _settings.IcsRefreshMinutes);
        IcsRefreshCombo.SelectedIndex = refreshIdx >= 0 ? refreshIdx : 1;

        SenScheduleEnabledCheckBox.IsChecked = _settings.SenScheduleEnabled;
        SenPhaseCircleCheckBox.IsChecked = _settings.ShowSenPhaseCircles;
        SenOnlineUrlTextBox.Text = _settings.SenOnlineUrl;
        SetSenSchedules(_settings.SenSchedules ?? new List<SenScheduleIteration>());

        WeatherEnabledToggle.IsChecked = _settings.WeatherEnabled;
        WeatherProviderCombo.SelectedIndex =
            _settings.WeatherProvider == WeatherProviderKind.QWeather ? 1 : 0;
        WeatherApiUrlTextBox.Text = string.IsNullOrWhiteSpace(_settings.WeatherApiUrl)
            ? WeatherService.DefaultWeatherApiUrl
            : _settings.WeatherApiUrl;
        QWeatherApiHostTextBox.Text = _settings.QWeatherApiHost ?? "";
        QWeatherDeveloperIdTextBox.Text = _settings.QWeatherDeveloperId ?? "";
        QWeatherProjectIdTextBox.Text = _settings.QWeatherProjectId ?? "";
        QWeatherKeyIdTextBox.Text = _settings.QWeatherKeyId ?? "";
        QWeatherPrivateKeyTextBox.Text = _settings.QWeatherPrivateKey ?? "";
        UpdateWeatherProviderPanels();
        int weatherRefreshIndex = Array.IndexOf(WeatherRefreshValues, _settings.WeatherRefreshMinutes);
        WeatherRefreshCombo.SelectedIndex = weatherRefreshIndex >= 0 ? weatherRefreshIndex : 2;

        _rssSubscriptions.Clear();
        HashSet<string> rssUrls = new(StringComparer.Ordinal);
        foreach (RssSubscription subscription in _settings.RssSubscriptions ?? new List<RssSubscription>())
        {
            if (_rssSubscriptions.Count >= RssNewsService.MaxSubscriptions)
                break;
            if (!RssSubscription.TryNormalizeUrl(subscription.Url, out string normalizedUrl)
                || !rssUrls.Add(normalizedUrl))
                continue;
            _rssSubscriptions.Add(new RssSubscriptionItem
            {
                Url = normalizedUrl,
                Alias = subscription.Alias?.Trim() ?? ""
            });
        }
        RefreshRssSubscriptionList();
        RssRefreshCombo.SelectedValue = RssNewsService.NormalizeRefreshMinutes(_settings.RssRefreshMinutes);
        RssNewsToolTipsToggle.IsChecked = _settings.ShowRssNewsToolTips;

        ShowHistoryTodayCheckBox.IsChecked = _settings.ShowHistoryToday;
        HashSet<string> historyCategories = (_settings.HistoryCategories ?? new List<string>())
            .ToHashSet(StringComparer.Ordinal);
        HistoryEventsCheckBox.IsChecked = historyCategories.Contains("事件");
        HistoryBirthsCheckBox.IsChecked = historyCategories.Contains("出生");
        HistoryDeathsCheckBox.IsChecked = historyCategories.Contains("逝世");
        HistoryMaxItemsCombo.SelectedIndex = _settings.HistoryMaxItems switch
        {
            5 => 0,
            20 => 2,
            0 => 3,
            _ => 1
        };
        HistoryMinYearCombo.SelectedIndex = _settings.HistoryMinYear switch
        {
            0 => 0,
            1800 => 2,
            _ => 1
        };

        _weatherLocations.Clear();
        List<string> savedLocations = _settings.WeatherLocations ?? new List<string>();
        if (savedLocations.Count == 0)
            savedLocations.Add("");

        for (int i = 0; i < savedLocations.Count; i++)
        {
            _weatherLocations.Add(new WeatherLocationItem
            {
                Index = i,
                City = savedLocations[i]
            });
        }
        RefreshWeatherLocationList();

        // #5 近期事件天数
        UpcomingDaysCombo.SelectedIndex = _settings.UpcomingDays switch
        {
            1 => 0,
            7 => 2,
            _ => 1  // 3 天默认
        };

        // #6 周起始日
        WeekStartCombo.SelectedIndex = _settings.WeekStartDay == WeekStartDay.Monday ? 1 : 0;
        ShowWeekNumbersCheckBox.IsChecked = _settings.ShowWeekNumbers;
        TaskbarClockTakeoverCheckBox.IsChecked = _settings.TaskbarClockTakeover;
        ClockDisplayModeCombo.SelectedIndex = _settings.TaskbarClockReplaceText
            ? (int)_settings.TaskbarClockDisplayMode : (int)TaskbarClockDisplayMode.System;
        LoadClockMonitors(_settings);
        ClockFormatBox.Text = _settings.TaskbarClockFormat ?? TaskbarClockTextComposer.DefaultFormat;
        UpdateTaskbarClockStylePanelState();

        // 托盘跑者选中回显（缺失时回退默认）
        SelectRunnerCardByName(_settings.RunnerName);
        _showRunnerInTray = _settings.ShowRunnerInTray;
        UpdateRunnerVisibilityButton();

        // 字体大小滑块事件
        FontSizeSlider.ValueChanged += (_, _) => UpdateFontSizeLabel();
    }

    private void SetSenSchedules(IEnumerable<SenScheduleIteration> schedules)
    {
        _senSchedules.Clear();
        _senSchedules.AddRange(schedules);
        RefreshSenScheduleList();
    }

    private void RefreshSenScheduleList()
    {
        SenIterationList.ItemsSource = null;
        SenIterationList.ItemsSource = _senSchedules;
        SenIterationEmptyText.Visibility = _senSchedules.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void PersistSenSchedules()
    {
        _settings.SenSchedules = _senSchedules.ToList();
        _settings.Save();
        App.RefreshCalendarSettings();
    }

    private void OnRefreshSenOnlineClick(object sender, RoutedEventArgs e)
    {
        SenOnlineRefreshButton.IsEnabled = false;
        ShowSenOnlineStatus("正在拉取在线迭代...", true);
        _ = RefreshSenOnlineAsync();
    }

    private async Task RefreshSenOnlineAsync()
    {
        try
        {
            string rootUrl = SenOnlineUrlTextBox.Text.Trim();
            if (rootUrl.Length == 0)
            {
                _settings.SenOnlineUrl = string.Empty;
                PersistSenSchedules();
                ShowSenOnlineStatus("在线数据地址为空，已停用在线拉取", false);
                return;
            }

            SenScheduleOnlineService.FetchResult result =
                await SenScheduleOnlineService.FetchIterationsAsync(rootUrl);
            if (result.Error != null && !result.FromCache)
            {
                ShowSenOnlineStatus($"在线拉取失败：{result.Error}", false);
                return;
            }

            SenScheduleOnlineService.MergeIterations(_senSchedules, result.Iterations);
            _settings.SenOnlineUrl = rootUrl;
            PersistSenSchedules();
            RefreshSenScheduleList();
            ShowSenOnlineStatus(result.FromCache
                ? $"在线拉取失败，已使用上次缓存（{result.Iterations.Count} 个迭代）：{result.Error}"
                : $"已拉取 {result.Iterations.Count} 个在线迭代",
                !result.FromCache);
        }
        finally
        {
            SenOnlineRefreshButton.IsEnabled = true;
        }
    }

    private void ShowSenOnlineStatus(string message, bool success)
    {
        SenOnlineStatusText.Text = message;
        SenOnlineStatusText.SetResourceReference(
            TextBlock.ForegroundProperty,
            success ? "TodayAccentBrush" : "WorkdayBadgeTextBrush");
        SenOnlineStatusText.Visibility = Visibility.Visible;
    }

    private void OnPreviewSenSchedule(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Button
            || sender is not FrameworkElement element
            || element.DataContext is not SenScheduleIteration iteration)
        {
            return;
        }

        e.Handled = true;
        SenSchedulePreviewWindow preview = new(iteration)
        {
            Owner = this
        };
        preview.ShowDialog();
    }

    private void OnSenDragHandleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement handle
            || handle.DataContext is not SenScheduleIteration iteration)
        {
            return;
        }

        _senDragItem = iteration;
        _senDragStartPoint = e.GetPosition(null);
        handle.CaptureMouse();
        e.Handled = true;
    }

    private void OnSenDragHandleMouseMove(object sender, MouseEventArgs e)
    {
        if (_senDragItem is null || e.LeftButton != MouseButtonState.Pressed)
            return;

        Point currentPoint = e.GetPosition(null);
        if (Math.Abs(currentPoint.X - _senDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(currentPoint.Y - _senDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (sender is not UIElement handle)
            return;

        SenScheduleIteration iteration = _senDragItem;
        _senDragItem = null;
        if (handle.IsMouseCaptured)
            handle.ReleaseMouseCapture();

        DataObject dragData = new(typeof(SenScheduleIteration), iteration);
        DragDrop.DoDragDrop(handle, dragData, DragDropEffects.Move);
        e.Handled = true;
    }

    private void OnSenScheduleDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(typeof(SenScheduleIteration)))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void OnSenScheduleDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(SenScheduleIteration)) is not SenScheduleIteration source
            || sender is not FrameworkElement targetElement
            || targetElement.DataContext is not SenScheduleIteration target
            || ReferenceEquals(source, target))
        {
            return;
        }

        int sourceIndex = _senSchedules.IndexOf(source);
        int targetIndex = _senSchedules.IndexOf(target);
        if (sourceIndex < 0 || targetIndex < 0)
            return;

        _senSchedules.RemoveAt(sourceIndex);
        if (sourceIndex < targetIndex)
            targetIndex--;

        _senSchedules.Insert(targetIndex, source);
        PersistSenSchedules();
        RefreshSenScheduleList();
        e.Handled = true;
    }

    private void OnToggleSenScheduleVisibility(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string id)
            return;

        SenScheduleIteration? iteration = _senSchedules.FirstOrDefault(item => item.Id == id);
        if (iteration is null)
            return;

        iteration.IsEnabled = !iteration.IsEnabled;
        PersistSenSchedules();
        RefreshSenScheduleList();
        e.Handled = true;
    }

    private void OnRemoveSenSchedule(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string id)
            return;

        SenScheduleIteration? iteration = _senSchedules.FirstOrDefault(item => item.Id == id);
        if (iteration is null)
            return;

        MessageBoxResult result = MessageBox.Show(
            $"确定删除迭代“{iteration.Name}”？",
            "删除森日程",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question);
        if (result != MessageBoxResult.OK)
            return;

        _senSchedules.Remove(iteration);
        PersistSenSchedules();
        RefreshSenScheduleList();
    }

    private void SetIcsUrlItems(IEnumerable<string> urls, IReadOnlyList<string>? aliases = null)
    {
        _icsUrls.Clear();
        List<string> urlList = urls.ToList();
        for (int i = 0; i < urlList.Count; i++)
        {
            string alias = aliases != null && i < aliases.Count ? aliases[i] : "";
            _icsUrls.Add(new IcsUrlItem
            {
                Index = i,
                FullUrl = urlList[i],
                DisplayUrl = ShortenSource(urlList[i]),
                Color = SubscriptionColors[i % SubscriptionColors.Length],
                Alias = alias
            });
        }

        _selectedIcsUrl = null;
        RefreshIcsUrlList();
    }

    /// <summary>
    /// 截短 URL 显示（保留域名和路径首尾）
    /// </summary>
    private static string ShortenUrl(string url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        if (url.Length <= 60) return url;

        try
        {
            Uri uri = new Uri(url);
            string path = uri.AbsolutePath;
            if (path.Length > 30)
                path = path.Substring(0, 15) + "..." + path.Substring(path.Length - 10);
            return $"{uri.Host}{path}";
        }
        catch
        {
            return url.Substring(0, 30) + "...";
        }
    }

    /// <summary>
    /// 刷新 ICS URL 列表控件
    /// </summary>
    private void RefreshIcsUrlList()
    {
        if (IcsUrlList == null) return;
        IcsUrlList.ItemsSource = null;
        IcsUrlList.ItemsSource = _icsUrls;
        _selectedIcsUrl ??= _icsUrls.FirstOrDefault();
        if (_selectedIcsUrl != null && !_icsUrls.Contains(_selectedIcsUrl))
            _selectedIcsUrl = _icsUrls.FirstOrDefault();
        UpdateSelectedIcsSource();
    }

    private static string ShortenSource(string source)
    {
        if (IsLocalIcsSource(source))
            return $"本地：{Path.GetFileName(source)}";

        return ShortenUrl(source);
    }

    private static bool IsLocalIcsSource(string source)
        => Path.IsPathRooted(source)
            || source.StartsWith("file://", StringComparison.OrdinalIgnoreCase);

    private void OnIcsUrlSelected(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is IcsUrlItem item)
        {
            _selectedIcsUrl = item;
            UpdateSelectedIcsSource();
        }
    }

    private void UpdateSelectedIcsSource()
    {
        if (IcsSelectedSourcePanel == null || IcsSelectedSourceLink == null
            || IcsSelectedSourceLinkText == null)
            return;

        bool hasSelection = _selectedIcsUrl != null && _icsUrls.Contains(_selectedIcsUrl);
        IcsSelectedSourcePanel.Visibility = hasSelection
            ? Visibility.Visible
            : Visibility.Collapsed;
        string source = hasSelection ? _selectedIcsUrl!.FullUrl : string.Empty;
        IcsSelectedSourceLinkText.Text = hasSelection
            ? ShortenSource(source)
            : string.Empty;
        IcsSelectedSourceLink.NavigateUri = hasSelection
            && !IsLocalIcsSource(source)
            && Uri.TryCreate(source, UriKind.Absolute, out Uri? uri)
                ? uri
                : null;
    }

    private void OnIcsSelectedSourceClick(object sender, RoutedEventArgs e)
    {
        if (_selectedIcsUrl != null && IsLocalIcsSource(_selectedIcsUrl.FullUrl))
        {
            OpenExternalUrl(_selectedIcsUrl.FullUrl);
            e.Handled = true;
            return;
        }

        if (sender is Hyperlink { NavigateUri: Uri uri })
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch { }
        }

        e.Handled = true;
    }

    private void OnIcsUrlLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is Hyperlink { DataContext: IcsUrlItem item })
            OpenExternalUrl(item.FullUrl);

        e.Handled = true;
    }

    private void OnChinaCalendarLinkClick(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl("https://github.com/YangH9/ChinaCalendar");
        e.Handled = true;
    }

    private void OnQWeatherJwtLinkClick(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl("https://jwt.qweather.com/");
        e.Handled = true;
    }

    private void OnAiDisclosureLinkClick(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl("https://digital-strategy.ec.europa.eu/en/policies/eu-icons-labelling-ai-generated-content");
        e.Handled = true;
    }

    private void OnMitLicenseLinkClick(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl("https://github.com/Chendaqian/CornerCalendar/blob/master/LICENSE.txt");
        e.Handled = true;
    }

    private void OnCcByLicenseLinkClick(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl("https://creativecommons.org/licenses/by/4.0/deed.zh-hans");
        e.Handled = true;
    }

    private void OnQWeatherIconsLinkClick(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl("https://icons.qweather.com/");
        e.Handled = true;
    }

    private void OnBuiltInIcsLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is Hyperlink { DataContext: BuiltInIcsSource source })
            OpenExternalUrl(source.Url);

        e.Handled = true;
    }

    private static void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    /// <summary>
    /// 添加本地 ICS 文件
    /// </summary>
    private void OnAddIcsUrl(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new()
        {
            Title = "选择 ICS 日历文件",
            Filter = "ICS 日历文件 (*.ics)|*.ics|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true)
            return;

        string path = Path.GetFullPath(dialog.FileName);
        if (_icsUrls.Any(item => string.Equals(item.FullUrl, path, StringComparison.OrdinalIgnoreCase)))
            return;

        int index = _icsUrls.Count;
        _icsUrls.Add(new IcsUrlItem
        {
            Index = index,
            FullUrl = path,
            DisplayUrl = ShortenSource(path),
            Color = SubscriptionColors[index % SubscriptionColors.Length]
        });
        _selectedIcsUrl = _icsUrls[^1];
        RefreshIcsUrlList();
    }

    /// <summary>
    /// 删除 ICS URL
    /// </summary>
    private void OnRemoveIcsUrl(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is int idx)
        {
            IcsUrlItem? item = _icsUrls.FirstOrDefault(u => u.Index == idx);
            if (item != null)
            {
                if (ReferenceEquals(_selectedIcsUrl, item))
                    _selectedIcsUrl = null;
                _icsUrls.Remove(item);
                // 重新编号和分配颜色
                for (int i = 0; i < _icsUrls.Count; i++)
                {
                    _icsUrls[i].Index = i;
                    _icsUrls[i].Color = SubscriptionColors[i % SubscriptionColors.Length];
                }
                RefreshIcsUrlList();
            }
        }
    }

    private void RefreshRssSubscriptionList()
    {
        RssSubscriptionCountText.Text = $"{_rssSubscriptions.Count} / {RssNewsService.MaxSubscriptions}";
        RssSubscriptionEmptyText.Visibility = _rssSubscriptions.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        AddRssSubscriptionButton.IsEnabled = _rssSubscriptions.Count < RssNewsService.MaxSubscriptions;
    }

    private void OnAddRssSubscription(object sender, RoutedEventArgs e)
    {
        if (_rssSubscriptions.Count >= RssNewsService.MaxSubscriptions)
        {
            MessageBox.Show($"最多添加 {RssNewsService.MaxSubscriptions} 个新闻订阅源", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!RssSubscription.TryNormalizeUrl(NewRssUrlTextBox.Text, out string normalizedUrl))
        {
            MessageBox.Show("请输入有效的 RSS 或 Atom 订阅地址（以 http:// 或 https:// 开头）", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_rssSubscriptions.Any(item =>
                string.Equals(item.Url, normalizedUrl, StringComparison.Ordinal)))
        {
            MessageBox.Show("该订阅地址已存在", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _rssSubscriptions.Add(new RssSubscriptionItem
        {
            Url = normalizedUrl,
            Alias = NewRssAliasTextBox.Text.Trim()
        });
        RefreshRssSubscriptionList();
        NewRssUrlTextBox.Text = "";
        NewRssAliasTextBox.Text = "";
        NewRssUrlTextBox.Focus();
    }

    private void OnRemoveRssSubscription(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is RssSubscriptionItem item)
        {
            _rssSubscriptions.Remove(item);
            RefreshRssSubscriptionList();
        }
    }

    private void UpdateFontSizeLabel()
    {
        int idx = (int)FontSizeSlider.Value + 2; // -2..2 → 0..4
        FontSizeLabel.Text = FontSizeLabels[idx];
    }

    private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized)
            return;

        if (SettingsCategoryList.SelectedIndex == 2 && !SenScheduleFeatureGate.IsUnlocked)
        {
            SettingsCategoryList.SelectedIndex = 3;
            return;
        }

        UpdateCategoryVisibility();
    }

    private void OnSettingsTitleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _settingsTitleClickCount++;
        if (_settingsTitleClickCount < SenScheduleUnlockClickCount)
            return;

        _settingsTitleClickCount = 0;
        bool unlocked = SenScheduleFeatureGate.Toggle();
        if (unlocked)
        {
            SenScheduleCategoryItem.Visibility = Visibility.Visible;
            SettingsCategoryList.SelectedIndex = 2;
            SettingsCategoryList.ScrollIntoView(SenScheduleCategoryItem);
        }
        else
        {
            if (SettingsCategoryList.SelectedIndex == 2)
                SettingsCategoryList.SelectedIndex = 3;
            SenScheduleCategoryItem.Visibility = Visibility.Collapsed;
        }

        App.RefreshCalendarSettings();
    }

    private void OnSettingsCategoryMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (SettingsCategoryList.Items.Count == 0)
            return;

        int direction = e.Delta < 0 ? 1 : -1;
        int nextIndex = Math.Clamp(
            SettingsCategoryList.SelectedIndex + direction,
            0,
            SettingsCategoryList.Items.Count - 1);
        if (!SenScheduleFeatureGate.IsUnlocked && nextIndex == 2)
            nextIndex = Math.Clamp(nextIndex + direction, 0, SettingsCategoryList.Items.Count - 1);
        if (nextIndex != SettingsCategoryList.SelectedIndex)
            SettingsCategoryList.SelectedIndex = nextIndex;

        e.Handled = true;
    }

    private void UpdateCategoryVisibility()
    {
        int selectedIndex = SettingsCategoryList?.SelectedIndex ?? 0;
        bool senScheduleVisible = SenScheduleFeatureGate.IsUnlocked;
        if (!senScheduleVisible && selectedIndex == 2)
        {
            if (SettingsCategoryList != null)
                SettingsCategoryList.SelectedIndex = 3;
            return;
        }

        GeneralPanel.Visibility = selectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        CalendarPanel.Visibility = selectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        SenPanel.Visibility = selectedIndex == 2 && senScheduleVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        HolidayPanel.Visibility = selectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        WeatherPanel.Visibility = selectedIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
        NewsPanel.Visibility = selectedIndex == 5 ? Visibility.Visible : Visibility.Collapsed;
        HistoryPanel.Visibility = selectedIndex == 6 ? Visibility.Visible : Visibility.Collapsed;
        RunnerPanel.Visibility = selectedIndex == 7 ? Visibility.Visible : Visibility.Collapsed;
        AboutPanel.Visibility = selectedIndex == 8 ? Visibility.Visible : Visibility.Collapsed;

        // 跑者预览动画仅在该分类可见时运行
        if (selectedIndex == 7)
            StartRunnerPreview();
        else
            StopRunnerPreview();
    }

    /// <summary>
    /// 跑者预览卡片：帧缓存、预览图与选中态载体
    /// </summary>
    private sealed class RunnerCardItem
    {
        internal RunnerInfo Runner { get; }
        internal IReadOnlyList<BitmapImage> Frames { get; }
        internal Border Card { get; }
        internal Image Preview { get; }
        internal int FrameIndex { get; set; }

        internal RunnerCardItem(
            RunnerInfo runner,
            IReadOnlyList<BitmapImage> frames,
            Border card,
            Image preview)
        {
            Runner = runner;
            Frames = frames;
            Card = card;
            Preview = preview;
        }
    }

    private const int RunnerPreviewIntervalMs = 200;

    private readonly List<RunnerCardItem> _runnerCards = new(40);
    private DispatcherTimer? _runnerPreviewTimer;
    private RunnerCardItem? _selectedRunnerCard;
    private bool _showRunnerInTray = true;

    /// <summary>
    /// 构建跑者预览画廊：每个跑者一张卡片（动画预览 + 显示名 + 选中态边框）。
    /// </summary>
    private void InitializeRunnerGallery()
    {
        IReadOnlyList<RunnerInfo> runners = RunnerLibrary.EnumerateRunners();
        foreach (RunnerInfo runner in runners)
        {
            List<BitmapImage> frames = new(runner.FramePaths.Count);
            foreach (string path in runner.FramePaths)
            {
                BitmapImage? frame = TryLoadFrameImage(path);
                if (frame != null)
                    frames.Add(frame);
            }
            if (frames.Count == 0)
                continue;

            Image preview = new()
            {
                Height = 36,
                Stretch = Stretch.Uniform,
                Source = frames[0]
            };
            TextBlock nameLabel = new()
            {
                Text = runner.DisplayName,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            };
            nameLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            nameLabel.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeFootnote");
            StackPanel content = new()
            {
                Width = 120,
                Margin = new Thickness(10, 8, 10, 8)
            };
            content.Children.Add(preview);
            content.Children.Add(nameLabel);
            Border card = new()
            {
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(0, 0, 10, 10),
                Cursor = Cursors.Hand,
                Child = content
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "SeparatorBrush");

            RunnerCardItem item = new(runner, frames, card, preview);
            card.MouseLeftButtonUp += (_, _) => SelectRunnerCard(item);
            _runnerCards.Add(item);
            RunnerGallery.Items.Add(card);
        }
    }

    private static BitmapImage? TryLoadFrameImage(string path)
    {
        try
        {
            BitmapImage image = new();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CornerCalendar: 跑者帧 '{path}' 加载失败：{ex.Message}");
            return null;
        }
    }

    private void SelectRunnerCard(RunnerCardItem card)
    {
        if (ReferenceEquals(_selectedRunnerCard, card))
            return;

        if (_selectedRunnerCard != null)
            _selectedRunnerCard.Card.SetResourceReference(Border.BorderBrushProperty, "SeparatorBrush");
        _selectedRunnerCard = card;
        card.Card.SetResourceReference(Border.BorderBrushProperty, "TodayAccentBrush");
    }

    private void SelectRunnerCardByName(string? runnerName)
    {
        RunnerCardItem? card = _runnerCards.FirstOrDefault(item =>
                string.Equals(item.Runner.Name, runnerName, StringComparison.OrdinalIgnoreCase))
            ?? _runnerCards.FirstOrDefault(item =>
                string.Equals(item.Runner.Name, RunnerLibrary.DefaultRunnerName, StringComparison.OrdinalIgnoreCase))
            ?? _runnerCards.FirstOrDefault();
        if (card != null)
            SelectRunnerCard(card);
    }

    private void OnToggleRunnerVisibility(object sender, RoutedEventArgs e)
    {
        _showRunnerInTray = RunnerVisibilityToggleButton.IsChecked == true;
        _settings.ShowRunnerInTray = _showRunnerInTray;
        _settings.Save();
        App.ApplyRunnerSettings();
        UpdateRunnerVisibilityButton();
    }

    private void UpdateRunnerVisibilityButton()
    {
        RunnerVisibilityToggleButton.IsChecked = _showRunnerInTray;
        RunnerVisibilityToggleButton.ToolTip = _showRunnerInTray
            ? "关闭后托盘改为显示默认图标"
            : "开启后在托盘显示跑者动画，帧速随 CPU 负载变化";
    }

    private void StartRunnerPreview()
    {
        if (_runnerCards.Count == 0)
            return;

        if (_runnerPreviewTimer == null)
        {
            _runnerPreviewTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(RunnerPreviewIntervalMs)
            };
            _runnerPreviewTimer.Tick += OnRunnerPreviewTick;
        }
        _runnerPreviewTimer.Start();
    }

    private void StopRunnerPreview()
        => _runnerPreviewTimer?.Stop();

    private void OnRunnerPreviewTick(object? sender, EventArgs e)
    {
        foreach (RunnerCardItem card in _runnerCards)
        {
            card.FrameIndex = (card.FrameIndex + 1) % card.Frames.Count;
            card.Preview.Source = card.Frames[card.FrameIndex];
        }
    }

    private async Task LoadHolidayFiltersAsync()
    {
        try
        {
            using ChinaCalendarService service = new(_settings.IcsRefreshMinutes);
            DateTime start = new(DateTime.Today.Year, 1, 1);
            List<CalendarEvent> events = await service.GetEventsAsync(start, start.AddYears(2));
            IReadOnlyList<HolidayFilterOption> options = BuildHolidayFilterOptions(events);
            HashSet<string> hiddenNames = (_settings.HiddenHolidayNames ?? new List<string>())
                .Select(CalendarEventFilter.NormalizeName)
                .ToHashSet(StringComparer.Ordinal);

            _holidayFilterOptions.Clear();
            foreach (HolidayFilterOption option in options)
            {
                option.IsEnabled = !hiddenNames.Contains(option.Name);
                _holidayFilterOptions.Add(option);
            }

            GregorianHolidayList.ItemsSource = _holidayFilterOptions
                .Where(option => option.Category == HolidayFilterCategory.Gregorian)
                .ToList();
            LunarHolidayList.ItemsSource = _holidayFilterOptions
                .Where(option => option.Category == HolidayFilterCategory.Lunar)
                .ToList();
            DynamicHolidayList.ItemsSource = _holidayFilterOptions
                .Where(option => option.Category == HolidayFilterCategory.Dynamic)
                .ToList();

            _holidayFiltersLoaded = true;
            HolidayFilterLoadingText.Visibility = Visibility.Collapsed;
            bool isEmpty = options.Count == 0;
            HolidayFilterTabs.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
            RefreshHolidayFilterLists();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CornerCalendar: Failed to load holiday filter options: {ex.Message}");
            HolidayFilterLoadingText.Text = "节日列表加载失败";
            HolidayFilterEmptyText.Visibility = Visibility.Visible;
        }
    }

    private static IReadOnlyList<HolidayFilterOption> BuildHolidayFilterOptions(
        IEnumerable<CalendarEvent> events)
    {
        Dictionary<string, List<CalendarEvent>> groups = new(StringComparer.Ordinal);
        foreach (CalendarEvent calendarEvent in events)
        {
            string name = CalendarEventFilter.NormalizeName(calendarEvent.Title);
            if (name.Length == 0)
                continue;

            if (!groups.TryGetValue(name, out List<CalendarEvent>? group))
            {
                group = new List<CalendarEvent>();
                groups[name] = group;
            }

            group.Add(calendarEvent);
        }

        return groups
            .Select(pair => CreateHolidayFilterOption(pair.Key, pair.Value))
            .OrderBy(option => option.SortDate)
            .ThenBy(option => option.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static HolidayFilterOption CreateHolidayFilterOption(
        string name,
        IReadOnlyList<CalendarEvent> events)
    {
        HolidayFilterCategory category = ClassifyHoliday(events);
        CalendarEvent firstEvent = events.OrderBy(calendarEvent => calendarEvent.StartTime).First();
        string timeText = BuildTimeText(category, events, firstEvent);
        string detailText = events
            .Select(calendarEvent => CleanRule(calendarEvent.Description))
            .FirstOrDefault(value => value.Length > 0)
            ?? string.Empty;

        return new HolidayFilterOption
        {
            Name = name,
            TimeText = timeText,
            DetailText = detailText,
            SortDate = firstEvent.StartTime.Date,
            Category = category
        };
    }

    private static string BuildTimeText(
        HolidayFilterCategory category,
        IReadOnlyList<CalendarEvent> events,
        CalendarEvent firstEvent)
    {
        if (category == HolidayFilterCategory.Gregorian)
            return $"{firstEvent.StartTime.Month}月{firstEvent.StartTime.Day}日";

        string timeText = events
            .Select(calendarEvent => CleanRule(calendarEvent.Description))
            .FirstOrDefault(value => value.Length > 0)
            ?? (category == HolidayFilterCategory.Lunar ? "农历日期" : "动态日期");

        if (timeText.StartsWith("每年", StringComparison.Ordinal))
            timeText = timeText[2..].TrimStart();

        int separatorIndex = timeText.IndexOfAny(['（', '(', '，', ',', '。', '；', ';']);
        if (separatorIndex > 0)
            timeText = timeText[..separatorIndex].TrimEnd();

        if (category == HolidayFilterCategory.Lunar
            && !timeText.StartsWith("农历", StringComparison.Ordinal))
        {
            timeText = "农历" + timeText;
        }

        return timeText.Length <= 18 ? timeText : $"{timeText[..18]}...";
    }

    private static HolidayFilterCategory ClassifyHoliday(
        IReadOnlyList<CalendarEvent> events)
    {
        if (events.Any(calendarEvent =>
                string.Equals(calendarEvent.CalendarName, "中国日历-二十四节气", StringComparison.Ordinal)))
        {
            return HolidayFilterCategory.Dynamic;
        }

        if (events.Any(calendarEvent => IsLunarDescription(calendarEvent.Description)))
            return HolidayFilterCategory.Lunar;

        if (events.Any(calendarEvent => IsDynamicDescription(calendarEvent.Description))
            || events.Select(calendarEvent => (calendarEvent.StartTime.Month, calendarEvent.StartTime.Day))
                .Distinct()
                .Count() > 1)
        {
            return HolidayFilterCategory.Dynamic;
        }

        return HolidayFilterCategory.Gregorian;
    }

    private static bool IsLunarDescription(string? description)
        => description is not null
            && (description.Contains("农历", StringComparison.Ordinal)
                || description.Contains("正月", StringComparison.Ordinal)
                || description.Contains("腊月", StringComparison.Ordinal));

    private static bool IsDynamicDescription(string? description)
        => description is not null
            && (description.Contains("星期", StringComparison.Ordinal)
                || description.Contains("节气", StringComparison.Ordinal)
                || description.Contains("第", StringComparison.Ordinal));

    private static string CleanRule(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return string.Empty;

        return description
            .Replace("\\r", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("\\n", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();
    }

    private void OnHolidaySearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (HolidaySearchPlaceholder != null)
        {
            HolidaySearchPlaceholder.Visibility = string.IsNullOrEmpty(HolidaySearchTextBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        if (_holidayFiltersLoaded)
            RefreshHolidayFilterLists();
    }

    private void OnHolidayFilterTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_holidayFiltersLoaded)
        {
            double settingsScrollOffset = SettingsContentScrollViewer.VerticalOffset;
            RefreshHolidayFilterLists();
            ResetHolidayScrollViewers();
            _ = ResetHolidayScrollViewersAsync();
            _ = RestoreSettingsScrollAsync(settingsScrollOffset);
        }
    }

    private void OnHolidayDetailModeChanged(object sender, RoutedEventArgs e)
    {
        _holidayDetailMode = HolidayDetailToggle.IsChecked == true;
        if (_holidayFiltersLoaded)
        {
            RefreshHolidayFilterLists();
            ResetHolidayScrollViewers();
            _ = ResetHolidayScrollViewersAsync();
        }
    }

    private void OnHolidayScrollViewerLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ScrollViewer scrollViewer)
            ResetHolidayScrollViewer(scrollViewer);
    }

    private void OnHolidayScrollViewerIsVisibleChanged(
        object sender,
        DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is ScrollViewer scrollViewer)
        {
            ResetHolidayScrollViewer(scrollViewer);
            _ = ResetHolidayScrollViewerAsync(scrollViewer);
        }
    }

    private void ResetHolidayScrollViewers()
    {
        ResetHolidayScrollViewer(GregorianHolidayScrollViewer);
        ResetHolidayScrollViewer(LunarHolidayScrollViewer);
        ResetHolidayScrollViewer(DynamicHolidayScrollViewer);
    }

    private async Task ResetHolidayScrollViewersAsync()
    {
        await Dispatcher.InvokeAsync(
            ResetHolidayScrollViewers,
            DispatcherPriority.Render);
        await Dispatcher.InvokeAsync(
            ResetHolidayScrollViewers,
            DispatcherPriority.ContextIdle);
    }

    private async Task RestoreSettingsScrollAsync(double offset)
    {
        await Dispatcher.InvokeAsync(
            () => SettingsContentScrollViewer.ScrollToVerticalOffset(offset),
            DispatcherPriority.Render);
        await Dispatcher.InvokeAsync(
            () => SettingsContentScrollViewer.ScrollToVerticalOffset(offset),
            DispatcherPriority.ContextIdle);
    }

    private async Task ResetHolidayScrollViewerAsync(ScrollViewer scrollViewer)
    {
        await Dispatcher.InvokeAsync(
            () => ResetHolidayScrollViewer(scrollViewer),
            DispatcherPriority.ContextIdle);
    }

    private static void ResetHolidayScrollViewer(ScrollViewer scrollViewer)
    {
        scrollViewer.ScrollToTop();
        scrollViewer.ScrollToVerticalOffset(0);
    }

    private void RefreshHolidayFilterLists()
    {
        HolidayFilterCategory category = HolidayFilterTabs.SelectedIndex switch
        {
            1 => HolidayFilterCategory.Lunar,
            2 => HolidayFilterCategory.Dynamic,
            _ => HolidayFilterCategory.Gregorian
        };
        string query = HolidaySearchTextBox.Text.Trim();
        List<HolidayFilterOption> visibleOptions = _holidayFilterOptions
            .Where(option => option.Category == category)
            .Where(option => query.Length == 0
                || option.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || option.TimeText.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(option => option.SortDate)
            .ThenBy(option => option.Name, StringComparer.Ordinal)
            .ToList();
        DataTemplate itemTemplate = (DataTemplate)FindResource(
            _holidayDetailMode
                ? "HolidayFilterDetailItemTemplate"
                : "HolidayFilterBriefItemTemplate");

        switch (category)
        {
            case HolidayFilterCategory.Gregorian:
                GregorianHolidayList.ItemTemplate = itemTemplate;
                GregorianHolidayList.ItemsSource = visibleOptions;
                break;

            case HolidayFilterCategory.Lunar:
                LunarHolidayList.ItemTemplate = itemTemplate;
                LunarHolidayList.ItemsSource = visibleOptions;
                break;

            case HolidayFilterCategory.Dynamic:
                DynamicHolidayList.ItemTemplate = itemTemplate;
                DynamicHolidayList.ItemsSource = visibleOptions;
                break;
        }

        HolidayFilterEmptyText.Text = query.Length == 0
            ? "暂无可配置的节日"
            : "没有找到相关节日";
        HolidayFilterEmptyText.Visibility = visibleOptions.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        UpdateStatusText.Text = "正在检查最新版本...";
        _ = CheckForUpdatesAsync();
    }

    private async Task CheckForUpdatesAsync()
    {
        try
        {
            // 手动检查不受“跳过此版本”影响，被跳过的版本仍可在这里看到。
            UpdateInfo? update = await UpdateCheckService.CheckAsync(CancellationToken.None);
            if (!IsVisible)
                return;

            if (update == null)
            {
                UpdateStatusText.Text = "检查更新失败，请检查网络连接。";
                ShowUpdatePrompt("检查更新失败", "未能获取最新版本信息，请稍后重试。");
                return;
            }

            string latestTag = update.Tag;
            string currentVersion = UpdateCheckService.CurrentVersion;

            if (!UpdateCheckService.IsNewer(latestTag, currentVersion))
            {
                UpdateStatusText.Text = $"当前版本 v{currentVersion} 已是最新版本。";
                ShowUpdatePrompt("已是最新版本", UpdateStatusText.Text);
            }
            else
            {
                UpdateStatusText.Text = $"当前版本 v{currentVersion}，最新版本 {latestTag}。";
                ShowReleasePrompt(latestTag, update.ReleaseUrl);
            }
        }
        catch (Exception ex)
        {
            ErrorLog.Write("CheckForUpdates", ex);
            UpdateStatusText.Text = "检查更新失败，请检查网络连接。";
            if (IsVisible)
                ShowUpdatePrompt("检查更新失败", "暂时无法获取最新版本，请检查网络连接后重试。也可以通过关于页的链接打开 GitHub Releases。");
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private bool? ShowUpdatePrompt(string title, string message, bool canOpenRelease = false)
    {
        UpdatePromptWindow prompt = new(title, message, canOpenRelease) { Owner = this };

        return prompt.ShowDialog();
    }

    private void ShowReleasePrompt(string latestTag, string releaseUrl)
    {
        if (ShowUpdatePrompt("发现新版本",
            $"当前版本 v{UpdateCheckService.CurrentVersion}\n最新版本 {latestTag}\n\n打开 GitHub Releases 查看更新内容并下载新版本。", true) == true)
            OpenExternalUrl(releaseUrl);
    }

    private void RefreshWeatherLocationList()
    {
        if (WeatherLocationList == null)
            return;

        WeatherLocationList.ItemsSource = null;
        WeatherLocationList.ItemsSource = _weatherLocations;
    }

    private void OnWeatherProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateWeatherProviderPanels();
    }

    /// <summary>
    /// 只显示当前数据源需要的配置项，避免把和风天气凭据和 Open-Meteo 地址混在一起。
    /// </summary>
    private void UpdateWeatherProviderPanels()
    {
        if (OpenMeteoSettingsPanel == null
            || QWeatherSettingsPanel == null
            || WeatherProviderDescriptionText == null)
        {
            return;
        }

        bool useQWeather = WeatherProviderCombo.SelectedIndex == 1;
        OpenMeteoSettingsPanel.Visibility = useQWeather ? Visibility.Collapsed : Visibility.Visible;
        QWeatherSettingsPanel.Visibility = useQWeather ? Visibility.Visible : Visibility.Collapsed;
        WeatherProviderDescriptionText.Text = useQWeather
            ? "和风天气使用 JWT（EdDSA）认证，请求会携带短期令牌；需要 API Host 与 JWT 凭据。"
            : "Open-Meteo 免费且无需密钥，可直接使用；也可替换为兼容其接口格式的服务地址。";
    }

    private void OnAddWeatherLocation(object sender, RoutedEventArgs e)
    {
        string city = NewWeatherCityTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(city))
        {
            MessageBox.Show("请输入城市名称", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _weatherLocations.Add(new WeatherLocationItem
        {
            Index = _weatherLocations.Count,
            City = city
        });
        NewWeatherCityTextBox.Text = "";
        RefreshWeatherLocationList();
    }

    private void OnRemoveWeatherLocation(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not int index)
            return;

        WeatherLocationItem? item = _weatherLocations.FirstOrDefault(location => location.Index == index);
        if (item == null)
            return;

        _weatherLocations.Remove(item);
        if (_weatherLocations.Count == 0)
        {
            _weatherLocations.Add(new WeatherLocationItem { Index = 0, City = "" });
        }

        NormalizeWeatherLocationIndices();
        RefreshWeatherLocationList();
    }

    private void OnWeatherDragHandleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement handle
            || handle.DataContext is not WeatherLocationItem item)
        {
            return;
        }

        _weatherDragItem = item;
        _weatherDragStartPoint = e.GetPosition(null);
        handle.CaptureMouse();
        e.Handled = true;
    }

    private void OnWeatherDragHandleMouseMove(object sender, MouseEventArgs e)
    {
        if (_weatherDragItem == null || e.LeftButton != MouseButtonState.Pressed)
            return;

        Point currentPoint = e.GetPosition(null);
        if (Math.Abs(currentPoint.X - _weatherDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(currentPoint.Y - _weatherDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (sender is not UIElement handle)
            return;

        WeatherLocationItem item = _weatherDragItem;
        _weatherDragItem = null;
        if (handle.IsMouseCaptured)
            handle.ReleaseMouseCapture();

        DataObject dragData = new(typeof(WeatherLocationItem), item);
        DragDrop.DoDragDrop(handle, dragData, DragDropEffects.Move);
        e.Handled = true;
    }

    private void OnWeatherLocationDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(typeof(WeatherLocationItem)))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void OnWeatherLocationDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(WeatherLocationItem)) is not WeatherLocationItem source
            || sender is not FrameworkElement targetElement
            || targetElement.DataContext is not WeatherLocationItem target
            || ReferenceEquals(source, target))
        {
            return;
        }

        int sourceIndex = _weatherLocations.IndexOf(source);
        int targetIndex = _weatherLocations.IndexOf(target);
        if (sourceIndex < 0 || targetIndex < 0)
            return;

        _weatherLocations.RemoveAt(sourceIndex);
        if (sourceIndex < targetIndex)
            targetIndex--;

        _weatherLocations.Insert(targetIndex, source);
        NormalizeWeatherLocationIndices();
        RefreshWeatherLocationList();
        e.Handled = true;
    }

    private void NormalizeWeatherLocationIndices()
    {
        for (int i = 0; i < _weatherLocations.Count; i++)
            _weatherLocations[i].Index = i;
    }

    private void OnApply(object sender, RoutedEventArgs e)
    {
        SaveSettings(closeWindow: false);
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        SaveSettings(closeWindow: true);
    }

    /// <summary>
    /// 从 UI 控件收集值并保存。
    /// </summary>
    private void SaveSettings(bool closeWindow)
    {
        if (!int.TryParse(PopupOpenDurationBox.Text.Trim(), out int popupOpenMilliseconds)
            || popupOpenMilliseconds < 0 || popupOpenMilliseconds > 2000)
        {
            SettingsCategoryList.SelectedIndex = 0;
            PopupOpenDurationBox.BringIntoView();
            PopupOpenDurationBox.Focus();
            MessageBox.Show("打开动画时长请输入 0～2000 之间的整数，单位为毫秒。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!int.TryParse(PopupCloseDurationBox.Text.Trim(), out int popupCloseMilliseconds)
            || popupCloseMilliseconds < 0 || popupCloseMilliseconds > 2000)
        {
            SettingsCategoryList.SelectedIndex = 0;
            PopupCloseDurationBox.BringIntoView();
            PopupCloseDurationBox.Focus();
            MessageBox.Show("收起动画时长请输入 0～2000 之间的整数，单位为毫秒。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool validClockFormat = UpdateClockPreview();
        if (!validClockFormat && ClockDisplayModeCombo.SelectedIndex != (int)TaskbarClockDisplayMode.System)
        {
            SettingsCategoryList.SelectedIndex = 0;
            ClockFormatBox.Focus();
            ClockFormatBox.BringIntoView();
            return;
        }

        bool weatherEnabled = WeatherEnabledToggle.IsChecked == true;
        WeatherProviderKind weatherProvider = WeatherProviderCombo.SelectedIndex == 1
            ? WeatherProviderKind.QWeather
            : WeatherProviderKind.OpenMeteo;
        string weatherApiUrl = WeatherApiUrlTextBox.Text.Trim();
        string qweatherApiHost = QWeatherApiHostTextBox.Text.Trim();
        string qweatherDeveloperId = QWeatherDeveloperIdTextBox.Text.Trim();
        string qweatherProjectId = QWeatherProjectIdTextBox.Text.Trim();
        string qweatherKeyId = QWeatherKeyIdTextBox.Text.Trim();
        string qweatherPrivateKey = QWeatherPrivateKeyTextBox.Text.Trim();

        if (weatherEnabled && weatherProvider == WeatherProviderKind.OpenMeteo)
        {
            if (!Uri.TryCreate(weatherApiUrl, UriKind.Absolute, out Uri? weatherUri)
                || (weatherUri.Scheme != Uri.UriSchemeHttp
                    && weatherUri.Scheme != Uri.UriSchemeHttps))
            {
                MessageBox.Show("请输入有效的 HTTP/HTTPS 天气服务地址", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
        }
        else if (weatherEnabled)
        {
            if (!QWeatherWeatherProvider.TryNormalizeApiHost(qweatherApiHost, out qweatherApiHost))
            {
                MessageBox.Show("请输入有效的和风天气 API Host，例如 xxxx.qweatherapi.com", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (string.IsNullOrWhiteSpace(qweatherDeveloperId)
                || string.IsNullOrWhiteSpace(qweatherProjectId)
                || string.IsNullOrWhiteSpace(qweatherKeyId)
                || string.IsNullOrWhiteSpace(qweatherPrivateKey))
            {
                MessageBox.Show("请填写和风天气的开发者 ID、项目 ID、凭据 ID 和私钥", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!QWeatherJwt.TryValidatePrivateKey(qweatherPrivateKey, out string keyError))
            {
                MessageBox.Show($"无法解析私钥：{keyError}", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
        }

        SettingsChanges changes = new(_settings);
        bool rssNewsToolTipsChanged = _settings.ShowRssNewsToolTips != (RssNewsToolTipsToggle.IsChecked == true);
        bool startupChanged = _settings.AutoStartup != (AutoStartupCheckBox.IsChecked == true);

        // #1 颜色主题
        _settings.ThemeMode = (ThemeMode)ThemeComboBox.SelectedIndex;

        // #2 字体大小
        _settings.FontSizeOffset = (int)FontSizeSlider.Value;
        _settings.PopupAnimationEnabled = PopupAnimationToggle.IsChecked == true;
        _settings.PopupOpenAnimationMilliseconds = popupOpenMilliseconds;
        _settings.PopupCloseAnimationMilliseconds = popupCloseMilliseconds;

        // #3 开机自启动
        _settings.AutoStartup = AutoStartupCheckBox.IsChecked == true;
        if (startupChanged || StartupHelper.IsEnabled() != _settings.AutoStartup)
            ApplyAutoStartup(_settings.AutoStartup);

        _settings.IcsUrls = _icsUrls.Select(u => u.FullUrl).ToList();
        _settings.IcsAliases = _icsUrls.Select(u => u.Alias ?? "").ToList();
        _settings.IcsRefreshMinutes = IcsRefreshValues[IcsRefreshCombo.SelectedIndex];
        _settings.SenScheduleEnabled = SenScheduleEnabledCheckBox.IsChecked == true;
        if (_resetShowSenSchedule.HasValue)
        {
            _settings.ShowSenSchedule = _resetShowSenSchedule.Value;
            _resetShowSenSchedule = null;
        }
        if (_resetSkippedUpdateVersion != null)
        {
            _settings.SkippedUpdateVersion = _resetSkippedUpdateVersion;
            _resetSkippedUpdateVersion = null;
        }
        _settings.ShowSenPhaseCircles = SenPhaseCircleCheckBox.IsChecked == true;
        _settings.SenOnlineUrl = SenOnlineUrlTextBox.Text.Trim();
        _settings.SenSchedules = _senSchedules.ToList();
        if (_holidayFiltersLoaded)
        {
            _settings.HiddenHolidayNames = _holidayFilterOptions
                .Where(option => !option.IsEnabled)
                .Select(option => option.Name)
                .ToList();
        }
        _settings.WeatherEnabled = weatherEnabled;
        _settings.WeatherProvider = weatherProvider;
        _settings.WeatherApiUrl = weatherApiUrl;
        _settings.QWeatherApiHost = qweatherApiHost;
        _settings.QWeatherDeveloperId = qweatherDeveloperId;
        _settings.QWeatherProjectId = qweatherProjectId;
        _settings.QWeatherKeyId = qweatherKeyId;
        _settings.QWeatherPrivateKey = qweatherPrivateKey;
        _settings.WeatherRefreshMinutes = WeatherRefreshValues[WeatherRefreshCombo.SelectedIndex];
        _settings.WeatherLocations = _weatherLocations
            .Select(location => location.City.Trim())
            .ToList();
        _settings.RssSubscriptions = _rssSubscriptions
            .Select(item => new RssSubscription
            {
                Url = item.Url.Trim(),
                Alias = item.Alias?.Trim() ?? ""
            })
            .ToList();
        _settings.ShowRssNewsToolTips = RssNewsToolTipsToggle.IsChecked == true;
        _settings.RssRefreshMinutes = RssRefreshCombo.SelectedValue is int minutes
            ? minutes
            : RssNewsService.DefaultRefreshMinutes;

        _settings.ShowHistoryToday = ShowHistoryTodayCheckBox.IsChecked == true;
        _settings.HistoryCategories = new[]
        {
            (Enabled: HistoryEventsCheckBox.IsChecked == true, Category: "事件"),
            (Enabled: HistoryBirthsCheckBox.IsChecked == true, Category: "出生"),
            (Enabled: HistoryDeathsCheckBox.IsChecked == true, Category: "逝世")
        }.Where(item => item.Enabled).Select(item => item.Category).ToList();
        _settings.HistoryMaxItems = HistoryMaxItemsCombo.SelectedIndex switch
        {
            0 => 5,
            2 => 20,
            3 => 0,
            _ => 10
        };
        _settings.HistoryMinYear = HistoryMinYearCombo.SelectedIndex switch
        {
            0 => 0,
            2 => 1800,
            _ => 1900
        };

        // #5 近期事件天数
        _settings.UpcomingDays = UpcomingDaysCombo.SelectedIndex switch
        {
            0 => 1,
            2 => 7,
            _ => 3
        };

        // #6 周起始日
        _settings.WeekStartDay = WeekStartCombo.SelectedIndex == 1
            ? WeekStartDay.Monday
            : WeekStartDay.Sunday;
        _settings.ShowWeekNumbers = ShowWeekNumbersCheckBox.IsChecked == true;
        _settings.TaskbarClockTakeover = TaskbarClockTakeoverCheckBox.IsChecked == true;
        _settings.TaskbarClockDisplayMode = (TaskbarClockDisplayMode)ClockDisplayModeCombo.SelectedIndex;
        _settings.TaskbarClockReplaceText = _settings.TaskbarClockDisplayMode != TaskbarClockDisplayMode.System;
        foreach (ClockMonitorOption option in _clockMonitors)
            _clockMonitorFormats[option.Id] = option.FormatIndex switch
            {
                1 => TaskbarClockMonitorMode.System,
                2 => TaskbarClockMonitorMode.Hidden,
                _ => TaskbarClockMonitorMode.Custom
            };
        _settings.TaskbarClockMonitorModes = new(_clockMonitorFormats, StringComparer.OrdinalIgnoreCase);
        if (validClockFormat)
            _settings.TaskbarClockFormat = ClockFormatBox.Text;

        // 托盘跑者
        if (_selectedRunnerCard != null)
            _settings.RunnerName = _selectedRunnerCard.Runner.Name;
        _settings.ShowRunnerInTray = _showRunnerInTray;

        bool autoCheckUpdatesChanged = _settings.AutoCheckUpdates != (AutoCheckUpdatesToggle.IsChecked == true);
        _settings.AutoCheckUpdates = AutoCheckUpdatesToggle.IsChecked == true;

        // 持久化
        _settings.Save();
        if (autoCheckUpdatesChanged)
            App.ApplyUpdateCheckSettings();
        if (changes.Runner)
            App.ApplyRunnerSettings();
        if (changes.Clock)
            App.ApplyTaskbarClockSettings();
        if (changes.Theme)
            ThemeHelper.ApplyTheme(_settings.ThemeMode);
        bool calendarChanged = changes.Calendar;
        if (changes.Appearance || calendarChanged)
            App.RefreshCalendarSettings(calendarChanged, changes.Subscriptions);
        if (changes.Weather)
            App.RefreshWeatherSettings();
        if (changes.RssNews)
            App.RefreshRssNewsSettings();
        if (rssNewsToolTipsChanged)
            App.ApplyRssNewsToolTipSettings();

        if (closeWindow)
            Close();
    }

    /// <summary>
    /// 恢复默认值
    /// </summary>
    private void OnResetDefaults(object sender, RoutedEventArgs e)
    {
        MessageBoxResult result = MessageBox.Show(
            "确定恢复所有设置为默认值？", "恢复默认",
            MessageBoxButton.OKCancel, MessageBoxImage.Question);

        if (result != MessageBoxResult.OK) return;

        AppSettings defaults = AppSettings.CreateDefaults();

        ThemeComboBox.SelectedIndex = (int)defaults.ThemeMode;
        FontSizeSlider.Value = defaults.FontSizeOffset;
        PopupAnimationToggle.IsChecked = defaults.PopupAnimationEnabled;
        PopupOpenDurationBox.Text = defaults.PopupOpenAnimationMilliseconds.ToString();
        PopupCloseDurationBox.Text = defaults.PopupCloseAnimationMilliseconds.ToString();
        AutoStartupCheckBox.IsChecked = defaults.AutoStartup;
        AutoCheckUpdatesToggle.IsChecked = defaults.AutoCheckUpdates;
        SetIcsUrlItems(defaults.IcsUrls, defaults.IcsAliases);
        IcsRefreshCombo.SelectedIndex = Array.IndexOf(IcsRefreshValues, defaults.IcsRefreshMinutes);
        SenScheduleEnabledCheckBox.IsChecked = defaults.SenScheduleEnabled;
        _resetShowSenSchedule = defaults.ShowSenSchedule;
        _resetSkippedUpdateVersion = defaults.SkippedUpdateVersion;
        SenPhaseCircleCheckBox.IsChecked = defaults.ShowSenPhaseCircles;
        SenOnlineUrlTextBox.Text = defaults.SenOnlineUrl;
        _senSchedules.Clear();
        RefreshSenScheduleList();
        foreach (HolidayFilterOption option in _holidayFilterOptions)
            option.IsEnabled = true;
        HolidayFilterTabs.SelectedIndex = 0;
        _weatherLocations.Clear();
        for (int i = 0; i < defaults.WeatherLocations.Count; i++)
        {
            _weatherLocations.Add(new WeatherLocationItem
            {
                Index = i,
                City = defaults.WeatherLocations[i]
            });
        }
        RefreshWeatherLocationList();
        NewWeatherCityTextBox.Text = "";
        WeatherEnabledToggle.IsChecked = defaults.WeatherEnabled;
        WeatherProviderCombo.SelectedIndex =
            defaults.WeatherProvider == WeatherProviderKind.QWeather ? 1 : 0;
        WeatherApiUrlTextBox.Text = defaults.WeatherApiUrl;
        QWeatherApiHostTextBox.Text = defaults.QWeatherApiHost;
        QWeatherDeveloperIdTextBox.Text = defaults.QWeatherDeveloperId;
        QWeatherProjectIdTextBox.Text = defaults.QWeatherProjectId;
        QWeatherKeyIdTextBox.Text = defaults.QWeatherKeyId;
        QWeatherPrivateKeyTextBox.Text = defaults.QWeatherPrivateKey;
        UpdateWeatherProviderPanels();
        WeatherRefreshCombo.SelectedIndex = Array.IndexOf(WeatherRefreshValues, defaults.WeatherRefreshMinutes);
        _rssSubscriptions.Clear();
        RefreshRssSubscriptionList();
        RssRefreshCombo.SelectedValue = defaults.RssRefreshMinutes;
        RssNewsToolTipsToggle.IsChecked = defaults.ShowRssNewsToolTips;
        NewRssUrlTextBox.Text = "";
        NewRssAliasTextBox.Text = "";
        ShowHistoryTodayCheckBox.IsChecked = defaults.ShowHistoryToday;
        HistoryEventsCheckBox.IsChecked = true;
        HistoryBirthsCheckBox.IsChecked = false;
        HistoryDeathsCheckBox.IsChecked = false;
        HistoryMaxItemsCombo.SelectedIndex = 1;
        HistoryMinYearCombo.SelectedIndex = 1;
        UpcomingDaysCombo.SelectedIndex = defaults.UpcomingDays switch
        {
            1 => 0,
            7 => 2,
            _ => 1
        };
        WeekStartCombo.SelectedIndex = defaults.WeekStartDay == WeekStartDay.Monday ? 1 : 0;
        ShowWeekNumbersCheckBox.IsChecked = defaults.ShowWeekNumbers;
        TaskbarClockTakeoverCheckBox.IsChecked = defaults.TaskbarClockTakeover;
        ClockDisplayModeCombo.SelectedIndex = (int)defaults.TaskbarClockDisplayMode;
        LoadClockMonitors(defaults);
        ClockFormatBox.Text = defaults.TaskbarClockFormat ?? TaskbarClockTextComposer.DefaultFormat;
        UpdateTaskbarClockStylePanelState();
        SelectRunnerCardByName(defaults.RunnerName);
        _showRunnerInTray = defaults.ShowRunnerInTray;
        UpdateRunnerVisibilityButton();
    }

    private void ClockFormatChanged(object sender, TextChangedEventArgs e)
    {
        if (ClockFormatPreview != null)
            UpdateClockPreview();
    }

    private bool UpdateClockPreview()
    {
        bool valid = TaskbarClockTextComposer.TryFormat(DateTime.Now, ClockFormatBox.Text,
            out TaskbarClockLines lines, out string error);
        ClockFormatPreview.Text = lines.DateLine.Length == 0
            ? lines.TimeLine
            : lines.TimeLine + Environment.NewLine + lines.DateLine;
        ClockFormatError.Text = error;
        ClockFormatError.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;

        return valid;
    }

    private void ClockDisplayModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateTaskbarClockStylePanelState();
    }

    private void LoadClockMonitors(AppSettings settings)
    {
        _clockMonitorFormats = settings.TaskbarClockMonitorModes == null
            ? new(StringComparer.OrdinalIgnoreCase)
            : new(settings.TaskbarClockMonitorModes, StringComparer.OrdinalIgnoreCase);
        _clockMonitors.Clear();
        int index = 1;
        foreach (DisplayMonitor monitor in DisplayMonitorHelper.GetDisplays())
        {
            TaskbarClockMonitorMode mode = _clockMonitorFormats.TryGetValue(monitor.Id, out TaskbarClockMonitorMode saved)
                ? saved : TaskbarClockMonitorMode.Custom;
            string primary = monitor.IsPrimary ? " · 主显示器" : string.Empty;
            _clockMonitors.Add(new ClockMonitorOption
            {
                Id = monitor.Id,
                Label = $"{index++}{primary} · {monitor.Name}（{monitor.Width}×{monitor.Height}）",
                FormatIndex = mode switch
                {
                    TaskbarClockMonitorMode.System => 1,
                    TaskbarClockMonitorMode.Hidden => 2,
                    _ => 0
                }
            });
        }
        ClockMonitorList.ItemsSource = null;
        ClockMonitorList.ItemsSource = _clockMonitors;
    }

    private void UpdateTaskbarClockStylePanelState()
    {
        if (TaskbarClockStylePanel == null || ClockDisplayModeCombo == null || ClockMonitorPanel == null)
            return;

        ClockMonitorPanel.Visibility = ClockDisplayModeCombo.SelectedIndex == (int)TaskbarClockDisplayMode.SelectedDisplays
            ? Visibility.Visible : Visibility.Collapsed;
        bool enabled = ClockDisplayModeCombo.SelectedIndex != (int)TaskbarClockDisplayMode.System;
        TaskbarClockStylePanel.IsEnabled = enabled;
        TaskbarClockStylePanel.Opacity = enabled ? 1.0 : 0.45;
    }

    private void ApplyAutoStartup(bool enable)
    {
        try
        {
            if (enable)
                StartupHelper.Enable();
            else
                StartupHelper.Disable();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"设置开机自启动失败：{ex.Message}", "错误",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnFooterLinkClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://chendaqian.github.io") { UseShellExecute = true });
        }
        catch { }
    }

    private void OnProjectLinkClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/Chendaqian/CornerCalendar")
            {
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void OnReleaseLinkClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(UpdateCheckService.GitHubReleasesUrl)
            {
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void OnRunCatLinkClick(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl("https://github.com/runcat-dev/RunCat365");
        e.Handled = true;
    }

    private void OnRunnerGalleryLinkClick(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl("https://runcat-dev.github.io/RunnerGallery/");
        e.Handled = true;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    /// <summary>
    /// 允许拖动无边框窗口
    /// </summary>
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        DragMove();
    }

    /// <summary>
    /// 窗口关闭时停止跑者预览动画，避免定时器悬挂
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        _clockPreviewTimer.Stop();
        StopRunnerPreview();
        base.OnClosed(e);
    }
}
