using System.Globalization;
using Clircs.Commands;
using Clircs.Identity;
using Clircs.Networking;
using Clircs.Protocol;
using Clircs.Protection;
using Clircs.Sessions;
using Clircs.State;
using Clircs.Users;

namespace Clircs.ConsoleClient;

// Owns live protection detection, evaluation, actions, and audit presentation.
internal sealed partial class ClientApplication
{
    private void HandleProtectionMonitoring(SessionEvent sessionEvent, ProtectionTarget? protectionTarget)
    {
        if (sessionEvent.Kind == SessionEventKind.Protection ||
            sessionEvent.Fields?.GetValueOrDefault("serverNotice") == "true" ||
            FindSession(sessionEvent.NetworkSessionId) is not { } session)
        {
            return;
        }
        var isPrivate = false;
        try
        {
            var fields = sessionEvent.Fields;
            if (fields is null) return;
            var channel = fields.GetValueOrDefault("channel");
            if (channel is null && session.State.TryGetBuffer(sessionEvent.BufferId, out var buffer) && buffer!.Kind == BufferKind.Channel)
            {
                channel = buffer.Name;
            }
            isPrivate = fields.GetValueOrDefault("private") == "true" ||
                session.State.TryGetBuffer(sessionEvent.BufferId, out var eventBuffer) && eventBuffer!.Kind == BufferKind.Query;
            var actor = sessionEvent.Kind switch
            {
                SessionEventKind.Part when fields.GetValueOrDefault("event") == "kick" => fields.GetValueOrDefault("actor"),
                SessionEventKind.Mode => fields.GetValueOrDefault("actor"),
                SessionEventKind.Nick => fields.GetValueOrDefault("oldNick"),
                _ => fields.GetValueOrDefault("nick")
            };
            if (string.IsNullOrWhiteSpace(actor) ||
                new IrcNameComparer(session.State.CaseMapping).Equals(actor, session.CurrentNickname))
            {
                return;
            }

            var profileId = ProfileFor(session)?.Id.ToString();
            var literalChannel = channel?.ToLowerInvariant();
            var foldedChannel = channel is null
                ? null
                : IrcCaseFold.Fold(channel, session.State.CaseMapping);

            var effectiveChannel = isPrivate
                ? null
                : _protectionStore.EffectiveChannel(profileId, literalChannel, foldedChannel);
            var channelSettings = effectiveChannel?.Settings;
            var personalSettings = isPrivate
                ? _protectionStore.EffectivePersonal(profileId).Settings
                : null;

            var enabled = personalSettings?.Enabled ?? channelSettings!.Enabled;
            if (!enabled || !isPrivate && channel is null)
            {
                return;
            }

            var rules = personalSettings?.Rules ?? channelSettings!.Rules;
            var evidence = BuildProtectionEvidence(sessionEvent, session, actor, channel, isPrivate);
            foreach (var item in evidence)
            {
                var detection = _userAndChannelPolicy.Evaluate(item, rules[item.Detector]);
                if (detection is null) continue;
                var isExempt = IsExemptFromProtection(
                    session,
                    channel,
                    actor,
                    fields,
                    channelSettings?.ExemptOperators ?? false,
                    personalSettings?.ExemptProtected ?? channelSettings!.ExemptProtected,
                    item.Detector,
                    protectionTarget?.Member,
                    out var directory);
                if (isExempt) continue;

                var location = channel ?? "private messages";
                var prefix =
                    $"{DetectorName(item.Detector)}: {actor} in {location} reached {detection.Count}/{detection.Rule.Threshold} " +
                    $"within {detection.Rule.WindowSeconds}s";
                var monitorOnly =
                    personalSettings?.Action == PersonalProtectionAction.Monitor ||
                    channelSettings?.Action == ChannelProtectionAction.Monitor;
                if (monitorOnly)
                {
                    PublishProtectionAudit(session, $"{prefix} - MONITOR (no action taken)",
                        item.Detector, actor, channel, null, isPrivate);
                    continue;
                }
                if (isPrivate)
                {
                    var identity = ProtectionIdentityKey(session, actor, fields);
                    _userAndChannelPolicy.IgnorePersonally(
                        session.State.Id,
                        identity,
                        DateTimeOffset.UtcNow.AddSeconds(personalSettings!.IgnoreSeconds));
                    PublishProtectionAudit(session,
                        $"{prefix} - IGNORED ({FormatDuration(TimeSpan.FromSeconds(personalSettings!.IgnoreSeconds))})",
                        item.Detector, actor, channel, null, isPrivate);
                    continue;
                }
                if (channel is null || protectionTarget is not { } target)
                {
                    PublishProtectionAudit(session, $"{prefix} - SUPPRESSED (no channel target was available)",
                        item.Detector, actor, channel, "missing channel", isPrivate);
                    continue;
                }
                var actionKey = $"{IrcCaseFold.Fold(channel, session.State.CaseMapping)}\0" +
                    IrcCaseFold.Fold(actor, session.State.CaseMapping);
                var actionNow = DateTimeOffset.UtcNow;
                if (!_userAndChannelPolicy.TryBeginProtectionAction(
                        session.State.Id,
                        actionKey,
                        actionNow,
                        actionNow.AddSeconds(Math.Max(5, detection.Rule.WindowSeconds))))
                {
                    PublishProtectionAudit(session, $"{prefix} - SUPPRESSED (a protection action is already pending)",
                        item.Detector, actor, channel, "action already pending", isPrivate);
                    continue;
                }
                StartSessionWork(
                    session,
                    $"channel protection ({item.Detector})",
                    () => ExecuteChannelProtectionAsync(
                        session,
                        channel,
                        actor,
                        target,
                        fields,
                        detection,
                        effectiveChannel!,
                        directory,
                        prefix));
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            PublishProtectionAudit(session, $"Protection monitor error: {exception.Message}", null, null, null, "evaluation error", isPrivate);
        }
    }

    private bool IsIgnoredCommunication(SessionEvent sessionEvent)
    {
        if (sessionEvent.Kind == SessionEventKind.Protection ||
            sessionEvent.Fields?.GetValueOrDefault("serverNotice") == "true" ||
            FindSession(sessionEvent.NetworkSessionId) is not { } session ||
            sessionEvent.Fields is not { } fields)
        {
            return false;
        }

        var actor = fields.GetValueOrDefault("nick") ??
            (IsCtcpReply(sessionEvent) ? fields.GetValueOrDefault("sender") : null);
        if (string.IsNullOrWhiteSpace(actor))
        {
            return false;
        }

        var isPrivate = fields.GetValueOrDefault("private") == "true" ||
            session.State.TryGetBuffer(sessionEvent.BufferId, out var buffer) &&
            buffer!.Kind == BufferKind.Query;

        var ignoreText = sessionEvent.Kind is SessionEventKind.Message or SessionEventKind.Action ||
            (sessionEvent.Kind == SessionEventKind.Notice && fields.GetValueOrDefault("event") is null)
            ? fields.GetValueOrDefault("message")
            : null;

        var manuallyIgnored = IsManualIgnoreCandidate(sessionEvent) &&
            IsManuallyIgnored(
                session.State.Id,
                actor,
                fields.GetValueOrDefault("username"),
                fields.GetValueOrDefault("host"),
                session.State.CaseMapping,
                ignoreText);

        var protectionIgnored = isPrivate &&
            _userAndChannelPolicy.IsPersonallyIgnored(
                session.State.Id,
                ProtectionIdentityKey(session, actor, fields),
                DateTimeOffset.UtcNow);

        var ignored = manuallyIgnored || protectionIgnored;
        if (ignored &&
            session.State.TryGetBuffer(sessionEvent.BufferId, out var ignoredBuffer) &&
            ignoredBuffer!.Kind == BufferKind.Query)
        {
            var removeEmptyQuery = false;
            lock (_windowTransactionGate)
            {
                removeEmptyQuery = _windowStates.TryRemoveInactiveEmpty(ignoredBuffer.Id);
                if (removeEmptyQuery)
                {
                    session.State.RemoveBuffer(ignoredBuffer.Id);
                }
            }

            if (removeEmptyQuery)
            {
                CancelWindowReads(ignoredBuffer.Id);
                _presenter.ForgetInputHistory(ignoredBuffer.Id);
            }
        }

        return ignored;
    }

    private static bool IsCtcpReply(SessionEvent sessionEvent) =>
        sessionEvent.Kind == SessionEventKind.Notice &&
        sessionEvent.Fields is { } fields &&
        fields.GetValueOrDefault("outputFamily") == "ctcp" &&
        fields.GetValueOrDefault("outputEnd") == "true";

    private static bool IsManualIgnoreCandidate(SessionEvent sessionEvent) =>
        sessionEvent.Kind is
            SessionEventKind.Message or
            SessionEventKind.Notice or
            SessionEventKind.Action ||
        sessionEvent.Fields?.GetValueOrDefault("event") == "dcc.invalid";

    private bool IsManuallyIgnored(
        NetworkSessionId sessionId,
        string nickname,
        string? username,
        string? host,
        IrcCaseMapping mapping,
        string? text)
    {
        if (_liveSessions.Runtime(sessionId) is not { } runtime)
            return false;

        var profile = ProfileFor(runtime.Session);
        var directory = profile is null
            ? _userAndChannelPolicy.FindSessionIgnoreDirectory(sessionId)
            : _userAndChannelPolicy.GetDirectory(
                profile.Id,
                () => _userDirectoryStore.Load(profile.Id));

        var temporaryEntries = runtime.GetTemporaryIgnores(DateTimeOffset.UtcNow);
        return directory?.IsIgnored(nickname, username, host, mapping, text) == true ||
            (temporaryEntries.Length > 0 && NetworkUserDirectory.MatchesIgnoreEntries(
                temporaryEntries.Select(ignore => ignore.Entry), nickname, username, host, mapping, text));
    }

    private static string ProtectionIdentityKey(
        IrcNetworkSession session,
        string actor,
        IReadOnlyDictionary<string, string?> fields)
    {
        var username = fields.GetValueOrDefault("username");
        var host = fields.GetValueOrDefault("host");
        var identity = string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(host)
            ? actor
            : $"{username}@{host}";
        return IrcCaseFold.Fold(identity, session.State.CaseMapping);
    }

    private async Task ExecuteChannelProtectionAsync(
        IrcNetworkSession session,
        string channelName,
        string actor,
        ProtectionTarget originalTarget,
        IReadOnlyDictionary<string, string?> fields,
        ProtectionDetection detection,
        EffectiveChannelProtectionSettings effectiveSettings,
        NetworkUserDirectory? directory,
        string auditPrefix)
    {
        var settings = effectiveSettings.Settings;
        var detector = detection.Evidence.Detector;
        try
        {
            var targetNick = originalTarget.Nickname;
            var comparer = new IrcNameComparer(session.State.CaseMapping);

            (string Message, string Reason)? GetSuppression()
            {
                if (FindSession(session.State.Id) is null ||
                    !session.State.TryGetChannel(channelName, out var channel) ||
                    !channel!.TryGetMember(session.CurrentNickname, out var self) ||
                    !HasOperatorPrivilege(session.Features, self!))
                {
                    return ($"you are not an operator in {channelName}", "client is not a channel operator");
                }

                if (comparer.Equals(targetNick, session.CurrentNickname) ||
                    !ReferenceEquals(channel, originalTarget.Channel) ||
                    !originalTarget.Channel.TryGetMember(targetNick, out var currentMember) ||
                    !ReferenceEquals(currentMember, originalTarget.Member) ||
                    originalTarget.Member.Username != originalTarget.Username ||
                    originalTarget.Member.Host != originalTarget.Host)
                {
                    return ($"{targetNick} left or changed identity in {channelName}", "target left or changed identity");
                }

                if (!_protectionStore.IsCurrentSnapshot(effectiveSettings.Snapshot) ||
                    (directory is not null && !_userAndChannelPolicy.IsCurrentDirectory(directory)))
                {
                    return ("protection settings or userlist changed", "protection settings or userlist changed");
                }

                return null;
            }

            bool CanWrite() => GetSuppression() is null;

            if (GetSuppression() is { } suppression)
            {
                PublishProtectionAudit(session, $"{auditPrefix} - SUPPRESSED ({suppression.Message})",
                    detector, actor, channelName, suppression.Reason, false);
                return;
            }

            string? banMask = null;
            if (settings.Action == ChannelProtectionAction.KickBan)
            {
                var username = originalTarget.Username ?? fields.GetValueOrDefault("username");
                var host = originalTarget.Host ?? fields.GetValueOrDefault("host");
                if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(host))
                {
                    PublishProtectionAudit(session,
                        $"{auditPrefix} - SUPPRESSED (no synchronized address is available for {targetNick})",
                        detector, actor, channelName, "missing synchronized address", false);
                    return;
                }
                var mask = BanmaskFormatter.Create(
                    new ChannelMemberState(targetNick, username, host),
                    _preferences.BanmaskStyle);
                banMask = mask;
                if (!await session.SendAutomationIfAsync(
                        "MODE",
                        [channelName, "+b", mask],
                        CanWrite,
                        SessionWorkToken(session),
                        afterWrite: settings.BanSeconds > 0
                            ? () => ScheduleTimedUnban(
                                session, channelName, mask, TimeSpan.FromSeconds(settings.BanSeconds))
                            : null))
                {
                    PublishProtectionAudit(session, $"{auditPrefix} - SUPPRESSED (protection conditions changed)",
                        detector, actor, channelName, "protection conditions changed", false);
                    return;
                }
            }

            var reason = ProtectionKickReason(detection);
            if (!await session.SendAutomationIfAsync(
                    "KICK",
                    [channelName, targetNick, reason],
                    CanWrite,
                    SessionWorkToken(session)))
            {
                var result = banMask is null
                    ? "SUPPRESSED (protection conditions changed before the kick)"
                    : $"BAN sent ({banMask}), KICK skipped (protection conditions changed)";
                PublishProtectionAudit(session, $"{auditPrefix} - {result}",
                    detector, actor, channelName, "protection conditions changed", false);
                return;
            }
            var action = settings.Action == ChannelProtectionAction.KickBan
                ? $"KICKBAN sent to {targetNick} ({banMask})"
                : $"KICK sent to {targetNick}";
            PublishProtectionAudit(session, $"{auditPrefix} - {action}",
                detector, actor, channelName, null, false);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or
            UnauthorizedAccessException)
        {
            if (FindSession(session.State.Id) is not null)
            {
                PublishProtectionAudit(session, $"{auditPrefix} - ACTION FAILED ({exception.Message})",
                    detector, actor, channelName, "action failed", false);
            }
        }
    }

