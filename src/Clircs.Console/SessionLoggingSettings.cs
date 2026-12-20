using Clircs.Identity;

namespace Clircs.ConsoleClient;

internal sealed class SessionLoggingSettings
{
    private readonly object _gate = new();
    private readonly Dictionary<(NetworkSessionId SessionId, bool WindowRule), HashSet<string>> _enabledTargets = [];

    public bool IsEnabled(NetworkSessionId sessionId, string target, bool windowRule = false)
    {
        lock (_gate)
            return _enabledTargets.TryGetValue((sessionId, windowRule), out var targets) &&
                targets.Contains(LoggingSettingsStore.NormalizeTarget(target));
    }

    public void Set(NetworkSessionId sessionId, string target, bool enabled, bool windowRule = false)
    {
        lock (_gate)
        {
            var key = (sessionId, windowRule);
            if (!_enabledTargets.TryGetValue(key, out var targets))
            {
                if (!enabled) return;
                targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _enabledTargets.Add(key, targets);
            }

            target = LoggingSettingsStore.NormalizeTarget(target);
            if (enabled) targets.Add(target);
            else if (targets.Remove(target) && targets.Count == 0)
                _enabledTargets.Remove(key);
        }
    }

    public void ClearSession(NetworkSessionId sessionId)
    {
        lock (_gate)
        {
            _enabledTargets.Remove((sessionId, false));
            _enabledTargets.Remove((sessionId, true));
        }
    }
}
