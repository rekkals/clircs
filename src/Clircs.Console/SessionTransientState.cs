using Clircs.Identity;
using Clircs.Protocol;

namespace Clircs.ConsoleClient;

// Owns short-lived automation state that is discarded when an IRC session ends.
internal sealed class SessionTransientState
{
    private readonly object _gate = new();
    private readonly Dictionary<TimedBanKey, CancellationTokenSource> _timedBans = [];
    private readonly HashSet<NetworkSessionId> _autojoinStarted = [];
    private readonly Dictionary<NetworkSessionId, HashSet<string>> _awayAcknowledgedSenders = [];

    public void ReplaceTimedBan(TimedBanKey key, CancellationTokenSource timer)
    {
        lock (_gate)
        {
            _timedBans.TryGetValue(key, out var previous);
            _timedBans[key] = timer;
            previous?.Cancel();
        }
    }

    public bool IsCurrentTimedBan(TimedBanKey key, CancellationTokenSource timer)
    {
        lock (_gate)
        {
            return ReferenceEquals(_timedBans.GetValueOrDefault(key), timer) &&
                !timer.IsCancellationRequested;
        }
    }

    public void RemoveTimedBan(TimedBanKey key, CancellationTokenSource timer)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_timedBans.GetValueOrDefault(key), timer))
                _timedBans.Remove(key);
        }
    }

    public void CancelTimedBan(TimedBanKey key)
    {
        lock (_gate)
        {
            if (_timedBans.Remove(key, out var timer))
                timer.Cancel();
        }
    }

    public void CancelTimedBans(NetworkSessionId sessionId)
    {
        lock (_gate)
        {
            var timers = _timedBans
                .Where(entry => entry.Key.SessionId == sessionId)
                .Select(entry => entry.Value)
                .ToArray();
            foreach (var timer in timers)
                timer.Cancel();
        }
    }

    public bool TryStartAutojoin(NetworkSessionId sessionId)
    {
        lock (_gate) return _autojoinStarted.Add(sessionId);
    }

    public void ResetAutojoin(NetworkSessionId sessionId)
    {
        lock (_gate) _autojoinStarted.Remove(sessionId);
    }

    public bool TryAcknowledgeAwaySender(
        NetworkSessionId sessionId,
        string nickname,
        IEqualityComparer<string> comparer)
    {
        lock (_gate)
        {
            if (!_awayAcknowledgedSenders.TryGetValue(sessionId, out var senders))
            {
                senders = new HashSet<string>(comparer);
                _awayAcknowledgedSenders.Add(sessionId, senders);
            }
            return senders.Add(nickname);
        }
    }

    public void ResetAwayAcknowledgements(NetworkSessionId sessionId)
    {
        lock (_gate) _awayAcknowledgedSenders.Remove(sessionId);
    }

    public void ClearSession(NetworkSessionId sessionId)
    {
        lock (_gate)
        {
            _autojoinStarted.Remove(sessionId);
            _awayAcknowledgedSenders.Remove(sessionId);
        }
    }
}

internal readonly record struct TimedBanKey(NetworkSessionId SessionId, string Channel, string Mask)
{
    public static TimedBanKey Create(
        NetworkSessionId sessionId,
        string channel,
        string mask,
        IrcCaseMapping caseMapping) =>
        new(sessionId, IrcCaseFold.Fold(channel, caseMapping), mask.ToUpperInvariant());
}