    internal static string ProtectionKickReason(ProtectionDetection detection)
    {
        var (label, singular, plural) = detection.Evidence.Detector switch
        {
            ProtectionDetector.Text => ("Text flood", "message", "messages"),
            ProtectionDetector.Repeat => ("Repeat flood", "repeat", "repeats"),
            ProtectionDetector.Join => ("Join flood", "join", "joins"),
            ProtectionDetector.Nick => ("Nick flood", "nick change", "nick changes"),
            ProtectionDetector.MassKick => ("Mass kick", "kick", "kicks"),
            ProtectionDetector.MassDeop => ("Mass deop", "deop", "deops"),
            ProtectionDetector.Caps => ("Caps flood", "message", "messages"),
            ProtectionDetector.Controls => ("Control-code flood", "message", "messages"),
            ProtectionDetector.ChannelCtcp => ("CTCP flood", "request", "requests"),
            _ => ("Channel protection", "event", "events")
        };
        var noun = detection.Count == 1 ? singular : plural;
        var seconds = detection.Elapsed.TotalSeconds.ToString("0.0##", CultureInfo.InvariantCulture);
        return $"{label}: {detection.Count} {noun} in {seconds} seconds";
    }

    private static IReadOnlyList<ProtectionEvidence> BuildProtectionEvidence(
        SessionEvent sessionEvent,
        IrcNetworkSession session,
        string actor,
        string? channel,
        bool isPrivate)
    {
        var evidence = new List<ProtectionEvidence>();
        var fields = sessionEvent.Fields!;
        var text = fields.GetValueOrDefault("message");
        void Add(ProtectionDetector detector, int weight = 1, string? counterActor = null) =>
            evidence.Add(new ProtectionEvidence(
                session.State.Id, detector, counterActor ?? actor, channel, text, sessionEvent.ReceivedAt, weight));

        if (isPrivate)
        {
            if (fields.GetValueOrDefault("event") is "ctcp" or "dcc.request" or "dcc.invalid")
                Add(ProtectionDetector.Ctcp);
            else if (fields.GetValueOrDefault("event") == "invite") Add(ProtectionDetector.Invite);
            else if (sessionEvent.Kind == SessionEventKind.Notice) Add(ProtectionDetector.PrivateNotice);
            else if (sessionEvent.Kind is SessionEventKind.Message or SessionEventKind.Action)
                Add(ProtectionDetector.PrivateMessage);
            return evidence;
        }
        if (channel is null) return evidence;

        if (fields.GetValueOrDefault("event") is "ctcp" or "dcc.request" or "dcc.invalid")
        {
            Add(ProtectionDetector.ChannelCtcp);
            return evidence;
        }

        if (sessionEvent.Kind is SessionEventKind.Message or SessionEventKind.Action or SessionEventKind.Notice)
        {
            Add(ProtectionDetector.Text);
            if (!string.IsNullOrWhiteSpace(text)) Add(ProtectionDetector.Repeat);
            if (HasExcessiveCaps(text)) Add(ProtectionDetector.Caps);
            if (int.TryParse(fields.GetValueOrDefault("controlCount"), out var controls) && controls >= 3)
                Add(ProtectionDetector.Controls);
        }
        var username = fields.GetValueOrDefault("username");
        var host = fields.GetValueOrDefault("host");
        if (sessionEvent.Kind == SessionEventKind.Join)
        {
            var fullPrefix = username is not null && host is not null ? $"{actor}!{username}@{host}" : actor;
            Add(ProtectionDetector.Join, counterActor: fullPrefix);
        }
        if (sessionEvent.Kind == SessionEventKind.Nick)
        {
            var stablePrefix = username is not null && host is not null ? $"{username}@{host}" : actor;
            Add(ProtectionDetector.Nick, counterActor: stablePrefix);
        }
        if (sessionEvent.Kind == SessionEventKind.Part && fields.GetValueOrDefault("event") == "kick")
            Add(ProtectionDetector.MassKick);
        if (sessionEvent.Kind == SessionEventKind.Mode)
        {
            var modes = fields.GetValueOrDefault("modes") ?? string.Empty;
            var deops = CountModeChanges(modes, 'o', adding: false);
            if (deops > 0) Add(ProtectionDetector.MassDeop, deops);
        }
        return evidence;
    }

