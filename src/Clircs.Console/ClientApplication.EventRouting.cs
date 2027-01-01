using Clircs.Commands;
using Clircs.Identity;
using Clircs.Networking;
using Clircs.Sessions;
using Clircs.State;

namespace Clircs.ConsoleClient;

internal enum SessionEventDispatchStage
{
    AdmissionAndAwayState,
    ProtectionAndDcc,
    OutputRouting,
    HistoryStorage,
    EventDelivery,
    WindowCompletion
}

// Owns inbound event routing, storage, logging, activity, and script delivery.
internal sealed partial class ClientApplication
{
    internal static IReadOnlyList<SessionEventDispatchStage> SessionEventDispatchStages { get; } =
        Array.AsReadOnly(
        [
            SessionEventDispatchStage.AdmissionAndAwayState,
            SessionEventDispatchStage.ProtectionAndDcc,
            SessionEventDispatchStage.OutputRouting,
            SessionEventDispatchStage.HistoryStorage,
            SessionEventDispatchStage.EventDelivery,
            SessionEventDispatchStage.WindowCompletion
        ]);

    private readonly record struct QueuedSessionEvent(SessionEvent Event, ProtectionTarget? Target);

    private readonly record struct ProtectionTarget(
        ChannelState Channel,
        ChannelMemberState Member,
        string Nickname,
        string? Username,
        string? Host);

    private void QueueInboundSessionEvent(SessionEvent sessionEvent)
    {
        if (sessionEvent.RemovedBanMasks is { } masks &&
            sessionEvent.Fields is { } fields &&
            fields.GetValueOrDefault("replay") != "true" &&
            fields.GetValueOrDefault("channel") is { } channel &&
            FindSession(sessionEvent.NetworkSessionId) is { } session)
        {
            foreach (var mask in masks)
                _sessionTransientState.CancelTimedBan(
                    TimedBanKey.Create(session.State.Id, channel, mask, session.State.CaseMapping));
        }
        if (sessionEvent.Kind == SessionEventKind.Message &&
            !sessionEvent.IsFishEncrypted &&
            sessionEvent.Fields?.GetValueOrDefault("message") is { } message &&
            !message.StartsWith("+OK ", StringComparison.Ordinal) &&
            FindSession(sessionEvent.NetworkSessionId) is { } fishSession &&
            fishSession.State.TryGetBuffer(sessionEvent.BufferId, out var fishBuffer) &&
            fishBuffer is { Kind: BufferKind.Channel } &&
            HasFishChannelKey(fishSession, fishBuffer.Name))
        {
            sessionEvent = sessionEvent with { IsPlaintextInFishChannel = true };
        }
        var queued = new QueuedSessionEvent(sessionEvent, CaptureProtectionTarget(sessionEvent));
        if (_inboundSessionEvents.Enqueue(queued) == ResourceQueueWriteResult.CapacityExceeded)
        {
            OpenInboundResourceCircuit(
                sessionEvent.NetworkSessionId,
                $"the pending IRC event backlog exceeded {InboundSessionEventPump<QueuedSessionEvent>.MaximumPendingItems:N0} entries");
        }
    }

    private ProtectionTarget? CaptureProtectionTarget(SessionEvent sessionEvent)
    {
        if (sessionEvent.Fields is not { } fields ||
            fields.GetValueOrDefault("replay") == "true" ||
            fields.GetValueOrDefault("channel") is not { Length: > 0 } channelName)
        {
            return null;
        }

        var nickname = sessionEvent.Kind switch
        {
            SessionEventKind.Nick => fields.GetValueOrDefault("newNick"),
            SessionEventKind.Part when fields.GetValueOrDefault("event") == "kick" =>
                fields.GetValueOrDefault("actor"),
            SessionEventKind.Mode => fields.GetValueOrDefault("actor"),
            _ => fields.GetValueOrDefault("nick")
        };

        if (string.IsNullOrWhiteSpace(nickname) ||
            FindSession(sessionEvent.NetworkSessionId) is not { } session ||
            !session.State.TryGetChannel(channelName, out var channel) ||
            channel is null ||
            !channel.TryGetMember(nickname, out var member) ||
            member is null)
        {
            return null;
        }

        return new ProtectionTarget(channel, member, nickname, member.Username, member.Host);
    }

