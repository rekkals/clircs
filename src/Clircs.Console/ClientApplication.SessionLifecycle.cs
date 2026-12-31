using Clircs.Commands;
using Clircs.Dcc;
using Clircs.Identity;
using Clircs.Infrastructure;
using Clircs.Networking;
using Clircs.Protocol;
using Clircs.Sessions;
using Clircs.State;
using Clircs.Transport;
using Clircs.Users;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;

namespace Clircs.ConsoleClient;

// Owns session connection, disconnection, reconnection, synchronization, and background work.
internal sealed partial class ClientApplication
{
    private Task StartSessionAsync(
        IrcConnectionOptions options,
        CancellationToken cancellationToken,
        string? requestedDisplayName = null,
        NetworkProfileId? profileId = null,
        int? preferredConnectionPosition = null,
        bool tolerateTaggedCapabilityMessages = false,
        IrcConnectionOptions? connectionRoute = null)
    {
        var displayName = UniqueDisplayName(requestedDisplayName ?? options.Endpoint.Host);
        NetworkSessionId? certificateNoticeSessionId = null;
        var sessionCertificatePolicy = _tlsCertificatePolicy.CreateSessionPolicy(
            notice => OnTlsCertificateNotice(certificateNoticeSessionId, notice));
        var session = new IrcNetworkSession(
            displayName,
            options,
            new TcpIrcTransportFactory(sessionCertificatePolicy),
            () => _quotes.Next(220),
            ignoreMatcher: (sessionId, nickname, username, host, mapping) =>
                IsManuallyIgnored(sessionId, nickname, username, host, mapping, text: null),
            redactNickServEcho: ServiceCommandPrivacy.RedactNickServEcho,
            prepareOutgoingChat: PrepareFishChat,
            decryptIncomingChat: DecryptFishChat);
        certificateNoticeSessionId = session.State.Id;
        RegisterSession(session, connectionRoute ?? options, profileId, preferredConnectionPosition);

        session.EventRaised += QueueInboundSessionEvent;
        session.StateChanged += OnSessionStateChanged;
        session.RegistrationCompleted += OnSessionRegistrationCompleted;
        session.SynchronizationCompleted += OnSessionSynchronizationCompleted;
        session.Disconnected += OnSessionDisconnected;
        session.ChannelLeaving += CancelWindowReadSends;
        session.ServerFeaturesUpdated += OnSessionServerFeaturesUpdated;
        session.ChannelSynchronized += OnChannelSynchronized;
        session.ChannelNamesSynchronized += OnChannelNamesSynchronized;
        session.ChannelMemberJoined += OnChannelMemberJoined;
        session.IsonReplyReceived += OnIsonReplyReceived;
        session.MonitorStatusReceived += OnMonitorStatusReceived;
        session.MonitorListFullReceived += OnMonitorListFullReceived;
        session.NicknameChanged += OnSessionNicknameChanged;
        session.NicknameRejected += OnSessionNicknameRejected;
        session.WireLineTransferred += OnWireLineTransferred;
        RedrawActiveBuffer(session, session.State.StatusBuffer, pendingEvent: null);
        StartSessionWork(
            session,
            "initial connection",
            () => ConnectInitialSessionAsync(
                session,
                cancellationToken,
                tolerateTaggedCapabilityMessages));
        return Task.CompletedTask;
    }

    internal void RegisterSession(
        IrcNetworkSession session,
        IrcConnectionOptions connectionRoute,
        NetworkProfileId? profileId,
        int? preferredConnectionPosition = null)
    {
        lock (_windowTransactionGate)
        {
            _liveSessions.Add(session, connectionRoute, profileId, _lifetime.Token);
            session.SetLagMeasurementEnabled(_preferences.LagMeter);
            session.SetFloodControlEnabled(_preferences.FloodControl);

            _windowStates.RegisterConnection(
                session.State.Id,
                session.State.StatusBuffer.Id,
                preferredConnectionPosition);
            _windowStates.Activate(session.State.Id, session.State.StatusBuffer.Id);
            _windowStates.ReplaceHistory(
                session.State.StatusBuffer.Id,
                _preferences.Startup
                    ? [StartupEvent(session, session.State.StatusBuffer)]
                    : []);
        }
    }

