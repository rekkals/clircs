using Clircs.Identity;
using Clircs.Networking;
using Clircs.Protocol;
using Clircs.Sessions;
using Clircs.Users;

namespace Clircs.ConsoleClient;

// Owns the application-level state for one live IRC session. Keeping the
// connection route, profile association, and reconnect operation beside the
// session prevents those values from drifting across parallel dictionaries.
internal sealed class LiveNetworkSession(
    IrcNetworkSession session,
    IrcConnectionOptions connectionRoute,
    NetworkProfileId? profileId,
    CancellationToken applicationToken)
{
    private readonly object _temporaryIgnoreGate = new();
    private readonly List<(IgnoreEntry Entry, DateTimeOffset ExpiresAt, CancellationToken ConnectionToken)>
        _temporaryIgnores = [];
    public IrcNetworkSession Session { get; } = session;

    public IrcConnectionOptions ConnectionRoute { get; } = connectionRoute;

    public NetworkProfileId? ProfileId { get; set; } = profileId;

    public AwayMessageStore TemporaryAwayMessages { get; } = new();

    public CancellationTokenSource? ReconnectCancellation { get; set; }

    public SessionWorkTracker Work { get; } = new(applicationToken);

    public Task PendingOutputRouteCleanup { get; set; } = Task.CompletedTask;

    public NotifyCoordinator Notify { get; } = new(new IrcNameComparer(session.State.CaseMapping));

    public GetnickCoordinator Getnick { get; } = new(new IrcNameComparer(session.State.CaseMapping));

    public JoinAttemptRegistry Joins { get; } = new(new IrcNameComparer(session.State.CaseMapping));

    public bool TrySetTemporaryIgnore(string entry, TimeSpan duration, string? pattern = null)
    {
        var proposed = new IgnoreEntry(entry, pattern);
        lock (_temporaryIgnoreGate)
        {
            if (Session.CaptureOnlineConnectionToken() is not { } connectionToken)
            {
                return false;
            }

            var now = DateTimeOffset.UtcNow;
            PruneTemporaryIgnoresUnsafe(now);

            var comparer = new IrcNameComparer(Session.State.CaseMapping);
            _temporaryIgnores.RemoveAll(ignore => ignore.Entry.HasKey(proposed.Sender, pattern, comparer));
            _temporaryIgnores.Add((proposed, now + duration, connectionToken));
            return true;
        }
    }

    public bool RemoveTemporaryIgnore(string entry, string? pattern = null)
    {
        lock (_temporaryIgnoreGate)
        {
            PruneTemporaryIgnoresUnsafe(DateTimeOffset.UtcNow);
            var comparer = new IrcNameComparer(Session.State.CaseMapping);
            return _temporaryIgnores.RemoveAll(ignore => ignore.Entry.HasKey(entry, pattern, comparer)) > 0;
        }
    }

    public (IgnoreEntry Entry, DateTimeOffset ExpiresAt)[] GetTemporaryIgnores(DateTimeOffset now)
    {
        lock (_temporaryIgnoreGate)
        {
            if (_temporaryIgnores.Count == 0) return [];
            PruneTemporaryIgnoresUnsafe(now);
            return _temporaryIgnores.Select(ignore => (ignore.Entry, ignore.ExpiresAt)).ToArray();
        }
    }

    public void ClearTemporaryIgnores()
    {
        lock (_temporaryIgnoreGate)
        {
            _temporaryIgnores.Clear();
        }
    }

    private void PruneTemporaryIgnoresUnsafe(DateTimeOffset now)
    {
        _temporaryIgnores.RemoveAll(ignore =>
            ignore.ExpiresAt <= now || ignore.ConnectionToken.IsCancellationRequested);
    }
}
