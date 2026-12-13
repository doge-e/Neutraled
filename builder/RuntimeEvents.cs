namespace Neutraled.Builder;

// The detached host delivers only its own data contracts. These events do not synthesize
// a game frame, battle or input. Event identifiers and ordering are Proposed.
public enum RuntimeEventId { Pulse, Notification }
public abstract record RuntimeEvent;
public sealed record RuntimePulse(long Sequence) : RuntimeEvent;
public sealed record RuntimeNotification(string Text) : RuntimeEvent;
public sealed record RuntimeDispatch(int Delivered, int Failed);

/// <summary>Synchronous registration-order delivery. Snapshot at entry, cancellation takes
/// effect for callbacks which have not started. No queue and no recursive publication.</summary>
internal sealed class RuntimeEvents
{
    private const int Capacity = 1024;
    private readonly List<Subscription> _listeners = [];
    private bool _dispatching;
    private sealed class Subscription(RuntimeEvents events, RuntimeModContext owner, RuntimeEventId id,
        Action<RuntimeEvent> handler) : IDisposable
    {
        internal readonly RuntimeModContext Owner = owner;
        internal readonly RuntimeEventId Id = id;
        internal readonly Action<RuntimeEvent> Handler = handler;
        internal volatile bool Disposed;

        public void Dispose()
        {
            lock (events._listeners)
            {
                if (Disposed) return;
                Disposed = true;
                events._listeners.Remove(this);
            }
        }
    }

    internal IDisposable Subscribe(RuntimeModContext owner, RuntimeEventId id, Action<RuntimeEvent> handler)
    {
        if (!Enum.IsDefined(id) || handler is null)
            throw new RuntimeRejection("RT-EVENT-INVALID", "subscribe", owner.ModId);
        lock (_listeners)
        {
            if (_listeners.Any(s => s.Owner == owner && s.Id == id && s.Handler == handler))
                throw new RuntimeRejection("RT-EVENT-DUPLICATE", "subscribe", owner.ModId);
            if (_listeners.Count >= Capacity)
                throw new RuntimeRejection("RT-EVENT-LIMIT", "subscribe", owner.ModId);
            var result = new Subscription(this, owner, id, handler);
            _listeners.Add(result);
            return result;
        }
    }

    internal void Revoke(RuntimeModContext context)
    {
        lock (_listeners)
        {
            _listeners.RemoveAll(s =>
            {
                if (s.Owner != context) return false;
                s.Disposed = true;
                return true;
            });
        }
    }

    // Caller owns the host gate. Never hold the subscription lock around user code.
    internal RuntimeDispatch Publish(RuntimeEventId id, RuntimeEvent data, Action<RuntimeDiagnostic> report)
    {
        if (_dispatching) throw new RuntimeRejection("RT-EVENT-NESTED", "dispatch");
        if ((id, data) is not ((RuntimeEventId.Pulse, RuntimePulse { Sequence: >= 0 }) or
            (RuntimeEventId.Notification, RuntimeNotification { Text.Length: <= 4096 })))
            throw new RuntimeRejection("RT-EVENT-INVALID", "dispatch");
        _dispatching = true;
        try
        {
            Subscription[] snapshot;
            lock (_listeners) snapshot = _listeners.Where(s => s.Id == id).ToArray();
            int delivered = 0, failed = 0;
            foreach (var s in snapshot)
            {
                if (s.Disposed || s.Owner.State != RuntimeState.Active) continue;
                try { s.Handler(data); delivered++; }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failed++;
                    report(new("RT-HANDLER-FAILED", s.Owner.ModId, "dispatch", false, ex.GetType().Name));
                }
            }
            return new(delivered, failed);
        }
        finally { _dispatching = false; }
    }
}