    private void OnSessionEvents(IReadOnlyList<QueuedSessionEvent> sessionEvents) =>
        _applicationEvents.Dispatch(() => _presenter.RunEventBatch(() =>
        {
            Action<SessionEvent> publishToScripts = _scriptManager.Publish;
            foreach (var queued in sessionEvents)
            {
                try
                {
                    DispatchSessionEvent(queued.Event, publishToScripts, queued.Target);
                }
                catch (Exception exception)
                {
                    LogUnexpectedApplicationWorkFailure("inbound IRC event delivery", exception);
                }
            }
        }));

    // Locally generated events use the same presentation path without making command
    // execution wait behind unrelated socket traffic already queued by a session.
    private void OnSessionEvent(SessionEvent sessionEvent) =>
        OnSessionEvents([new QueuedSessionEvent(sessionEvent, null)]);

    internal void DispatchSessionEvent(
        SessionEvent sessionEvent,
        Action<SessionEvent> publishToScripts) =>
        DispatchSessionEvent(sessionEvent, publishToScripts, null);

    private void DispatchSessionEvent(
        SessionEvent sessionEvent,
        Action<SessionEvent> publishToScripts,
        ProtectionTarget? protectionTarget)
    {
        var scriptDelivery = sessionEvent.ScriptDelivery;
        var presentationEvent = scriptDelivery is null
            ? sessionEvent
            : sessionEvent with { ScriptDelivery = null };

        var context = new SessionEventDispatchContext(presentationEvent, publishToScripts)
        {
            SuppressScriptDelivery = scriptDelivery is not null,
            OriginalProtectionTarget = protectionTarget
        };

        foreach (var stage in SessionEventDispatchStages)
        {
            if (!DispatchSessionEventStage(stage, context))
            {
                break;
            }
        }

        if (scriptDelivery?.Observation is { } observation &&
            FindSession(observation.NetworkSessionId) is not null)
        {
            publishToScripts(observation with { ReceivedAt = sessionEvent.ReceivedAt });
        }
    }

