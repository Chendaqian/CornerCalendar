namespace CornerCalendar.Core.Services;

/// <summary>
/// 控制同一 Explorer 进程的时钟模块检查频率
/// </summary>
internal sealed class ClockTapCheckSchedule
{
    private const long CheckIntervalMilliseconds = 5 * 60 * 1000;
    private const long HeartbeatTimeoutMilliseconds = 5000;
    private long _nextCheckAt;
    private long? _lastHeartbeatAt;

    public void RequestCheck() => Volatile.Write(ref _nextCheckAt, 0);

    public bool RecordHeartbeat(long now)
    {
        long? previous = _lastHeartbeatAt;
        _lastHeartbeatAt = now;

        return previous.HasValue && now - previous.Value >= HeartbeatTimeoutMilliseconds;
    }

    public bool TryBeginCheck(int processId, int confirmedProcessId, long now)
    {
        if (processId <= 0)
            return false;
        if (processId == confirmedProcessId && now < Volatile.Read(ref _nextCheckAt))
            return false;

        // 在检查开始时更新期限，避免检查完成时覆盖期间新收到的请求。
        Volatile.Write(ref _nextCheckAt, now + CheckIntervalMilliseconds);

        return true;
    }
}