    private bool IsExemptFromProtection(
        IrcNetworkSession session,
        string? channel,
        string actor,
        IReadOnlyDictionary<string, string?> fields,
        bool exemptOperators,
        bool exemptProtected,
        ProtectionDetector detector,
        ChannelMemberState? affectedMember,
        out NetworkUserDirectory? directory)
    {
        directory = null;
        ChannelMemberState? member = null;
        if (channel is not null && session.State.TryGetChannel(channel, out var channelState))
        {
            channelState!.TryGetMember(actor, out member);
        }
        var memberForOperatorExemption = detector == ProtectionDetector.Nick ? affectedMember : member;
        if (OperatorExemptionApplies(detector) && exemptOperators && memberForOperatorExemption is not null &&
            HasOperatorPrivilege(session.Features, memberForOperatorExemption))
            return true;

        var username = fields.GetValueOrDefault("username") ?? member?.Username;
        var host = fields.GetValueOrDefault("host") ?? member?.Host;
        if (username is null || host is null || ProfileFor(session) is not { } profile) return false;
        directory = _userAndChannelPolicy.GetDirectory(
            profile.Id,
            () => _userDirectoryStore.Load(profile.Id));
        var match = directory.Match($"{actor}!{username}@{host}", session.State.CaseMapping);
        if (match.Conflict || match.User is null) return false;
        var roles = match.User.EffectiveRoles(channel, session.State.CaseMapping);
        return exemptProtected && roles.HasFlag(UserRole.Protected);
    }

