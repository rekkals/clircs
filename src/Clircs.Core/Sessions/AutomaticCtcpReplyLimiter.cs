namespace Clircs.Sessions;

// Keep just enough history to rate-limit automatic CTCP replies.
// The per-source limit caps replies to one sender, and the session-wide limit covers distributed floods.
internal sealed class AutomaticCtcpReplyLimiter
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    private const int PerSourceLimit = 5;
    private const int GlobalLimit = 20;
    private readonly object _gate = new();
    private readonly Queue<(string Source, DateTimeOffset Timestamp)> _replies = new();
    private DateTimeOffset _lastWarning = DateTimeOffset.MinValue;

    public bool TryAcquire(string source, DateTimeOffset now, out bool reportSuppression)
    {
        lock (_gate)
        {
            while (_replies.TryPeek(out var oldest) && now - oldest.Timestamp >= Window)
            {
                _replies.Dequeue();
            }

            if (_replies.Count >= GlobalLimit ||
                _replies.Count(reply => StringComparer.OrdinalIgnoreCase.Equals(reply.Source, source)) >= PerSourceLimit)
            {
                reportSuppression = now - _lastWarning >= Window;
                if (reportSuppression) _lastWarning = now;
                return false;
            }

            _replies.Enqueue((source, now));
            reportSuppression = false;
            return true;
        }
    }
}
