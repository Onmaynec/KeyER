namespace KeyER;

internal enum SessionPhase
{
    Idle, CheckingTarget, Countdown, Preflight, Typing, Paused, Verifying, Stopping
}

// All transitions are owned by the UI thread. A lease identifies one attempt,
// including its asynchronous preflight, input, verification and cleanup.
internal sealed class SessionLifecycle
{
    private SessionLease? _current;
    public SessionLease? Current => Volatile.Read(ref _current);
    public SessionPhase Phase => Current?.Phase ?? SessionPhase.Idle;
    public bool IsBusy => Current is not null;

    public SessionLease? TryBegin(SessionPhase phase, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsBusy || phase is not (SessionPhase.CheckingTarget or SessionPhase.Countdown or SessionPhase.Preflight))
            return null;
        var lease = new SessionLease(phase, cancellationToken);
        Volatile.Write(ref _current, lease);
        return lease;
    }

    public bool IsCurrent(SessionLease? lease) => lease is not null && ReferenceEquals(Current, lease);

    public bool TryTransition(SessionLease lease, SessionPhase next)
    {
        if (!IsCurrent(lease) || lease.Token.IsCancellationRequested) return false;
        var allowed = (lease.Phase, next) switch
        {
            (SessionPhase.Countdown, SessionPhase.Preflight) => true,
            (SessionPhase.Preflight, SessionPhase.Typing) => true,
            (SessionPhase.Typing, SessionPhase.Paused or SessionPhase.Verifying) => true,
            (SessionPhase.Paused, SessionPhase.Typing or SessionPhase.Verifying) => true,
            _ => false
        };
        if (allowed) lease.Phase = next;
        return allowed;
    }

    public bool Stop()
    {
        var lease = Current;
        if (lease is null || lease.Phase == SessionPhase.Stopping) return false;
        lease.Phase = SessionPhase.Stopping;
        lease.Cancel();
        return true;
    }

    public bool Finish(SessionLease lease)
    {
        if (!IsCurrent(lease)) return false;
        Volatile.Write(ref _current, null);
        lease.Dispose();
        return true;
    }
}

internal sealed class SessionLease : IDisposable
{
    private readonly CancellationTokenSource _cts;
    public SessionLease(SessionPhase phase, CancellationToken token)
    {
        Phase = phase;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        Token = _cts.Token;
    }

    public string Id { get; } = Guid.NewGuid().ToString("D");
    public CancellationToken Token { get; }
    public SessionPhase Phase { get; set; }
    internal void Cancel() => _cts.Cancel();
    public void Dispose() => _cts.Dispose();
}