    private void PublishProtectionAudit(
        IrcNetworkSession session,
        string text,
        ProtectionDetector? detector,
        string? actor,
        string? channel,
        string? suppression,
        bool personal)
    {
        OnSessionEvent(new SessionEvent(
            session.State.Id,
            ProtectionAuditBuffer(session, personal).Id,
            SessionEventKind.Protection,
            TerminalTextSanitizer.Sanitize(text),
            DateTimeOffset.Now,
            new Dictionary<string, string?>
            {
                ["detector"] = detector?.ToString(),
                ["actor"] = actor,
                ["channel"] = channel,
                ["suppression"] = suppression
            }));
    }

    private static bool HasExcessiveCaps(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var letters = text.Where(char.IsLetter).ToArray();
        return letters.Length >= 10 && letters.Count(char.IsUpper) / (double)letters.Length >= 0.70;
    }

    internal static int CountModeChanges(string modes, char target, bool adding)
    {
        var state = true;
        var count = 0;
        foreach (var mode in modes)
        {
            if (mode == '+') state = true;
            else if (mode == '-') state = false;
            else if (mode == target && state == adding) count++;
        }
        return count;
    }

    internal static bool OperatorExemptionApplies(ProtectionDetector detector) =>
        detector is not (ProtectionDetector.MassKick or ProtectionDetector.MassDeop);