    private bool DispatchSessionEventStage(
        SessionEventDispatchStage stage,
        SessionEventDispatchContext context) => stage switch
        {
            SessionEventDispatchStage.AdmissionAndAwayState => AdmitSessionEvent(context),
            SessionEventDispatchStage.ProtectionAndDcc => ApplyProtectionAndDcc(context),
            SessionEventDispatchStage.OutputRouting => RouteSessionEvent(context),
            SessionEventDispatchStage.HistoryStorage => StoreSessionEvent(context),
            SessionEventDispatchStage.EventDelivery => DeliverSessionEvent(context),
            SessionEventDispatchStage.WindowCompletion => CompleteSessionEvent(context),
            _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, null)
        };

    private bool AdmitSessionEvent(SessionEventDispatchContext context)
    {
        var sessionEvent = context.Event;
        context.IsSelfMessage =
            sessionEvent.Fields?.GetValueOrDefault("self") == "true" &&
            sessionEvent.Kind is SessionEventKind.Message or SessionEventKind.Action or SessionEventKind.Notice;
        if (!context.IsSelfMessage && IsIgnoredCommunication(sessionEvent))
        {
            if (IsCtcpReply(sessionEvent))
            {
                _outputRouting.TryResolve(sessionEvent, out _);
            }

            return false;
        }

        if (!context.IsSelfMessage)
        {
            RecordAwayMessage(sessionEvent);
        }
        var awayChanged = sessionEvent.Fields?.GetValueOrDefault("event") == "away";
        context.ReturnedFromAway = awayChanged &&
            sessionEvent.Fields!.GetValueOrDefault("away") == "false";
        if (awayChanged && !context.ReturnedFromAway)
        {
            _sessionTransientState.ResetAwayAcknowledgements(sessionEvent.NetworkSessionId);
        }

        if (sessionEvent.Kind == SessionEventKind.Part &&
            sessionEvent.Fields?.GetValueOrDefault("self") == "true" &&
            sessionEvent.Fields.GetValueOrDefault("channel") is { } departedChannel &&
            FindSession(sessionEvent.NetworkSessionId) is { } departedSession)
        {
            var cloneKey = CloneChannelKey(departedSession, departedChannel);
            _channelSynchronization.ForgetChannel(cloneKey);
        }

        context.ActiveBefore = ActiveLocation();
        context.IsHighlightEcho = sessionEvent.Fields?.GetValueOrDefault("highlightEcho") == "true";
        context.IsReplay = sessionEvent.Fields?.GetValueOrDefault("replay") == "true";
        return true;
    }

    private bool ApplyProtectionAndDcc(SessionEventDispatchContext context)
    {
        if (!context.IsHighlightEcho && !context.IsReplay && !context.IsSelfMessage)
        {
            HandleProtectionMonitoring(context.Event, context.OriginalProtectionTarget);
            HandleAutomaticKickRejoin(context.Event);
        }

        context.Event = RouteDccProtocolEvent(context.Event);
        var sessionEvent = context.Event;
        var highlightRegex = _preferences.HighlightRegex;
        var isHighlighted = !context.IsReplay && sessionEvent.IsHighlighted &&
            (highlightRegex is not null || _preferences.HighlightNickname);

        // A foreground highlight copy already carries the result from the source event.
        if (highlightRegex is not null && !context.IsReplay && !context.IsHighlightEcho)
        {
            isHighlighted = !context.IsSelfMessage &&
                sessionEvent.Kind is (SessionEventKind.Message or SessionEventKind.Action) &&
                sessionEvent.Fields is { } fields &&
                fields.GetValueOrDefault("channel") is { Length: > 0 } &&
                fields.GetValueOrDefault("message") is { } text &&
                highlightRegex.IsMatch(text);
        }

        if (sessionEvent.IsHighlighted != isHighlighted)
        {
            context.Event = sessionEvent with { IsHighlighted = isHighlighted };
        }
        context.EchoHighlight = isHighlighted && !context.IsHighlightEcho;
        return true;
    }

    private bool RouteSessionEvent(SessionEventDispatchContext context)
    {
        context.Event = HandleJoinForward(context.Event);
        context.Event = RoutePendingJoinEvent(context.Event);
        context.Event = ActivateConfirmedCycleJoin(context.Event);
        context.Event = RouteActiveResponse(context.Event);
        context.IsHiddenChannelAnnouncement = ShouldHideChannelAnnouncement(context.Event);
        if (ActiveLocation() != context.ActiveBefore)
        {
            RedrawActiveBuffer(context.IsHiddenChannelAnnouncement ? null : context.Event);
        }

        var routedEvent = RouteOutputEvent(context.Event);
        if (routedEvent is null)
        {
            return false;
        }
        context.Event = routedEvent;
        return true;
    }

    private bool ShouldHideChannelAnnouncement(SessionEvent sessionEvent)
    {
        var family = sessionEvent.Kind switch
        {
            SessionEventKind.Join => ChannelEventFamily.Join,
            SessionEventKind.Part => SessionEventPresentation.From(sessionEvent).Subtype switch
            {
                SessionEventSubtype.None => ChannelEventFamily.Part,
                SessionEventSubtype.Quit => ChannelEventFamily.Quit,
                _ => ChannelEventFamily.None
            },
            SessionEventKind.Nick => ChannelEventFamily.Nick,
            _ => ChannelEventFamily.None
        };

        if (family == ChannelEventFamily.None ||
            FindSession(sessionEvent.NetworkSessionId) is not { } session ||
            ProfileIdFor(session) is not { } profileId ||
            !session.State.TryGetBuffer(sessionEvent.BufferId, out var buffer) ||
            buffer is not { Kind: BufferKind.Channel })
        {
            return false;
        }

        var hidden = _channelEventFilters.GetHidden(
            profileId, buffer.Name, session.State.CaseMapping);

        return (hidden & family) != ChannelEventFamily.None;
    }

    private bool ShouldPresentJoinInformation(SessionEvent sessionEvent) =>
        sessionEvent.Fields?.GetValueOrDefault("onJoin") switch
        {
            "users" => _preferences.OnJoinUsers,
            "topic" => _preferences.OnJoinTopic,
            "created" => _preferences.OnJoinCreated,
            "modes" => _preferences.OnJoinModes,
            "sync" => _preferences.OnJoinSync,
            _ => true
        };

    private bool StoreSessionEvent(SessionEventDispatchContext context)
    {
        var sessionEvent = context.Event;
        var eventSessionBeforeStore = FindSession(sessionEvent.NetworkSessionId);
        var eventBufferNameBeforeStore =
            eventSessionBeforeStore?.State.TryGetBuffer(sessionEvent.BufferId, out var bufferBeforeStore) == true
                ? bufferBeforeStore!.Name
                : "status";
        var hideDccProgress =
            sessionEvent.Fields?.GetValueOrDefault("event") == "dcc.transfer.progress" &&
            (eventBufferNameBeforeStore != "=dcc" ||
                _outputRouting.DestinationFor("dcc") != OutputDestination.Dedicated);

        context.SuppressNativePresentation = context.IsHiddenChannelAnnouncement ||
            !ShouldPresentJoinInformation(sessionEvent) || hideDccProgress;
        lock (_windowTransactionGate)
        {
            if (FindSession(sessionEvent.NetworkSessionId)?.State
                    .TryGetBuffer(sessionEvent.BufferId, out _) != true)
            {
                return false;
            }

            if (context.IsHiddenChannelAnnouncement)
            {
                _windowStates.RegisterWindow(sessionEvent.BufferId, sessionEvent.NetworkSessionId);
            }
            else if (!context.SuppressNativePresentation)
            {
                context.Stored = StoreWindowEventUnsafe(
                    sessionEvent,
                    eventBufferNameBeforeStore,
                    context.IsReplay,
                    trackUnread: true);
            }
        }
        if (!context.SuppressNativePresentation && !context.Stored.Stored)
        {
            return false;
        }
        if (context.Stored.EmergencyLimitReached)
        {
            OpenInboundResourceCircuit(
                sessionEvent.NetworkSessionId,
                $"a window reached the emergency scrollback limit of {ScrollbackRetention.EmergencyMaximumEntries:N0} entries");
        }
        else if (context.Stored.TotalEmergencyLimitReached)
        {
            OpenInboundResourceCircuit(
                sessionEvent.NetworkSessionId,
                $"application scrollback reached the emergency limit of {ScrollbackRetention.EmergencyMaximumTotalEntries:N0} entries");
        }

        context.EventSession = FindSession(sessionEvent.NetworkSessionId);
        if (context.EventSession?.State.TryGetBuffer(sessionEvent.BufferId, out var foundBuffer) == true)
        {
            context.EventBuffer = foundBuffer;
        }
        context.BufferName = context.EventBuffer?.Name ?? "status";
        return true;
    }

    private bool DeliverSessionEvent(SessionEventDispatchContext context)
    {
        if (!context.SuppressNativePresentation)
        {
            if (LogSessionEvent(context.Event, context.EventSession, context.EventBuffer) ==
                ResourceQueueWriteResult.CapacityExceeded)
            {
                OpenInboundResourceCircuit(
                    context.Event.NetworkSessionId,
                    $"the pending log backlog exceeded {EventLogWriter.MaximumPendingEntries:N0} entries");
            }
            if (context.Stored.IsActive && !context.Stored.IsScrolled)
            {
                if (context.Stored.Replaced)
                {
                    RedrawActiveBuffer();
                    context.RedrewForReplacement = true;
                }
                else
                {
                    PresentWindowEvent(context.Event, context.BufferName, context.Stored.DateChange);
                }
            }
        }

        if (!context.SuppressScriptDelivery &&
            !context.IsHighlightEcho &&
            context.Event.Fields?.GetValueOrDefault("event") != "irc.wire")
        {
            context.PublishToScripts(context.Event);
        }
        return true;
    }

    private bool CompleteSessionEvent(SessionEventDispatchContext context)
    {
        var closedActivePart = CloseConfirmedPartBuffer(context.Event);
        if (closedActivePart)
        {
            RedrawActiveBuffer();
        }
        else if (!context.RedrewForReplacement)
        {
            RefreshWindowChrome();
        }
        if (context.EchoHighlight && !context.Stored.IsActive && context.EventSession is not null)
        {
            EchoHighlightInActiveBuffer(context.Event, context.EventSession, context.BufferName);
        }
        if (context.ReturnedFromAway && context.EventSession is not null)
        {
            var inbox = AwayInbox(context.EventSession);
            var unreadCount = inbox.Store.ForInbox(inbox.Key).Count(entry => !entry.Read);
            if (unreadCount > 0)
            {
                var message = unreadCount == 1
                    ? "1 unread away message. Use /messages list or /messages window."
                    : $"{unreadCount} unread away messages. Use /messages list or /messages window.";
                DisplayCommandResult(
                    CommandResult.Success(message),
                    new CommandContext(context.Event.NetworkSessionId, context.Event.BufferId));
            }
        }
        TryAutoAcceptXdcc(context.Event);
        return true;
    }

    private sealed class SessionEventDispatchContext(
        SessionEvent sessionEvent,
        Action<SessionEvent> publishToScripts)
    {
        public Action<SessionEvent> PublishToScripts { get; } = publishToScripts;
        public SessionEvent Event { get; set; } = sessionEvent;
        public (NetworkSessionId? SessionId, BufferId? BufferId) ActiveBefore { get; set; }
        public bool IsHighlightEcho { get; set; }
        public bool IsReplay { get; set; }
        public bool IsSelfMessage { get; set; }
        public bool ReturnedFromAway { get; set; }
        public bool EchoHighlight { get; set; }
        public bool IsHiddenChannelAnnouncement { get; set; }
        public bool SuppressNativePresentation { get; set; }
        public bool SuppressScriptDelivery { get; init; }
        public ProtectionTarget? OriginalProtectionTarget { get; init; }
        public StoredWindowEvent Stored { get; set; }
        public IrcNetworkSession? EventSession { get; set; }
        public BufferState? EventBuffer { get; set; }
        public string BufferName { get; set; } = "status";
        public bool RedrewForReplacement { get; set; }
    }

    private void OnWireLineTransferred(IrcNetworkSession session, IrcWireLine wireLine)
    {
        if (!session.State.TryGetBuffer("=debug", out var buffer) || buffer!.Kind != BufferKind.Diagnostics)
        {
            return;
        }

        OnSessionEvent(new SessionEvent(
            session.State.Id,
            buffer.Id,
            SessionEventKind.Diagnostic,
            FormatWireDebugLine(wireLine),
            wireLine.Timestamp,
            new Dictionary<string, string?>
            {
                ["event"] = "irc.wire",
                ["direction"] = wireLine.Direction == IrcWireDirection.Received ? "received" : "sent",
                ["suppressActivity"] = "true"
            }));
    }

    private ResourceQueueWriteResult LogSessionEvent(
        SessionEvent sessionEvent,
        IrcNetworkSession? session,
        BufferState? buffer)
    {
        if (session is null || buffer is null || !CanLog(buffer))
            return ResourceQueueWriteResult.Accepted;

        var profile = ProfileFor(session);
        var target = LoggingTarget(buffer);
        var windowRule = UsesWindowLoggingRule(buffer);
        var enabled = profile is null
            ? _sessionLogging.IsEnabled(session.State.Id, target, windowRule)
            : _loggingStore.IsEnabled(profile.Id, target, windowRule);
        if (!enabled) return ResourceQueueWriteResult.Accepted;

        var lines = TranscriptFormatter.FormatLines(sessionEvent, _preferences.ShowHosts);
        if (lines.Count == 0) return ResourceQueueWriteResult.Accepted;

        return profile is null
            ? _logWriter.EnqueueSession(
                session.Options.Endpoint, session.State.Id, buffer.Kind, target, sessionEvent.Timestamp, lines)
            : _logWriter.Enqueue(
                profile.DisplayName, buffer.Kind, target, sessionEvent.Timestamp, lines);
    }

    private void OpenInboundResourceCircuit(NetworkSessionId sessionId, string reason)
    {
        if (!_inboundResourceCircuitBreaker.TryOpen(sessionId)) return;
        var session = FindSession(sessionId);
        if (session is null) return;

        StartSessionWork(session, "emergency inbound resource circuit breaker", async () =>
        {
            try
            {
                await session.DisconnectAsync("Client input overload", SessionWorkToken(session));
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or OperationCanceledException)
            {
                // The connection may already be closing. The local incident remains
                // authoritative and is published below either way.
            }

            OnSessionEvent(new SessionEvent(
                session.State.Id,
                session.State.StatusBuffer.Id,
                SessionEventKind.Error,
                $"Emergency flood circuit breaker disconnected {session.State.DisplayName}: {reason}; use /reconnect to reconnect",
                DateTimeOffset.Now,
                new Dictionary<string, string?>
                {
                    ["clientResult"] = "true",
                    ["suppressActivity"] = "true",
                    ["event"] = "resource.circuitOpen"
                }));
        });
    }

    private SessionEvent RoutePendingJoinEvent(SessionEvent sessionEvent)
    {
        var isConfirmedJoin = sessionEvent.Kind == SessionEventKind.Join &&
            sessionEvent.Fields?.GetValueOrDefault("self") == "true";
        var isDeniedJoin = sessionEvent.Fields?.GetValueOrDefault("joinError") == "true";
        if ((!isConfirmedJoin && !isDeniedJoin) ||
            sessionEvent.Fields?.GetValueOrDefault("channel") is not { } channel)
        {
            return sessionEvent;
        }

        var runtime = RuntimeFor(sessionEvent.NetworkSessionId);
        if (runtime is null)
        {
            return sessionEvent;
        }
        if (!runtime.Joins.Complete(channel, isDeniedJoin, out var destination)) return sessionEvent;

        lock (_windowTransactionGate)
        {
            if (isConfirmedJoin)
            {
                _windowStates.Activate(sessionEvent.NetworkSessionId, sessionEvent.BufferId);
                return sessionEvent;
            }

            return sessionEvent with { BufferId = destination };
        }
    }

    private SessionEvent HandleJoinForward(SessionEvent sessionEvent)
    {
        if (sessionEvent.Fields?.GetValueOrDefault("joinForward") != "true" ||
            sessionEvent.Fields.GetValueOrDefault("forwardFrom") is not { } requested ||
            sessionEvent.Fields.GetValueOrDefault("channel") is not { } forwarded)
        {
            return sessionEvent;
        }

        RuntimeFor(sessionEvent.NetworkSessionId)?.Joins.Forward(requested, forwarded);
        return sessionEvent;
    }

    private void HandleAutomaticKickRejoin(SessionEvent sessionEvent)
    {
        if (!_preferences.AutoRejoinOnKick || sessionEvent.Kind != SessionEventKind.Part ||
            sessionEvent.Fields?.GetValueOrDefault("event") != "kick" ||
            sessionEvent.Fields.GetValueOrDefault("self") != "true" ||
            sessionEvent.Fields.GetValueOrDefault("channel") is not { } channel ||
            FindSession(sessionEvent.NetworkSessionId) is not { } session)
        {
            return;
        }

        StartSessionWork(
            session,
            "automatic channel rejoin",
            () => RejoinAfterKickAsync(session, channel));
    }

    private async Task RejoinAfterKickAsync(IrcNetworkSession session, string channel)
    {
        try
        {
            await SendJoinAsync(session, [channel], IrcOutboundPriority.Automation, SessionWorkToken(session));
        }
        catch (OperationCanceledException) when (SessionWorkToken(session).IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            PublishStatus(session, SessionEventKind.Error, $"Automatic rejoin failed for {channel}: {exception.Message}");
        }
    }

    private void OnSessionStateChanged(IrcNetworkSession session)
    {
        _applicationEvents.Dispatch(() =>
        {
            if (_windowStates.IsActiveSession(session.State.Id))
            {
                RefreshWindowChrome();
            }
        });
    }

    private SessionEvent RouteActiveResponse(SessionEvent sessionEvent)
    {
        var routeRequested = sessionEvent.Fields?.GetValueOrDefault("routeActive") == "true";
        if (!routeRequested)
        {
            return sessionEvent;
        }

        return _windowStates.ActiveBufferFor(sessionEvent.NetworkSessionId) is { } activeBuffer
            ? sessionEvent with { BufferId = activeBuffer }
            : sessionEvent;
    }

    private SessionEvent ActivateConfirmedCycleJoin(SessionEvent sessionEvent)
    {
        if (sessionEvent.Kind != SessionEventKind.Join ||
            sessionEvent.Fields?.GetValueOrDefault("self") != "true" ||
            sessionEvent.Fields.GetValueOrDefault("channel") is not { } channel)
        {
            return sessionEvent;
        }

        var runtime = RuntimeFor(sessionEvent.NetworkSessionId);
        if (runtime is null || !runtime.Joins.CompleteCycle(channel)) return sessionEvent;
        lock (_windowTransactionGate)
        {
            _windowStates.Activate(sessionEvent.NetworkSessionId, sessionEvent.BufferId);
        }
        return sessionEvent;
    }

    private bool CloseConfirmedPartBuffer(SessionEvent sessionEvent)
    {
        if (sessionEvent.Kind != SessionEventKind.Part || sessionEvent.Fields is null ||
            sessionEvent.Fields.GetValueOrDefault("self") != "true" ||
            sessionEvent.Fields.GetValueOrDefault("event") == "kick")
        {
            return false;
        }

        var session = FindSession(sessionEvent.NetworkSessionId);
        if (session is null || sessionEvent.BufferId == session.State.StatusBuffer.Id)
        {
            return false;
        }

        if (sessionEvent.Fields.GetValueOrDefault("channel") is { } partedChannel &&
            IsCyclePending(sessionEvent.NetworkSessionId, partedChannel))
        {
            return false;
        }

        var wasActive = false;
        lock (_windowTransactionGate)
        {
            if (_windowStates.IsActiveBuffer(sessionEvent.BufferId))
            {
                wasActive = true;
                SelectPreviousBufferUnsafe(sessionEvent.BufferId, session);
            }
            _windowStates.Remove(sessionEvent.BufferId);
            session.State.RemoveBuffer(sessionEvent.BufferId);
        }
        CancelWindowReads(sessionEvent.BufferId);
        _presenter.ForgetInputHistory(sessionEvent.BufferId);
        return wasActive;
    }

    private void TrackOutputRequest(IrcNetworkSession session, string family, Guid? requestId = null)
    {
        var configured = _outputRouting.DestinationFor(family);
        var destination = configured switch
        {
            OutputDestination.Status => session.State.StatusBuffer.Id,
            OutputDestination.Dedicated => session.State.GetOrCreateBuffer(BufferKind.Results, $"={family}").Id,
            _ when _windowStates.ActiveBufferFor(session.State.Id) is { } active => active,
            _ => session.State.StatusBuffer.Id
        };
        if (requestId is { } id)
        {
            _outputRouting.SetRequest(session.State.Id, id, destination);
        }
        else
        {
            _outputRouting.SetFamily(session.State.Id, family, destination);
        }
        AssignBufferNumberUnsafe(destination);
    }

    private bool TryTrackExclusiveOutputRequest(IrcNetworkSession session, string family)
    {
        var configured = _outputRouting.DestinationFor(family);
        BufferId? destination = configured switch
        {
            OutputDestination.Status => session.State.StatusBuffer.Id,
            OutputDestination.Dedicated when family == "list" => null,
            OutputDestination.Dedicated => session.State.GetOrCreateBuffer(BufferKind.Results, $"={family}").Id,
            _ when _windowStates.ActiveBufferFor(session.State.Id) is { } active => active,
            _ => session.State.StatusBuffer.Id
        };
        if (!_outputRouting.TrySetExclusiveFamily(session.State.Id, family, destination)) return false;
        if (destination is { } bufferId) AssignBufferNumberUnsafe(bufferId);
        return true;
    }

    private void CancelOutputRequest(IrcNetworkSession session, string family, Guid? requestId = null)
    {
        if (requestId is { } id)
        {
            _outputRouting.RemoveRequest(session.State.Id, id);
        }
        else
        {
            _outputRouting.RemoveFamily(session.State.Id, family);
        }
    }

    private SessionEvent? RouteOutputEvent(SessionEvent sessionEvent)
    {
        _outputRouting.ExpireUnmatchedFollowUps(sessionEvent);

        if (sessionEvent.Fields is null ||
            !sessionEvent.Fields.TryGetValue("outputFamily", out var family) ||
            string.IsNullOrWhiteSpace(family))
        {
            return sessionEvent;
        }

        if (family.Equals("whois", StringComparison.OrdinalIgnoreCase) &&
            sessionEvent.Fields.GetValueOrDefault("numeric") == "318" &&
            sessionEvent.Presentation is null)
        {
            _outputRouting.TryResolve(sessionEvent, out _);
            return null;
        }

        if (family.Equals("who", StringComparison.OrdinalIgnoreCase) &&
            sessionEvent.Fields.GetValueOrDefault("automatic") == "true")
        {
            if (sessionEvent.Fields.TryGetValue("outputTarget", out var automaticTarget) &&
                automaticTarget is not null)
            {
                _channelSynchronization.CompleteAutomaticWho(
                    sessionEvent.NetworkSessionId,
                    automaticTarget);
            }
            return null;
        }

        var hasRoute = _outputRouting.TryResolve(sessionEvent, out var destination, out var deferredWindow);
        if (!hasRoute || deferredWindow)
        {
            if (family.Equals("who", StringComparison.OrdinalIgnoreCase) &&
                sessionEvent.Fields.TryGetValue("outputTarget", out var target) &&
                target is not null &&
                _channelSynchronization.IsAutomaticWho(sessionEvent.NetworkSessionId, target))
            {
                if (sessionEvent.Fields.TryGetValue("outputEnd", out var autoEnd) &&
                    autoEnd?.Equals("true", StringComparison.OrdinalIgnoreCase) == true)
                {
                    _channelSynchronization.CompleteAutomaticWho(sessionEvent.NetworkSessionId, target);
                }
                return null;
            }
            if (sessionEvent.Fields.GetValueOrDefault("routeConfigured") != "true") return sessionEvent;
            var routeSession = _liveSessions.Find(sessionEvent.NetworkSessionId);
            var configured = deferredWindow
                ? OutputDestination.Dedicated
                : _outputRouting.DestinationFor(family);
            var canOpenDedicatedWindow = family != "list" ||
                sessionEvent.Presentation?.Table is { Rows.Count: > 0 };
            var dedicatedFamily = family.Equals("wallops", StringComparison.OrdinalIgnoreCase)
                ? sessionEvent.Fields.GetValueOrDefault("wallopsType") ?? family
                : family;
            destination = configured switch
            {
                OutputDestination.Active when routeSession is not null &&
                    _windowStates.ActiveBufferFor(routeSession.State.Id) is { } active => active,
                OutputDestination.Dedicated when canOpenDedicatedWindow => routeSession?.State
                    .GetOrCreateBuffer(BufferKind.Results, $"={dedicatedFamily}").Id ?? sessionEvent.BufferId,
                _ => routeSession?.State.StatusBuffer.Id ?? sessionEvent.BufferId
            };
            AssignBufferNumberUnsafe(destination);
            return sessionEvent with { BufferId = destination };
        }

        return sessionEvent with { BufferId = destination };
    }

    private void EchoInActiveBuffer(
        IrcNetworkSession session,
        SessionEventKind kind,
        string text,
        BufferId? excludedBufferId = null)
    {
        var activeBufferId = _windowStates.ActiveBufferId;

        if (activeBufferId is null || activeBufferId == excludedBufferId ||
            !session.State.TryGetBuffer(activeBufferId.Value, out _))
        {
            return;
        }

        OnSessionEvent(new SessionEvent(
            session.State.Id,
            activeBufferId.Value,
            kind,
            TerminalTextSanitizer.Sanitize(text),
            DateTimeOffset.Now));
    }

    private void EchoHighlightInActiveBuffer(SessionEvent sourceEvent, IrcNetworkSession sourceSession, string sourceBuffer)
    {
        var (activeSession, buffer) = _windowStates.ResolveActive(_liveSessions);
        var activeBuffer = buffer?.Id;
        if (activeSession is null || activeBuffer is null ||
            !activeSession.State.TryGetBuffer(activeBuffer.Value, out _)) return;

        var network = ProfileFor(sourceSession)?.DisplayName ?? sourceSession.Features.NetworkName ?? sourceSession.State.DisplayName;
        var source = activeSession.State.Id == sourceSession.State.Id ? sourceBuffer : $"{network}/{sourceBuffer}";
        var fields = (sourceEvent.Fields ?? new Dictionary<string, string?>())
            .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        fields["highlightEcho"] = "true";
        fields["source"] = source;
        OnSessionEvent(sourceEvent with
        {
            NetworkSessionId = activeSession.State.Id,
            BufferId = activeBuffer.Value,
            Fields = fields
        });
    }

}
