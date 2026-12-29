using System.Globalization;
using Clircs.Dcc;
using Clircs.Identity;
using Clircs.Protocol;
using Clircs.State;

namespace Clircs.Sessions;

public sealed class IrcSessionProcessor
{
    private const int MaximumAcceptEntries = 1_024;
    private const int MaximumDisplayedNames = 4_096;
    private readonly NetworkSessionState _state;
    private readonly SessionEventBuilder _eventBuilder;
    private readonly IdentityQueryResponseProcessor _identityQueries;
    private readonly NetworkQueryResponseProcessor _networkQueries;
    private readonly ChannelListResponseProcessor _channelLists;
    private readonly ChannelQueryRequestTracker _channelQueries;
    private readonly List<string> _acceptResults = [];
    private bool _acceptTruncated;
    private PendingCallerId? _pendingCallerId;
    private AutomaticVersionProbeState _automaticVersionProbeState;
    private bool _automaticUserModeQueryPending;
    private bool _operAttemptPending;
    private string? _lastAwayReplyNickname;
    private string? _lastAwayReplyMessage;

    public IrcSessionProcessor(NetworkSessionState state, string initialNickname)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        ArgumentException.ThrowIfNullOrWhiteSpace(initialNickname);
        CurrentNickname = initialNickname;
        _eventBuilder = new SessionEventBuilder(_state);
        _identityQueries = new IdentityQueryResponseProcessor(_state, Features, _eventBuilder);
        _networkQueries = new NetworkQueryResponseProcessor(Features, _eventBuilder);
        _channelLists = new ChannelListResponseProcessor(_state, Features, _eventBuilder);
        _channelQueries = new ChannelQueryRequestTracker(_state);
    }

    public string CurrentNickname { get; private set; }

    public ServerFeatures Features { get; } = new();

    internal Func<NetworkSessionId, string, string?, string?, IrcCaseMapping, bool>? QueryIgnoreMatcher { get; init; }

    public void ResetForReconnect(string nickname)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nickname);
        CurrentNickname = nickname;
        Features.Reset();
        ResetPendingQueries();
    }

    internal void ResetPendingQueries()
    {
        _identityQueries.Reset();
        _networkQueries.Reset();
        _channelLists.Reset();
        _channelQueries.Reset();
        _acceptResults.Clear();
        _acceptTruncated = false;
        _pendingCallerId = null;
        _automaticVersionProbeState = AutomaticVersionProbeState.None;
        _automaticUserModeQueryPending = false;
        _operAttemptPending = false;
        _lastAwayReplyNickname = null;
        _lastAwayReplyMessage = null;
    }

    public Guid BeginWhoRequest(
        IReadOnlyList<string> arguments,
        bool automatic = false,
        bool operatorsOnly = false)
    {
        return _identityQueries.BeginWho(
            arguments, automatic, operatorsOnly: operatorsOnly);
    }

    internal void BeginWhoRequest(
        Guid requestId,
        IReadOnlyList<string> arguments,
        bool automatic,
        bool operatorsOnly = false) =>
        _identityQueries.BeginWho(arguments, automatic, requestId, operatorsOnly);

    public void CancelWhoRequest(Guid requestId)
    {
        _identityQueries.CancelWho(requestId);
    }

    public void BeginAutomaticVersionProbe()
    {
        _automaticVersionProbeState = AutomaticVersionProbeState.AwaitingVersion;
    }

    public void CancelAutomaticVersionProbe()
    {
        _automaticVersionProbeState = AutomaticVersionProbeState.None;
    }

    public void BeginAutomaticUserModeQuery()
    {
        _automaticUserModeQueryPending = true;
    }

    public void CancelAutomaticUserModeQuery()
    {
        _automaticUserModeQueryPending = false;
    }

    public void BeginOperAttempt()
    {
        _operAttemptPending = true;
    }

    public void CancelOperAttempt()
    {
        _operAttemptPending = false;
    }

    public Guid BeginWhoisRequest(string nickname, bool includeIdle, bool automatic = false)
    {
        return _identityQueries.BeginWhois(nickname, includeIdle, automatic);
    }

    public void CancelWhoisRequest(Guid requestId)
    {
        _identityQueries.CancelWhois(requestId);
    }

    public bool TryBeginChannelListRequest(string channelName, char mode, out Guid requestId)
    {
        return _channelLists.TryBeginRequest(channelName, mode, out requestId);
    }

    public void CancelChannelListRequest(Guid requestId)
    {
        _channelLists.CancelRequest(requestId);
    }

    public bool TryBeginNamesRequest(string channelName, out Guid requestId) =>
        _channelQueries.TryBegin(channelName, ChannelQueryKind.Names, out requestId);

    public bool TryBeginTopicRequest(string channelName, out Guid requestId) =>
        _channelQueries.TryBegin(channelName, ChannelQueryKind.Topic, out requestId);

    public bool TryBeginModeRequest(
        string channelName, out Guid requestId, bool awaitWrite = false) =>
        _channelQueries.TryBegin(channelName, ChannelQueryKind.Mode, out requestId, awaitWrite);

    internal void RecordModeWrite(string channelName, Guid requestId, bool automatic) =>
        _channelQueries.RecordModeWrite(channelName, requestId, automatic);

    public void CancelChannelQueryRequest(Guid requestId) =>
        _channelQueries.Cancel(requestId);

    public IReadOnlyList<SessionEvent> Process(
        IrcMessage message,
        DateTimeOffset? occurredAt = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        var events = new List<SessionEvent>();
        var now = occurredAt ?? DateTimeOffset.Now;
        var sender = NickFromPrefix(message.Prefix);
        var senderIdentity = ParsePrefix(message.Prefix);
        var suppressAutomaticVersionOutput =
            ObserveAutomaticVersionProbe(message);
        var followUpRequestId = _channelQueries.TakeFollowUp(
            message.Command,
            message.Parameters.Count >= 2 ? message.Parameters[1] : null);
        ObserveConnectionMetadata(message);

        if (_pendingCallerId is { } pending && message.Command != "717")
        {
            events.Add(CallerIdEvent(pending.Target, pending.Text, notified: false, now));
            _pendingCallerId = null;
        }

        if (_identityQueries.TryProcess(message, now, out var identityEvents))
        {
            events.AddRange(identityEvents);
            return events;
        }

        if (_networkQueries.TryProcess(message, now, out var networkEvents))
        {
            events.AddRange(networkEvents);
            return events;
        }

        if (_channelLists.TryProcess(message, now, out var channelListEvents))
        {
            events.AddRange(channelListEvents);
            return events;
        }

        switch (message.Command)
        {
            case "PING":
            case "PONG":
            case "TAGMSG":
                break;
            case "001":
                if (message.Parameters.Count > 0)
                {
                    CurrentNickname = message.Parameters[0];
                }

                events.Add(Status(
                    SessionEventKind.Server,
                    Last(message),
                    now,
                    Fields(("event", "greeting"))));
                break;
            case "010":
                if (message.Parameters.Count >= 3)
                {
                    var redirectServer = message.Parameters[1];
                    var redirectPort = message.Parameters[2];
                    events.Add(Status(
                        SessionEventKind.Server,
                        $"Server redirect: use {redirectServer}:{redirectPort}",
                        now,
                        Fields(
                            ("numeric", "010"),
                            ("server", redirectServer),
                            ("port", redirectPort))));
                }

                break;
            case "020":
                events.Add(Status(
                    SessionEventKind.Server,
                    Last(message),
                    now,
                    Fields(("numeric", "020"))));
                break;
            case "042":
                if (message.Parameters.Count >= 2)
                {
                    var uniqueId = message.Parameters[1];
                    Features.ObserveIrcNetUniqueId();
                    events.Add(Status(
                        SessionEventKind.Server,
                        $"Your unique ID: {uniqueId}",
                        now,
                        Fields(("numeric", "042"), ("uniqueId", uniqueId))));
                }

                break;
            case "043":
                if (message.Parameters.Count >= 2)
                {
                    ApplySelfNicknameChange(
                        message.Parameters[0],
                        message.Parameters[1],
                        now,
                        events,
                        forcedByCollision: true);
                }

                break;
            case "005":
                var previousCaseMapping = _state.CaseMapping;
                Features.ApplyIsupport(message, _state);
                if (_state.CaseMapping != previousCaseMapping)
                {
                    _identityQueries.ReindexNames();
                }

                if (!suppressAutomaticVersionOutput)
                {
                    events.Add(Status(
                        SessionEventKind.Server,
                        $"Server features: {string.Join(' ', message.Parameters.Skip(1))}",
                        now,
                        Fields(("event", "greeting"))));
                }
                break;
            case var welcomeNumeric when IsWelcomeNumeric(welcomeNumeric):
                events.Add(Status(
                    SessionEventKind.Server,
                    string.Join(' ', message.Parameters.Skip(1)),
                    now,
                    Fields(("event", "greeting"))));
                break;
            case "JOIN":
                if (message.Parameters.Count == 0)
                {
                    break;
                }

                var joinedChannel = message.Parameters[0];
                var joinBuffer = _state.GetOrCreateBuffer(BufferKind.Channel, joinedChannel);
                var joinedState = _state.GetOrCreateChannel(joinedChannel);
                joinedState.GetOrAddMember(sender, senderIdentity.Username, senderIdentity.Host);
                if (IsCurrentNickname(sender))
                {
                    joinedState.IsJoined = true;

                    if (!string.IsNullOrWhiteSpace(senderIdentity.Username))
                    {
                        _state.SetVisibleUsername(senderIdentity.Username);
                    }

                    if (!string.IsNullOrWhiteSpace(senderIdentity.Host))
                    {
                        _state.SetVisibleHost(senderIdentity.Host);
                    }
                }
                events.Add(Event(joinBuffer, SessionEventKind.Join, $"{sender} joined {joinedChannel}", now,
                    Fields(("nick", sender), ("username", senderIdentity.Username), ("host", senderIdentity.Host),
                        ("channel", joinedChannel), ("self", IsCurrentNickname(sender) ? "true" : null))));
                break;
            case "PART":
                if (message.Parameters.Count == 0)
                {
                    break;
                }

                var partedChannel = message.Parameters[0];
                var partBuffer = _state.GetOrCreateBuffer(BufferKind.Channel, partedChannel);
                if (_state.TryGetChannel(partedChannel, out var partedState))
                {
                    partedState!.RemoveMember(sender);
                }
                var partReason = message.Parameters.Count > 1 ? $" ({message.Parameters[1]})" : string.Empty;
                events.Add(Event(partBuffer, SessionEventKind.Part, $"{sender} left {partedChannel}{partReason}", now,
                    Fields(("nick", sender), ("username", senderIdentity.Username), ("host", senderIdentity.Host),
                        ("channel", partedChannel), ("reason", message.Parameters.Count > 1 ? message.Parameters[1] : null),
                        ("self", IsCurrentNickname(sender) ? "true" : null))));
                if (IsCurrentNickname(sender))
                {
                    _state.RemoveChannel(partedChannel);
                }
                break;
            case "QUIT":
                var quitReason = message.Parameters.Count > 0 ? $" ({message.Parameters[0]})" : string.Empty;
                foreach (var channel in _state.Channels.Where(channel => channel.RemoveMember(sender)).ToArray())
                {
                    var quitBuffer = _state.GetOrCreateBuffer(BufferKind.Channel, channel.Name);
                    events.Add(Event(quitBuffer, SessionEventKind.Part, $"{sender} quit{quitReason}", now,
                        Fields(("nick", sender), ("username", senderIdentity.Username), ("host", senderIdentity.Host),
                            ("channel", channel.Name), ("reason", message.Parameters.Count > 0 ? message.Parameters[0] : null), ("event", "quit"))));
                }
                break;
            case "KILL":
                if (message.Parameters.Count >= 1 && IsCurrentNickname(message.Parameters[0]))
                {
                    var reason = message.Parameters.Count > 1 ? message.Parameters[1] : "No reason given";
                    events.Add(Status(
                        SessionEventKind.Error,
                        $"You were killed by {sender}: {reason}",
                        now,
                        Fields(("event", "kill"), ("actor", sender), ("reason", reason), ("self", "true"))));
                }
                break;
            case "KICK":
                if (message.Parameters.Count >= 2)
                {
                    var kickChannel = message.Parameters[0];
                    var kickedNick = message.Parameters[1];
                    var kickReason = message.Parameters.Count > 2 ? $" ({message.Parameters[2]})" : string.Empty;
                    var kickBuffer = _state.GetOrCreateBuffer(BufferKind.Channel, kickChannel);
                    if (_state.TryGetChannel(kickChannel, out var kickState))
                    {
                        kickState!.RemoveMember(kickedNick);
                    }
                    var selfKick = IsCurrentNickname(kickedNick);
                    events.Add(Event(kickBuffer, SessionEventKind.Part,
                        selfKick ? $"You were kicked by {sender}{kickReason}" : $"{kickedNick} was kicked by {sender}{kickReason}",
                        now,
                        Fields(("nick", kickedNick), ("actor", sender), ("channel", kickChannel),
                            ("reason", message.Parameters.Count > 2 ? message.Parameters[2] : null), ("event", "kick"),
                            ("self", selfKick ? "true" : null))));
                    if (selfKick)
                    {
                        _state.RemoveChannel(kickChannel);
                    }
                }
                break;
            case "PRIVMSG":
                ProcessPrivmsg(message, sender, now, events);
                break;
            case "NOTICE":
                ProcessNotice(message, sender, now, events);
                break;
            case "WALLOPS":
                ProcessWallops(message, sender, now, events);
                break;
            case "INVITE":
                if (message.Parameters.Count >= 2)
                {
                    events.Add(Status(
                        SessionEventKind.Notice,
                        $"{sender} invited you to {message.Parameters[1]}",
                        now,
                        Fields(("event", "invite"), ("nick", sender), ("username", senderIdentity.Username),
                            ("host", senderIdentity.Host), ("channel", message.Parameters[1]), ("private", "true"),
                            ("outputFamily", "invite"), ("routeConfigured", "true"))));
                }
                break;
            case "301":
                if (message.Parameters.Count >= 3)
                {
                    var awayTarget = message.Parameters[1];
                    var awayMessage = message.Parameters[2];
                    if (_lastAwayReplyNickname is not null &&
                        NameComparer().Equals(_lastAwayReplyNickname, awayTarget) &&
                        string.Equals(_lastAwayReplyMessage, awayMessage, StringComparison.Ordinal))
                    {
                        break;
                    }

                    _lastAwayReplyNickname = awayTarget;
                    _lastAwayReplyMessage = awayMessage;

                    var hasAwayQuery =
                        _state.TryGetBuffer(awayTarget, out var awayQuery) &&
                        awayQuery!.Kind == BufferKind.Query;
                    events.Add(Event(
                        hasAwayQuery ? awayQuery! : _state.StatusBuffer,
                        SessionEventKind.Notice,
                        $"{awayTarget} is away: {awayMessage}",
                        now,
                        Fields(
                            ("event", "away.reply"),
                            ("numeric", "301"),
                            ("target", awayTarget),
                            ("routeActive", hasAwayQuery ? null : "true"))));
                }
                break;
            case "305":
                _state.SetAway(false);
                events.Add(Status(
                    SessionEventKind.Status,
                    "You are no longer marked away",
                    now,
                    Fields(("event", "away"), ("away", "false"), ("routeActive", "true"))));
                break;
            case "306":
                _state.SetAway(true);
                events.Add(Status(
                    SessionEventKind.Status,
                    "You are now marked away",
                    now,
                    Fields(("event", "away"), ("away", "true"), ("routeActive", "true"))));
                break;
            case "381":
                _operAttemptPending = false;
                var operSuccess = IrcTextFormatting.Parse(Last(message)).PlainText;
                events.Add(Status(
                    SessionEventKind.Status,
                    $"IRC operator authentication succeeded: {operSuccess}",
                    now,
                    Fields(
                        ("event", "oper"),
                        ("numeric", "381"),
                        ("routeActive", "true"))));
                break;
            case "464" when _operAttemptPending:
                _operAttemptPending = false;
                var operPasswordFailure = IrcTextFormatting.Parse(Last(message)).PlainText;
                events.Add(Status(
                    SessionEventKind.Error,
                    $"IRC operator authentication failed: {operPasswordFailure}",
                    now,
                    Fields(
                        ("event", "oper"),
                        ("numeric", "464"),
                        ("routeActive", "true"))));
                break;
            case "464":
                events.Add(Status(
                    SessionEventKind.Error,
                    $"Authentication failed: {Last(message).TrimEnd('.')} Automatic reconnect was not started",
                    now,
                    Fields(("event", "authentication"), ("numeric", "464"))));
                break;
            case "491":
                _operAttemptPending = false;
                var operFailure = IrcTextFormatting.Parse(Last(message)).PlainText;
                events.Add(Status(
                    SessionEventKind.Error,
                    $"IRC operator authentication failed: {operFailure}",
                    now,
                    Fields(
                        ("event", "oper"),
                        ("numeric", "491"),
                        ("routeActive", "true"))));
                break;
            case "501" when message.Parameters.Count == 2 &&
                !string.IsNullOrWhiteSpace(Last(message)):
            case "502":
                events.Add(Status(
                    SessionEventKind.Error,
                    $"Could not set user modes: {Last(message)}",
                    now,
                    Fields(("event", "usermodes"), ("numeric", message.Command))));
                break;
            case "302":
                foreach (var entry in Last(message).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var equals = entry.IndexOf('=');
                    var at = entry.LastIndexOf('@');
                    if (equals <= 0 || at <= equals || at + 1 >= entry.Length)
                    {
                        continue;
                    }

                    var nickname = entry[..equals].TrimEnd('*');
                    if (!IsCurrentNickname(nickname))
                    {
                        continue;
                    }

                    var usernameStart = equals + 1;
                    if (usernameStart < at && entry[usernameStart] is '+' or '-')
                    {
                        usernameStart++;
                    }

                    if (usernameStart < at)
                    {
                        _state.SetVisibleUsername(entry[usernameStart..at]);
                    }

                    _state.SetVisibleHost(entry[(at + 1)..]);
                    break;
                }
                break;
            case "900":
                if (message.Parameters.Count >= 3)
                {
                    var account = message.Parameters[2];
                    _state.SetAccountName(account);
                    var identity = message.Parameters[1];
                    var userSeparator = identity.IndexOf('!');
                    var hostSeparator = identity.LastIndexOf('@');

                    if (userSeparator >= 0 &&
                        userSeparator + 1 < hostSeparator)
                    {
                        _state.SetVisibleUsername(
                            identity[(userSeparator + 1)..hostSeparator]);
                    }

                    if (hostSeparator >= 0 &&
                        hostSeparator + 1 < identity.Length)
                    {
                        _state.SetVisibleHost(identity[(hostSeparator + 1)..]);
                    }
                    events.Add(Status(
                        SessionEventKind.Status,
                        $"Logged in as {account}",
                        now,
                        Fields(("event", "account.login"), ("account", account), ("numeric", "900"))));
                }
                break;
            case "901" when message.Parameters.Count == 3 &&
                ParsePrefix(message.Parameters[1]) is (_, not null, not null) &&
                !string.IsNullOrWhiteSpace(Last(message)):
                _state.SetAccountName(null);
                events.Add(Status(
                    SessionEventKind.Server,
                    Last(message),
                    now,
                    Fields(("numeric", "901"))));
                break;
            case "396":
                if (message.Parameters.Count >= 2)
                {
                    var visibleHost = message.Parameters[1];
                    _state.SetVisibleHost(visibleHost);
                    var source = message.Parameters.Count >= 3
                        ? ParentheticalDetail(Last(message))
                        : null;
                    var suffix = source is null
                        ? string.Empty
                        : $" ({char.ToLowerInvariant(source[0])}{source[1..]})";
                    events.Add(Status(
                        SessionEventKind.Status,
                        $"Hidden host is now {visibleHost}{suffix}",
                        now,
                        Fields(("event", "host.hidden"), ("host", visibleHost), ("numeric", "396"))));
                }
                break;
            case "NICK":
                if (message.Parameters.Count == 0)
                {
                    break;
                }

                var newNickname = message.Parameters[0];
                var nameComparer = new IrcNameComparer(_state.CaseMapping);
                var selfNickChange = nameComparer.Equals(sender, CurrentNickname);

                if (!selfNickChange && nameComparer.Equals(newNickname, CurrentNickname))
                {
                    // IRCnet follows numeric 043 with a normal NICK message when the
                    // affected client shares a suitable channel. The state change and
                    // user-facing notification were already applied from 043.
                    foreach (var channel in _state.Channels)
                    {
                        channel.RenameMember(sender, newNickname);
                    }

                    break;
                }

                if (selfNickChange)
                {
                    ApplySelfNicknameChange(sender, newNickname, now, events);
                    break;
                }

                var nickChannels = _state.Channels
                    .Where(channel => channel.RenameMember(sender, newNickname))
                    .ToArray();

                if (nickChannels.Length == 0)
                {
                    events.Add(Status(
                        SessionEventKind.Nick,
                        $"{sender} is now known as {newNickname}",
                        now,
                        Fields(("oldNick", sender), ("newNick", newNickname),
                            ("username", senderIdentity.Username), ("host", senderIdentity.Host))));
                }
                else
                {
                    foreach (var channel in nickChannels)
                    {
                        events.Add(Event(
                            _state.GetOrCreateBuffer(BufferKind.Channel, channel.Name),
                            SessionEventKind.Nick,
                            $"{sender} is now known as {newNickname}",
                            now,
                            Fields(("oldNick", sender), ("newNick", newNickname), ("username", senderIdentity.Username),
                                ("host", senderIdentity.Host), ("channel", channel.Name))));
                    }
                }
                break;
            case "TOPIC":
                if (message.Parameters.Count >= 2)
                {
                    var topicBuffer = _state.GetOrCreateBuffer(BufferKind.Channel, message.Parameters[0]);
                    var formattedTopic = IrcTextFormatting.Parse(message.Parameters[1]);
                    _state.GetOrCreateChannel(message.Parameters[0]).Topic = message.Parameters[1];
                    events.Add(Event(
                        topicBuffer,
                        SessionEventKind.Topic,
                        $"{sender} changed the topic to: {formattedTopic.PlainText}",
                        now,
                        Fields(("channel", message.Parameters[0]), ("topic", formattedTopic.PlainText)),
                        formattedContent: formattedTopic));
                }

                break;
            case "MODE":
                if (message.Parameters.Count >= 2)
                {
                    var modeTarget = message.Parameters[0];
                    var modeChange = string.Join(' ', message.Parameters.Skip(1));
                    if (Features.IsChannel(modeTarget))
                    {
                        var modeBuffer = _state.GetOrCreateBuffer(BufferKind.Channel, modeTarget);
                        var removedBanMasks = ApplyModes(
                            _state.GetOrCreateChannel(modeTarget), message.Parameters.Skip(1).ToArray(), reset: false);
                        var modeEvent = Event(modeBuffer, SessionEventKind.Mode, $"{sender} sets mode {modeChange}", now,
                            Fields(("actor", sender), ("channel", modeTarget), ("modes", message.Parameters[1]),
                                ("parameters", string.Join(' ', message.Parameters.Skip(2)))));
                        events.Add(removedBanMasks is null ? modeEvent : modeEvent with { RemovedBanMasks = removedBanMasks });
                    }
                    else
                    {
                        if (new IrcNameComparer(_state.CaseMapping).Equals(modeTarget, CurrentNickname))
                        {
                            _state.ApplyUserModes(message.Parameters[1]);
                        }
                        events.Add(Status(SessionEventKind.Mode, $"{sender} sets mode {modeChange} on {modeTarget}", now));
                    }
                }

                break;
            case "331":
                if (message.Parameters.Count >= 2)
                {
                    var topicChannel = message.Parameters[1];
                    var topicRequestId = _channelQueries.Complete(
                        topicChannel,
                        ChannelQueryKind.Topic);

                    if (_state.TryGetChannel(topicChannel, out var noTopicState))
                    {
                        noTopicState!.Topic = null;
                        noTopicState.TopicSetBy = null;
                        noTopicState.TopicSetAt = null;
                    }

                    var noTopicBuffer = _state.TryGetBuffer(topicChannel, out var existingNoTopicBuffer)
                        ? existingNoTopicBuffer!
                        : _state.StatusBuffer;

                    events.Add(Event(
                        noTopicBuffer,
                        SessionEventKind.Topic,
                        Last(message),
                        now,
                        Fields(
                            ("numeric", "331"),
                            ("channel", topicChannel),
                            ("outputFamily", topicRequestId is null ? null : "topic"),
                            ("outputRequestId", topicRequestId?.ToString("D")),
                            ("outputEnd", topicRequestId is null ? null : "true"))));
                }

                break;
            case "332":
                if (message.Parameters.Count >= 3)
                {
                    var topicChannel = message.Parameters[1];
                    var topicRequestId = _channelQueries.CompleteWithFollowUp(
                        topicChannel,
                        ChannelQueryKind.Topic,
                        "333");
                    var topicBuffer = _state.TryGetBuffer(topicChannel, out var existingTopicBuffer)
                        ? existingTopicBuffer!
                        : _state.StatusBuffer;
                    var formattedTopic = IrcTextFormatting.Parse(message.Parameters[2]);

                    if (_state.TryGetChannel(topicChannel, out var receivedTopicState))
                    {
                        receivedTopicState!.Topic = message.Parameters[2];
                    }

                    events.Add(Event(
                        topicBuffer,
                        SessionEventKind.Topic,
                        $"Topic: {formattedTopic.PlainText}",
                        now,
                        Fields(
                            ("channel", topicChannel),
                            ("topic", formattedTopic.PlainText),
                            ("outputFamily", topicRequestId is null ? null : "topic"),
                            ("outputRequestId", topicRequestId?.ToString("D")),
                            ("outputEnd", topicRequestId is null ? null : "true"),
                            ("outputFollowUp", topicRequestId is null ? null : "true")),
                        formattedContent: formattedTopic));
                }

                break;
            case "333":
                if (message.Parameters.Count >= 4)
                {
                    var topicChannel = message.Parameters[1];
                    var topicSetter = NickFromPrefix(message.Parameters[2]);
                    DateTimeOffset? topicSetAt = long.TryParse(message.Parameters[3], out var topicTimestamp)
                        ? DateTimeOffset.FromUnixTimeSeconds(topicTimestamp).ToLocalTime()
                        : null;

                    if (_state.TryGetChannel(topicChannel, out var topicInfoState))
                    {
                        topicInfoState!.TopicSetBy = topicSetter;
                        topicInfoState.TopicSetAt = topicSetAt;
                    }

                    var topicInfoBuffer = _state.TryGetBuffer(topicChannel, out var existingTopicInfoBuffer)
                        ? existingTopicInfoBuffer!
                        : _state.StatusBuffer;
                    var setAtText = topicSetAt is null
                        ? string.Empty
                        : $" on {topicSetAt:yyyy-MM-dd 'at' HH:mm:ss}";

                    events.Add(Event(
                        topicInfoBuffer,
                        SessionEventKind.Topic,
                        $"Set by: {topicSetter}{setAtText}",
                        now,
                        Fields(
                            ("setter", topicSetter),
                            ("timestamp", message.Parameters[3]),
                            ("channel", topicChannel),
                            ("outputFamily", followUpRequestId is null ? null : "topic"),
                            ("outputRequestId", followUpRequestId?.ToString("D")),
                            ("outputEnd", followUpRequestId is null ? null : "true"))));
                }

                break;
            case "341":
                if (message.Parameters.Count >= 2)
                {
                    var invitedNick = message.Parameters[^2];
                    var invitedChannel = message.Parameters[^1];
                    events.Add(Status(
                        SessionEventKind.Notice,
                        $"Invited {invitedNick} to {invitedChannel}",
                        now,
                        Fields(("event", "invite.confirmation"), ("nick", invitedNick),
                            ("channel", invitedChannel), ("numeric", "341"),
                            ("outputFamily", "invite"), ("routeConfigured", "true"),
                            ("outputEnd", "true"))));
                }
                break;
            case "329":
                if (message.Parameters.Count >= 3)
                {
                    var createdChannel = message.Parameters[1];
                    DateTimeOffset? createdAt = long.TryParse(
                        message.Parameters[2],
                        out var createdTimestamp)
                        ? DateTimeOffset.FromUnixTimeSeconds(createdTimestamp)
                            .ToLocalTime()
                        : null;

                    if (_state.TryGetChannel(createdChannel, out var createdState))
                    {
                        createdState!.CreatedAt = createdAt;
                    }

                    var createdBuffer = _state.TryGetBuffer(
                        createdChannel,
                        out var existingCreatedBuffer)
                        ? existingCreatedBuffer!
                        : _state.StatusBuffer;

                    events.Add(Event(
                        createdBuffer,
                        SessionEventKind.ChannelInfo,
                        createdAt is null
                            ? "Created: unknown"
                            : $"Created: {createdAt:yyyy-MM-dd 'at' HH:mm:ss}",
                        now,
                        Fields(
                            ("timestamp", message.Parameters[2]),
                            ("channel", createdChannel),
                            ("outputFamily", followUpRequestId is null ? null : "mode"),
                            ("outputRequestId", followUpRequestId?.ToString("D")),
                            ("outputEnd", followUpRequestId is null ? null : "true"))));
                }

                break;
            case "328":
                if (message.Parameters.Count >= 3)
                {
                    var urlChannel = message.Parameters[1];
                    events.Add(Event(
                        _state.GetOrCreateBuffer(BufferKind.Channel, urlChannel),
                        SessionEventKind.ChannelInfo,
                        $"URL: {message.Parameters[2]}",
                        now,
                        Fields(("channel", urlChannel), ("url", message.Parameters[2]), ("numeric", "328"))));
                }
                break;
            case "324":
                if (message.Parameters.Count >= 3)
                {
                    var modeChannel = message.Parameters[1];
                    var (modeRequestId, automaticModeReply, _) = _channelQueries.CompleteRequest(
                        modeChannel,
                        ChannelQueryKind.Mode,
                        followUpCommand: "329");
                    var modeText = string.Join(
                        ' ',
                        message.Parameters.Skip(2));

                    if (_state.TryGetChannel(modeChannel, out var modeState))
                    {
                        ApplyModes(
                            modeState!,
                            message.Parameters.Skip(2).ToArray(),
                            reset: true);
                    }

                    if (modeRequestId is { } requestId)
                    {
                        var modeBuffer = _state.TryGetBuffer(
                            modeChannel,
                            out var existingModeBuffer)
                            ? existingModeBuffer!
                            : _state.StatusBuffer;

                        events.Add(Event(
                            modeBuffer,
                            SessionEventKind.ChannelInfo,
                            $"Channel modes for {modeChannel}: {modeText}",
                            now,
                            Fields(
                                ("numeric", "324"),
                                ("channel", modeChannel),
                                ("modes", modeText),
                                ("outputFamily", "mode"),
                                ("outputRequestId", requestId.ToString("D")),
                                ("outputEnd", "true"),
                                ("outputFollowUp", "true"))));
                    }

                    else if (automaticModeReply &&
                        modeState is not null &&
                        _state.TryGetBuffer(modeChannel, out var joinModeBuffer))
                    {
                        var modes = message.Parameters[2];
                        events.Add(Event(
                            joinModeBuffer!,
                            SessionEventKind.ChannelInfo,
                            $"Modes: {modes}",
                            now,
                            Fields(
                                ("numeric", "324"),
                                ("channel", modeChannel),
                                ("modes", modes),
                                ("onJoin", "modes"))));
                    }
                }

                break;
            case "325":
                if (message.Parameters.Count >= 3)
                {
                    var uniqueOperatorChannel = message.Parameters[1];
                    var uniqueOperatorNick = message.Parameters[2];
                    events.Add(Event(
                        _state.GetOrCreateBuffer(
                            BufferKind.Channel,
                            uniqueOperatorChannel),
                        SessionEventKind.ChannelInfo,
                        $"Unique channel operator: {uniqueOperatorNick}",
                        now,
                        Fields(
                            ("numeric", "325"),
                            ("channel", uniqueOperatorChannel),
                            ("nick", uniqueOperatorNick))));
                }

                break;
            case "221":
                if (message.Parameters.Count >= 2)
                {
                    var suppressOutput = _automaticUserModeQueryPending;
                    _automaticUserModeQueryPending = false;
                    _state.ApplyUserModes(message.Parameters[1], reset: true);
                    if (!suppressOutput)
                    {
                        events.Add(Status(
                            SessionEventKind.Mode,
                            $"User modes: {string.Join(' ', message.Parameters.Skip(1))}",
                            now));
                    }
                }

                break;
            case "470":
                if (message.Parameters.Count >= 3)
                {
                    var requestedChannel = message.Parameters[1];
                    var forwardedChannel = message.Parameters[2];
                    events.Add(Event(
                        _state.GetOrCreateBuffer(BufferKind.Channel, forwardedChannel),
                        SessionEventKind.ChannelInfo,
                        $"Forwarded from {requestedChannel} to {forwardedChannel}",
                        now,
                        Fields(("channel", forwardedChannel), ("forwardFrom", requestedChannel),
                            ("numeric", "470"), ("joinForward", "true"))));
                }
                break;
            case "432":
                var invalidNick = message.Parameters.Count >= 2 ? message.Parameters[1] : "unknown";
                events.Add(Status(
                    SessionEventKind.Error,
                    $"Invalid nickname: {invalidNick}",
                    now,
                    Fields(("numeric", "432"), ("routeActive", "true"))));
                break;
            case "433":
                var usedNick = message.Parameters.Count >= 2 ? message.Parameters[1] : "unknown";
                events.Add(Status(SessionEventKind.Error, $"Nickname is already in use: {usedNick}", now,
                    Fields(("routeActive", "true"))));
                break;
            case "437":
                var unavailableTarget = message.Parameters.Count >= 2 ? message.Parameters[1] : "unknown";
                var unavailableKind = Features.IsChannel(unavailableTarget) ? "Channel" : "Nickname";
                events.Add(Status(SessionEventKind.Error,
                    $"{unavailableKind} is temporarily unavailable: {unavailableTarget}", now,
                    Fields(("routeActive", "true"))));
                break;
            case "303":
                // ISON replies are consumed by the session's internal notify monitor.
                break;
            case "730":
            case "731":
            case "732":
            case "733":
                // MONITOR replies are consumed by the session's notify monitor.
                break;
            case "734":
                events.Add(Status(SessionEventKind.Error, "The server MONITOR list is full", now,
                    Fields(("numeric", "734"))));
                break;
            case "281" when Features.Supports("ACCEPT") || Features.Supports("CALLERID"):
                if (!_acceptTruncated && message.Parameters.Count >= 2)
                {
                    var entries = message.Parameters.Skip(1)
                        .SelectMany(parameter => parameter.Split(
                            ' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        .ToArray();
                    var remaining = MaximumAcceptEntries - _acceptResults.Count;
                    _acceptResults.AddRange(entries.Take(remaining));
                    _acceptTruncated = entries.Length > remaining;
                }
                break;
            case "282" when Features.Supports("ACCEPT") || Features.Supports("CALLERID"):
                var acceptedNicknames = _acceptResults.Distinct(NameComparer())
                    .OrderBy(nickname => IrcCaseFold.Fold(nickname, _state.CaseMapping), StringComparer.Ordinal).ToArray();
                var partialAcceptSummary = _acceptTruncated
                    ? $"Showing {acceptedNicknames.Length:N0} entries (partial result)"
                    : null;
                _acceptResults.Clear();
                _acceptTruncated = false;
                if (acceptedNicknames.Length == 0)
                {
                    events.Add(Status(
                        SessionEventKind.Server,
                        "The ACCEPT list is empty",
                        now,
                        Fields(("numeric", "282"))));
                    break;
                }

                var acceptRows = acceptedNicknames
                    .Select(nickname => (IReadOnlyList<string>)new[] { nickname })
                    .ToArray();
                var acceptEntryLabel = acceptedNicknames.Length == 1 ? "entry" : "entries";
                events.Add(Status(
                    SessionEventKind.Server,
                    $"ACCEPT: {partialAcceptSummary ?? $"{acceptedNicknames.Length} nickname(s)"}",
                    now,
                    Fields(("numeric", "282")),
                    new PresentationBlock(
                        "ACCEPT",
                        Table: new PresentationTable(
                            ["Entry"], acceptRows,
                            MaximumWidths: [PresentationTable.UnboundedWidth]),
                        Summary: partialAcceptSummary ?? $"{acceptedNicknames.Length:N0} accept {acceptEntryLabel}")));
                break;
            case "391" when message.Parameters.Count == 3 &&
                !string.IsNullOrWhiteSpace(Last(message)):
                events.Add(Status(SessionEventKind.Server, Last(message), now,
                    Fields(("numeric", "391"))));
                break;
            case "402" when message.Parameters.Count == 3:
                events.Add(Status(SessionEventKind.Error,
                    $"No such server: {message.Parameters[1]}", now,
                    Fields(("numeric", "402"))));
                break;
            case "404":
                var blockedTarget = message.Parameters.Count >= 2 ? message.Parameters[1] : "that target";
                events.Add(Status(SessionEventKind.Error,
                    $"Cannot send to {blockedTarget}: {Last(message).TrimEnd('.')}", now,
                    Fields(("numeric", "404"), ("routeActive", "true"))));
                break;
            case "531":
                var restrictedMessageTarget = message.Parameters.Count >= 2
                    ? message.Parameters[1]
                    : "that user";

                // On this one, we preserve what the server sends because 531 has wildly different
                // outputs across IRCds. We format the target and route it, but let the server
                // explain the why.
                events.Add(Status(
                    SessionEventKind.Error,
                    $"Message to {restrictedMessageTarget} failed: {Last(message)}",
                    now,
                    Fields(
                        ("numeric", "531"),
                        ("target", restrictedMessageTarget),
                        ("routeActive", "true"))));
                break;
            case "407" when message.Parameters.Count == 3 &&
                !string.IsNullOrWhiteSpace(Last(message)):
                events.Add(Status(SessionEventKind.Error,
                    $"{message.Parameters[1]}: {Last(message)}", now,
                    Fields(("numeric", "407"))));
                break;
            case "416" when message.Parameters.Count >= 2 &&
                !string.IsNullOrWhiteSpace(Last(message)):
                events.Add(Status(SessionEventKind.Error,
                    string.Join(' ', message.Parameters.Skip(1)), now,
                    Fields(("numeric", "416"))));
                break;
            case "441" when message.Parameters.Count == 4:
                events.Add(Status(SessionEventKind.Error,
                    $"{message.Parameters[1]} is not on {message.Parameters[2]}", now,
                    Fields(("numeric", "441"))));
                break;
            case "442":
                var missingMembershipChannel = message.Parameters.Count >= 2 ? message.Parameters[1] : "that channel";
                events.Add(Status(SessionEventKind.Error, $"You are not on {missingMembershipChannel}", now,
                    Fields(("numeric", "442"), ("routeActive", "true"))));
                break;
            case "443":
                var existingMember = message.Parameters.Count >= 2 ? message.Parameters[1] : "That nickname";
                var existingMemberChannel = message.Parameters.Count >= 3 ? message.Parameters[2] : "that channel";
                events.Add(Status(SessionEventKind.Error,
                    $"{existingMember} is already on {existingMemberChannel}", now,
                    Fields(("numeric", "443"), ("routeActive", "true"))));
                break;
            case "461":
                var missingParametersCommand = message.Parameters.Count >= 2 ? message.Parameters[1] : "Command";
                if (missingParametersCommand.Equals("OPER", StringComparison.OrdinalIgnoreCase))
                {
                    _operAttemptPending = false;
                }
                events.Add(Status(SessionEventKind.Error,
                    $"{missingParametersCommand} requires more parameters", now,
                    Fields(("numeric", "461"), ("routeActive", "true"))));
                break;
            case "456" when Features.Supports("ACCEPT") || Features.Supports("CALLERID"):
                events.Add(Status(SessionEventKind.Error, "The server ACCEPT list is full", now,
                    Fields(("numeric", "456"), ("routeActive", "true"))));
                break;
            case "457" when Features.Supports("ACCEPT") || Features.Supports("CALLERID"):
                var existingAcceptNickname = message.Parameters.Count >= 2 ? message.Parameters[1] : "That nickname";
                events.Add(Status(SessionEventKind.Error,
                    $"{existingAcceptNickname} is already on your ACCEPT list", now,
                    Fields(("numeric", "457"), ("routeActive", "true"))));
                break;
            case "458" when Features.Supports("ACCEPT") || Features.Supports("CALLERID"):
                var missingAcceptNickname = message.Parameters.Count >= 2 ? message.Parameters[1] : "That nickname";
                events.Add(Status(SessionEventKind.Error,
                    $"{missingAcceptNickname} is not on your ACCEPT list", now,
                    Fields(("numeric", "458"), ("routeActive", "true"))));
                break;
            case "467":
                var keyedChannel = message.Parameters.Count >= 2 ? message.Parameters[1] : "that channel";
                events.Add(Status(SessionEventKind.Error, $"A channel key is already set on {keyedChannel}", now,
                    Fields(("numeric", "467"), ("routeActive", "true"))));
                break;
            case "472":
                var unknownMode = message.Parameters.Count >= 2 ? message.Parameters[1] : "unknown";
                events.Add(Status(SessionEventKind.Error, $"Unknown mode: {unknownMode}", now,
                    Fields(("numeric", "472"), ("routeActive", "true"))));
                break;
            case "481":
                events.Add(Status(SessionEventKind.Error, "Permission denied", now,
                    Fields(("numeric", "481"), ("routeActive", "true"))));
                break;
            case "482":
                var operatorChannel = message.Parameters.Count >= 2 ? message.Parameters[1] : "that channel";
                events.Add(Status(SessionEventKind.Error,
                    $"You are not a channel operator in {operatorChannel}", now,
                    Fields(("numeric", "482"), ("routeActive", "true"))));
                break;
            case "698" when message.Parameters.Count == 5 &&
                    Features.IsChannel(message.Parameters[1]) &&
                    message.Parameters[3].Length == 1 &&
                    !string.IsNullOrWhiteSpace(Last(message)):
                {
                    var buffer = _state.TryGetBuffer(message.Parameters[1], out var channelBuffer) &&
                        channelBuffer is { Kind: BufferKind.Channel }
                        ? channelBuffer
                        : _state.StatusBuffer;
                    events.Add(Event(buffer, SessionEventKind.Server, Last(message), now,
                        Fields(("numeric", "698"))));
                    break;
                }
            case "744" when message.Parameters.Count == 3 &&
                Features.IsChannel(message.Parameters[1]) &&
                !string.IsNullOrWhiteSpace(Last(message)):
                events.Add(Status(SessionEventKind.Error,
                    $"{message.Parameters[1]}: {Last(message)}", now,
                    Fields(("numeric", "744"))));
                break;
            case "353":
                if (message.Parameters.Count >= 4)
                {
                    var namesChannel = message.Parameters[2];
                    var report = _channelQueries.FindNamesReport(namesChannel);
                    var namesState = report?.Roster;
                    if (namesState is null &&
                        _state.TryGetChannel(namesChannel, out var joinedNamesState) &&
                        joinedNamesState is { NamesSynchronized: false })
                    {
                        namesState = joinedNamesState;
                        namesState.BeginNames();
                    }

                    if (namesState is not null)
                    {
                        foreach (var token in message.Parameters[3].Split(
                                     ' ',
                                     StringSplitOptions.RemoveEmptyEntries))
                        {
                            AddName(namesState, token, report);
                        }
                    }
                }

                break;
            case "366":
                if (message.Parameters.Count >= 2)
                {
                    var channelName = message.Parameters[1];
                    var (requestId, _, report) = _channelQueries.CompleteRequest(
                        channelName, ChannelQueryKind.Names);
                    var channel = report?.Roster;
                    if (channel is null &&
                        _state.TryGetChannel(channelName, out var joinedNamesChannel) &&
                        joinedNamesChannel is { NamesSynchronized: false })
                    {
                        channel = joinedNamesChannel;
                        channel.NamesSynchronized = true;
                    }

                    if (channel is null)
                    {
                        break;
                    }
                    var members = channel.Members;
                    var names = members
                        .OrderBy(member => member.Nickname, StringComparer.OrdinalIgnoreCase)
                        .Take(MaximumDisplayedNames)
                        .Select(member =>
                            $"{Features.HighestPrefix(member.PrefixModes)}{member.Nickname}")
                        .ToArray();
                    var ops = members.Count(member =>
                        member.PrefixModes.Contains('o'));
                    var voices = members.Count(member =>
                        member.PrefixModes.Contains('v') &&
                        !member.PrefixModes.Contains('o'));
                    var buffer = _state.TryGetBuffer(channelName, out var channelBuffer)
                        ? channelBuffer!
                        : _state.StatusBuffer;
                    var emptyResult = requestId is not null && names.Length == 0;

                    events.Add(Event(
                        buffer,
                        SessionEventKind.Server,
                        emptyResult
                            ? $"No names returned for {channelName}"
                            : $"NAMES {channelName}",
                        now,
                        Fields(
                            ("numeric", "366"),
                            ("channel", channelName),
                            ("clientResult", emptyResult ? "true" : null),
                            ("outputFamily", requestId is null ? null : "names"),
                            ("outputRequestId", requestId?.ToString("D")),
                            ("outputEnd", requestId is null ? null : "true")),
                        presentation: emptyResult ? null : new PresentationBlock(
                            requestId is null
                                ? $"Users ({channelName}): Total: {members.Count}, Ops: {ops}, Voice: {voices}, Normal: {members.Count - ops - voices}"
                                : $"NAMES: {channelName}",
                            Summary: report?.Truncated == true
                                ? $"Showing {names.Length:N0} users (partial result)"
                                : names.Length < members.Count
                                    ? $"Showing {names.Length:N0} of {members.Count:N0} users (partial result)"
                                    : null,
                            Grid: names,
                            BracketGridCells: true,
                            TitleHighlight: channelName)));
                }

                break;
            case "403":
            case "405":
            case "471":
            case "473":
            case "474":
            case "475":
            case "476":
            case "477":
                var deniedChannel = message.Parameters.Count >= 2 ? message.Parameters[1] : "unknown";
                var denialReason = message.Command switch
                {
                    "403" => "no such channel",
                    "405" => "you have joined too many channels",
                    "471" => "channel is full",
                    "473" => "channel is invite-only",
                    "474" => "you are banned from that channel",
                    "475" => "incorrect channel key",
                    "476" => "invalid channel name or mask",
                    _ => Last(message).TrimEnd('.')
                };
                if (message.Command == "403" ||
                    (message.Command == "477" && deniedChannel.StartsWith('+')))
                {
                    var (requestId, automatic, _) = _channelQueries.CompleteRequest(
                        deniedChannel, ChannelQueryKind.Mode);
                    if (requestId is not null || automatic)
                    {
                        events.Add(Status(
                            SessionEventKind.Error,
                            $"Cannot query modes for {deniedChannel}: {denialReason}",
                            now,
                            Fields(
                                ("numeric", message.Command),
                                ("channel", deniedChannel),
                                ("outputFamily", requestId is null ? null : "mode"),
                                ("outputRequestId", requestId?.ToString("D")),
                                ("outputEnd", requestId is null ? null : "true"))));
                        break;
                    }
                }
                events.Add(Status(
                    SessionEventKind.Error,
                    $"Cannot join {deniedChannel}: {denialReason}",
                    now,
                    Fields(("joinError", "true"), ("channel", deniedChannel), ("numeric", message.Command))));
                break;
            case "716":
                if (message.Parameters.Count >= 2)
                {
                    _pendingCallerId = new PendingCallerId(message.Parameters[1], Last(message));
                }
                break;
            case "717":
                var guardTarget = message.Parameters.Count >= 2
                    ? message.Parameters[1]
                    : _pendingCallerId?.Target ?? "unknown";
                var pairedGuard = _pendingCallerId is { } pendingGuard &&
                    new IrcNameComparer(_state.CaseMapping).Equals(pendingGuard.Target, guardTarget);
                if (_pendingCallerId is { } unpairedGuard && !pairedGuard)
                {
                    events.Add(CallerIdEvent(unpairedGuard.Target, unpairedGuard.Text, notified: false, now));
                }
                var guardText = pairedGuard ? _pendingCallerId!.Text : Last(message);
                events.Add(CallerIdEvent(guardTarget, guardText, pairedGuard, now, notificationOnly: !pairedGuard));
                _pendingCallerId = null;
                break;
            case "718":
                var blockedSender = message.Parameters.Count >= 2 ? message.Parameters[1] : "Someone";
                var blockedSenderAddress = message.Parameters.Count >= 3 ? message.Parameters[2] : null;
                var blockedSenderLabel = string.IsNullOrWhiteSpace(blockedSenderAddress)
                    ? blockedSender
                    : $"{blockedSender} [{blockedSenderAddress}]";
                events.Add(Status(
                    SessionEventKind.CallerId,
                    $"{blockedSenderLabel} tried to message you while you have user mode +{Features.CallerIdMode}",
                    now,
                    Fields(("numeric", "718"), ("outputFamily", "callerid"),
                        ("nick", blockedSender), ("address", blockedSenderAddress),
                        ("serverText", Last(message)), ("routeConfigured", "true"))));
                break;
            case "421":
                var unknownCommand = message.Parameters.Count >= 2
                    ? message.Parameters[1]
                    : "unknown";
                events.Add(Status(
                    SessionEventKind.Error,
                    $"Unknown command: {unknownCommand}",
                    now,
                    Fields(("numeric", "421"), ("routeActive", "true"))));
                break;
            case "351":
                if (!suppressAutomaticVersionOutput)
                {
                    events.Add(Status(
                        SessionEventKind.Server,
                        $"Server version: {string.Join(' ', message.Parameters.Skip(1))}",
                        now,
                        Fields(("numeric", "351"))));
                }
                break;
            case "372":
            case "375":
            case "376":
            case "422":
                events.Add(Status(
                    SessionEventKind.Server,
                    Last(message),
                    now,
                    Fields(("event", "greeting"))));
                break;
            case "704" or "705" or "706" when message.Parameters.Count == 3:
                events.Add(Status(
                    SessionEventKind.Server,
                    Last(message),
                    now,
                    Fields(("numeric", message.Command))));
                break;
            case "ERROR":
                events.Add(Status(SessionEventKind.Error, Last(message), now));
                break;
            default:
                if (_identityQueries.TryCollectUnknownWhois(message))
                {
                    break;
                }
                if (message.Command.All(char.IsDigit))
                {
                    var skipRecipient = message.Parameters.Count > 0 &&
                        (message.Parameters[0] == "*" || IsCurrentNickname(message.Parameters[0]));
                    var numericText = string.Join(' ', message.Parameters.Skip(skipRecipient ? 1 : 0));
                    if (!string.IsNullOrWhiteSpace(numericText))
                    {
                        events.Add(Status(SessionEventKind.Server, numericText, now));
                    }

                    break;
                }

                events.Add(Status(
                    SessionEventKind.Server,
                    $"{message.Command} {string.Join(' ', message.Parameters)}",
                    now));
                break;
        }

        AnnotateJoinInformation(message, events);
        if (message.Command is "QUIT" or "NICK" or "043")
        {
            SetNetworkScriptDelivery(
                events, message.Command == "QUIT" ? SessionEventKind.Part : SessionEventKind.Nick);
        }
        return events;
    }

    private void SetNetworkScriptDelivery(List<SessionEvent> events, SessionEventKind kind)
    {
        var firstIndex = events.FindIndex(item => item.Kind == kind);
        if (firstIndex < 0)
        {
            return;
        }

        var original = events[firstIndex];
        var fields = original.Fields?.ToDictionary(pair => pair.Key, pair => pair.Value);
        fields?.Remove("channel");

        var affectedChannels = new List<SessionEventChannel>();
        var lastIndex = firstIndex;
        for (var index = firstIndex; index < events.Count; index++)
        {
            var copy = events[index];
            if (copy.Kind != kind)
            {
                continue;
            }

            if (copy.Fields?.GetValueOrDefault("channel") is { } channel)
            {
                affectedChannels.Add(new SessionEventChannel(channel, copy.BufferId));
            }

            events[index] = copy with { ScriptDelivery = ScriptEventDelivery.DisplayOnly };
            lastIndex = index;
        }

        var observation = original with
        {
            BufferId = _state.StatusBuffer.Id,
            Fields = fields,
            AffectedChannels = affectedChannels.ToArray()
        };
        events[lastIndex] = events[lastIndex] with
        {
            ScriptDelivery = new ScriptEventDelivery(observation)
        };
    }

    private void AnnotateJoinInformation(
        IrcMessage message,
        List<SessionEvent> events)
    {
        if (message.Command == "JOIN")
        {
            if (message.Parameters.Count > 0 &&
                IsCurrentNickname(NickFromPrefix(message.Prefix)) &&
                _state.TryGetChannel(message.Parameters[0], out var joinedChannel))
            {
                joinedChannel!.PendingJoinInformation =
                    ChannelJoinInformation.Users |
                    ChannelJoinInformation.Topic |
                    ChannelJoinInformation.Created;
            }
            return;
        }

        var information = message.Command switch
        {
            "331" or "332" => ChannelJoinInformation.Topic,
            "333" => ChannelJoinInformation.TopicSetter,
            "329" => ChannelJoinInformation.Created,
            "366" => ChannelJoinInformation.Users,
            _ => ChannelJoinInformation.None
        };
        if ((information == ChannelJoinInformation.None && message.Command != "324") ||
            message.Parameters.Count < 2 ||
            !_state.TryGetChannel(message.Parameters[1], out var foundChannel))
        {
            return;
        }

        var channel = foundChannel!;
        var comparer = NameComparer();
        for (var index = 0; index < events.Count; index++)
        {
            var sessionEvent = events[index];
            if (sessionEvent.Fields is not { } fields ||
                !comparer.Equals(fields.GetValueOrDefault("channel"), channel.Name))
            {
                continue;
            }

            var manual = fields.GetValueOrDefault("outputRequestId") is not null;
            if (manual && information == ChannelJoinInformation.Users)
            {
                continue;
            }

            if (message.Command == "324")
            {
                // Keep a manual MODE query's later creation reply outside join filtering.
                if (manual)
                    channel.PendingJoinInformation &= ~ChannelJoinInformation.Created;
                continue;
            }

            var onJoin = !manual &&
                (channel.PendingJoinInformation & information) != 0;
            channel.PendingJoinInformation &= ~information;

            if (message.Command is "331" or "332")
            {
                channel.PendingJoinInformation &= ~ChannelJoinInformation.TopicSetter;
                if (message.Command == "332" && onJoin)
                    channel.PendingJoinInformation |= ChannelJoinInformation.TopicSetter;
            }

            if (!onJoin) continue;

            events[index] = sessionEvent with
            {
                Fields = new Dictionary<string, string?>(fields, StringComparer.Ordinal)
                {
                    ["onJoin"] = information switch
                    {
                        ChannelJoinInformation.Users => "users",
                        ChannelJoinInformation.Created => "created",
                        _ => "topic"
                    }
                }
            };
        }
    }

    private void ApplySelfNicknameChange(
        string oldNickname,
        string newNickname,
        DateTimeOffset now,
        ICollection<SessionEvent> events,
        bool forcedByCollision = false)
    {
        CurrentNickname = newNickname;

        var affectedChannels = new HashSet<string>(new IrcNameComparer(_state.CaseMapping));
        foreach (var channel in _state.Channels)
        {
            if (channel.RenameMember(oldNickname, newNickname))
            {
                affectedChannels.Add(channel.Name);
            }
        }

        var text = forcedByCollision
            ? $"Nickname collision: you are now known as {newNickname}"
            : $"You are now known as {newNickname}";

        foreach (var buffer in _state.Buffers.Where(buffer =>
                     buffer.Kind is BufferKind.Status or BufferKind.Channel or BufferKind.Query or BufferKind.Results))
        {
            events.Add(Event(
                buffer,
                SessionEventKind.Nick,
                text,
                now,
                Fields(
                    ("oldNick", oldNickname),
                    ("newNick", newNickname),
                    ("channel", buffer.Kind == BufferKind.Channel && affectedChannels.Contains(buffer.Name)
                        ? buffer.Name
                        : null),
                    ("self", "true"),
                    ("numeric", forcedByCollision ? "043" : null))));
        }
    }

    private void ProcessPrivmsg(IrcMessage message, string sender, DateTimeOffset now, ICollection<SessionEvent> events)
    {
        if (message.Parameters.Count < 2)
        {
            return;
        }

        var wireTarget = message.Parameters[0];
        var target = Features.NormalizeMessageTarget(wireTarget);
        var text = message.Parameters[1];
        var isChannel = Features.IsChannel(target);
        var selfMessage = IsCurrentNickname(sender);

        var hasOpeningDelimiter = text.Length >= 2 && text[0] == '\u0001';
        var hasClosingDelimiter = hasOpeningDelimiter && text[^1] == '\u0001';
        var ctcpEnd = hasClosingDelimiter ? text.Length - 1 : text.Length;
        var ctcp = hasOpeningDelimiter ? text[1..ctcpEnd] : null;
        var isAction = ctcp is not null &&
            (ctcp.Equals("ACTION", StringComparison.OrdinalIgnoreCase) ||
             ctcp.StartsWith("ACTION ", StringComparison.OrdinalIgnoreCase));

        if (ctcp is not null && (hasClosingDelimiter || isAction))
        {
            if (selfMessage && !isAction)
            {
                return;
            }
            if (ctcp.StartsWith("DCC ", StringComparison.OrdinalIgnoreCase))
            {
                var identity = ParsePrefix(message.Prefix);
                if (DccOfferParser.TryParse(ctcp, out var offer, out var error))
                {
                    var protocol = offer!.IsSecure
                        ? offer.Type == DccRequestType.Chat ? "SCHAT" : "SSEND"
                        : offer.Type.ToString().ToUpperInvariant();
                    events.Add(Status(SessionEventKind.Notice, $"DCC {protocol} request from {sender}", now,
                        Fields(("event", "dcc.request"), ("nick", sender), ("username", identity.Username),
                            ("host", identity.Host), ("dcc.type", offer.Type.ToString().ToLowerInvariant()),
                            ("dcc.filename", offer.Filename), ("dcc.address", offer.Address),
                            ("dcc.port", offer.Port.ToString(CultureInfo.InvariantCulture)),
                            ("dcc.size", offer.Size?.ToString(CultureInfo.InvariantCulture)),
                            ("dcc.token", offer.PassiveToken), ("dcc.passive", offer.IsPassive ? "true" : "false"),
                            ("dcc.secure", offer.IsSecure ? "true" : "false"),
                            ("dcc.raw", offer.RawPayload), ("message", offer.RawPayload),
                            ("channel", isChannel ? target : null), ("private", isChannel ? null : "true"))));
                }
                else if (DccResumeParser.TryParse(ctcp, out var resume, out _))
                {
                    events.Add(Status(SessionEventKind.Notice,
                        $"DCC {resume!.Operation.ToString().ToUpperInvariant()} from {sender}", now,
                        Fields(("event", "dcc.control"), ("nick", sender),
                            ("username", identity.Username), ("host", identity.Host),
                            ("dcc.operation", resume.Operation.ToString().ToLowerInvariant()),
                            ("dcc.filename", resume.Filename),
                            ("dcc.port", resume.Port.ToString(CultureInfo.InvariantCulture)),
                            ("dcc.position", resume.Position.ToString(CultureInfo.InvariantCulture)),
                            ("dcc.token", resume.PassiveToken), ("dcc.raw", resume.RawPayload),
                            ("message", resume.RawPayload), ("channel", isChannel ? target : null),
                            ("private", isChannel ? null : "true"))));
                }
                else
                {
                    events.Add(Status(SessionEventKind.Error, $"Invalid DCC request from {sender}: {error}", now,
                        Fields(("event", "dcc.invalid"), ("nick", sender),
                            ("username", identity.Username), ("host", identity.Host), ("dcc.raw", ctcp),
                            ("dcc.error", error), ("message", ctcp), ("channel", isChannel ? target : null),
                            ("private", isChannel ? null : "true"))));
                }
            }
            else if (isAction)
            {
                var actionText = IrcTextFormatting.Parse(
                    ctcp.Length == 6 ? string.Empty : ctcp[7..]);
                var actionBuffer = isChannel
                    ? _state.GetOrCreateBuffer(BufferKind.Channel, target)
                    : AutomaticQueryBuffer(selfMessage ? target : sender, message.Prefix, selfMessage);
                if (actionBuffer is null)
                {
                    return;
                }
                var displayedAction = actionText.PlainText.Length == 0
                    ? $"* {sender}"
                    : $"* {sender} {actionText.PlainText}";
                events.Add(Event(actionBuffer, SessionEventKind.Action, displayedAction, now,
                    Fields(("nick", sender), ("self", selfMessage ? "true" : null),
                        ("username", ParsePrefix(message.Prefix).Username),
                        ("host", ParsePrefix(message.Prefix).Host), ("message", actionText.PlainText),
                        ("channel", isChannel ? target : null), ("private", isChannel ? null : "true")),
                    formattedContent: actionText) with
                {
                    IsHighlighted = isChannel && !selfMessage &&
                        ContainsNickname(actionText.PlainText, CurrentNickname)
                });
            }
            else
            {
                var ctcpBuffer = isChannel
                    ? _state.GetOrCreateBuffer(BufferKind.Channel, target)
                    : _state.StatusBuffer;
                var displayedCtcp = ctcp.StartsWith("PING ", StringComparison.OrdinalIgnoreCase)
                    ? "PING"
                    : ctcp;
                events.Add(Event(ctcpBuffer, SessionEventKind.Notice, $"CTCP from {sender}: {displayedCtcp}", now,
                    Fields(("event", "ctcp"), ("outputFamily", "ctcp"), ("routeConfigured", "true"),
                        ("nick", sender), ("username", ParsePrefix(message.Prefix).Username),
                        ("host", ParsePrefix(message.Prefix).Host), ("message", ctcp),
                        ("channel", isChannel ? target : null), ("private", isChannel ? null : "true"))));
            }

            return;
        }

        var formattedText = IrcTextFormatting.Parse(text);
        var plainText = formattedText.PlainText;
        var buffer = isChannel
            ? _state.GetOrCreateBuffer(BufferKind.Channel, target)
            : AutomaticQueryBuffer(selfMessage ? target : sender, message.Prefix, selfMessage);
        if (buffer is null)
        {
            return;
        }

        var isHighlighted = isChannel && !selfMessage &&
            ContainsNickname(plainText, CurrentNickname);
        string? nickPrefix = null;
        if (Features.IsChannel(target) && _state.TryGetChannel(target, out var messageChannel) &&
            messageChannel!.TryGetMember(sender, out var messageMember))
        {
            nickPrefix = Features.HighestPrefix(messageMember!.PrefixModes)?.ToString();
        }
        events.Add(Event(buffer, SessionEventKind.Message, $"<{nickPrefix}{sender}> {plainText}", now,
            Fields(("nick", sender), ("self", selfMessage ? "true" : null),
                ("username", ParsePrefix(message.Prefix).Username),
                ("host", ParsePrefix(message.Prefix).Host), ("nickPrefix", nickPrefix), ("message", plainText),
                ("channel", isChannel ? target : null), ("private", isChannel ? null : "true"),
                ("controlCount", text.Count(character => char.IsControl(character)).ToString())),
            formattedContent: formattedText) with
        {
            IsHighlighted = isHighlighted
        });
    }

    private BufferState? AutomaticQueryBuffer(string nickname, string? senderPrefix, bool selfMessage)
    {
        const int maximumAutomaticQueries = 100;
        if (_state.TryGetBuffer(nickname, out var existing)) return existing!;

        if (!selfMessage && QueryIgnoreMatcher is { } ignoreMatcher)
        {
            var (_, username, host) = ParsePrefix(senderPrefix);
            if (ignoreMatcher(_state.Id, nickname, username, host, _state.CaseMapping))
            {
                return null;
            }
        }

        return _state.Buffers.Count(buffer => buffer.Kind == BufferKind.Query) >= maximumAutomaticQueries
            ? _state.StatusBuffer
            : _state.GetOrCreateBuffer(BufferKind.Query, nickname);
    }

    private void ProcessWallops(
        IrcMessage message,
        string sender,
        DateTimeOffset now,
        ICollection<SessionEvent> events)
    {
        if (message.Parameters.Count == 0)
        {
            return;
        }

        var text = message.Parameters[^1];
        string? wallopsType = text switch
        {
            _ when text.StartsWith("LOCOPS - ", StringComparison.Ordinal) ||
                   text.StartsWith("SLOCOPS - ", StringComparison.Ordinal) => "locops",
            _ when text.StartsWith("OPERWALL - ", StringComparison.Ordinal) => "operwall",
            _ when text.StartsWith("ADMINWALL - ", StringComparison.Ordinal) => "adminwall",
            _ => null
        };

        var identity = ParsePrefix(message.Prefix);
        var formattedText = IrcTextFormatting.Parse(text);
        events.Add(Event(
            _state.StatusBuffer,
            SessionEventKind.Notice,
            $"WALLOPS from {sender}: {formattedText.PlainText}",
            now,
            Fields(
                ("event", "wallops"),
                ("nick", sender),
                ("username", identity.Username),
                ("host", identity.Host),
                ("message", formattedText.PlainText),
                ("wallopsType", wallopsType),
                ("outputFamily", "wallops"),
                ("routeConfigured", "true")),
            formattedContent: formattedText));
    }

    private void ProcessNotice(IrcMessage message, string sender, DateTimeOffset now, ICollection<SessionEvent> events)
    {
        if (message.Parameters.Count < 2)
        {
            return;
        }

        var target = Features.NormalizeMessageTarget(message.Parameters[0]);
        var noticeIsChannel = Features.IsChannel(target);
        var noticeIsServer = IsServerNoticeSource(message.Prefix);
        var selfMessage = !noticeIsServer && IsCurrentNickname(sender);

        var buffer = _state.StatusBuffer;
        if (noticeIsChannel && !selfMessage)
        {
            buffer = _state.GetOrCreateBuffer(BufferKind.Channel, target);
        }
        else if (noticeIsChannel &&
                 _state.TryGetBuffer(target, out var existingChannel) &&
                 existingChannel is { Kind: BufferKind.Channel })
        {
            buffer = existingChannel;
        }
        var text = message.Parameters[1];
        if (!noticeIsServer &&
            text.Length >= 2 && text[0] == '\u0001' && text[^1] == '\u0001')
        {
            if (selfMessage)
            {
                return;
            }
            var ctcp = text[1..^1];
            var replyIdentity = ParsePrefix(message.Prefix);
            var replyFields = Fields(
                ("outputFamily", "ctcp"),
                ("sender", sender),
                ("username", replyIdentity.Username),
                ("host", replyIdentity.Host),
                ("outputEnd", "true"));
            if (ctcp.StartsWith("PING ", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(ctcp[5..], out var sentAt))
            {
                var elapsed = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - sentAt);
                events.Add(Event(buffer, SessionEventKind.Notice, $"CTCP PING reply from {sender}: {elapsed / 1000d:0.000} seconds", now,
                    replyFields));
            }
            else if (ctcp.Equals("PING", StringComparison.OrdinalIgnoreCase))
            {
                events.Add(Event(buffer, SessionEventKind.Notice, $"CTCP PING reply from {sender}.", now,
                    replyFields));
            }
            else
            {
                var separator = ctcp.IndexOf(' ');
                var command = (separator < 0 ? ctcp : ctcp[..separator]).ToUpperInvariant();
                var payload = separator < 0 ? string.Empty : ctcp[(separator + 1)..].TrimStart();
                var formatted = payload.Length == 0
                    ? $"CTCP {command} reply from {sender}."
                    : $"CTCP {command} reply from {sender}: {payload}";
                events.Add(Event(buffer, SessionEventKind.Notice, formatted, now,
                    replyFields));
            }

            return;
        }

        var noticeIdentity = ParsePrefix(message.Prefix);
        var formattedText = IrcTextFormatting.Parse(text);
        var displayedText = selfMessage
            ? $"->{target}<- {formattedText.PlainText}"
            : $"-{sender}- {formattedText.PlainText}";
        events.Add(Event(buffer, SessionEventKind.Notice, displayedText, now,
            Fields(("nick", sender), ("self", selfMessage ? "true" : null),
                ("username", noticeIdentity.Username),
                ("host", noticeIdentity.Host),
                ("message", formattedText.PlainText),
                ("serverNotice", noticeIsServer ? "true" : null),
                ("target", noticeIsChannel || noticeIsServer ? null : message.Parameters[0]),
                ("channel", noticeIsChannel ? target : null),
                ("private", noticeIsChannel || noticeIsServer ? null : "true"),
                ("outputFamily", noticeIsChannel ? null : noticeIsServer ? "snotice" : "notice"),
                ("routeConfigured", noticeIsChannel ? null : "true")),
            formattedContent: formattedText));
    }

    private bool IsServerNoticeSource(string? prefix)
    {
        if (string.IsNullOrEmpty(prefix))
        {
            return true;
        }

        if (prefix.IndexOfAny(['!', '@']) >= 0)
        {
            return false;
        }

        // A bare source may be a nickname, so also check the known server name.
        return prefix.Contains('.') ||
            prefix.Equals(_state.ServerName, StringComparison.OrdinalIgnoreCase);
    }

    private SessionEvent Status(
        SessionEventKind kind,
        string text,
        DateTimeOffset now,
        IReadOnlyDictionary<string, string?>? fields = null,
        PresentationBlock? presentation = null) =>
        _eventBuilder.Status(kind, text, now, fields, presentation);

    private SessionEvent CallerIdEvent(
        string target,
        string serverText,
        bool notified,
        DateTimeOffset now,
        bool notificationOnly = false)
    {
        var text = notificationOnly
            ? $"{target} was notified that your message was blocked by server-side ignore (+{Features.CallerIdMode})"
            : $"Message to {target} was blocked by server-side ignore (+{Features.CallerIdMode})" +
              (notified ? "; they were notified" : string.Empty);
        return Status(
            SessionEventKind.CallerId,
            text,
            now,
            Fields(("outputFamily", "callerid"), ("target", target),
                ("serverText", serverText), ("routeConfigured", "true")));
    }

    private SessionEvent Event(
        BufferState buffer,
        SessionEventKind kind,
        string text,
        DateTimeOffset now,
        IReadOnlyDictionary<string, string?>? fields = null,
        PresentationBlock? presentation = null,
        IrcFormattedText? formattedContent = null) =>
        _eventBuilder.Create(buffer, kind, text, now, fields, presentation, formattedContent);

    private static string Last(IrcMessage message) => message.Parameters.Count == 0 ? string.Empty : message.Parameters[^1];

    private static bool IsWelcomeNumeric(string command) => command is "002" or "003" or "004" or
        "250" or "251" or "252" or "253" or "254" or "255" or "256" or "257" or "258" or "259" or
        "260" or "261" or "262" or "263" or "264" or "265" or "266";

    private IEqualityComparer<string> NameComparer() => new IrcNameComparer(_state.CaseMapping);

    private static string? ParentheticalDetail(string value)
    {
        var open = value.LastIndexOf('(');
        var close = value.LastIndexOf(')');
        if (open < 0 || close <= open + 1) return null;
        var detail = value[(open + 1)..close].Trim().TrimEnd('.');
        return detail.Length == 0 ? null : detail;
    }

    private sealed record PendingCallerId(string Target, string Text);

    private enum AutomaticVersionProbeState
    {
        None,
        AwaitingVersion,
        ReceivingIsupport
    }

    private bool ObserveAutomaticVersionProbe(IrcMessage message)
    {
        switch (_automaticVersionProbeState)
        {
            case AutomaticVersionProbeState.AwaitingVersion
                when message.Command == "351":
                _automaticVersionProbeState =
                    AutomaticVersionProbeState.ReceivingIsupport;
                return true;

            case AutomaticVersionProbeState.ReceivingIsupport
                when message.Command == "005":
                return true;

            case AutomaticVersionProbeState.ReceivingIsupport:
                _automaticVersionProbeState =
                    AutomaticVersionProbeState.None;
                return false;

            case AutomaticVersionProbeState.AwaitingVersion
                when message.Command == "421" &&
                     message.Parameters.Count >= 2 &&
                     message.Parameters[1].Equals(
                         "VERSION",
                         StringComparison.OrdinalIgnoreCase):
                _automaticVersionProbeState =
                    AutomaticVersionProbeState.None;
                return false;

            default:
                return false;
        }
    }

    internal void ObserveConnectionMetadata(IrcMessage message)
    {
        if (message.Command == "004" && message.Parameters.Count >= 2)
        {
            _state.SetServerName(message.Parameters[1]);
            if (message.Parameters.Count >= 3)
            {
                Features.ObserveServerSoftware(message.Parameters[2]);
            }
        }
        else if (message.Command == "001")
        {
            _state.SetServerName(message.Prefix);
        }

        var secureWhoisNumeric = message.Command == "671" ||
            message.Command == "320" && Features.DaemonFamily == IrcDaemonFamily.IrcNet;

        if (secureWhoisNumeric && message.Parameters.Count >= 2 &&
            new IrcNameComparer(_state.CaseMapping).Equals(message.Parameters[1], CurrentNickname))
        {
            _state.SetUpstreamTls(true);
        }

        var sojuSignature = message.Command == "004" &&
            message.Parameters.Count >= 3 &&
            message.Parameters[2].Equals("soju", StringComparison.OrdinalIgnoreCase);

        var irssiProxySignature = message.Command == "002" &&
            message.Parameters.Count >= 2 &&
            message.Parameters[^1].StartsWith(
                "Your host is irssi-proxy, running version ", StringComparison.OrdinalIgnoreCase);

        var lurkerSignature = message.Command == "CAP" &&
            message.Prefix?.Equals("lurker.bouncer", StringComparison.OrdinalIgnoreCase) == true;

        var ircCloudSignature = message.Command == "CAP" &&
            message.Prefix?.Equals("bnc.irccloud.com", StringComparison.OrdinalIgnoreCase) == true;

        var shroudBncSignature = message.Command == "NOTICE" &&
            message.Parameters.Count >= 2 &&
            message.Parameters[0].Equals("AUTH", StringComparison.OrdinalIgnoreCase) &&
            message.Parameters[^1].StartsWith("*** shroudBNC ", StringComparison.OrdinalIgnoreCase);

        var zncToken = message.Command == "005" && message.Parameters
            .Skip(1)
            .Select(parameter => parameter.Split('=', 2)[0])
            .Any(name => name.Equals("ZNC", StringComparison.OrdinalIgnoreCase));
        var zncPrefix = message.Prefix?.Contains("znc.in", StringComparison.OrdinalIgnoreCase) == true ||
            message.Prefix?.StartsWith("*status", StringComparison.OrdinalIgnoreCase) == true;
        if (zncToken || zncPrefix)
        {
            _state.SetBouncer("ZNC");
        }
        else if (lurkerSignature)
        {
            _state.SetBouncer("Lurker");
        }
        else if (ircCloudSignature)
        {
            _state.SetBouncer("IRCCloud");
        }
        else if (shroudBncSignature)
        {
            _state.SetBouncer("shroudBNC");
        }
        else if (sojuSignature)
        {
            _state.SetBouncer("soju");
        }
        else if (irssiProxySignature)
        {
            _state.SetBouncer("Irssi Proxy");

            const string proxySuffix = ".proxy";
            if (message.Prefix?.EndsWith(
                    proxySuffix,
                    StringComparison.OrdinalIgnoreCase) == true)
            {
                var networkName = message.Prefix[..^proxySuffix.Length];
                Features.ObserveNetworkName(networkName);
            }
        }
    }

    public static string NickFromPrefix(string? prefix)
    {
        if (string.IsNullOrEmpty(prefix))
        {
            return "server";
        }

        var separator = prefix.IndexOfAny(['!', '@']);
        return separator < 0 ? prefix : prefix[..separator];
    }

    private bool IsCurrentNickname(string nickname) =>
        new IrcNameComparer(_state.CaseMapping).Equals(nickname, CurrentNickname);

    private void AddName(ChannelState channel, string token, NamesReport? report)
    {
        var prefixModes = new List<char>();
        var offset = 0;
        while (offset < token.Length && Features.TryGetPrefixMode(token[offset], out var mode))
        {
            prefixModes.Add(mode);
            offset++;
        }

        if (offset >= token.Length)
        {
            return;
        }

        var identity = ParsePrefix(token[offset..]);
        if (report is not null && channel.MemberCount >= MaximumDisplayedNames &&
            !channel.TryGetMember(identity.Nickname, out _))
        {
            report.Truncated = true;
            return;
        }

        var member = channel.GetOrAddMember(identity.Nickname, identity.Username, identity.Host);
        member.ClearPrefixModes();
        foreach (var mode in prefixModes)
        {
            member.AddPrefixMode(mode);
        }
    }

    private IReadOnlyList<string>? ApplyModes(ChannelState channel, IReadOnlyList<string> parameters, bool reset)
    {
        if (parameters.Count == 0)
        {
            return null;
        }

        if (reset)
        {
            channel.ResetModes();
        }

        List<string>? removedBanMasks = null;
        var adding = true;
        var parameterIndex = 1;
        foreach (var mode in parameters[0])
        {
            if (mode == '+')
            {
                adding = true;
                continue;
            }

            if (mode == '-')
            {
                adding = false;
                continue;
            }

            string? parameter = null;
            if (Features.ModeTakesParameter(mode, adding) && parameterIndex < parameters.Count)
            {
                parameter = parameters[parameterIndex++];
            }

            if (Features.IsPrefixMode(mode) && parameter is not null)
            {
                channel.SetMemberPrefix(parameter, mode, adding);
            }
            else if (Features.ChannelModesA.Contains(mode) && parameter is not null)
            {
                if (adding)
                {
                    channel.AddChannelListEntry(new ChannelListEntry(mode, parameter));
                }
                else
                {
                    channel.RemoveChannelListEntry(mode, parameter);
                    if (mode == 'b' && !reset)
                        (removedBanMasks ??= []).Add(parameter);
                }
            }
            else
            {
                channel.SetMode(mode, adding, parameter);
            }
        }
        return removedBanMasks;
    }

    internal static (string Nickname, string? Username, string? Host) ParsePrefix(string? prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix))
        {
            return ("server", null, null);
        }

        var bang = prefix.IndexOf('!');
        var at = prefix.IndexOf('@', bang + 1);
        if (bang <= 0 || at <= bang + 1 || at == prefix.Length - 1)
        {
            return (NickFromPrefix(prefix), null, null);
        }

        return (prefix[..bang], prefix[(bang + 1)..at], prefix[(at + 1)..]);
    }

    private static IReadOnlyDictionary<string, string?> Fields(params (string Name, string? Value)[] values) =>
        values.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal);

    private bool ContainsNickname(string text, string nickname)
    {
        var foldedText = IrcCaseFold.Fold(text, _state.CaseMapping);
        var foldedNick = IrcCaseFold.Fold(nickname, _state.CaseMapping);
        var start = 0;
        while ((start = foldedText.IndexOf(foldedNick, start, StringComparison.Ordinal)) >= 0)
        {
            var before = start == 0 || !IsNicknameCharacter(foldedText[start - 1]);
            var end = start + foldedNick.Length;
            var after = end == foldedText.Length || !IsNicknameCharacter(foldedText[end]);
            if (before && after) return true;
            start++;
        }
        return false;
    }

    private static bool IsNicknameCharacter(char character) =>
        char.IsLetterOrDigit(character) || character is '-' or '_' or '[' or ']' or '\\' or '`' or '^' or '{' or '}' or '|';
}