    private void OnLogWriterError(string message) => _presenter.Result(message, success: false);


    private bool TryFriendlyChannelScope(
        IReadOnlyList<string> arguments,
        out ProtectionScope? scope,
        out string label,
        out CommandResult failure)
    {
        scope = null;
        label = string.Empty;
        failure = CommandResult.Success();
        string channel;
        NetworkProfile? profile;
        IrcNetworkSession? session;

        if (arguments.Count == 1 &&
            arguments[0].Equals("--global", StringComparison.OrdinalIgnoreCase))
        {
            scope = new ProtectionScope(ProtectionScopeKind.Global);
            label = "global defaults";
            return true;
        }
        else if (arguments.Count == 0)
        {
            session = ActiveSession();
            channel = ActiveChannel() ?? string.Empty;
            if (session is null || channel.Length == 0)
            {
                failure = CommandResult.Failure(
                    "Use this in a channel window, or specify both network and channel: /cprot on EFnet #clircs");
                return false;
            }
            profile = ProfileFor(session);
            if (profile is null)
            {
                failure = CommandResult.Failure(
                    "This connection has no saved network profile. Connect with /server <profile>, or specify an existing profile by name.");
                return false;
            }
        }
        else if (arguments.Count == 1 && IsChannelProtectionTarget(arguments[0]))
        {
            session = ActiveSession();
            if (session is null)
            {
                failure = CommandResult.Failure("Specify a network as well: /cprot on EFnet #clircs");
                return false;
            }
            profile = ProfileFor(session);
            if (profile is null)
            {
                failure = CommandResult.Failure(
                    "This connection has no saved network profile. Connect with /server <profile>, or specify an existing profile by name.");
                return false;
            }
            channel = arguments[0];
        }
        else if (arguments.Count == 2)
        {
            if (!TryProtectionProfile(arguments[0], out profile, out failure))
                return false;
            channel = arguments[1];
        }
        else
        {
            failure = CommandResult.Failure("Channel protection scope must be <channel>, <network> <channel>, <network> *, or --global.");
            return false;
        }

        if (!IsChannelProtectionTarget(channel))
        {
            failure = CommandResult.Failure($"'{channel}' is not a channel name. Use * for the network-wide channel default.");
            return false;
        }
        if (channel == "*")
        {
            scope = new ProtectionScope(ProtectionScopeKind.Network, profile!.Id.ToString());
            label = $"all channels on {profile.DisplayName}";
            return true;
        }
        var normalized = channel.ToLowerInvariant();
        scope = new ProtectionScope(ProtectionScopeKind.Channel, profile!.Id.ToString(), normalized);
        label = $"{profile.DisplayName} {channel}";
        return true;
    }

