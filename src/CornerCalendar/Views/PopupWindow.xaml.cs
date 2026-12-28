using CornerCalendar.Core.Helpers;
using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using CornerCalendar.ViewModels;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace CornerCalendar.Views;

public partial class PopupWindow : Window
{
    private readonly CalendarViewModel _calendarViewModel;
    private readonly AppSettings _settings;

    /// <summary>最近一次弹出时的目标显示器（由任务栏点击或托盘点击传入），尺寸变化后按它重新定位。</summary>
    private nint _targetMonitor;
    private bool _repositionPending;

    private readonly IHistoryTodayService _historyTodayService;
    private EventDetailWindow? _detailWindow;
    private DateTime? _detailDate;
    private WeatherForecastWindow? _weatherForecastWindow;
    private WeatherInfo? _currentWeather;
    private readonly List<string> _weatherLocations;
    private CancellationTokenSource? _weatherLoadCts;
    private int _weatherIndex;
    private bool _pendingForecastOpen;    // 天气加载中用户点击了天气区：数据到达后立即打开七天天气窗口
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _dayChangeTimer;
    private const double PopupTravel = 12;
    internal bool IsPopupOpen { get; private set; }

    public PopupWindow()
    {
        // 加载设置
        _settings = AppSettings.Load();
        _weatherLocations = _settings.WeatherLocations?.Count > 0
            ? _settings.WeatherLocations.ToList()
            : new List<string> { "" };

        // 初始化 ViewModel
        _calendarViewModel = new CalendarViewModel();
        _historyTodayService = new WikimediaHistoryTodayService();

        InitializeComponent();

        // 设置 DataContext
        DataContext = _calendarViewModel;

        // 绑定事件列表
        EventListControl.ItemsSource = _calendarViewModel.UpcomingEvents;

        // 订阅事件列表变化以更新空状态提示
        _calendarViewModel.UpcomingEvents.CollectionChanged += (_, _) => UpdateNoEventsVisibility();

        // 订阅加载错误状态（ISSUES #12）
        _calendarViewModel.PropertyChanged += OnViewModelPropertyChanged;

        Loaded += OnLoaded;
        _clockTimer.Tick += UpdateClockHands;
        WeatherSection.Visibility = _settings.WeatherEnabled ? Visibility.Visible : Visibility.Collapsed;
        WeatherSection.IsVisibleChanged += OnClockVisibilityChanged;

        // 窗口尺寸变化时重新定位（异步加载事件后窗口变高）
        SizeChanged += OnSizeChanged;

        // 点击日期格显示当天详情，详情中同时展示节日信息和历史资料
        Calendar.DateClicked += OnDateClicked;

        // 主面板激活后支持使用左右方向键切换月份
        PreviewKeyDown += OnPreviewKeyDown;

        // 面板保持打开时跨过午夜也要移动今日标记
        _dayChangeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _dayChangeTimer.Tick += OnDayChangeTimerTick;
    }

