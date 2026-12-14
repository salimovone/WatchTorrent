namespace WatchTorrent.Services;

/// <summary>Retargetable rate changes keep the audio clock from jumping by 100% in one block.</summary>
internal sealed class PlaybackRateTransition(Func<float, bool> apply, float initialRate = 1)
{
    private CancellationTokenSource? _pending;
    private float _applied = initialRate;
    public float Target { get; private set; } = initialRate;

    public bool Set(float target)
    {
        if (target <= 0 || !float.IsFinite(target)) return false;
        if (Math.Abs(Target - target) < 0.001f) return true;
        Cancel();
        Target = target;
        float start = _applied;
        var cancellation = _pending = new CancellationTokenSource();
        // First small step is synchronous so unsupported rates can be rejected.
        if (!Apply(start + (target - start) / 10)) { Cancel(); Target = _applied; return false; }
        _ = CompleteAsync(start, target, cancellation.Token);
        return true;
    }

    private bool Apply(float rate)
    {
        if (!apply(rate)) return false;
        _applied = rate;
        return true;
    }

    private async Task CompleteAsync(float start, float target, CancellationToken token)
    {
        try
        {
            for (int step = 2; step <= 10; step++)
            {
                await Task.Delay(20, token);
                token.ThrowIfCancellationRequested();
                if (!Apply(start + (target - start) * step / 10)) { Target = _applied; return; }
            }
        }
        catch (OperationCanceledException) { }
    }

    public void Cancel()
    {
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = null;
    }
}

/// <summary>
/// Serializes native LibVLC rate changes on a background worker so hold-to-2x
/// never blocks the UI thread and transient failures on release recover cleanly.
/// </summary>
internal sealed class PlaybackRateDispatcher : IDisposable
{
    private readonly Func<float, bool> _apply;
    private readonly object _sync = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Task _worker;
    private float? _pending;
    private long _generation;
    private bool _closed;
    private bool _workerExited;

    public PlaybackRateDispatcher(Func<float, bool> apply)
    {
        _apply = apply;
        _worker = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public bool Enqueue(float rate)
    {
        if (rate <= 0 || !float.IsFinite(rate)) return false;
        lock (_sync)
        {
            if (_closed) return false;
            _pending = rate;
            _generation++;
            if (!_workerExited) _wake.Set();
        }
        return true;
    }

    public void Cancel()
    {
        lock (_sync)
        {
            _pending = null;
            _generation++;
            _closed = true;
            if (!_workerExited) _wake.Set();
        }
    }

    private void Run()
    {
        try
        {
            while (true)
            {
                float? next;
                long gen;
                lock (_sync)
                {
                    if (_closed) return;
                    next = _pending;
                    gen = _generation;
                    _pending = null;
                }
                if (next is not { } rate)
                {
                    _wake.WaitOne(20);
                    continue;
                }

                bool ok = TryApply(rate);
                for (int retry = 0; !ok && retry < 4; retry++)
                {
                    lock (_sync)
                    {
                        if (_closed || _pending != null || _generation != gen) break;
                    }
                    _wake.WaitOne(25);
                    lock (_sync)
                    {
                        if (_closed || _pending != null || _generation != gen) break;
                    }
                    ok = TryApply(rate);
                }
            }
        }
        finally
        {
            lock (_sync)
            {
                _workerExited = true;
                _wake.Dispose();
            }
        }
    }

    private bool TryApply(float rate)
    {
        try { return _apply(rate); }
        catch { return false; }
    }

    public void Dispose()
    {
        Cancel();
        try { _worker.Wait(200); }
        catch { }
    }
}
