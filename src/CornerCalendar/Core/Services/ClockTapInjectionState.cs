namespace CornerCalendar.Core.Services;

/// <summary>
/// 记录 ClockTap.dll 最近一次确认注入的 explorer，并决定何时需要再次枚举目标进程模块。
/// </summary>
internal sealed class ClockTapInjectionState
{
    // 与原生侧 HostIsRunning 的 5 秒超时保持一致；心跳中断超过该值时，
    // ClockTap.dll 可能已自行卸载，而 explorer 进程本身没有变化。
    private const long HeartbeatStallMilliseconds = 5000;

    private int _processId;
    private long _lastHeartbeatAtMilliseconds;
    private int _auditRequested;

    /// <summary>最近一次确认已注入的 explorer 进程号；0 表示尚未确认。</summary>
    public int ProcessId => Volatile.Read(ref _processId);

    /// <summary>
    /// 记录宿主已向共享内存发布一次心跳。相邻两次发布时间超过原生侧的五秒容忍时间时，
    /// 请求一次审计：原生模块可能已经卸载，但 explorer 的进程号并未改变。
    /// </summary>
    public void RecordHeartbeat(long nowMilliseconds)
    {
        long previous = Interlocked.Exchange(ref _lastHeartbeatAtMilliseconds, nowMilliseconds);
        if (previous != 0 && nowMilliseconds - previous >= HeartbeatStallMilliseconds)
            Interlocked.Exchange(ref _auditRequested, 1);
    }

    /// <summary>
    /// 判断是否应该枚举目标进程模块。explorer 进程变化或宿主心跳曾中断时检查；
    /// 强制检查用于设置应用、首次注入和共享内存重建等需要立即确认的路径。
    /// </summary>
    public bool ShouldAudit(int processId, bool force = false)
    {
        if (processId <= 0)
            return false;

        bool heartbeatExpired = Interlocked.Exchange(ref _auditRequested, 0) != 0;
        return force || heartbeatExpired || processId != ProcessId;
    }

    /// <summary>完整检查或注入已成功，记录进程并消费已经处理完的审计请求。</summary>
    public void RecordSuccess(int processId)
    {
        if (processId <= 0)
            throw new ArgumentOutOfRangeException(nameof(processId));

        Volatile.Write(ref _processId, processId);
        Interlocked.Exchange(ref _auditRequested, 0);
    }

    /// <summary>关闭接管、注入失败或退出时清除确认结果，下次使用前必须重新检查。</summary>
    public void Clear()
    {
        Volatile.Write(ref _processId, 0);
        Volatile.Write(ref _lastHeartbeatAtMilliseconds, 0);
        Interlocked.Exchange(ref _auditRequested, 0);
    }
}
