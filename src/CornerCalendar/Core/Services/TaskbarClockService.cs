using CornerCalendar.Core.Helpers;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 任务栏时钟接管服务：把自绘的两行时钟文本注入任务栏，并拦截左键点击打开日历。
/// </summary>
/// <remarks>
/// 文本替换由注入 explorer 的 <c>ClockTap.dll</c> 完成：Windows 11 挂钩任务栏托盘自身的
/// GetTimeFormatEx/GetDateFormatEx，把系统两行时钟的格式化结果替换成
/// <see cref="TaskbarClockTextBuffer"/>（共享内存）里的自定义文本；Windows 10 子类化
/// <c>TrayClockWClass</c>，在 WM_PAINT 里按同一份共享内存自绘两行。两条路径都不创建覆盖窗口。
/// 本类只负责组装文本、写共享内存、注入与 explorer 重启后的自愈。
/// </remarks>
public sealed class TaskbarClockService : IDisposable
{
    private static readonly TimeSpan TextInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ShellCheckInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ClickRefreshInterval = TimeSpan.FromSeconds(3);

    private const string ClockTapFileName = "ClockTap.dll";

    private const string ExplorerAdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string ShowSecondsValueName = "ShowSecondsInSystemClock";

    private readonly DispatcherTimer _textTimer;
    private readonly DispatcherTimer _shellCheckTimer;
    private readonly DispatcherTimer _clickRefreshTimer;

    private TaskbarClockTextBuffer? _buffer;
    private TaskbarClockClickInterceptor? _interceptor;
    private int _injectedProcessId;
    private int _injectionInProgress;
    private bool _lastInjectFailed;
    private bool _lastHookFailed;
    private bool _disposed;
    private int? _originalShowSeconds;

    public TaskbarClockService()
    {
        _textTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TextInterval };
        _textTimer.Tick += OnTextTimerTick;

