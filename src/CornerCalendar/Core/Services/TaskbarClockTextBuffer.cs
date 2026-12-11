using System.IO.MemoryMappedFiles;
using System.Text;
using CornerCalendar.Core.Helpers;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 往共享内存写入任务栏时钟的文本与样式；注入 explorer 的 ClockTap.dll 以 250ms 周期读取。
/// </summary>
/// <remarks>
/// 写指针协议：写入前把 <c>version</c> 置为奇数，写完置为偶数；读取端发现前后版本不一致就跳过本次。
/// </remarks>
public sealed class TaskbarClockTextBuffer : IDisposable
{
    private const string MappingName = @"Local\CornerCalendar.ClockTap";

    private readonly object _sync = new();
    private MemoryMappedFile? _mapping;
    private MemoryMappedViewAccessor? _view;
    private int _version;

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
        lock (_sync)
        {
            if (_view != null)
                return true;

            try
            {
                _mapping = MemoryMappedFile.CreateOrOpen(MappingName, ClockTapLayout.TotalSize);
                _view = _mapping.CreateViewAccessor(0, ClockTapLayout.TotalSize);
                return true;
            }
            catch (Exception ex)
            {
                Helpers.ErrorLog.Write("创建任务栏时钟共享内存", ex);
                Dispose();
                return false;
            }
        }
    }

    /// <summary>写入两行文本。</summary>
    public void Publish(TaskbarClockLines lines)
    {
        if (!EnsureCreated())
            return;

        TaskbarClockLines sanitized = lines.Sanitize();
        lock (_sync)
        {
            if (_view == null)
                return;

            BeginWrite();
            WriteString(ClockTapLayout.TimeLineOffset, sanitized.TimeLine, ClockTapLayout.LineCapacity);
            // 原生时钟把空字符串视为回退系统日期，单行模板用空格留空第二行。
            WriteString(ClockTapLayout.DateLineOffset, sanitized.DateLine.Length == 0 ? " " : sanitized.DateLine, ClockTapLayout.LineCapacity);
            EndWrite();
        }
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