namespace Yuyi.Core.Providers;

/// <summary>
/// A small async mutex with two priority levels. The current holder is never interrupted;
/// when it releases, waiting high-priority callers run before waiting normal callers.
/// Callers with the same priority run in arrival order.
/// </summary>
public sealed class PriorityGate : IDisposable
{
    private readonly object _sync = new();
    private readonly LinkedList<Waiter> _waiters = new();
    private Waiter? _current;
    private bool _disposed;

    public Task<IDisposable> AcquireAsync(bool highPriority, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Waiter waiter;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            waiter = new Waiter(highPriority);
            if (_current is null)
            {
                _current = waiter;
                waiter.Completion.TrySetResult(true);
            }
            else
            {
                _waiters.AddLast(waiter);
            }
        }

        return WaitForLeaseAsync(waiter, cancellationToken);
    }

    private async Task<IDisposable> WaitForLeaseAsync(Waiter waiter, CancellationToken cancellationToken)
    {
        if (!waiter.Completion.Task.IsCompleted)
        {
            try
            {
                await waiter.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_current, waiter))
                    {
                        _current = null;
                        GrantNext();
                    }
                    else
                    {
                        _waiters.Remove(waiter);
                    }
                }
                throw;
            }
        }

        if (cancellationToken.IsCancellationRequested)
        {
            Release(waiter);
            throw new OperationCanceledException(cancellationToken);
        }
        return new Lease(this, waiter);
    }

    private void Release(Waiter waiter)
    {
        lock (_sync)
        {
            if (!ReferenceEquals(_current, waiter)) return;
            _current = null;
            GrantNext();
        }
    }

    private void GrantNext()
    {
        Waiter? next = null;
        foreach (var candidate in _waiters)
        {
            if (!candidate.HighPriority) continue;
            next = candidate;
            break;
        }
        next ??= _waiters.First?.Value;
        if (next is null) return;
        _waiters.Remove(next);
        _current = next;
        next.Completion.TrySetResult(true);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var waiter in _waiters) waiter.Completion.TrySetCanceled();
            _waiters.Clear();
        }
    }

    private sealed class Waiter
    {
        public Waiter(bool highPriority)
        {
            HighPriority = highPriority;
        }

        public bool HighPriority { get; }
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Lease : IDisposable
    {
        private PriorityGate? _gate;
        private readonly Waiter _waiter;

        public Lease(PriorityGate gate, Waiter waiter)
        {
            _gate = gate;
            _waiter = waiter;
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _gate, null)?.Release(_waiter);
        }
    }
}
