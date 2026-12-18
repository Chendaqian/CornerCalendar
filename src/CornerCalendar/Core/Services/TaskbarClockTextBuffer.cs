using CornerCalendar.Core.Helpers;
using System.IO.MemoryMappedFiles;
using System.Text;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 往共享内存写入任务栏时钟的文本与样式；由 ClockTap.dll 按显示路径读取。
/// </summary>
/// <remarks>
/// 写指针协议：写入前把 <c>version</c> 置为奇数，写完置为偶数；读取端发现前后版本不一致就跳过本次。
/// </remarks>
public sealed class TaskbarClockTextBuffer : IDisposable
{
    private const string MappingName = @"Local\CornerCalendar.ClockTap";

    // v1.4 之前的宿主与固定模块共用 664 字节布局；Windows 按页取整成 4096 字节。
    // 旧 DLL 占着这个映射时，新宿主按 5020 字节映射会失败，需要等 Explorer 重启把它释放。
    private const int LegacyLayoutSize = 664;

    /// <summary>共享内存映射失败后的重试间隔；Explorer 重启后应能自动恢复。</summary>
    private static readonly TimeSpan CreateRetryDelay = TimeSpan.FromSeconds(10);

    private readonly object _sync = new();
    private MemoryMappedFile? _mapping;
    private MemoryMappedViewAccessor? _view;
    private int _version;
    private DateTime _nextCreateAttemptUtc = DateTime.MinValue;
    private bool _staleSectionReported;

    /// <summary>
    /// 共享内存刚创建（含旧段释放后的重建）时触发；此时段内只有默认值，
    /// 服务需要重新写入接管开关、字号和各屏模式，否则会一直显示系统时间。
    /// </summary>
    public event EventHandler? MappingCreated;

    /// <summary>开启/关闭接管标记；关闭时原生侧会恢复系统原样。</summary>
    public bool Enabled { get; private set; }

    /// <summary>是否显示我们自己的时钟（隐藏但不恢复系统）。</summary>
    public bool Visible { get; private set; } = true;

    /// <summary>字号（DIP）。</summary>
    public int FontSize { get; private set; } = 12;

    /// <summary>对齐：0 右、1 居中、2 左。</summary>
    public int TextAlign { get; private set; }

    /// <summary>前景色（COLORREF）；0 表示跟随系统主题。</summary>
    public int TextColor { get; private set; }

    /// <summary>字体名；空表示系统默认。</summary>
    public string FontFamily { get; private set; } = string.Empty;

    /// <summary>确保共享内存已创建。</summary>
    public bool EnsureCreated()
    {
        bool created = false;
        lock (_sync)
        {
            if (_view != null)
                return true;

            // 旧版注入模块占着规格不符的映射时，每秒重试都会失败并刷日志。
            // 按固定间隔重试，Explorer 重启后自动恢复，同时避免同一条错误反复写入。
            if (DateTime.UtcNow < _nextCreateAttemptUtc)
                return false;

            try
            {
                _mapping = MemoryMappedFile.CreateOrOpen(MappingName, ClockTapLayout.TotalSize);
                _view = _mapping.CreateViewAccessor(0, ClockTapLayout.TotalSize);
                WriteCurrentState();
                ReportStaleSectionRecovered();
                created = true;
            }
            catch (UnauthorizedAccessException ex)
            {
                ReportStaleSection(ex);
                Dispose();
                return false;
            }
            catch (Exception ex)
            {
                Helpers.ErrorLog.Write("创建任务栏时钟共享内存", ex);
                _nextCreateAttemptUtc = DateTime.UtcNow.Add(CreateRetryDelay);
                Dispose();
                return false;
            }
        }

        if (created)
            MappingCreated?.Invoke(this, EventArgs.Empty);

        return created;
    }

