using System.Threading;

namespace ScreenManagement.Test;

/// <summary>
/// 测试用 TimeProvider：定时器到期时立即触发回调并同步推进当前时间，
/// 使延迟逻辑可确定性验证且不产生真实等待。
/// </summary>
internal sealed class TestTimeProvider : TimeProvider
{
    private readonly object _lock = new();
    private DateTimeOffset _utcNow;

    public TestTimeProvider(DateTimeOffset? start = null)
    {
        StartTime = start ?? new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        _utcNow = StartTime;
    }

    public DateTimeOffset StartTime { get; }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_lock)
            return _utcNow;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new FakeTimer(this, callback, state);
        if (dueTime != Timeout.InfiniteTimeSpan)
            timer.Schedule(dueTime);
        return timer;
    }

    private void Advance(TimeSpan delta)
    {
        lock (_lock)
            _utcNow += delta;
    }

    private sealed class FakeTimer : ITimer
    {
        private readonly TestTimeProvider _provider;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private int _disposed;

        public FakeTimer(TestTimeProvider provider, TimerCallback callback, object? state)
        {
            _provider = provider;
            _callback = callback;
            _state = state;
        }

        public void Schedule(TimeSpan dueTime)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            _provider.Advance(dueTime < TimeSpan.Zero ? TimeSpan.Zero : dueTime);
            ThreadPool.QueueUserWorkItem(_ => _callback(_state));
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return false;
            if (dueTime != Timeout.InfiniteTimeSpan)
                Schedule(dueTime);
            return true;
        }

        public void Dispose() => Interlocked.Exchange(ref _disposed, 1);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