    private bool TryFriendlyNetworkScope(
        IReadOnlyList<string> arguments,
        out ProtectionScope? scope,
        out string label,
        out CommandResult failure)
    {
        scope = null;
        label = string.Empty;
        failure = CommandResult.Success();
        NetworkProfile? profile;
        if (arguments.Count == 1 &&
            arguments[0].Equals("--global", StringComparison.OrdinalIgnoreCase))
        {
            scope = new ProtectionScope(ProtectionScopeKind.Global);
            label = "global defaults";
            return true;
        }
        else if (arguments.Count == 0)
        {
            var session = ActiveSession();
            if (session is null)
            {
                failure = CommandResult.Failure("Connect to a network or name one, such as /pprot on EFnet.");
                return false;
            }
            profile = ProfileFor(session);
            if (profile is null)
            {
                failure = CommandResult.Failure(
                    "This connection has no saved network profile. Connect with /server <profile>, or specify an existing profile by name.");
                return false;
            }
        }
        else if (arguments.Count == 1)
        {
            if (!TryProtectionProfile(arguments[0], out profile, out failure))
                return false;
        }
        else
        {
            failure = CommandResult.Failure("Personal protection scope must be <network> or --global.");
            return false;
        }
        scope = new ProtectionScope(ProtectionScopeKind.Network, profile!.Id.ToString());
        label = profile.DisplayName;
        return true;
    }

    private bool TryProtectionProfile(
        string name,
        out NetworkProfile? profile,
        out CommandResult failure)
    {
        profile = _profileStore.Find(name);
        failure = profile is null
            ? CommandResult.Failure($"No network profile named '{name}' exists.")
            : CommandResult.Success();
        return profile is not null;
    }

    private static bool IsChannelProtectionTarget(string value) =>
        value == "*" || value.Length > 1 && value[0] is '#' or '&' or '+' or '!';