    /// <summary>把已保存的样式与开关写回新创建的段，避免重建后保持默认值（显示系统时间）。</summary>
    private void WriteCurrentState()
    {
        if (_view == null)
            return;

        BeginWrite();
        _view.Write(ClockTapLayout.EnabledOffset, Enabled ? 1 : 0);
        _view.Write(ClockTapLayout.VisibleOffset, Visible ? 1 : 0);
        _view.Write(ClockTapLayout.FontSizeOffset, FontSize);
        _view.Write(ClockTapLayout.TextAlignOffset, TextAlign);
        _view.Write(ClockTapLayout.TextColorOffset, TextColor);
        WriteString(ClockTapLayout.FontFamilyOffset, FontFamily, ClockTapLayout.FontCapacity);
        EndWrite();
    }

    /// <summary>
    /// 判定现有同名映射是否仍是旧版 664 字节布局：旧布局可以映射 664 字节，
    /// 但映射不到当前总长，这与"残留映射大小不足"的症状一致。
    /// </summary>
    private static bool HasLegacyLayout()
    {
        try
        {
            using MemoryMappedFile existing = MemoryMappedFile.OpenExisting(MappingName, MemoryMappedFileRights.ReadWrite);
            using MemoryMappedViewAccessor probe = existing.CreateViewAccessor(
                0,
                LegacyLayoutSize,
                MemoryMappedFileAccess.ReadWrite);
            return probe.Capacity >= LegacyLayoutSize;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 映射失败时只记录一次可操作的提示：重复的"Access is denied"（旧版实测每秒一条）
    /// 会把真正原因埋掉，用户也不知道要重启 Explorer。
    /// </summary>
    private void ReportStaleSection(Exception exception)
    {
        _nextCreateAttemptUtc = DateTime.UtcNow.Add(CreateRetryDelay);
        if (_staleSectionReported)
            return;

        _staleSectionReported = true;
        string reason = HasLegacyLayout()
            ? $"同名共享内存仍是旧版布局（{LegacyLayoutSize} 字节），当前版本需要 {ClockTapLayout.TotalSize} 字节，" +
              "通常是旧版 ClockTap.dll（v1.4 之前的固定模块）仍驻留在 Explorer 中并占着旧映射。"
            : "已存在同名共享内存但无法按当前大小写入，可能是上次注入的映射残留或权限不符。";
        Helpers.ErrorLog.Write(
            "创建任务栏时钟共享内存",
            $"{reason}{Environment.NewLine}请完全退出本应用，然后重启“Windows 资源管理器”或重启系统，再重新启动本应用。" +
            $"{Environment.NewLine}底层错误：{exception.Message}");
    }

    private void ReportStaleSectionRecovered()
    {
        _nextCreateAttemptUtc = DateTime.MinValue;
        if (!_staleSectionReported)
            return;

        _staleSectionReported = false;
        Helpers.ErrorLog.Write("创建任务栏时钟共享内存", "旧版映射已释放，已按当前布局重新创建共享内存。");
    }

    /// <summary>
    /// 写入当前文本和整分回退文本，返回是否已发布心跳
    /// </summary>
    public bool Publish(TaskbarClockLines current, TaskbarClockLines fallback)
    {
        if (!EnsureCreated())
            return false;

        TaskbarClockLines lines = current.Sanitize();
        TaskbarClockLines hook = current == fallback ? lines : fallback.Sanitize();
        lock (_sync)
        {
            if (_view == null)
                return false;

            BeginWrite();
            WriteLines(ClockTapLayout.TimeLineOffset, ClockTapLayout.DateLineOffset, lines);
            WriteLines(ClockTapLayout.FallbackTimeOffset, ClockTapLayout.FallbackDateOffset, hook);
            EndWrite();

            return true;
        }
    }

    private void WriteLines(int timeOffset, int dateOffset, TaskbarClockLines lines)
    {
        WriteString(timeOffset, lines.TimeLine, ClockTapLayout.LineCapacity);
        // 原生时钟把空字符串视为回退系统日期，单行模板用空格留空第二行。
        WriteString(dateOffset, lines.DateLine.Length == 0 ? " " : lines.DateLine, ClockTapLayout.LineCapacity);
    }

    public void SetMonitorFormats(AppSettings settings)
    {
        IReadOnlyList<DisplayMonitor> monitors = DisplayMonitorHelper.GetDisplays();
        lock (_sync)
        {
            if (_view == null)
                return;

            BeginWrite();
            int count = Math.Min(monitors.Count, ClockTapLayout.MaxMonitors);
            for (int index = 0; index < count; index++)
            {
                DisplayMonitor monitor = monitors[index];
                int offset = ClockTapLayout.MonitorsOffset + index * ClockTapLayout.MonitorEntrySize;
                TaskbarClockMonitorMode mode = settings.GetClockMode(monitor.Id);
                WriteString(offset, monitor.DeviceName, 32);
                _view.Write(offset + 64, (int)mode);
            }
            _view.Write(ClockTapLayout.MonitorCountOffset, count);
            EndWrite();
        }
    }

    private void BeginWrite()
    {
        if (_view == null)
            return;

        _view.Write(ClockTapLayout.VersionOffset, ++_version | 1);
    }

    private void EndWrite()
    {
        if (_view == null)
            return;

        ++_version;
        _view.Write(ClockTapLayout.VersionOffset, _version & ~1);
    }

    /// <summary>更新接管开关。</summary>
    public void SetEnabled(bool enabled)
    {
        Enabled = enabled;
        WriteInt32(ClockTapLayout.EnabledOffset, enabled ? 1 : 0, bumpVersion: true);
    }

    /// <summary>更新显示开关。</summary>
    public void SetVisible(bool visible)
    {
        Visible = visible;
        WriteInt32(ClockTapLayout.VisibleOffset, visible ? 1 : 0, bumpVersion: false);
    }

    /// <summary>更新字号。</summary>
    public void SetFontSize(int fontSize)
    {
        FontSize = Math.Clamp(fontSize, 8, 24);
        WriteInt32(ClockTapLayout.FontSizeOffset, FontSize, bumpVersion: true);
    }

    /// <summary>更新对齐方式。</summary>
    public void SetTextAlign(int textAlign)
    {
        TextAlign = Math.Clamp(textAlign, 0, 2);
        WriteInt32(ClockTapLayout.TextAlignOffset, TextAlign, bumpVersion: false);
    }

    /// <summary>更新前景色（COLORREF，0 表示跟随主题）。</summary>
    public void SetTextColor(int colorRef)
    {
        TextColor = colorRef;
        WriteInt32(ClockTapLayout.TextColorOffset, TextColor, bumpVersion: true);
    }

    /// <summary>更新字体名。</summary>
    public void SetFontFamily(string fontFamily)
    {
        FontFamily = fontFamily ?? string.Empty;
        lock (_sync)
        {
            WriteString(ClockTapLayout.FontFamilyOffset, FontFamily, ClockTapLayout.FontCapacity);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _view?.Dispose();
            _view = null;
            _mapping?.Dispose();
            _mapping = null;
        }
    }

    private void WriteInt32(int offset, int value, bool bumpVersion)
    {
        if (!EnsureCreated())
            return;

        lock (_sync)
        {
            if (_view == null)
                return;

            try
            {
                if (bumpVersion)
                    _view.Write(ClockTapLayout.VersionOffset, ++_version | 1);

                _view.Write(offset, value);

                if (bumpVersion)
                {
                    ++_version;
                    _view.Write(ClockTapLayout.VersionOffset, _version & ~1);
                }
            }
            catch (Exception ex)
            {
                Helpers.ErrorLog.Write("写入任务栏时钟共享内存", ex);
            }
        }
    }

    private void WriteString(int offset, string value, int capacity)
    {
        if (_view == null)
            return;

        try
        {
            byte[] bytes = Encoding.Unicode.GetBytes(value ?? string.Empty);
            int maxBytes = (capacity - 1) * sizeof(char);
            int length = Math.Min(bytes.Length, maxBytes);
            _view.WriteArray(offset, bytes, 0, length);
            _view.Write(offset + length, (short)0);
            for (int index = length + sizeof(char); index < capacity * sizeof(char); index += sizeof(char))
                _view.Write(offset + index, (short)0);
        }
        catch (Exception ex)
        {
            Helpers.ErrorLog.Write("写入任务栏时钟文本", ex);
        }
    }
}
