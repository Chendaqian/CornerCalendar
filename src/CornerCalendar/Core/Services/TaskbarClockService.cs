using CornerCalendar.Core.Helpers;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 任务栏时钟接管服务：把自绘的两行时钟文本注入任务栏，并拦截左键点击打开日历。
/// </summary>
/// <remarks>
/// Windows 11 优先直写原生时钟，全部自定义时可回退到系统格式化钩子。
/// Windows 10 子类化 TrayClockWClass，按同一份共享内存自绘两行。
/// 宿主负责发布文本、准备符号缓存并管理接管生命周期。
/// </remarks>
public sealed class TaskbarClockService : IDisposable
{
    private static readonly TimeSpan TextInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ShellCheckInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ClickRefreshInterval = TimeSpan.FromSeconds(3);

    private const string ClockTapFileName = "ClockTap.dll";

    private readonly DispatcherTimer _textTimer;
    private readonly DispatcherTimer _shellCheckTimer;
    private readonly DispatcherTimer _clickRefreshTimer;

    private TaskbarClockTextBuffer? _buffer;
    private CancellationTokenSource? _symbolDownload;
    private TaskbarClockClickInterceptor? _interceptor;
    private int _injectedProcessId;
    private int _injectionInProgress;
    private bool _lastInjectFailed;
    private bool _lastHookFailed;
    private volatile bool _disposed;
    private readonly object _lifecycleLock = new();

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
                && injectedProcessId == ModuleInjector.GetShellProcessId()
                && ModuleInjector.IsClockTapLoaded(injectedProcessId);
        }
    }

    /// <summary>启动文本替换与点击拦截；已启动时重复调用只刷新设置。</summary>
    public void Start()
    {
        if (_disposed)
            return;

        _buffer ??= new TaskbarClockTextBuffer();
        // 旧段释放后重建的共享内存只有默认值，必须重新应用接管开关与逐屏模式。
        _buffer.MappingCreated -= OnBufferMappingCreated;
        _buffer.MappingCreated += OnBufferMappingCreated;
        _buffer.EnsureCreated();
        _buffer.SetVisible(true);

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
        _buffer.SetMonitorFormats(settings);

        if (_interceptor != null)
            ApplyTakeoverSetting(settings.TaskbarClockTakeover);

        bool replaceText = settings.TaskbarClockReplaceText
            && settings.TaskbarClockDisplayMode != TaskbarClockDisplayMode.System;
        if (replaceText)
        {
            if (WindowsVersion.IsWindows11OrGreater && _symbolDownload == null)
            {
                _symbolDownload = new CancellationTokenSource();
                CancellationToken token = _symbolDownload.Token;
                _ = Task.Run(() => TaskbarSymbolCache.EnsureAsync(token), token);
            }
            _buffer.SetFontSize(settings.TaskbarClockFontSize);
            PublishClockText();
            EnsureInjected();
            _textTimer.Start();
            _shellCheckTimer.Start();
        }
        else
        {
            CancelSymbolDownload();
            _textTimer.Stop();
            _shellCheckTimer.Stop();
        }

        _buffer.SetEnabled(replaceText);
        if (!replaceText)
        {
            lock (_lifecycleLock)
            {
                ModuleInjector.WaitForClockTapUnload(ModuleInjector.GetShellProcessId(), 3000);
                Volatile.Write(ref _injectedProcessId, 0);
            }
        }

        TaskbarClockHelper.RefreshClockDisplay();

        if (_interceptor?.Enabled == true)
            TaskbarClockHelper.RefreshInBackground();
    }

    private void CancelSymbolDownload()
    {
        _symbolDownload?.Cancel();
        _symbolDownload?.Dispose();
        _symbolDownload = null;
    }

    private void OnBufferMappingCreated(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        ApplySettings();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        CancelSymbolDownload();

        _textTimer.Stop();
        _textTimer.Tick -= OnTextTimerTick;
        _shellCheckTimer.Stop();
        _shellCheckTimer.Tick -= OnShellCheckTimerTick;
        _clickRefreshTimer.Stop();
        _clickRefreshTimer.Tick -= OnClickRefreshTimerTick;

        // 关闭接管：原生侧收到 enabled=0 会直接返回系统原生文本
        lock (_lifecycleLock)
        {
            _buffer?.SetEnabled(false);
            try
            {
                if (!ModuleInjector.WaitForClockTapUnload(ModuleInjector.GetShellProcessId(), 3000))
                    ErrorLog.Write("卸载任务栏时钟", new InvalidOperationException("等待 ClockTap.dll 卸载超时。"));
            }
            catch (Exception ex)
            {
                ErrorLog.Write("等待任务栏时钟卸载", ex);
            }
            Volatile.Write(ref _injectedProcessId, 0);
        }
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
        _buffer?.SetMonitorFormats(AppSettings.Current);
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
            (TaskbarClockLines current, TaskbarClockLines fallback) =
                TaskbarClockTextComposer.ComposeForDisplay(DateTime.Now, AppSettings.Current);
            buffer.Publish(current, fallback);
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

        if (shellProcessId == Volatile.Read(ref _injectedProcessId) && ModuleInjector.IsClockTapLoaded(shellProcessId))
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
                lock (_lifecycleLock)
                {
                    if (_disposed || !AppSettings.Current.TaskbarClockReplaceText)
                        return;

                    int processId = ModuleInjector.GetShellProcessId();
                    if (processId == 0)
                        return;

                    if (processId == Volatile.Read(ref _injectedProcessId) && ModuleInjector.IsClockTapLoaded(processId))
                        return;

                    if (ModuleInjector.TryInject(processId, dllPath, out string error))
                    {
                        Volatile.Write(ref _injectedProcessId, processId);
                        _lastInjectFailed = false;
                        Debug.WriteLine($"CornerCalendar: ClockTap 已注入 explorer ({processId})");
                        // 注入完成后提醒任务栏重新读取一次；能否立即生效取决于系统版本，
                        // 不支持时最迟在下一分钟的 :00 刷新。
                        TaskbarClockHelper.RefreshClockDisplay();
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
                }
            }
            finally
            {
                Interlocked.Exchange(ref _injectionInProgress, 0);
            }
        });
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