    private async Task ConnectInitialSessionAsync(
        IrcNetworkSession session,
        CancellationToken cancellationToken,
        bool tolerateTaggedCapabilityMessages)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        timeout.CancelAfter(ConnectionAttemptTimeout);
        try
        {
            await session.ConnectAsync(
                timeout.Token,
                tolerateTaggedCapabilityMessages);
        }
        catch (OperationCanceledException) when (
            cancellationToken.IsCancellationRequested || _lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedConnectionFailure(exception))
        {
            // Connection and registration failures are already rendered by the session.
        }
    }

    private static bool IsExpectedConnectionFailure(Exception exception) => exception is
        IOException or
        SocketException or
        TimeoutException or
        System.Security.Authentication.AuthenticationException or
        IrcProtocolException or
        InvalidOperationException;

    private async Task CloseSessionAsync(IrcNetworkSession session, string reason)
    {
        await CloseDccForSessionAsync(session.State.Id);
        InvalidateDccRequests(session, "The network session closed.");
        session.EventRaised -= QueueInboundSessionEvent;
        session.StateChanged -= OnSessionStateChanged;
        session.RegistrationCompleted -= OnSessionRegistrationCompleted;
        session.SynchronizationCompleted -= OnSessionSynchronizationCompleted;
        session.Disconnected -= OnSessionDisconnected;
        session.ChannelLeaving -= CancelWindowReadSends;
        session.ServerFeaturesUpdated -= OnSessionServerFeaturesUpdated;
        session.ChannelSynchronized -= OnChannelSynchronized;
        session.ChannelNamesSynchronized -= OnChannelNamesSynchronized;
        session.ChannelMemberJoined -= OnChannelMemberJoined;
        session.IsonReplyReceived -= OnIsonReplyReceived;
        session.MonitorStatusReceived -= OnMonitorStatusReceived;
        session.MonitorListFullReceived -= OnMonitorListFullReceived;
        session.NicknameChanged -= OnSessionNicknameChanged;
        session.NicknameRejected -= OnSessionNicknameRejected;
        session.WireLineTransferred -= OnWireLineTransferred;
        await _inboundSessionEvents.DrainAsync();
        var closingRuntime = _liveSessions.Runtime(session);
        CancelReconnectUnsafe(session.State.Id);
        closingRuntime?.Notify.Stop();
        closingRuntime?.Getnick.Reset();
        _sessionTransientState.CancelTimedBans(session.State.Id);

        Exception? disconnectFailure = null;
        try
        {
            await session.DisconnectAsync(reason);
        }
        catch (Exception exception)
        {
            disconnectFailure = exception;
        }
        finally
        {
            if (closingRuntime is not null)
            {
                closingRuntime.ClearTemporaryIgnores();
                await closingRuntime.Work.StopAndWaitAsync();
                closingRuntime.Work.Dispose();
            }
        }

        BufferId[] closedBufferIds;
        lock (_windowTransactionGate)
        {
            var closingActiveSession = _windowStates.IsActiveSession(session.State.Id);
            if (closingActiveSession)
            {
                SelectAfterSessionCloseUnsafe(session);
            }
            _liveSessions.Remove(session.State.Id);
            _scriptWindows.RemoveSession(session.State.Id);
            closedBufferIds = session.State.Buffers.Select(buffer => buffer.Id).ToArray();
            foreach (var bufferId in closedBufferIds)
            {
                _windowStates.Remove(bufferId);
            }

            if (closingActiveSession && _windowStates.IsActiveSession(session.State.Id))
            {
                SelectFallbackSessionUnsafe();
            }
        }
        _userAndChannelPolicy.ClearSession(session.State.Id);
        foreach (var bufferId in closedBufferIds) _dcc.ClearChatBuffer(bufferId);
        _outputRouting.ClearSession(session.State.Id);
        _inboundResourceCircuitBreaker.Reset(session.State.Id);
        _sessionTransientState.ClearSession(session.State.Id);
        _channelSynchronization.ClearSession(session.State.Id);
        _sessionLogging.ClearSession(session.State.Id);
        _logWriter.ReleaseSession(session.State.Id);
        foreach (var bufferId in closedBufferIds)
        {
            CancelWindowReads(bufferId);
            _presenter.ForgetInputHistory(bufferId);
        }

        await session.DisposeAsync();
        if (disconnectFailure is not null)
        {
            LogUnexpectedSessionWorkFailure(session, "session disconnect", disconnectFailure);
        }
    }

    private async Task CloseDccForSessionAsync(NetworkSessionId sessionId)
    {
        var requests = _dcc.Requests.Snapshot()
            .Where(request => request.NetworkSessionId == sessionId)
            .ToArray();
        foreach (var request in requests)
        {
            CancelDccExpiration(request.Id);
            CancelPendingDccResume(request.Id);
            CancelDccChatConnection(request.Id);
            await StopDccChatListenerAsync(request.Id);
            if (request.Offer.Type == DccRequestType.Send)
            {
                CancelDccTransfer(request.Id);
                if (request.Offer.IsPassiveRequest && request.State == DccRequestState.Pending)
                    CleanupUnstartedPassiveSend(request.Id);
            }
            if (request.Offer.Type == DccRequestType.Chat && request.State == DccRequestState.Connected)
            {
                await EndDccChatAsync(request.Id, DccRequestState.Closed,
                    $"DCC {DccProtocolName(request.Offer)} closed with the network session");
                continue;
            }
            if (!DccRequestRegistry.IsTerminal(request.State) &&
                _dcc.Requests.TryTransition(request.Id, DccRequestState.Invalidated,
                    "The network session closed", out var invalidated))
            {
                var peer = invalidated!.Direction == DccRequestDirection.Incoming ? "from" : "to";
                PublishDccState(invalidated,
                    $"DCC {DccProtocolName(request.Offer)} #{request.Id} {peer} {request.Sender} " +
                    "ended because the network session closed");
            }
        }
        await _dcc.AwaitTasksAsync(requests.Select(request => request.Id));
    }

    private async Task CloseAllSessionsAsync(string reason)
    {
        foreach (var session in SessionsSnapshot())
        {
            await CloseSessionAsync(session, reason);
        }
    }

    private void StartSessionWork(IrcNetworkSession session, string operation, Func<Task> start)
    {
        var runtime = _liveSessions.Runtime(session);
        runtime?.Work.TryStart(
            operation,
            start,
            (name, exception) => LogUnexpectedSessionWorkFailure(session, name, exception));
    }

    private void LogUnexpectedApplicationWorkFailure(string operation, Exception exception)
    {
        try
        {
            var directory = Path.Combine(_dataDirectory, "logs");
            var entry =
                $"[{DateTimeOffset.Now:O}] Application work failed: {operation}{Environment.NewLine}" +
                $"{exception}{Environment.NewLine}{Environment.NewLine}";
            DurableFileWriter.Shared.AppendText(
                Path.Combine(directory, "application-errors.log"),
                entry);
        }
        catch (Exception logException) when (
            logException is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }

        DisplayCommandResult(CommandResult.Failure(
            $"Background operation failed unexpectedly: {operation}; details were written to the clircs error log"));
    }

    private void LogUnexpectedSessionWorkFailure(
        IrcNetworkSession session,
        string operation,
        Exception exception)
    {
        try
        {
            var directory = Path.Combine(_dataDirectory, "logs");
            var entry =
                $"[{DateTimeOffset.Now:O}] Session work failed: {operation}{Environment.NewLine}" +
                $"Network session: {session.State.Id}{Environment.NewLine}" +
                $"{exception}{Environment.NewLine}{Environment.NewLine}";
            DurableFileWriter.Shared.AppendText(
                Path.Combine(directory, "application-errors.log"),
                entry);
        }
        catch (Exception logException) when (
            logException is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // The operational-output audit will consolidate error-log ownership.
        }

        if (FindSession(session.State.Id) is not null)
        {
            PublishStatus(
                session,
                SessionEventKind.Error,
                $"Background operation failed unexpectedly: {operation}; details were written to the clircs error log");
        }
    }

    private void OnSessionRegistrationCompleted(IrcNetworkSession session)
    {
        _inboundResourceCircuitBreaker.Reset(session.State.Id);
        var target = ProfileFor(session)?.GetnickTarget;
        RuntimeFor(session)?.Getnick.Configure(
            target,
            session.CurrentNickname,
            session.Features.NicknameLengthLimit);

        if (target is not null &&
            NicknameLengthError(session, target) is { } error)
        {
            PublishStatus(session, SessionEventKind.Error, $"Getnick: {error}");
        }

        StartNotifyMonitor(session);
        StartSessionWork(
            session,
            "visible-host discovery",
            () => DiscoverVisibleHostAsync(session));
    }

    private async Task DiscoverVisibleHostAsync(IrcNetworkSession session)
    {
        try
        {
            await session.SendAsync(
                "USERHOST",
                [session.CurrentNickname],
                IrcOutboundPriority.Automation,
                SessionWorkToken(session));
        }
        catch (OperationCanceledException) when (SessionWorkToken(session).IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            // Automatic DCC address discovery is best-effort. /set dcc.address remains available.
        }
    }

    private void OnSessionSynchronizationCompleted(IrcNetworkSession session)
    {
        _sessionTransientState.ResetAutojoin(session.State.Id);
        StartSessionWork(
            session,
            "configured user modes",
            () => ApplyConfiguredUserModesAsync(session));
        StartSessionWork(
            session,
            "configured autojoin",
            () => RunConfiguredAutojoinAsync(session));
    }

    private void OnSessionDisconnected(IrcNetworkSession session, SessionDisconnectInfo info)
    {
        foreach (var buffer in session.State.Buffers)
        {
            CancelWindowReadSends(buffer.Id);
        }

        InvalidateDccRequests(session, "The IRC connection closed.");
        _sessionTransientState.ResetAutojoin(session.State.Id);
        _channelSynchronization.ClearSession(session.State.Id);
        if (_liveSessions.Runtime(session) is { } runtime)
        {
            runtime.ClearTemporaryIgnores();
            runtime.Notify.Stop();
            runtime.Getnick.Reset();
            runtime.Joins.Reset();
            runtime.PendingOutputRouteCleanup = ClearConnectionOutputRoutesAsync(session.State.Id);
        }

        if (info.AnnounceToBuffers)
        {
            PublishDisconnectedToSessionBuffers(session);
        }

        if (info.Exception is IrcCapabilityException capabilityFailure)
        {
            CancelReconnect(session.State.Id);
            var messages = CapabilityFailureMessages(capabilityFailure);
            PublishStatus(session, SessionEventKind.Error, messages.Detail);
            PublishStatus(session, SessionEventKind.Error, messages.Result);
            return;
        }

        if (info.Kind == SessionDisconnectKind.Intentional || !info.RetryRecommended)
        {
            CancelReconnect(session.State.Id);
            if (!info.RetryRecommended && info.Kind != SessionDisconnectKind.Intentional &&
                !info.Message.StartsWith("Authentication failed:", StringComparison.OrdinalIgnoreCase))
            {
                PublishStatus(session, SessionEventKind.Error,
                    "Automatic reconnect was not started because the server explicitly refused this connection.");
            }
            return;
        }

        var enabled = info.Kind == SessionDisconnectKind.Killed ? _preferences.KillReconnect : _preferences.NetworkReconnect;
        if (!enabled)
        {
            PublishStatus(session, SessionEventKind.Status,
                info.Kind == SessionDisconnectKind.Killed
                    ? "reconnect.kill is off; this network session will remain offline."
                    : "reconnect.network is off; this network session will remain offline.");
            return;
        }

        ScheduleReconnect(session, info.Kind);
    }

    private async Task ClearConnectionOutputRoutesAsync(NetworkSessionId sessionId)
    {
        await _inboundSessionEvents.DrainAsync();
        _outputRouting.ClearSession(sessionId);
    }

    private ValueTask ReconnectSessionAsync(
        IrcNetworkSession session,
        IrcConnectionOptions options,
        CancellationToken cancellationToken,
        bool tolerateTaggedCapabilityMessages = false) =>
        session.ReconnectAsync(
            options,
            cancellationToken,
            tolerateTaggedCapabilityMessages,
            waitForDisconnectCleanup: () =>
                RuntimeFor(session)?.PendingOutputRouteCleanup ?? Task.CompletedTask);

    internal static (string Detail, string Result) CapabilityFailureMessages(
        IrcCapabilityException failure) =>
        (
            $"CAP ERROR: {failure.Message}",
            failure.DuringRegistration
                ? "CAP ERROR: Automatic reconnect was not started. To reconnect anyway, use /reconnect tolerate"
                : "CAP ERROR: Connection closed"
        );

    private void PublishDisconnectedToSessionBuffers(IrcNetworkSession session)
    {
        var timestamp = DateTimeOffset.Now;
        foreach (var buffer in session.State.Buffers.Where(buffer =>
                     buffer.Kind is not (BufferKind.Status or BufferKind.DccChat or BufferKind.DccTransfer)))
        {
            OnSessionEvent(new SessionEvent(
                session.State.Id,
                buffer.Id,
                SessionEventKind.Status,
                "Disconnected",
                timestamp,
                new Dictionary<string, string?>
                {
                    ["clientResult"] = "true",
                    ["suppressActivity"] = "true",
                    ["event"] = "disconnect"
                }));
        }
    }

    private void ScheduleReconnect(IrcNetworkSession session, SessionDisconnectKind kind)
    {
        if (!_liveSessions.TryBeginReconnect(session.State.Id, _lifetime.Token, out var cancellation))
        {
            return;
        }
        StartSessionWork(
            session,
            "automatic reconnect loop",
            () => RunReconnectLoopAsync(session, kind, cancellation!));
    }

    private async Task RunReconnectLoopAsync(
        IrcNetworkSession session,
        SessionDisconnectKind kind,
        CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        var profile = ProfileFor(session);
        var policy = profile?.Reconnect ?? ReconnectPolicy.Default;
        var maximumAttempts = _preferences.ReconnectLimit;
        try
        {
            var loop = new AutomaticReconnectLoop(
                policy,
                maximumAttempts,
                async (attempt, attemptToken) =>
                {
                    var route = ConnectionRouteFor(session);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(attemptToken);
                    timeout.CancelAfter(ConnectionAttemptTimeout);
                    try
                    {
                        await ReconnectSessionAsync(session, route, timeout.Token);
                    }
                    catch (OperationCanceledException) when (!attemptToken.IsCancellationRequested)
                    {
                        throw new TimeoutException(ReconnectTimeoutMessage(attempt));
                    }
                    PublishStatus(session, SessionEventKind.Status,
                        $"Reconnect socket opened to {route.Endpoint}; waiting for IRC registration.");
                });
            var outcome = await loop.RunAsync(
                (attempt, attempts, delay) => PublishStatus(session, SessionEventKind.Status,
                    $"{(kind == SessionDisconnectKind.Killed ? "Kill reconnect" : "Reconnect")} attempt {attempt}/{attempts} in {FormatDuration(TimeSpan.FromSeconds(Math.Round(delay.TotalSeconds, MidpointRounding.AwayFromZero)))}. Use /reconnect cancel to stop."),
                (attempt, exception) => PublishStatus(session, SessionEventKind.Error,
                    exception is TimeoutException ? exception.Message : ReconnectFailureMessage(attempt, exception)),
                token);

            if (outcome == AutomaticReconnectOutcome.NoAttemptsConfigured)
            {
                PublishStatus(session, SessionEventKind.Status,
                    "reconnect.limit is 0. Use /reconnect to try manually.");
            }
            else if (outcome == AutomaticReconnectOutcome.Exhausted)
            {
                PublishStatus(session, SessionEventKind.Error,
                    $"Reconnect stopped after {maximumAttempts} unsuccessful attempts. Use /reconnect to try again.");
            }
        }
        finally
        {
            _liveSessions.CompleteReconnect(session.State.Id, cancellation);
            cancellation.Dispose();
        }
    }

    internal static string ReconnectTimeoutMessage(int attempt) =>
        $"Reconnect attempt {attempt} failed: Connection timed out.";

    internal static string ReconnectFailureMessage(int attempt, Exception exception) =>
        $"Reconnect attempt {attempt} failed: {NormalizeConnectionFailure(exception)}";

    private static string NormalizeConnectionFailure(Exception exception)
    {
        if (FindSocketException(exception) is { } socketException)
        {
            var normalized = socketException.SocketErrorCode switch
            {
                SocketError.TimedOut => "Connection timed out.",
                SocketError.ConnectionRefused => "Connection refused.",
                SocketError.HostNotFound or SocketError.NoData => "Unknown host.",
                SocketError.TryAgain => "Host lookup failed temporarily.",
                SocketError.NetworkUnreachable => "Network is unreachable.",
                SocketError.HostUnreachable => "Host is unreachable.",
                _ => null
            };

            if (normalized is not null)
            {
                return normalized;
            }
        }

        var message = TerminalTextSanitizer.Sanitize(exception.Message);
        return message.Contains("No such host is known", StringComparison.OrdinalIgnoreCase)
            ? "Unknown host."
            : message;
    }

    private static SocketException? FindSocketException(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException socketException)
            {
                return socketException;
            }
        }

        return null;
    }

    private IrcConnectionOptions ConnectionRouteFor(IrcNetworkSession session)
    {
        var route = _liveSessions.ConnectionRoute(session.State.Id, session.Options);
        var profile = ProfileFor(session);
        if (profile is null)
        {
            return route;
        }

        var refreshedRoute = route with
        {
            Identity = profile.ApplyIdentityOverrides(CurrentIdentity())
        };
        return ApplyProfileServerPassword(
            profile,
            ApplyProfileSasl(profile, refreshedRoute));
    }

    private bool CancelReconnect(NetworkSessionId sessionId)
        => CancelReconnectUnsafe(sessionId);

    private bool CancelReconnectUnsafe(NetworkSessionId sessionId)
    {
        return _liveSessions.CancelReconnect(sessionId);
    }

    private async Task ApplyConfiguredUserModesAsync(IrcNetworkSession session)
    {
        try
        {
            var modes = ProfileFor(session)?.UserModesOverride ?? _preferences.UserModes;
            if (modes.Length > 0)
            {
                await session.SendAsync("MODE", [session.CurrentNickname, modes], IrcOutboundPriority.Automation, SessionWorkToken(session));
            }
            if (session.State.UserModes.Length == 0)
            {
                // Some servers or bouncers may not send the current user modes during registration
                // or attachment, but we only query if we don't observe live mode state.
                await session.SynchronizeUserModesAsync(SessionWorkToken(session));
            }
        }
        catch (OperationCanceledException) when (SessionWorkToken(session).IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            PublishStatus(session, SessionEventKind.Error, $"Could not apply configured user modes: {exception.Message}");
        }
    }

    private void StartNotifyMonitor(IrcNetworkSession session)
    {
        var runtime = RuntimeFor(session);
        if (runtime is null || !runtime.Notify.TryStartMonitor(runtime.Work.Token, out var cancellation)) return;
        StartSessionWork(
            session,
            "notify monitor",
            () => RunNotifyMonitorAsync(session, runtime.Notify, cancellation));
    }

    private async Task RunNotifyMonitorAsync(
        IrcNetworkSession session,
        NotifyCoordinator coordinator,
        CancellationTokenSource cancellation)
    {
        var cancellationToken = cancellation.Token;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (session.ConnectionState == IrcConnectionState.Online)
                    await coordinator.RefreshAsync(
                        token => RequestNotifyStatusAsync(session, coordinator, token).AsTask(),
                        cancellationToken);
                await Task.Delay(TimeSpan.FromSeconds(60), cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally
        {
            coordinator.MonitorCompleted(cancellation);
        }
    }

    private async ValueTask RequestNotifyStatusAsync(
        IrcNetworkSession session,
        NotifyCoordinator coordinator,
        CancellationToken cancellationToken)
    {
        var profile = ProfileFor(session);
        var runtime = RuntimeFor(session);
        if (profile is null || runtime is null ||
            session.ConnectionState != IrcConnectionState.Online) return;

        var comparer = IrcNameComparerFor(session);
        var getnick = runtime.Getnick.Snapshot();
        var requested = new HashSet<string>(profile.NotifyNicknames, comparer);
        if (getnick.WatchTarget is { } target) requested.Add(target);

        if (session.Features.Supports("MONITOR"))
        {
            await SynchronizeMonitorAsync(session, requested, coordinator, cancellationToken);
            if (getnick.WatchTarget is not { } watchTarget) return;

            if (!coordinator.RejectedMonitorSnapshot(comparer).Contains(watchTarget))
            {
                await session.SendAsync(
                    "MONITOR", ["S"], IrcOutboundPriority.Automation, cancellationToken);
                return;
            }

            requested.Clear();
            requested.Add(watchTarget);
        }

        var batches = new List<string[]>();
        var current = new List<string>();
        var length = 5;
        foreach (var nickname in requested)
        {
            if (current.Count > 0 && length + nickname.Length + 1 > 350)
            {
                batches.Add(current.ToArray());
                current.Clear();
                length = 5;
            }
            current.Add(nickname);
            length += nickname.Length + 1;
        }
        if (current.Count > 0) batches.Add(current.ToArray());
        foreach (var batch in batches)
        {
            coordinator.EnqueueIson(batch, getnick.Generation);
            try
            {
                await session.SendAsync("ISON", batch, IrcOutboundPriority.Automation, cancellationToken);
            }
            catch
            {
                coordinator.RemoveFailedIson(batch);
                throw;
            }
        }
    }

    private async ValueTask SynchronizeMonitorAsync(
        IrcNetworkSession session,
        HashSet<string> desired,
        NotifyCoordinator coordinator,
        CancellationToken cancellationToken)
    {
        var comparer = IrcNameComparerFor(session);
        var rejected = coordinator.RejectedMonitorSnapshot(comparer);
        var wanted = new HashSet<string>(desired.Except(rejected, comparer), comparer);
        var existing = coordinator.MonitorSubscriptionsSnapshot(comparer);

        var removed = existing.Except(wanted, comparer).ToArray();
        var added = wanted.Except(existing, comparer).ToArray();
        foreach (var batch in MonitorBatches(removed))
            await session.SendAsync("MONITOR", ["-", string.Join(',', batch)], IrcOutboundPriority.Automation, cancellationToken);
        foreach (var batch in MonitorBatches(added))
            await session.SendAsync("MONITOR", ["+", string.Join(',', batch)], IrcOutboundPriority.Automation, cancellationToken);

        coordinator.SetMonitorSubscriptions(desired);
    }

    private static IEnumerable<string[]> MonitorBatches(IEnumerable<string> nicknames)
    {
        var current = new List<string>();
        var length = "MONITOR + ".Length;
        foreach (var nickname in nicknames)
        {
            if (current.Count > 0 && length + nickname.Length + 1 > 350)
            {
                yield return current.ToArray();
                current.Clear();
                length = "MONITOR + ".Length;
            }
            current.Add(nickname);
            length += nickname.Length + 1;
        }
        if (current.Count > 0) yield return current.ToArray();
    }

    private void OnSessionNicknameChanged(
        IrcNetworkSession session,
        string nickname,
        bool forced)
    {
        var runtime = RuntimeFor(session);
        if (runtime is null) return;
        var previous = runtime.Getnick.Snapshot().WatchTarget;
        runtime.Getnick.NicknameChanged(nickname, forced);
        if (!string.Equals(previous, runtime.Getnick.Snapshot().WatchTarget, StringComparison.Ordinal))
            ScheduleNotifyRefresh(session);
    }

    private void OnSessionNicknameRejected(
        IrcNetworkSession session,
        string? nickname)
    {
        var runtime = RuntimeFor(session);
        if (runtime is null) return;
        var previous = runtime.Getnick.Snapshot().WatchTarget;
        runtime.Getnick.NicknameRejected(nickname);
        if (!string.Equals(previous, runtime.Getnick.Snapshot().WatchTarget, StringComparison.Ordinal))
            ScheduleNotifyRefresh(session);
    }

    private void OnIsonReplyReceived(IrcNetworkSession session, IReadOnlyList<string> reportedOnline)
    {
        var profile = ProfileFor(session);
        var runtime = RuntimeFor(session);
        if (profile is null || runtime is null) return;
        var comparer = IrcNameComparerFor(session);
        var changes = runtime.Notify.ApplyIson(profile.NotifyNicknames, reportedOnline, comparer);
        foreach (var nickname in changes.Online)
            PublishNotify(session, nickname, online: true);
        foreach (var nickname in changes.Offline)
            PublishNotify(session, nickname, online: false);

        var getnick = runtime.Getnick.Snapshot();
        if (changes.GetnickGeneration is { } generation &&
            getnick.WatchTarget is { } target &&
            changes.Requested.Contains(target, comparer) &&
            !reportedOnline.Contains(target, comparer))
        {
            ScheduleGetnickClaim(session, target, generation);
        }
    }

    private void OnMonitorStatusReceived(
        IrcNetworkSession session,
        bool online,
        IReadOnlyList<string> nicknames)
    {
        var runtime = RuntimeFor(session);
        if (runtime is null) return;
        var profile = ProfileFor(session);
        var changed = runtime.Notify.ApplyMonitor(profile?.NotifyNicknames ?? [], online, nicknames);

        foreach (var nickname in changed)
            PublishNotify(session, nickname, online);

        if (!online)
        {
            var generation = runtime.Getnick.Snapshot().Generation;
            foreach (var nickname in nicknames)
                ScheduleGetnickClaim(session, nickname, generation);
        }
    }

    private void OnMonitorListFullReceived(
        IrcNetworkSession session,
        IReadOnlyList<string> nicknames)
    {
        var runtime = RuntimeFor(session);
        if (runtime is null) return;
        runtime.Notify.RejectMonitor(nicknames);
        if (runtime.Getnick.Snapshot().WatchTarget is { } target &&
            nicknames.Contains(target, IrcNameComparerFor(session)))
        {
            ScheduleNotifyRefresh(session);
        }
    }

    private void ScheduleNotifyRefresh(
        IrcNetworkSession session,
        bool retryRejectedMonitor = false) =>
        StartSessionWork(
            session,
            "nickname availability refresh",
            () => RefreshNotifyTransportAsync(session, retryRejectedMonitor));

    private void ScheduleGetnickClaim(
        IrcNetworkSession session,
        string nickname,
        long generation)
    {
        var runtime = RuntimeFor(session);
        if (runtime is null || session.ConnectionState != IrcConnectionState.Online ||
            !runtime.Getnick.TryBeginClaim(nickname, generation, Environment.TickCount64, out var claim))
        {
            return;
        }

        StartSessionWork(
            session,
            "getnick claim",
            () => SendGetnickClaimAsync(session, runtime.Getnick, claim));
    }

    private async Task SendGetnickClaimAsync(
        IrcNetworkSession session,
        GetnickCoordinator coordinator,
        GetnickClaim claim)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            SessionWorkToken(session), claim.CancellationToken);
        var sent = false;
        try
        {
            if (!coordinator.IsCurrentClaim(claim) ||
                session.ConnectionState != IrcConnectionState.Online) return;

            await session.SendAsync(
                "NICK",
                [claim.Nickname],
                IrcOutboundPriority.Automation,
                cancellation.Token,
                cancelBeforeSend: true);
            sent = true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedConnectionFailure(exception))
        {
            PublishStatus(session, SessionEventKind.Error,
                $"Could not request nickname {claim.Nickname}: {exception.Message}");
        }
        finally
        {
            if (!sent) coordinator.AbandonClaim(claim);
        }
    }

    private void OnSessionServerFeaturesUpdated(IrcNetworkSession session)
    {
        ReindexLiveIrcNames(session);

        var getnick = RuntimeFor(session)?.Getnick;
        var nicknameLengthChanged = getnick?.UpdateNicknameLength(
            session.Features.NicknameLengthLimit) == true;
        if (nicknameLengthChanged &&
            getnick?.Snapshot().Target is { } target &&
            NicknameLengthError(session, target) is { } error)
        {
            PublishStatus(session, SessionEventKind.Error, $"Getnick: {error}");
        }

        StartSessionWork(
            session,
            "advertised-network association",
            () => AssociateAdvertisedNetworkAsync(session));
        if (session.Features.Supports("MONITOR") || nicknameLengthChanged)
        {
            StartSessionWork(
                session,
                "notify transport refresh",
                () => RefreshNotifyTransportAsync(session));
        }
    }

    private static IEqualityComparer<string> IrcNameComparerFor(IrcNetworkSession session) =>
        new IrcNameComparer(session.State.CaseMapping);

    private void ReindexLiveIrcNames(IrcNetworkSession session)
    {
        var runtime = RuntimeFor(session);
        if (runtime is null) return;
        var comparer = IrcNameComparerFor(session);
        runtime.Notify.Reindex(comparer);
        runtime.Getnick.Reindex(comparer);
        runtime.Joins.Reindex(comparer);
    }

    private async Task RefreshNotifyTransportAsync(
        IrcNetworkSession session,
        bool retryRejectedMonitor = false)
    {
        var runtime = RuntimeFor(session);
        var profile = ProfileFor(session);
        if (runtime is null || profile is null ||
            session.ConnectionState != IrcConnectionState.Online) return;

        await runtime.Notify.RefreshAsync(
            token => RequestNotifyStatusAsync(session, runtime.Notify, token).AsTask(),
            runtime.Work.Token,
            retryRejectedMonitor);
    }

    private void OnChannelSynchronized(IrcNetworkSession session, ChannelState channel)
    {
        var key = CloneChannelKey(session, channel.Name);
        var pending = _channelSynchronization.CloneScan(key);
        if (pending is not null)
        {
            pending.TrySetResult(true);
            return;
        }

        ReportJoinSynchronization(session, channel);
        var members = channel.Members.Select(member => (member.Nickname, Member: member)).ToArray();
        StartSessionWork(
            session,
            "channel user policies",
            () => ApplyUserPoliciesAsync(session, channel, members, checkExistingMembersForBans: true));
        var reportClones = _preferences.CloneDetection &&
            _channelSynchronization.TryReportCloneSummary(key);
        if (reportClones) PublishCloneSummary(session, channel);
    }

    private void OnChannelNamesSynchronized(IrcNetworkSession session, ChannelState channel) =>
        StartSessionWork(
            session,
            "channel WHO synchronization",
            () => RequestChannelWhoAsync(session, channel));

    private async Task RequestChannelWhoAsync(IrcNetworkSession session, ChannelState channel)
    {
        var cancellationToken = SessionWorkToken(session);
        try
        {
            _channelSynchronization.BeginAutomaticWho(session.State.Id, channel.Name);
            await session.SendWhoAsync(
                Guid.NewGuid(),
                [channel.Name],
                IrcOutboundPriority.Automation,
                cancellationToken,
                automatic: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            _channelSynchronization.CompleteAutomaticWho(session.State.Id, channel.Name);
            PublishStatus(session, SessionEventKind.Error, $"WHO synchronization failed for {channel.Name}: {exception.Message}");
        }
    }

    private async Task RefreshCloneDataAsync(
        IrcNetworkSession session,
        ChannelState channel,
        CancellationToken cancellationToken)
    {
        var key = CloneChannelKey(session, channel.Name);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _channelSynchronization.BeginCloneScan(key, completion);

        var requestId = Guid.NewGuid();
        try
        {
            await session.SendWhoAsync(
                requestId,
                [channel.Name],
                IrcOutboundPriority.Interactive,
                cancellationToken,
                automatic: true);
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
        }
        catch
        {
            session.CancelWhoRequest(requestId);
            throw;
        }
        finally
        {
            _channelSynchronization.CompleteCloneScan(key);
        }
    }

    private CommandResult ClonePresentation(ChannelState channel)
    {
        var groups = CloneGroups(channel);
        if (groups.Length == 0) return CommandResult.Success($"No clones found in {channel.Name}.");
        var rows = new List<IReadOnlyList<string>>();
        for (var groupIndex = 0; groupIndex < groups.Length; groupIndex++)
        {
            if (groupIndex > 0) rows.Add(["", "", ""]);
            rows.AddRange(groups[groupIndex].Members.Select(member => (IReadOnlyList<string>)new[]
            {
                member.Nickname,
                member.Username is null ? member.Host! : $"{member.Username}@{member.Host}",
                member.RealName ?? string.Empty
            }));
        }
        var users = groups.Sum(group => group.Members.Length);
        return CommandResult.Success(new PresentationBlock(
            "CLONES:",
            Table: new PresentationTable(["Nick", "Address", "Name"], rows, new HashSet<int> { 1 }),
            Summary: $"{users} {(users == 1 ? "user" : "users")} share " +
                     $"{groups.Length} {(groups.Length == 1 ? "host" : "hosts")}.",
            TitleHighlight: channel.Name));
    }

    private void PublishCloneSummary(IrcNetworkSession session, ChannelState channel)
    {
        var groups = CloneGroups(channel);
        if (groups.Length == 0) return;
        var users = groups.Sum(group => group.Members.Length);
        PublishChannelNotice(session, channel,
            $"Clone detection: {users} users share {groups.Length} " +
            $"{(groups.Length == 1 ? "host" : "hosts")}. Use /clones for details.");
    }

    private void PublishChannelNotice(IrcNetworkSession session, ChannelState channel, string text)
    {
        var buffer = session.State.GetOrCreateBuffer(BufferKind.Channel, channel.Name);
        OnSessionEvent(new SessionEvent(
            session.State.Id,
            buffer.Id,
            SessionEventKind.Notice,
            TerminalTextSanitizer.Sanitize(text),
            DateTimeOffset.Now,
            new Dictionary<string, string?> { ["cloneDetection"] = "true", ["channel"] = channel.Name }));
    }

    private static CloneGroup[] CloneGroups(ChannelState channel) => channel.Members
        .Where(member => !string.IsNullOrWhiteSpace(member.Host))
        .GroupBy(member => member.Host!, StringComparer.OrdinalIgnoreCase)
        .Where(group => group.Count() > 1)
        .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
        .Select(group => new CloneGroup(
            group.Key,
            group.OrderBy(member => member.Nickname, StringComparer.OrdinalIgnoreCase).ToArray()))
        .ToArray();

    private static (NetworkSessionId SessionId, string Channel) CloneChannelKey(
        IrcNetworkSession session,
        string channel) =>
        (session.State.Id, IrcCaseFold.Fold(channel, session.State.CaseMapping));

    private void OnChannelMemberJoined(IrcNetworkSession session, ChannelState channel, ChannelMemberState member)
    {
        if (new IrcNameComparer(session.State.CaseMapping).Equals(member.Nickname, session.CurrentNickname))
        {
            RecordJoinStart(session, channel.Name, overwrite: false);
        }
        if (channel.NamesSynchronized)
        {
            var nickname = member.Nickname;
            var joinedMask = channel.WhoSynchronized ? member.FullMask : null;
            StartSessionWork(
                session,
                "joined-user policies",
                () => ApplyUserPoliciesAsync(session, channel, [(nickname, member)], joinedMask));
        }

        if (!new IrcNameComparer(session.State.CaseMapping).Equals(member.Nickname, session.CurrentNickname))
        {
            StartSessionWork(
                session,
                "joined-user information",
                () => AnnounceUserInfoAsync(session, channel, member));
        }
        if (_preferences.CloneDetection && !string.IsNullOrWhiteSpace(member.Host) &&
            !new IrcNameComparer(session.State.CaseMapping).Equals(member.Nickname, session.CurrentNickname))
        {
            var matches = channel.Members
                .Where(candidate => !new IrcNameComparer(session.State.CaseMapping)
                    .Equals(candidate.Nickname, member.Nickname) &&
                    candidate.Host?.Equals(member.Host, StringComparison.OrdinalIgnoreCase) == true)
                .Select(candidate => candidate.Nickname)
                .Append(member.Nickname)
                .OrderBy(nickname => nickname, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (matches.Length > 1)
            {
                PublishChannelNotice(session, channel,
                    $"Clone detected: {string.Join(", ", matches)} using shared address {member.Host}");
            }
        }
    }

    private async Task AnnounceUserInfoAsync(IrcNetworkSession session, ChannelState channel, ChannelMemberState member)
    {
        try
        {
            var profile = ProfileFor(session);
            if (profile is null || member.FullMask is null) return;
            var directory = _userAndChannelPolicy.GetDirectory(
                profile.Id,
                () => _userDirectoryStore.Load(profile.Id));
            var match = directory.Match(member.FullMask, session.State.CaseMapping);
            if (match.Conflict || match.User is null) return;
            var info = match.User.GetChannelComment(channel.Name, session.State.CaseMapping);
            if (string.IsNullOrWhiteSpace(info)) info = match.User.Comment;
            if (string.IsNullOrWhiteSpace(info)) return;
            await session.SendMessageAsync(channel.Name, $"[{member.Nickname}] {info}", SessionWorkToken(session));
        }
        catch (OperationCanceledException) when (SessionWorkToken(session).IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or IrcProtocolException)
        {
            PublishStatus(session, SessionEventKind.Error, $"Could not announce user infoline for {member.Nickname}: {exception.Message}");
        }
    }

    internal async Task ApplyUserPoliciesAsync(
        IrcNetworkSession session,
        ChannelState channel,
        IEnumerable<(string Nickname, ChannelMemberState Member)> members,
        string? joinedMask = null,
        bool checkExistingMembersForBans = false)
    {
        var policyGate = UserPolicyGate(session, channel.Name);
        var entered = false;
        try
        {
            var sessionToken = SessionWorkToken(session);
            await policyGate.WaitAsync(sessionToken);
            entered = true;
            var profile = ProfileFor(session);
            if (profile is null || !channel.NamesSynchronized || !channel.WhoSynchronized ||
                !session.State.TryGetChannel(channel.Name, out var currentChannel) ||
                !ReferenceEquals(channel, currentChannel) ||
                !channel.TryGetMember(session.CurrentNickname, out var self) ||
                !HasOperatorPrivilege(session.Features, self!))
            {
                return;
            }

            var directory = _userAndChannelPolicy.GetDirectory(
                profile.Id,
                () => _userDirectoryStore.Load(profile.Id));

            var mapping = session.State.CaseMapping;
            var policyBans = directory.PolicyBans
                .Where(ban => PolicyAppliesToChannel(ban, channel.Name, mapping))
                .ToArray();
            var sentBanMasks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var comparer = new IrcNameComparer(session.State.CaseMapping);
            var targets = new Dictionary<string, (ChannelMemberState Member, string Mask)>(comparer);
            var op = new List<string>();
            var voice = new List<string>();
            var deop = new List<string>();
            var kick = new List<string>();
            foreach (var (nickname, member) in members)
            {
                if (comparer.Equals(nickname, session.CurrentNickname) ||
                    !channel.TryGetMember(nickname, out var currentMember) ||
                    !ReferenceEquals(member, currentMember) ||
                    member.FullMask is not { } mask)
                {
                    continue;
                }

                if ((checkExistingMembersForBans || mask == joinedMask) &&
                    policyBans.FirstOrDefault(ban =>
                        NetworkUserDirectory.WildcardMatches(ban.Mask, mask, mapping)) is { } matchedBan)
                {
                    var banReady = sentBanMasks.Contains(matchedBan.Mask) ||
                        channel.Bans.Contains(matchedBan.Mask, StringComparer.OrdinalIgnoreCase);

                    if (!banReady && await session.SendAutomationIfAsync(
                            "MODE", [channel.Name, "+b", matchedBan.Mask],
                            () => CanEnforcePolicyBan(session, channel, directory, matchedBan) &&
                                channel.TryGetMember(nickname, out var currentTarget) &&
                                ReferenceEquals(member, currentTarget) &&
                                member.FullMask == mask,
                            sessionToken))
                    {
                        sentBanMasks.Add(matchedBan.Mask);
                        banReady = true;
                    }

                    if (banReady)
                    {
                        await SendPolicyBanKickAsync(
                            session, channel, directory, matchedBan, (nickname, member, mask), sessionToken);
                        continue;
                    }
                }

                var match = directory.Match(mask, session.State.CaseMapping);

                if (match.Conflict)
                {
                    PublishStatus(session, SessionEventKind.Error,
                        $"User policy conflict for {mask}: {string.Join(", ", match.Candidates.Select(user => user.Handle))}");
                    continue;
                }

                if (match.User is not { } user) continue;

                targets[nickname] = (member, mask);
                var roles = user.EffectiveRoles(channel.Name, session.State.CaseMapping);
                if (roles.HasFlag(UserRole.OperatorEligible) && roles.HasFlag(UserRole.AutoOp) && !member.PrefixModes.Contains('o'))
                {
                    op.Add(nickname);
                }

                if (roles.HasFlag(UserRole.AutoVoice) && !member.PrefixModes.Contains('v'))
                {
                    voice.Add(nickname);
                }

                if (!roles.HasFlag(UserRole.Protected) && roles.HasFlag(UserRole.Deop) && member.PrefixModes.Contains('o'))
                {
                    deop.Add(nickname);
                }

                if (!roles.HasFlag(UserRole.Protected) && roles.HasFlag(UserRole.KickOnJoin))
                {
                    kick.Add(nickname);
                }
            }

            await SendModesAsync('o', true, op);
            await SendModesAsync('v', true, voice);
            await SendModesAsync('o', false, deop);
            foreach (var nickname in kick.Where(nickname => CanQueue("kick", nickname)))
            {
                await SendActionAsync("KICK", [channel.Name, nickname, "User policy"], "kick", [nickname]);
            }

            bool CanQueue(string action, string nickname) =>
                !_userAndChannelPolicy.HasUserActionReservation(session.State.Id,
                    UserPolicyActionKey(session, channel.Name, action, nickname), DateTimeOffset.UtcNow);

            async Task<bool> SendActionAsync(
                string command, string[] parameters, string action, IReadOnlyList<string> nicknames)
            {
                bool CanWrite() =>
                    session.State.TryGetChannel(channel.Name, out var liveChannel) &&
                    ReferenceEquals(channel, liveChannel) &&
                    channel.TryGetMember(session.CurrentNickname, out var currentSelf) &&
                    HasOperatorPrivilege(session.Features, currentSelf!) &&
                    ProfileFor(session)?.Id == directory.NetworkProfileId &&
                    _userAndChannelPolicy.IsCurrentDirectory(directory) &&
                    nicknames.All(nickname => targets.TryGetValue(nickname, out var target) &&
                        channel.TryGetMember(nickname, out var current) &&
                        ReferenceEquals(target.Member, current) && target.Member.FullMask == target.Mask);

                if (!CanWrite() || !await session.SendAutomationIfAsync(command, parameters, CanWrite, sessionToken))
                    return false;

                foreach (var nickname in nicknames) ReserveUserPolicyAction(session, channel.Name, action, nickname);
                return true;
            }

            async Task SendModesAsync(char mode, bool adding, List<string> nicknames)
            {
                var action = $"{(adding ? '+' : '-')}{mode}";
                var batches = ChannelModeBatcher.Create(
                    mode, adding, nicknames.Where(nickname => CanQueue(action, nickname)),
                    session.Features.ModesPerCommand);
                foreach (var batch in batches)
                {
                    if (await SendActionAsync("MODE", [channel.Name, batch.ModeString, .. batch.Targets],
                            action, batch.Targets) || batch.Targets.Count == 1) continue;

                    foreach (var nickname in batch.Targets)
                        await SendActionAsync("MODE", [channel.Name, action, nickname], action, [nickname]);
                }
            }
        }
        catch (OperationCanceledException) when (SessionWorkToken(session).IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            PublishStatus(session, SessionEventKind.Error, $"User policy failed in {channel.Name}: {exception.Message}");
        }
        finally
        {
            if (entered) policyGate.Release();
        }
    }

    private SemaphoreSlim UserPolicyGate(IrcNetworkSession session, string channel)
    {
        return _userAndChannelPolicy.ChannelGate(
            session.State.Id,
            IrcCaseFold.Fold(channel, session.State.CaseMapping));
    }

    private bool ReserveUserPolicyAction(IrcNetworkSession session, string channel, string action, string target)
    {
        var key = UserPolicyActionKey(session, channel, action, target);
        var now = DateTimeOffset.UtcNow;
        return _userAndChannelPolicy.TryReserveUserAction(
            session.State.Id,
            key,
            now,
            now.AddSeconds(5));
    }

    private static string UserPolicyActionKey(IrcNetworkSession session, string channel, string action, string target)
    {
        var mapping = session.State.CaseMapping;
        return string.Join('\0', IrcCaseFold.Fold(channel, mapping), action, IrcCaseFold.Fold(target, mapping));
    }

    private static bool PolicyAppliesToChannel(PolicyBan ban, string channel, IrcCaseMapping mapping)
    {
        var comparer = new IrcNameComparer(mapping);
        return ban.Channels.Any(configured => configured == "*" || comparer.Equals(configured, channel));
    }

    private async Task AssociateAdvertisedNetworkAsync(IrcNetworkSession session)
    {
        try
        {
            var profile = ProfileFor(session);

            if (profile is null)
            {
                return;
            }

            profile = UpdateProfileFromSession(profile, session);
            AssociateProfile(session, profile);
            if (profile.NetworkName is not null &&
                session.Features.NetworkName is not null &&
                !profile.NetworkName.Equals(session.Features.NetworkName, StringComparison.OrdinalIgnoreCase))
            {
                PublishStatus(
                    session,
                    SessionEventKind.Error,
                    $"Profile network is {profile.NetworkName}, but this server advertises NETWORK={session.Features.NetworkName}.");
            }

        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            PublishStatus(session, SessionEventKind.Error, $"Could not associate network profile: {exception.Message}");
        }
    }

    private async Task RunConfiguredAutojoinAsync(IrcNetworkSession session)
    {
        var profile = ProfileFor(session);

        if (!_sessionTransientState.TryStartAutojoin(session.State.Id))
        {
            return;
        }

        var restore = session.ChannelsToRestore;
        var channels = (profile?.AutojoinChannels ?? [])
            .Concat(restore.Keys)
            .Distinct(new IrcNameComparer(session.State.CaseMapping))
            .Where(channel => !session.State.TryGetChannel(channel, out _))
            .ToArray();
        if (channels.Length == 0)
        {
            return;
        }

        try
        {
            PublishStatus(session, SessionEventKind.Status,
                $"Restoring channels: {string.Join(", ", channels)}");
            foreach (var channel in channels)
            {
                var parameters = restore.TryGetValue(channel, out var key) && !string.IsNullOrWhiteSpace(key)
                    ? new[] { channel, key }
                    : new[] { channel };
                await SendJoinAsync(session, parameters, IrcOutboundPriority.Automation, SessionWorkToken(session));
            }
        }
        catch (OperationCanceledException) when (SessionWorkToken(session).IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            PublishStatus(session, SessionEventKind.Error, $"Autojoin failed: {exception.Message}");
        }
    }

    private async Task RunAutojoinAsync(
        IrcNetworkSession session,
        NetworkProfile profile,
        CancellationToken cancellationToken)
    {
        if (profile.AutojoinChannels.Count == 0)
        {
            PublishStatus(session, SessionEventKind.Status, $"{profile.DisplayName} has no autojoin channels.");
            return;
        }

        PublishStatus(session, SessionEventKind.Status, $"Autojoining: {string.Join(", ", profile.AutojoinChannels)}");
        foreach (var channel in profile.AutojoinChannels)
        {
            await SendJoinAsync(session, [channel], IrcOutboundPriority.Automation, cancellationToken);
        }
    }

    private async ValueTask SendJoinAsync(
        IrcNetworkSession session,
        IReadOnlyList<string> parameters,
        IrcOutboundPriority priority,
        CancellationToken cancellationToken,
        BufferId? returnBuffer = null)
    {
        var channels = parameters.Count == 0
            ? []
            : parameters[0].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var channel in channels)
        {
            RecordJoinStart(session, channel, overwrite: true);
            if (returnBuffer is { } destination)
            {
                RecordPendingJoinRoute(session, channel, destination);
            }
        }
        var keys = parameters.Count > 1
            ? parameters[1].Split(',', StringSplitOptions.TrimEntries)
            : [];
        for (var index = 0; index < channels.Length; index++)
        {
            session.PrepareJoin(channels[index], index < keys.Length ? keys[index] : null);
        }
        try
        {
            await session.SendAsync("JOIN", parameters, priority, cancellationToken);
        }
        catch
        {
            var joins = RuntimeFor(session)?.Joins;
            if (joins is not null)
                foreach (var channel in channels) joins.ForgetJoin(channel);
            throw;
        }
    }

    private void RecordPendingJoinRoute(IrcNetworkSession session, string channel, BufferId destination)
    {
        RuntimeFor(session)?.Joins.RecordReturnRoute(channel, destination);
    }

    private void RecordJoinStart(IrcNetworkSession session, string channel, bool overwrite)
    {
        RuntimeFor(session)?.Joins.RecordStart(channel, Stopwatch.GetTimestamp(), overwrite);
    }

    private void ReportJoinSynchronization(IrcNetworkSession session, ChannelState channel)
    {
        if (RuntimeFor(session)?.Joins.TryTakeStart(channel.Name, out var startedAt) != true) return;
        var elapsed = Stopwatch.GetElapsedTime(startedAt).TotalSeconds;
        var buffer = session.State.GetOrCreateBuffer(BufferKind.Channel, channel.Name);
        OnSessionEvent(new SessionEvent(
            session.State.Id,
            buffer.Id,
            SessionEventKind.ChannelSync,
            $"Join synchronized in {elapsed:0.000} seconds",
            DateTimeOffset.Now,
            new Dictionary<string, string?>
            {
                ["channel"] = channel.Name,
                ["onJoin"] = "sync",
                ["seconds"] = elapsed.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)
            }));
    }

    private void MarkCyclePending(IrcNetworkSession session, string channel)
    {
        RuntimeFor(session)?.Joins.MarkCycle(channel);
    }

    private bool IsCyclePending(NetworkSessionId sessionId, string channel)
        => _liveSessions.Runtime(sessionId)?.Joins.IsCyclePending(channel) == true;

    private void ClearCyclePending(NetworkSessionId sessionId, string channel)
        => _liveSessions.Runtime(sessionId)?.Joins.CompleteCycle(channel);

    private CommandResult SaveAutojoin(NetworkProfile profile, IEnumerable<string> channels, string successMessage)
    {
        try
        {
            _profileStore.Replace(profile.WithAutojoin(channels));
            return CommandResult.Success(successMessage);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return CommandResult.Failure(exception.Message);
        }
    }

    private void PublishNotify(
        IrcNetworkSession session,
        string nickname,
        bool online) =>
        OnSessionEvent(new SessionEvent(
            session.State.Id,
            session.State.StatusBuffer.Id,
            SessionEventKind.Notice,
            TerminalTextSanitizer.Sanitize(FormatLocalCommandResult(
                $"Notify: {nickname} is {(online ? "online" : "offline")}")),
            DateTimeOffset.Now,
            new Dictionary<string, string?>
            {
                ["outputFamily"] = "notify",
                ["routeConfigured"] = "true"
            }));

    private void PublishStatus(IrcNetworkSession session, SessionEventKind kind, string text) =>
        OnSessionEvent(new SessionEvent(
            session.State.Id,
            session.State.StatusBuffer.Id,
            kind,
            TerminalTextSanitizer.Sanitize(FormatLocalCommandResult(text)),
            DateTimeOffset.Now));

    private void OnTlsCertificateNotice(
        NetworkSessionId? sessionId,
        TlsCertificateNotice notice)
    {
        var session = sessionId is { } id
            ? _liveSessions.Find(id)
            : null;
        if (session is null)
        {
            _presenter.Result(notice.Text, notice.Success);
            return;
        }

        PublishStatus(
            session,
            notice.Success ? SessionEventKind.Status : SessionEventKind.Error,
            notice.Text);
    }

}
