using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>
/// A lock whose waiters get it in priority order (then first come, first served): the transaction queue. Each
/// transaction holds it from its first frame to its last report, so a Get and its Report are never interleaved with
/// another transaction. Replies the protocol needs at once (nonces, Supervision reports) do not take it.
/// </summary>
/// <remarks>Replaces the zwave-js <c>TransactionQueue</c> + <c>SortedList</c>.</remarks>
public sealed class PriorityGate
{
    private readonly Lock _gate = new();
    private readonly PriorityQueue<TaskCompletionSource<IDisposable>, (MessagePriority Priority, long Sequence)> _waiters = new();
    private long _sequence;
    private bool _held;

    /// <summary>Number of waiting transactions.</summary>
    public int Waiting
    {
        get { lock (_gate) return _waiters.Count; }
    }

    /// <summary>Waits for the gate; dispose the result to release it.</summary>
    public async Task<IDisposable> AcquireAsync(MessagePriority priority, CancellationToken cancellationToken = default)
    {
        TaskCompletionSource<IDisposable> tcs;
        lock (_gate)
        {
            if (!_held)
            {
                _held = true;
                return new Releaser(this);
            }
            tcs = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Enqueue(tcs, (priority, _sequence++));
        }
        using (cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken)))
            return await tcs.Task.ConfigureAwait(false);
    }

    private void Release()
    {
        while (true)
        {
            TaskCompletionSource<IDisposable> next;
            lock (_gate)
            {
                if (!_waiters.TryDequeue(out next!, out _))
                {
                    _held = false;
                    return;
                }
            }
            // A cancelled waiter does not take the gate; hand it to the next one.
            if (next.TrySetResult(new Releaser(this))) return;
        }
    }

    private sealed class Releaser(PriorityGate owner) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) owner.Release();
        }
    }
}