    private void OnClockVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (WeatherSection.IsVisible)
        {
            UpdateClockHands(this, EventArgs.Empty);
            _clockTimer.Start();
        }
        else
            _clockTimer.Stop();
    }

    private void UpdateClockHands(object? sender, EventArgs e)
    {
        DateTime now = DateTime.Now;
        HourHandRotation.Angle = (now.Hour % 12 + now.Minute / 60.0) * 30;
        MinuteHandRotation.Angle = (now.Minute + now.Second / 60.0) * 6;
        SecondHandRotation.Angle = now.Second * 6;
    }

    private void OnDayChangeTimerTick(object? sender, EventArgs e)
    {
        if (IsVisible)
            _ = _calendarViewModel.RefreshForNewDayAsync();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Left)
        {
            _calendarViewModel.NavigatePreviousMonth();
            e.Handled = true;
        }
        else if (e.Key == Key.Right)
        {
            _calendarViewModel.NavigateNextMonth();
            e.Handled = true;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _dayChangeTimer.Start();
        ApplySettings();
        UpdateNoEventsVisibility();
        UpdateErrorVisibility();
        UpdateWeatherPage();
    }

    /// <summary>
    /// 将面板定位到任务栏旁，从当前画面展开。
    /// </summary>
    /// <remark>
    /// 设置与日历数据在隐藏期间已由 App.RefreshCalendarSettings 同步；
    /// 窗口实例保活复用，打开无重建成本。
    /// </remark>
    public void ShowPopup(nint monitor = default)
    {
        if (IsPopupOpen)
        {
            Activate();
            return;
        }

        IsPopupOpen = true;
        _targetMonitor = monitor;
        if (!IsVisible)
        {
            RootBorder.Opacity = 0;
            PopupSlide.Y = PopupTravel;
            UpdateSenScheduleButton();
            UpdateRssButton();
            _ = _calendarViewModel.RefreshForNewDayAsync();
            StartWeatherLoad();
            Show();
        }
        _dayChangeTimer.Start();
        WindowPositionHelper.PositionNearTaskbar(this, _targetMonitor);
        RootBorder.IsHitTestVisible = true;
        AnimatePopup();
        Activate();
    }

    private void AnimatePopup()
    {
        bool opening = IsPopupOpen;
        double opacity = RootBorder.Opacity;
        double offset = PopupSlide.Y;
        double targetOpacity = opening ? 1 : 0;
        double targetOffset = opening ? 0 : PopupTravel;
        RootBorder.BeginAnimation(OpacityProperty, null);
        PopupSlide.BeginAnimation(TranslateTransform.YProperty, null);
        double distance = Math.Abs(targetOpacity - opacity);
        int milliseconds = Math.Clamp(opening
            ? _settings.PopupOpenAnimationMilliseconds
            : _settings.PopupCloseAnimationMilliseconds, 0, 2000);
        if (!_settings.PopupAnimationEnabled || !SystemParameters.ClientAreaAnimation
            || milliseconds == 0 || distance < 0.001)
        {
            RootBorder.Opacity = targetOpacity;
            PopupSlide.Y = targetOffset;
            if (!IsPopupOpen)
                Hide();
            return;
        }

        // 新动画在下一帧开始，首帧之前保留打断时的画面。
        RootBorder.Opacity = opacity;
        PopupSlide.Y = offset;
        Duration duration = new Duration(TimeSpan.FromMilliseconds(milliseconds * distance));
        CubicEase easing = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseIn };
        DoubleAnimation fade = new DoubleAnimation(opacity, targetOpacity, duration) { EasingFunction = easing };
        DoubleAnimation slide = new DoubleAnimation(offset, targetOffset, duration) { EasingFunction = easing };
        fade.Completed += (_, _) =>
        {
            if (!IsVisible || RootBorder.Opacity != targetOpacity || IsPopupOpen != opening)
                return;

            RootBorder.Opacity = targetOpacity;
            PopupSlide.Y = targetOffset;
            RootBorder.BeginAnimation(OpacityProperty, null);
            PopupSlide.BeginAnimation(TranslateTransform.YProperty, null);
            if (!IsPopupOpen)
                Hide();
        };
        PopupSlide.BeginAnimation(TranslateTransform.YProperty, slide);
        RootBorder.BeginAnimation(OpacityProperty, fade);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CalendarViewModel.ErrorText))
            UpdateErrorVisibility();
    }

    /// <summary>
    /// 加载失败时显示错误提示（ISSUES #12）
    /// </summary>
    private void UpdateErrorVisibility()
    {
        LoadErrorText.Text = _calendarViewModel.ErrorText ?? "";
        LoadErrorText.Visibility = string.IsNullOrEmpty(_calendarViewModel.ErrorText)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void UpdateWeatherPage()
    {
        int count = _weatherLocations.Count;
        WeatherPageText.Text = $"{_weatherIndex + 1}/{count}";
        bool canSwitch = count > 1;
        WeatherPager.Visibility = canSwitch ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CancelWeatherLoad()
    {
        if (_weatherLoadCts != null)
        {
            try
            {
                _weatherLoadCts.Cancel();
            }
            finally
            {
                _weatherLoadCts.Dispose();
                _weatherLoadCts = null;
            }
        }
    }

    private void StartWeatherLoad(bool forceRefresh = false)
    {
        CancelWeatherLoad();
        if (!_settings.WeatherEnabled)
            return;

        _weatherLoadCts = new CancellationTokenSource();
        _ = LoadWeatherAsync(_weatherIndex, _weatherLoadCts.Token, forceRefresh);
    }

    private async Task LoadWeatherAsync(int index, CancellationToken cancellationToken, bool forceRefresh)
    {
        string location = _weatherLocations[index];
        WeatherIconHost.Content = null;
        WeatherCityText.Text = string.IsNullOrWhiteSpace(location) ? "自动定位" : location;
        WeatherConditionRun.Text = "加载天气中...";
        SetWeatherSummary(null, null);
        ApplyWeatherSurface(WeatherIconKind.Unknown);

        try
        {
            WeatherInfo? weather = await WeatherService.GetWeatherAsync(
                location,
                cancellationToken,
                WeatherProviderOptions.FromSettings(_settings),
                _settings.WeatherRefreshMinutes,
                forceRefresh);
            if (cancellationToken.IsCancellationRequested || index != _weatherIndex)
                return;

            if (weather == null)
            {
                _currentWeather = null;
                _pendingForecastOpen = false;
                ApplyWeatherSurface(WeatherIconKind.Unknown);
                WeatherConditionRun.Text = "天气获取失败";
                WeatherSection.ToolTip = "天气获取失败";
                return;
            }

            _currentWeather = weather;
            ApplyWeatherSurface(weather.IconKind);
            WeatherIconHost.Content = WeatherIconFactory.Create(
                weather.IconKind,
                weather.ProviderIconCode);
            WeatherCityText.Text = weather.City;
            WeatherConditionRun.Text = weather.Description;
            WeatherForecastDay? today = weather.Forecast
                .FirstOrDefault(day => day.Date.Date == DateTime.Today);
            SetWeatherSummary(weather, today);
            WeatherSection.ToolTip =
                $"{weather.City}\n" +
                $"天气：{weather.Description}\n" +
                $"温度：当前 {weather.Temperature:F0}°，体感 {weather.FeelsLikeTemperature:F0}°\n" +
                $"湿度：{weather.RelativeHumidity:F0}%\n" +
                $"云量：{weather.CloudCover:F0}%\n" +
                $"风速：{weather.WindSpeed:F0} km/h\n" +
                $"降水：当前 {weather.Precipitation:F1} mm，概率 {WeatherPrecipitationRun.Text}\n" +
                $"紫外线：{weather.UvIndex:F1}\n" +
                $"能见度：{weather.Visibility / 1000:F1} km\n" +
                $"日出日落：{today?.Sunrise ?? "--:--"} / {today?.Sunset ?? "--:--"}\n" +
                "点击查看未来七天天气";
            SyncWeatherForecastWindow(weather);
        }
        catch (OperationCanceledException)
        {
            // 切换天气位置时取消旧请求，不显示错误。
        }
        catch
        {
            if (!cancellationToken.IsCancellationRequested && index == _weatherIndex)
            {
                _pendingForecastOpen = false;
                WeatherConditionRun.Text = "天气获取失败";
            }
        }
    }

    /// <summary>
    /// 天气数据到达后同步七天天气窗口：已打开则刷新为当前城市；有待打开请求则立即打开。
    /// </summary>
    private void SyncWeatherForecastWindow(WeatherInfo weather)
    {
        if (_weatherForecastWindow?.IsVisible == true)
        {
            _weatherForecastWindow.UpdateForecast(weather);
            return;
        }

        if (_pendingForecastOpen)
        {
            _pendingForecastOpen = false;
            _weatherForecastWindow ??= new WeatherForecastWindow();
            _weatherForecastWindow.ShowForecast(weather, this);
        }
    }

    private void OnPreviousWeatherClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ChangeWeather(-1);
    }

    private void OnNextWeatherClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ChangeWeather(1);
    }

    private void OnRefreshWeatherClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        StartWeatherLoad(forceRefresh: true);
    }

    private void OnWeatherSectionPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject))
            return;

        if (_weatherForecastWindow?.IsVisible == true)
        {
            // 已打开：点击天气区收起
            _weatherForecastWindow.Hide();
            _pendingForecastOpen = false;
        }
        else if (_currentWeather?.Forecast.Count > 0)
        {
            _weatherForecastWindow ??= new WeatherForecastWindow();
            _weatherForecastWindow.ShowForecast(_currentWeather, this);
        }
        else
        {
            // 天气仍在加载：数据到达后立即打开，点击不再有"死区"
            _pendingForecastOpen = true;
        }

        e.Handled = true;
    }

    private static bool IsInsideButton(DependencyObject? element)
    {
        while (element != null)
        {
            if (element is Button)
                return true;
            // 点击彩色内联文本时 OriginalSource 是 Run（ContentElement 而非 Visual），
            // VisualTreeHelper 会抛异常，需改走逻辑树（Run → TextBlock → …）
            element = element is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }

        return false;
    }

    private void ChangeWeather(int direction)
    {
        if (_weatherLocations.Count < 2)
            return;

        _weatherIndex = (_weatherIndex + direction + _weatherLocations.Count)
            % _weatherLocations.Count;
        UpdateWeatherPage();
        StartWeatherLoad();
    }

    /// <summary>
    /// 窗口尺寸变化后重新定位，确保不超出屏幕底部
    /// </summary>
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsPopupOpen || _repositionPending)
            return;

        // 等新布局完成后再定位，避免在 SizeChanged 中重复修改原生窗口尺寸。
        _repositionPending = true;
        Dispatcher.InvokeAsync(() =>
        {
            _repositionPending = false;
            if (IsPopupOpen && IsVisible)
                WindowPositionHelper.PositionNearTaskbar(this, _targetMonitor);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// 应用用户设置到界面
    /// </summary>
    private void ApplySettings()
    {
        // #2 字体大小偏移
        ApplyFontSizeOffset();

        // #6 周起始日（网格数据已在 VM 构造时按设置完成首次加载，这里只同步表头，不再重复刷新 —— ISSUES #10）
        _calendarViewModel.WeekStartDay = _settings.WeekStartDay == WeekStartDay.Monday ? 1 : 0;
        Calendar.UpdateWeekHeaders(_calendarViewModel.WeekStartDay);
        Calendar.ShowWeekNumbers = _settings.ShowWeekNumbers;
        UpdateSenScheduleButton();

        // #7 天气氛围渐变：主题切换后重新取当前主题下的渐变画刷
        ApplyWeatherSurface(_currentWeather?.IconKind ?? WeatherIconKind.Unknown);
    }

    /// <summary>
    /// 按天气状态给天气卡片换氛围渐变底色；未知或加载中时使用中性底色。
    /// 使用动态资源引用，跟随系统切换深浅主题时无需重新取画刷。
    /// </summary>
    private void ApplyWeatherSurface(WeatherIconKind iconKind)
    {
        string resourceKey = iconKind switch
        {
            WeatherIconKind.Clear => "WeatherSurfaceClearBrush",
            WeatherIconKind.PartlyCloudy => "WeatherSurfacePartlyCloudyBrush",
            WeatherIconKind.Cloudy => "WeatherSurfaceCloudyBrush",
            WeatherIconKind.Fog => "WeatherSurfaceFogBrush",
            WeatherIconKind.Rain => "WeatherSurfaceRainBrush",
            WeatherIconKind.Snow => "WeatherSurfaceSnowBrush",
            WeatherIconKind.Thunder => "WeatherSurfaceThunderBrush",
            _ => "WeatherSurfaceDefaultBrush"
        };

        WeatherSection.SetResourceReference(Border.BackgroundProperty, resourceKey);
    }

    internal void UpdateRssButton()
    {
        bool isOpen = App.IsRssNewsWindowOpen;
        if (isOpen)
            RssButton.SetResourceReference(BackgroundProperty, "SelectedBrush");
        else
            RssButton.ClearValue(BackgroundProperty);

        RssButton.SetResourceReference(ForegroundProperty, isOpen ? "TodayAccentBrush" : "TextSecondaryBrush");
        RssButton.ToolTip = isOpen ? "关闭新闻" : "打开新闻";
    }

    private void UpdateSenScheduleButton()
    {
        bool enabled = SenScheduleFeatureGate.IsUnlocked && _settings.SenScheduleEnabled;
        // 总开关关闭时隐藏“森”按钮，重新开启需进入设置窗口。
        SenScheduleButton.Visibility = enabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        SenScheduleButton.Opacity = 1.0;
        if (_settings.ShowSenSchedule)
            SenScheduleButton.SetResourceReference(BackgroundProperty, "SelectedBrush");
        else
            SenScheduleButton.ClearValue(BackgroundProperty);
        SenScheduleButtonText.SetResourceReference(TextBlock.ForegroundProperty,
            _settings.ShowSenSchedule ? "TodayAccentBrush" : "TextSecondaryBrush");
        SenScheduleButton.ToolTip = _settings.ShowSenSchedule ? "隐藏森日程" : "显示森日程";
    }

    public void RefreshSettings(bool reloadData, bool reloadSubscriptions)
    {
        CloseDetailWindow();
        ApplySettings();
        if (reloadData)
            _ = _calendarViewModel.ReloadSettingsAsync(reloadSubscriptions);
    }

    /// <summary>
    /// 应用设置页保存后的天气位置与接口配置，并立即刷新当前天气。
    /// </summary>
    public void RefreshWeatherSettings()
    {
        WeatherSection.Visibility = _settings.WeatherEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (!_settings.WeatherEnabled)
        {
            CancelWeatherLoad();
            _pendingForecastOpen = false;
            _currentWeather = null;
            CloseWeatherForecastWindow();
            return;
        }

        string? currentLocation = _weatherIndex >= 0 && _weatherIndex < _weatherLocations.Count
            ? _weatherLocations[_weatherIndex]
            : null;

        List<string> locations = (_settings.WeatherLocations ?? new List<string>()).ToList();
        if (locations.Count == 0)
            locations.Add(string.Empty);

        _weatherLocations.Clear();
        _weatherLocations.AddRange(locations);

        int currentIndex = currentLocation is null
            ? -1
            : _weatherLocations.FindIndex(location =>
                string.Equals(location, currentLocation, StringComparison.OrdinalIgnoreCase));
        _weatherIndex = currentIndex >= 0
            ? currentIndex
            : Math.Clamp(_weatherIndex, 0, _weatherLocations.Count - 1);

        UpdateWeatherPage();
        StartWeatherLoad(forceRefresh: true);
    }

    /// <summary>
    /// 字号基准表，与 Views/Themes/FontSizes.xaml 一一对应。
    /// ISSUES #16：字号已收敛为资源键，这里按档位覆写应用级资源，
    /// 替代旧的 ScaleTransform 整体缩放（整体缩放会导致布局失真与渲染模糊）。
    /// </summary>
    private static readonly (string Key, double Base)[] FontSizeResources =
    {
        ("FontSizeHero", 20),
        ("FontSizeWeatherMetric", 11),
        ("FontSizeHeading", 18),
        ("FontSizePreviewLarge", 17),
        ("FontSizeWindowTitle", 15),
        ("FontSizeSubtitle", 14),
        ("FontSizeItemTitle", 13),
        ("FontSizeBody", 12),
        ("FontSizeSecondary", 11),
        ("FontSizeFootnote", 10),
        ("FontSizeCaption", 9),
        ("FontSizeLunar", 8),
        ("FontSizeCalendarInfo", 9),
    };

    private const double MainWindowScale = 1.3;

    /// <summary>
    /// 应用字体大小偏移：offset 范围 -2~+2，每级缩放 6%（与旧版手感一致），
    /// 对每个字号资源键按档位覆写。DynamicResource 使已打开的窗口即时生效。
    /// </summary>
    private void ApplyFontSizeOffset()
    {
        double scale = 1.0 + _settings.FontSizeOffset * 0.06;
        foreach ((string key, double baseSize) in FontSizeResources)
        {
            Application.Current.Resources[key] = baseSize * scale;
            Resources[key] = baseSize * MainWindowScale * scale;
        }
    }

    /// <summary>
    /// 收起子窗口，并在退场动画结束后隐藏面板。
    /// </summary>
    public void HidePopup()
    {
        if (!IsPopupOpen)
            return;

        IsPopupOpen = false;
        RootBorder.IsHitTestVisible = false;
        _pendingForecastOpen = false;
        _dayChangeTimer.Stop();
        CloseWeatherForecastWindow();
        CloseDetailWindow();
        AnimatePopup();
    }

    /// <summary>
    /// 点击日期后显示当天详情窗口，不再通过鼠标悬浮触发。
    /// </summary>
    private void OnDateClicked(CalendarDay day)
    {
        if (_detailWindow?.IsVisible == true
            && _detailDate?.Date == day.Date.Date)
        {
            CloseDetailWindow();
            return;
        }

        if (_detailWindow == null)
        {
            _detailWindow = new EventDetailWindow(_historyTodayService);
            _detailWindow.ShowActivated = false;
        }

        _detailDate = day.Date.Date;
        _detailWindow.ShowDay(day, this);
    }

    /// <summary>
    /// 关闭详情窗口
    /// </summary>
    private void CloseDetailWindow()
    {
        if (_detailWindow != null)
        {
            _detailWindow.Hide();
        }
        _detailDate = null;
    }

    private void SetWeatherSummary(WeatherInfo? weather, WeatherForecastDay? today)
    {
        if (weather == null)
        {
            CurrentTemperatureRun.Text = "--°";
            WeatherPrecipitationRun.Text = "--%";
            WeatherWindRun.Text = "-- km/h";
            WeatherFeelsLikeRun.Text = "--°";
            WeatherHumidityRun.Text = "--%";
            return;
        }

        CurrentTemperatureRun.Text = $"{weather.Temperature:F0}°";
        CurrentTemperatureRun.SetResourceReference(
            System.Windows.Documents.TextElement.ForegroundProperty,
            GetTemperatureBrushKey(weather.Temperature));
        WeatherPrecipitationRun.Text = today == null
            ? "--%"
            : $"{today.PrecipitationProbability:F0}%";
        WeatherWindRun.Text = $"{weather.WindSpeed:F0} km/h";
        WeatherFeelsLikeRun.Text = $"{weather.FeelsLikeTemperature:F0}°";
        WeatherHumidityRun.Text = $"{weather.RelativeHumidity:F0}%";
        WeatherFeelsLikeRun.SetResourceReference(
            System.Windows.Documents.TextElement.ForegroundProperty,
            GetTemperatureBrushKey(weather.FeelsLikeTemperature));
    }

    private static string GetTemperatureBrushKey(double temperature)
    {
        return temperature < 15
            ? "WeatherColdBrush"
            : temperature > 25
                ? "WeatherWarmBrush"
                : "TextPrimaryBrush";
    }

    private void CloseWeatherForecastWindow()
    {
        if (_weatherForecastWindow != null)
        {
            _weatherForecastWindow.Hide();
        }
    }

    private void DisposeChildWindows()
    {
        if (_detailWindow != null)
        {
            _detailWindow.Close();
            _detailWindow = null;
        }

        if (_weatherForecastWindow != null)
        {
            _weatherForecastWindow.Close();
            _weatherForecastWindow = null;
        }

        _detailDate = null;
    }

    /// <summary>
    /// 隐藏时同时关闭详情
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        _clockTimer.Stop();
        WeatherSection.IsVisibleChanged -= OnClockVisibilityChanged;
        DisposeChildWindows();
        CancelWeatherLoad();
        _dayChangeTimer.Stop();
        _calendarViewModel.Dispose(); // 释放数据源服务持有的资源（ICS HttpClient 等）
        base.OnClosed(e);
    }

    /// <summary>
    /// 更新事件列表区域的可见性（有事件显示列表，无事件显示占位文案）
    /// </summary>
    private void UpdateNoEventsVisibility()
    {
        bool hasEvents = _calendarViewModel.UpcomingEvents.Count > 0;
        EventScrollViewer.Visibility = hasEvents ? Visibility.Visible : Visibility.Collapsed;
        NoEventsText.Visibility = hasEvents ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// 点击刷新按钮强制刷新日历数据
    /// </summary>
    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        _ = RefreshCalendarAsync();
    }

    private async Task RefreshCalendarAsync()
    {
        RefreshButton.IsEnabled = false;
        try
        {
            await _calendarViewModel.ForceRefreshAsync();
            UpdateNoEventsVisibility();
        }
        finally
        {
            RefreshButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// 点击齿轮图标打开设置窗口（模态）
    /// </summary>
    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        CloseDetailWindow();
        App.ShowSettings(this);
    }

    private void OnRssClick(object sender, RoutedEventArgs e)
    {
        App.ToggleRssNewsWindow(this);
    }

    private void OnSenScheduleClick(object sender, RoutedEventArgs e)
    {
        _ = ToggleSenScheduleAsync();
    }

    private async Task ToggleSenScheduleAsync()
    {
        SenScheduleButton.IsEnabled = false;
        try
        {
            CloseDetailWindow();
            await _calendarViewModel.SetSenScheduleVisibleAsync(!_settings.ShowSenSchedule);
            UpdateSenScheduleButton();
            UpdateNoEventsVisibility();
        }
        finally
        {
            SenScheduleButton.IsEnabled = true;
        }
    }

    private void OnClosePopupClick(object sender, RoutedEventArgs e)
    {
        HidePopup();
    }
}