        _shellCheckTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ShellCheckInterval };
        _shellCheckTimer.Tick += OnShellCheckTimerTick;

        _clickRefreshTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ClickRefreshInterval };
        _clickRefreshTimer.Tick += OnClickRefreshTimerTick;
    }

    /// <summary>用户点击任务栏时钟（点击已被吞掉）。</summary>
    public event EventHandler<TaskbarClockClickEventArgs>? ClockClicked;

    /// <summary>当前是否在拦截点击（同时受设置开关与钩子安装结果影响）。</summary>
    public bool IsIntercepting => _interceptor?.IsHooked == true && _interceptor.Enabled;

    /// <summary>
    /// 文字接管是否可用：ClockTap.dll 在 Windows 11 挂钩 SystemTray.dll 的格式化调用，
    /// 在 Windows 10 子类化 TrayClockWClass 自绘，两者都支持。
    /// </summary>
    public static bool SupportsTextReplacement => WindowsVersion.IsWindows10OrGreater;

    /// <summary>时钟文本是否已成功注入。</summary>
    public bool IsTextInjected
    {
        get
        {
            int injectedProcessId = Volatile.Read(ref _injectedProcessId);
            return SupportsTextReplacement
                && injectedProcessId != 0
                && injectedProcessId == ModuleInjector.GetShellProcessId();
        }
    }

    /// <summary>启动文本替换与点击拦截；已启动时重复调用只刷新设置。</summary>
    public void Start()
    {
        if (_disposed)
            return;

        _buffer ??= new TaskbarClockTextBuffer();
        _buffer.EnsureCreated();
        _buffer.SetVisible(true);
        RestoreOrphanedSystemSeconds();

        if (_interceptor == null)
        {
            TaskbarClockClickInterceptor interceptor = new();
            interceptor.ClockClicked += OnInterceptorClockClicked;
            _interceptor = interceptor;
        }

        ApplySettings();
    }

    /// <summary>设置保存后调用：刷新接管开关、文本内容与样式。</summary>
    public void ApplySettings()
    {
        if (_disposed || _buffer == null)
            return;

        AppSettings settings = AppSettings.Current;

        if (_interceptor != null)
            ApplyTakeoverSetting(settings.TaskbarClockTakeover);

        // Win10 由 ClockTap.dll 子类化原生时钟窗口自绘，不再需要打开系统“显示秒”。
        bool replaceText = settings.TaskbarClockReplaceText;
        if (replaceText)
        {
            _buffer.SetFontSize(settings.TaskbarClockFontSize);
            PublishClockText();
            EnsureInjected();
            _textTimer.Start();
            _shellCheckTimer.Start();
        }
        else
        {
            _textTimer.Stop();
            _shellCheckTimer.Stop();
        }

        _buffer.SetEnabled(replaceText);

        // 系统只在“显示秒”时每秒重绘时钟；Win11 接管的是系统 TextBlock 的文本，需要它按秒刷新才能让秒数走动。
        // Win10 是自己接管 WM_PAINT 并每秒重绘，改注册表既没必要也会污染用户设置。
        // 只在接管确实生效时才改系统设置：注入失败时不留下任何注册表改动。
        ApplySystemSecondsForCurrentState();

        if (_interceptor?.Enabled == true)
            TaskbarClockHelper.RefreshInBackground();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        _textTimer.Stop();
        _textTimer.Tick -= OnTextTimerTick;
        _shellCheckTimer.Stop();
        _shellCheckTimer.Tick -= OnShellCheckTimerTick;
        _clickRefreshTimer.Stop();
        _clickRefreshTimer.Tick -= OnClickRefreshTimerTick;

        // 关闭接管：原生侧收到 enabled=0 会直接返回系统原生文本
        _buffer?.SetEnabled(false);
        ApplySystemSeconds(false);
        _buffer?.Dispose();
        _buffer = null;

        if (_interceptor != null)
        {
            _interceptor.ClockClicked -= OnInterceptorClockClicked;
            _interceptor.Dispose();
            _interceptor = null;
        }
    }

    /// <summary>
    /// 开关点击接管时立即安装/卸载 WH_MOUSE_LL，而不是只改 Enabled 留着一个全局钩子。
    /// 安装失败后允许下一次设置变更重试，避免句柄非零却永远不生效。
    /// </summary>
    private void ApplyTakeoverSetting(bool enabled)
    {
        if (_interceptor == null)
            return;

        if (!enabled)
        {
            _interceptor.Enabled = false;
            _interceptor.Stop();
            _clickRefreshTimer.Stop();
            _lastHookFailed = false;
            return;
        }

        _interceptor.Enabled = true;
        if (_interceptor.IsHooked)
        {
            _clickRefreshTimer.Start();
            return;
        }

        if (_interceptor.Start())
        {
            _lastHookFailed = false;
            _clickRefreshTimer.Start();
            TaskbarClockHelper.RefreshInBackground();
            return;
        }

        _interceptor.Enabled = false;
        _clickRefreshTimer.Stop();
        if (!_lastHookFailed)
        {
            _lastHookFailed = true;
            ErrorLog.Write(
                "任务栏时钟钩子安装失败",
                new InvalidOperationException($"SetWindowsHookEx 失败，Win32Error={Marshal.GetLastWin32Error()}"));
        }
    }

    private void OnTextTimerTick(object? sender, EventArgs e) => PublishClockText();

    private void OnShellCheckTimerTick(object? sender, EventArgs e)
    {
        if (AppSettings.Current.TaskbarClockReplaceText)
            EnsureInjected();
    }

    private void OnClickRefreshTimerTick(object? sender, EventArgs e)
    {
        if (_interceptor?.Enabled == true)
            TaskbarClockHelper.RefreshInBackground();
    }

    private void PublishClockText()
    {
        TaskbarClockTextBuffer? buffer = _buffer;
        if (buffer == null)
            return;

        try
        {
            buffer.Publish(TaskbarClockTextComposer.Compose(DateTime.Now, AppSettings.Current));
        }
        catch (Exception ex)
        {
            ErrorLog.Write("更新任务栏时钟文本", ex);
        }
    }

    /// <summary>
    /// 确保 ClockTap.dll 已注入当前 explorer。注入包含远程线程与 5 秒等待，不能放在
    /// UI 线程或 WH_MOUSE_LL 回调线程上，否则钩子会被系统判定超时并移除。
    /// </summary>
    private void EnsureInjected()
    {
        int shellProcessId = ModuleInjector.GetShellProcessId();
        if (shellProcessId == 0)
            return;

        if (shellProcessId == Volatile.Read(ref _injectedProcessId))
            return;

        // 上一次注入的远程线程仍未结束（可能卡在目标进程的 LoadLibrary），
        // 此时再发起注入只会继续堆积挂起的线程与远程缓冲区。
        if (ModuleInjector.IsInjectionPending)
            return;

        if (Interlocked.CompareExchange(ref _injectionInProgress, 1, 0) != 0)
            return;

        string dllPath = Path.Combine(AppContext.BaseDirectory, ClockTapFileName);
        _ = Task.Run(() =>
        {
            try
            {
                if (_disposed)
                    return;

                int processId = ModuleInjector.GetShellProcessId();
                if (processId == 0)
                    return;

                if (processId == Volatile.Read(ref _injectedProcessId))
                    return;

                if (ModuleInjector.TryInject(processId, dllPath, out string error))
                {
                    Volatile.Write(ref _injectedProcessId, processId);
                    _lastInjectFailed = false;
                    Debug.WriteLine($"CornerCalendar: ClockTap 已注入 explorer ({processId})");
                }
                else
                {
                    Volatile.Write(ref _injectedProcessId, 0);
                    if (!_lastInjectFailed)
                    {
                        _lastInjectFailed = true;
                        ErrorLog.Write("注入任务栏时钟", new InvalidOperationException(error));
                    }
                }

                // 注入结果决定是否改写系统“显示秒”：成功才打开，失败则还原。
                _textTimer.Dispatcher.BeginInvoke(new Action(ApplySystemSecondsForCurrentState));
            }
            finally
            {
                Interlocked.Exchange(ref _injectionInProgress, 0);
            }
        });
    }

    /// <summary>
    /// 按当前状态决定是否打开系统“显示秒”：必须同时满足文字接管开启、显示秒开启、
    /// Windows 11，并且 ClockTap.dll 已成功注入当前 explorer。
    /// </summary>
    private void ApplySystemSecondsForCurrentState()
    {
        AppSettings settings = AppSettings.Current;
        ApplySystemSeconds(
            settings.TaskbarClockReplaceText
            && settings.TaskbarClockShowSeconds
            && WindowsVersion.IsWindows11OrGreater
            && IsTextInjected);
    }

    /// <summary>
    /// 开关系统的“显示秒”：接管期间强制打开，让时钟每秒重绘；不再接管时恢复用户原本的设置。
    /// 原值同时写进设置文件，应用异常退出后下次启动可以还原。
    /// </summary>
    private void ApplySystemSeconds(bool enable)
    {
        try
        {
            AppSettings settings = AppSettings.Current;
            using RegistryKey? key = Registry.CurrentUser.CreateSubKey(ExplorerAdvancedKey, writable: true);
            if (key == null)
                return;

            // -1 表示用户本来就开着“显示秒”，退出时保持不动；其它值是需要还原的原值。
            if (enable)
            {
                if (_originalShowSeconds is null)
                {
                    int current = key.GetValue(ShowSecondsValueName) is int value ? value : 0;
                    int record = current == 1 ? -1 : current;
                    _originalShowSeconds = record;
                    if (settings.TaskbarClockShowSecondsOriginal != record)
                    {
                        settings.TaskbarClockShowSecondsOriginal = record;
                        settings.Save();
                    }
                }

                if (key.GetValue(ShowSecondsValueName) is not int now || now != 1)
                    key.SetValue(ShowSecondsValueName, 1, RegistryValueKind.DWord);
            }
            else if (_originalShowSeconds is int restore)
            {
                if (restore >= 0)
                    key.SetValue(ShowSecondsValueName, restore, RegistryValueKind.DWord);
                _originalShowSeconds = null;
                if (settings.TaskbarClockShowSecondsOriginal is not null)
                {
                    settings.TaskbarClockShowSecondsOriginal = null;
                    settings.Save();
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CornerCalendar: 更新系统时钟秒显示失败: {ex}");
        }
    }

    /// <summary>上次异常退出可能把系统“显示秒”留在打开状态，启动时先还原。</summary>
    private void RestoreOrphanedSystemSeconds()
    {
        AppSettings settings = AppSettings.Current;
        if (settings.TaskbarClockShowSecondsOriginal is not int orphan)
            return;

        try
        {
            using RegistryKey? key = Registry.CurrentUser.CreateSubKey(ExplorerAdvancedKey, writable: true);
            if (orphan >= 0)
                key?.SetValue(ShowSecondsValueName, orphan, RegistryValueKind.DWord);
            settings.TaskbarClockShowSecondsOriginal = null;
            settings.Save();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CornerCalendar: 还原系统时钟秒显示失败: {ex}");
        }
    }

    private void OnInterceptorClockClicked(object? sender, TaskbarClockClickEventArgs e)
    {
        try
        {
            ClockClicked?.Invoke(this, e);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CornerCalendar: 任务栏时钟点击处理失败: {ex}");
            ErrorLog.Write("任务栏时钟点击", ex);
        }
    }
}



