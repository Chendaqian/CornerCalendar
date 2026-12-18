using System.Diagnostics;

namespace CornerCalendar.Core.Helpers;

/// <summary>
/// 串行化任务栏时钟的强制刷新请求：同一时间只保留一个后台工作循环，
/// 等待期间重复的请求合并为最新一次，缓存失效前发出的旧请求直接丢弃。
/// </summary>
internal sealed class TaskbarClockRefreshGate
{
    private readonly Action<int> _refresh;
    private readonly Func<int> _currentVersion;
    private readonly Action<Action> _startWorker;
    private int _refreshQueued;
    private int _pendingVersion = -1;

    internal TaskbarClockRefreshGate(Action<int> refresh, Func<int> currentVersion, Action<Action>? startWorker = null)
    {
        _refresh = refresh;
        _currentVersion = currentVersion;
        _startWorker = startWorker ?? (worker =>
        {
            _ = Task.Run(worker);
        });
    }

    internal void Request(int cacheVersion)
    {
        Volatile.Write(ref _pendingVersion, cacheVersion);
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1)
            return;

        _startWorker(RunWorker);
    }

    private void RunWorker()
    {
        try
        {
            while (true)
            {
                int pendingVersion = Interlocked.Exchange(ref _pendingVersion, -1);
                if (pendingVersion < 0)
                    break;

                // 失效后到达的旧版本请求直接丢弃；新的失效会递增版本号。
                if (pendingVersion != _currentVersion())
                    continue;

                try
                {
                    _refresh(pendingVersion);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"CornerCalendar: 任务栏时钟定位失败: {ex.Message}");
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _refreshQueued, 0);

            // 收尾与下一次请求并发时，避免请求在队列退出的一瞬间丢失。
            int pendingVersion = Volatile.Read(ref _pendingVersion);
            if (pendingVersion >= 0
                && pendingVersion == _currentVersion()
                && Interlocked.Exchange(ref _refreshQueued, 1) == 0)
            {
                _startWorker(RunWorker);
            }
        }
    }
}