    internal static ProtectionDetector? ParseFriendlyProtectionDetector(string value, bool personal)
    {
        var normalized = value.Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(".", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();
        var detector = normalized switch
        {
            "text" => ProtectionDetector.Text,
            "repeat" => ProtectionDetector.Repeat,
            "join" => ProtectionDetector.Join,
            "nick" => ProtectionDetector.Nick,
            "kick" => ProtectionDetector.MassKick,
            "deop" => ProtectionDetector.MassDeop,
            "caps" => ProtectionDetector.Caps,
            "controls" => ProtectionDetector.Controls,
            "ctcp" => personal
                ? ProtectionDetector.Ctcp
                : ProtectionDetector.ChannelCtcp,
            "message" or "msg" or "privmsg" => ProtectionDetector.PrivateMessage,
            "notice" => ProtectionDetector.PrivateNotice,
            "invite" => ProtectionDetector.Invite,
            _ => (ProtectionDetector?)null
        };
        if (detector is null) return null;
        return (personal ? PersonalProtectionDetectors : ChannelProtectionDetectors).Contains(detector.Value)
            ? detector
            : null;
    }

    private static PresentationBlock? FriendlyProtectionHelp(
        string requested,
        bool personal)
    {
        var topic = requested.TrimStart('/').ToLowerInvariant();
        var command = personal ? "pprot" : "cprot";
        var protection = personal ? "personal" : "channel";
        var scopes = personal
            ? "<network>, --global"
            : "<channel>, <network> <channel>, <network> *, --global";

        var detector = ParseFriendlyProtectionDetector(topic, personal);
        if (detector is not null)
        {
            var name = DetectorName(detector.Value);
            return new PresentationBlock(
                "HELP:",
                [
                    new("Usage", $"/{command} {name} <events> <within> [scope]"),
                    new("Description", $"Set the {name} detection threshold"),
                    new("Disable/reset", $"/{command} {name} <off|default> [scope]"),
                    new("Time", "Seconds or s/m/h/d; maximum 1h"),
                    new("Scopes", scopes)
                ],
                TitleHighlight: $"/{command} {name}");
        }

        var detail = topic switch
        {
            "status" => (
                $"/{command} status [scope]",
                $"Show {protection} protection settings"),
            "on" => (
                $"/{command} on [scope]",
                $"Enable {protection} protection"),
            "off" => (
                $"/{command} off [scope]",
                $"Disable {protection} protection"),
            "action" => (
                personal
                    ? "/pprot action <monitor|ignore> [scope]"
                    : "/cprot action <monitor|kick|kickban> [scope]",
                $"Set the {protection} protection action"),
            "exempt" => (
                personal
                    ? "/pprot exempt friends <on|off> [scope]"
                    : "/cprot exempt <chanops|friends> <on|off> [scope]",
                $"Set {protection} protection exemptions"),
            "reset" => (
                $"/{command} reset [scope]",
                $"Reset {protection} protection settings"),
            "audit" => (
                $"/{command} audit",
                $"Open the {protection} protection audit window"),
            "counters" => (
                $"/{command} counters",
                $"Show active {protection} protection counters"),
            "bantime" when !personal => (
                "/cprot bantime <duration|permanent> [scope]",
                "Set how long protection bans last"),
            "ignoretime" when personal => (
                "/pprot ignoretime <duration> [scope]",
                "Set how long protection ignores last"),
            _ => default
        };
        if (detail == default) return null;

        var fields = new List<PresentationField>
        {
            new("Usage", detail.Item1),
            new("Description", detail.Item2)
        };
        if (topic == "bantime")
        {
            fields.Add(new("Duration", "Use s, m, h, or d; 1s through 30d"));
        }
        else if (topic == "ignoretime")
        {
            fields.Add(new("Duration", "Use s, m, h, or d; 1s through 1d"));
        }
        if (topic is not ("audit" or "counters"))
        {
            fields.Add(new("Scopes", scopes));
        }

        return new PresentationBlock(
            "HELP:", fields, TitleHighlight: $"/{command} {topic}");
    }

    private static bool TryFriendlyProtectionDuration(string value, out TimeSpan duration)
    {
        if (int.TryParse(value, out var seconds) && seconds is >= 1 and <= 3600)
        {
            duration = TimeSpan.FromSeconds(seconds);
            return true;
        }
        return TryParseDuration(value, out duration);
    }

    internal static PresentationBlock ChannelProtectionPresentation(
        string title,
        ChannelProtectionSettings settings)
    {
        var fields = new List<PresentationField>
        {
            new("Protection", settings.Enabled ? "on" : "off"),
            new("Action", ChannelActionName(settings.Action))
        };

        if (settings.Action == ChannelProtectionAction.KickBan)
        {
            fields.Add(new PresentationField(
                "Ban time",
                settings.BanSeconds == 0
                    ? "permanent"
                    : FormatDuration(TimeSpan.FromSeconds(settings.BanSeconds))));
        }
        fields.Add(new PresentationField(
            "Exempt chanops",
            settings.ExemptOperators ? "yes" : "no"));
        fields.Add(new PresentationField(
            "Exempt friends",
            settings.ExemptProtected ? "yes" : "no"));
        fields.Add(new PresentationField(string.Empty, string.Empty));

        return new PresentationBlock(
            title,
            fields,
            ProtectionRuleTable(settings.Rules, ChannelProtectionDetectors));
    }

    internal static PresentationBlock PersonalProtectionPresentation(
        string title,
        PersonalProtectionSettings settings)
    {
        var fields = new List<PresentationField>
        {
            new("Protection", settings.Enabled ? "on" : "off"),
            new("Action", PersonalActionName(settings.Action))
        };

        if (settings.Action == PersonalProtectionAction.Ignore)
        {
            fields.Add(new PresentationField(
                "Ignore time",
                FormatDuration(TimeSpan.FromSeconds(settings.IgnoreSeconds))));
        }
        fields.Add(new PresentationField(
            "Exempt friends",
            settings.ExemptProtected ? "yes" : "no"));
        fields.Add(new PresentationField(string.Empty, string.Empty));

        return new PresentationBlock(
            title,
            fields,
            ProtectionRuleTable(settings.Rules, PersonalProtectionDetectors));
    }

    internal static PresentationBlock ProtectionCountersPresentation(
        string title,
        IReadOnlyList<ProtectionCounter> counters,
        DateTimeOffset now,
        bool personal)
    {
        var detectors = personal
            ? PersonalProtectionDetectors
            : ChannelProtectionDetectors;
        var relevant = counters
            .Where(counter => detectors.Contains(counter.Detector))
            .ToArray();

        if (relevant.Length == 0)
        {
            var kind = personal ? "personal" : "channel";
            return new PresentationBlock(
                title,
                Summary: $"No active {kind} protection counters.");
        }

        IReadOnlyList<IReadOnlyList<string>> rows = personal
            ? relevant.Select(counter => (IReadOnlyList<string>)
            [
                DetectorName(counter.Detector),
                counter.Actor,
                counter.Count.ToString(),
                FormatDuration(counter.ExpiresAt - now)
            ]).ToArray()
            : relevant.Select(counter => (IReadOnlyList<string>)
            [
                DetectorName(counter.Detector),
                counter.Actor,
                counter.Channel ?? "-",
                counter.Count.ToString(),
                FormatDuration(counter.ExpiresAt - now)
            ]).ToArray();

        return new PresentationBlock(
            title,
            Table: new PresentationTable(
                personal
                    ? ["Rule", "Actor", "Events", "Expires in"]
                    : ["Rule", "Actor", "Channel", "Events", "Expires in"],
                rows));
    }

    private static PresentationTable ProtectionRuleTable(
        IReadOnlyDictionary<ProtectionDetector, ProtectionRule> rules,
        IReadOnlyCollection<ProtectionDetector> detectors) =>
        new(
            ["Rule", "State", "Events", "Within"],
            detectors.Select(detector =>
            {
                var rule = rules[detector];
                return (IReadOnlyList<string>)new[]
                {
                    DetectorName(detector),
                    rule.Enabled ? "on" : "off",
                    rule.Threshold.ToString(),
                    $"{rule.WindowSeconds}s"
                };
            }).ToArray());

    private BufferState ProtectionAuditBuffer(
        IrcNetworkSession session,
        bool personal) =>
        session.State.GetOrCreateBuffer(
            BufferKind.Results,
            personal ? "=pprot" : "=cprot");

    internal static string DetectorName(ProtectionDetector detector) => detector switch
    {
        ProtectionDetector.MassKick => "kick",
        ProtectionDetector.MassDeop => "deop",
        ProtectionDetector.PrivateMessage => "message",
        ProtectionDetector.PrivateNotice => "notice",
        ProtectionDetector.Ctcp or ProtectionDetector.ChannelCtcp => "ctcp",
        _ => detector.ToString().ToLowerInvariant()
    };

    private static bool TryParseChannelProtectionAction(string value, out ChannelProtectionAction action)
    {
        var normalized = value.Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();
        action = normalized switch
        {
            "monitor" => ChannelProtectionAction.Monitor,
            "kick" => ChannelProtectionAction.Kick,
            "kickban" or "kb" => ChannelProtectionAction.KickBan,
            _ => default
        };
        return normalized is "monitor" or "kick" or "kickban" or "kb";
    }

    private static string ChannelActionName(ChannelProtectionAction action) => action switch
    {
        ChannelProtectionAction.Monitor => "monitor",
        ChannelProtectionAction.Kick => "kick",
        ChannelProtectionAction.KickBan => "kickban",
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    private static string PersonalActionName(PersonalProtectionAction action) => action switch
    {
        PersonalProtectionAction.Ignore => "ignore",
        PersonalProtectionAction.Monitor => "monitor",
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };


    private sealed record CloneGroup(string Host, ChannelMemberState[] Members);
}
