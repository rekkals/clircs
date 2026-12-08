using Clircs.Commands;
using Clircs.Dcc;
using Clircs.Identity;
using Clircs.Networking;
using Clircs.Protocol;
using Clircs.Sessions;
using Clircs.State;
using Clircs.Transport;
using Clircs.Users;
using System.Globalization;
using System.Security.Cryptography.X509Certificates;

namespace Clircs.ConsoleClient;

// Owns DCC negotiation, transfers, chat sessions, and runtime transitions.
internal sealed partial class ClientApplication
{
    private void TryAutoAcceptXdcc(SessionEvent sessionEvent)
    {
        if (_exitRequested || !_preferences.XdccAuto ||
            sessionEvent.Fields is not { } fields ||
            fields.GetValueOrDefault("event") != "dcc.request" ||
            fields.GetValueOrDefault("dcc.state") != "pending" ||
            fields.GetValueOrDefault("private") != "true" ||
            fields.GetValueOrDefault("replay") == "true" ||
            !int.TryParse(
                fields.GetValueOrDefault("dcc.id"),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var requestId) ||
            !_dcc.Requests.TryGet(requestId, out var request) ||
            request is null ||
            request.NetworkSessionId != sessionEvent.NetworkSessionId ||
            request.Offer.Size is null ||
            FindSession(request.NetworkSessionId) is not { } session ||
            session.ConnectionState != IrcConnectionState.Online)
        {
            return;
        }

        var authorization = _dcc.ReserveXdccRequest(
            request, IrcNameComparerFor(session));
        if (authorization is null) return;

        var context = new CommandContext(
            sessionEvent.NetworkSessionId, sessionEvent.BufferId);
        if (!_applicationWork.TryStart(
                "XDCC auto-accept",
                () => AutoAcceptXdccAsync(context, requestId, authorization),
                LogUnexpectedApplicationWorkFailure))
        {
            _dcc.RemoveXdccRequest(authorization);
        }
    }

    private async Task AutoAcceptXdccAsync(
        CommandContext context,
        int requestId,
        PendingXdccRequest authorization)
    {
        try
        {
            await _commandExecution.ExecuteAsync(
                context,
                async cancellationToken =>
                {
                    if (!_dcc.RemoveXdccRequest(authorization) ||
                        _exitRequested || !_preferences.XdccAuto ||
                        !_dcc.Requests.TryGet(requestId, out var request) ||
                        request is not { State: DccRequestState.Pending } ||
                        request.NetworkSessionId != authorization.NetworkSessionId ||
                        FindSession(request.NetworkSessionId) is not { } session ||
                        session.ConnectionState != IrcConnectionState.Online)
                    {
                        return CommandResult.Success();
                    }

                    var result = request.Offer.IsPassiveRequest
                        ? await StartIncomingPassiveDccSendAsync(request, cancellationToken)
                        : StartIncomingDccSend(request);

                    if (!result.Succeeded &&
                        _dcc.Requests.TryGet(requestId, out var current) &&
                        current is { State: DccRequestState.Pending or DccRequestState.Failed })
                    {
                        PublishDccState(
                            current,
                            result.Message ?? $"Could not automatically accept DCC request #{requestId}");
                    }

                    return CommandResult.Success();
                },
                _applicationWork.Token);
        }
        finally
        {
            _dcc.RemoveXdccRequest(authorization);
        }
    }

    private (NetworkUserDirectory Directory, UserRecord User) ResolveSdccPeer(
        DccRequest request,
        bool copyDirectory = false)
    {
        if (FindSession(request.NetworkSessionId) is not { } session ||
            session.ConnectionState != IrcConnectionState.Online)
        {
            throw new InvalidOperationException("The connection for this DCC request is no longer online.");
        }

        if (ProfileFor(session) is not { } profile)
        {
            throw new InvalidOperationException("SDCC certificate authentication requires a saved network profile.");
        }

        if (request.PeerHostmask is not { } hostmask)
        {
            throw new InvalidOperationException($"Cannot determine a hostmask for {request.Sender}.");
        }

        NetworkUserDirectory directory;
        try
        {
            directory = _userAndChannelPolicy.GetDirectory(
                profile.Id, () => _userDirectoryStore.Load(profile.Id));
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Could not load the userlist for {profile.DisplayName}: {exception.Message}", exception);
        }

        if (copyDirectory) directory = directory.DeepCopy();
        var match = directory.Match(hostmask, session.State.CaseMapping);
        if (match.Conflict)
        {
            throw new InvalidOperationException(
                $"{request.Sender} matches multiple userlist entries on {profile.DisplayName}.");
        }

        if (match.User is not { } user)
        {
            throw new InvalidOperationException(
                $"{request.Sender} does not match a userlist entry on {profile.DisplayName}.");
        }

        if (!user.Roles.HasFlag(UserRole.Sdcc))
        {
            throw new InvalidOperationException($"{user.Handle} requires global +s for SDCC authentication.");
        }

        return (directory, user);
    }

    private bool RequiresSdccCertificate(DccRequest request) =>
        request.Offer.IsSecure &&
        (request.Offer.Type == DccRequestType.Chat ? _preferences.AuthSchat : _preferences.AuthSsend);

    private DccCertificateAuthentication? CreateSdccAuthentication(
        DccRequest request,
        CancellationToken requestCancellationToken) =>
        CreateSdccAuthentication(request, requestCancellationToken, out _);

    private DccCertificateAuthentication? CreateSdccAuthentication(
        DccRequest request,
        CancellationToken requestCancellationToken,
        out (NetworkProfileId ProfileId, UserRecordId UserId)? authenticatedPeer)
    {
        authenticatedPeer = null;
        if (!RequiresSdccCertificate(request)) return null;

        var (directory, user) = ResolveSdccPeer(request);
        var profileId = directory.NetworkProfileId;
        var userId = user.Id;
        authenticatedPeer = (profileId, userId);

        return new DccCertificateAuthentication(
            LoadSdccCertificateForTls,
            (certificate, cancellationToken) =>
                VerifySdccPeerAsync(request.Id, profileId, userId, certificate, cancellationToken),
            requestCancellationToken);
    }

    private X509Certificate2? LoadSdccCertificateForTls()
    {
        try
        {
            return _sdccLocalCertificate.Load(X509KeyStorageFlags.UserKeySet);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidOperationException(exception.Message, exception);
        }
    }

    private async ValueTask<bool> VerifySdccPeerAsync(
        int requestId,
        NetworkProfileId profileId,
        UserRecordId userId,
        SdccPeerCertificate certificate,
        CancellationToken cancellationToken)
    {
        var (request, _, user) = ResolvePendingSdccPeer(
            requestId, profileId, userId, cancellationToken);
        if (request.State == DccRequestState.Pending)
        {
            if (!_dcc.Requests.TryTransition(request.Id, DccRequestState.Connecting, null, out _))
            {
                throw new InvalidOperationException("The DCC request is no longer pending.");
            }

            CancelDccExpiration(request.Id);
        }
        var previousFingerprint = user.RememberedSdccCertificate?.Sha256Fingerprint;
        if (previousFingerprint == certificate.Sha256Fingerprint) return true;

        var subject = TerminalTextSanitizer.Sanitize(certificate.Subject);
        var fields = new List<PresentationField>
        {
            new("Request", $"#{request.Id} {DccProtocolName(request.Offer)}"),
            new("Network", TerminalTextSanitizer.Sanitize(request.Network)),
            new("Peer", TerminalTextSanitizer.Sanitize(request.Sender)),
            new("Handle", TerminalTextSanitizer.Sanitize(user.Handle)),
            new("Subject", string.IsNullOrWhiteSpace(subject) ? "no subject" : subject),
            new("Expires", $"{certificate.ValidUntil:u}"),
            new("SHA-256", FormatTlsFingerprint(certificate.Sha256Fingerprint))
        };
        if (previousFingerprint is not null)
        {
            fields.Add(new PresentationField("Previous SHA-256", FormatTlsFingerprint(previousFingerprint)));
        }

        var details = new PresentationBlock(
            previousFingerprint is null ? "SDCC Certificate" : "SDCC Certificate Changed",
            fields);
        var answer = await Task.Run(
            () => _presenter.ReadPrompt(
                "Accept [o]nce, re[m]ember, or [r]eject (default)? ",
                details,
                cancellationToken),
            cancellationToken).ConfigureAwait(false);

        var choice = answer?.Trim().ToLowerInvariant();
        if (choice is not ("o" or "m")) return false;

        var result = await _commandExecution.ExecuteAsync(
            new CommandContext(request.NetworkSessionId, null),
            token =>
            {
                var (_, directory, currentUser) = ResolvePendingSdccPeer(
                    requestId, profileId, userId, token, copyDirectory: choice == "m");
                var currentFingerprint = currentUser.RememberedSdccCertificate?.Sha256Fingerprint;
                if (currentFingerprint == certificate.Sha256Fingerprint)
                {
                    return ValueTask.FromResult(CommandResult.Success());
                }

                if (currentFingerprint != previousFingerprint)
                {
                    throw new InvalidOperationException(
                        "The remembered SDCC certificate changed while the prompt was open. Try again.");
                }

                if (choice == "m")
                {
                    token.ThrowIfCancellationRequested();
                    currentUser.SetRememberedSdccCertificate(certificate);
                    try
                    {
                        SaveUserDirectory(directory);
                    }
                    catch (Exception exception) when (
                        exception is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        throw new InvalidOperationException(
                            $"Could not remember the SDCC certificate: {exception.Message}", exception);
                    }
                }

                return ValueTask.FromResult(CommandResult.Success());
            },
            cancellationToken).ConfigureAwait(false);

        return result.Succeeded;
    }

    private (DccRequest Request, NetworkUserDirectory Directory, UserRecord User) ResolvePendingSdccPeer(
        int requestId,
        NetworkProfileId profileId,
        UserRecordId userId,
        CancellationToken cancellationToken,
        bool copyDirectory = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_dcc.Requests.TryGet(requestId, out var request) ||
            request is not { State: DccRequestState.Pending or DccRequestState.Connecting })
        {
            throw new InvalidOperationException("The DCC request is no longer pending.");
        }

        var (directory, user) = ResolveSdccPeer(request, copyDirectory);
        if (directory.NetworkProfileId != profileId || user.Id != userId)
        {
            throw new InvalidOperationException("The userlist match for this DCC request changed.");
        }

        return (request, directory, user);
    }

    private SessionEvent RouteDccProtocolEvent(SessionEvent sessionEvent)
    {
        var eventName = sessionEvent.Fields?.GetValueOrDefault("event");
        if (eventName is not ("dcc.request" or "dcc.control" or "dcc.invalid") ||
            FindSession(sessionEvent.NetworkSessionId) is not { } session)
        {
            return sessionEvent;
        }

        var protocolFields = sessionEvent.Fields!;
        if (eventName == "dcc.invalid")
        {
            var invalidDestination = session.State.StatusBuffer;
            return sessionEvent with
            {
                BufferId = invalidDestination.Id,
                Fields = WithFields(protocolFields, ("dcc.state", "invalid"))
            };
        }

        if (eventName == "dcc.control")
        {
            return RouteDccControlEvent(session, sessionEvent);
        }

        var raw = protocolFields.GetValueOrDefault("dcc.raw");
        string? error = raw is null ? "The DCC request payload is missing." : null;
        DccOffer? offer = null;
        if (raw is null || !DccOfferParser.TryParse(raw, out offer, out error))
        {
            var invalidDestination = session.State.StatusBuffer;
            return sessionEvent with
            {
                BufferId = invalidDestination.Id,
                Kind = SessionEventKind.Error,
                Text = $"Invalid DCC request from {protocolFields.GetValueOrDefault("nick") ?? "unknown"}: {error}",
                Fields = WithFields(protocolFields, ("event", "dcc.invalid"), ("dcc.state", "invalid"))
            };
        }

        var senderNick = protocolFields.GetValueOrDefault("nick");
        var sender = senderNick ?? "unknown";

        if (offer!.IsPassiveResponse)
        {
            var match = _dcc.Requests.Snapshot().FirstOrDefault(candidate =>
                PassiveResponseMatches(candidate, session.State.Id, sender, offer, session.State.CaseMapping));
            if (match is null || !_dcc.Requests.TryTransitionWithOffer(
                    match.Id, DccRequestState.Connecting, offer,
                    "The passive DCC response was received", out var connecting))
            {
                return sessionEvent with
                {
                    BufferId = session.State.StatusBuffer.Id,
                    Kind = SessionEventKind.Error,
                    Text = $"Unmatched passive DCC response from {sender}",
                    Fields = WithFields(protocolFields, ("dcc.state", "unmatched"))
                };
            }

            CancelDccExpiration(match.Id);
            BufferState responseDestination;
            if (offer.Type == DccRequestType.Chat)
            {
                StartOutgoingPassiveDccChat(connecting!);
                responseDestination = DccChatBuffer(session, connecting!);
            }
            else
            {
                responseDestination = DccNotificationBufferFor(session, match.Id);
                var outgoing = _dcc.OutgoingSend(match.Id);
                if (outgoing is null)
                {
                    _dcc.Requests.TryTransition(
                        match.Id,
                        DccRequestState.Failed,
                        $"The passive DCC {DccProtocolName(match.Offer)} runtime was no longer available",
                        out _);
                    _dcc.ClearNotificationBuffer(match.Id);
                    return sessionEvent with
                    {
                        BufferId = responseDestination.Id,
                        Kind = SessionEventKind.Error,
                        Text = $"Passive DCC SEND response #{match.Id} could not be started",
                        Fields = WithFields(protocolFields,
                            ("dcc.id", match.Id.ToString(CultureInfo.InvariantCulture)),
                            ("dcc.direction", "outgoing"), ("dcc.state", "failed"))
                    };
                }
                _dcc.TrackTask(match.Id, RunOutgoingPassiveDccSendAsync(connecting!, outgoing));
            }

            return sessionEvent with
            {
                BufferId = responseDestination.Id,
                Kind = SessionEventKind.Status,
                Text = $"Passive DCC {DccProtocolName(offer)} response #{match.Id} received from {sender}; connecting",
                Fields = WithFields(protocolFields,
                    ("dcc.id", match.Id.ToString(CultureInfo.InvariantCulture)),
                    ("dcc.direction", "outgoing"), ("dcc.state", "connecting"))
            };
        }

        if (offer is { Type: DccRequestType.Send, Filename: { } incomingFilename } &&
            !DccFilenamePolicy.TryAssess(incomingFilename, out _))
        {
            var invalidDestination = session.State.StatusBuffer;
            var invalidMessage =
                $"Invalid DCC {DccProtocolName(offer)} request from {sender}: " +
                "the filename cannot be saved safely";

            return sessionEvent with
            {
                BufferId = invalidDestination.Id,
                Kind = SessionEventKind.Error,
                Text = invalidMessage,
                Presentation = null,
                Fields = WithFields(
                    protocolFields,
                    ("event", "dcc.invalid"),
                    ("message", invalidMessage),
                    ("dcc.state", "invalid"))
            };
        }

        var peerHostmask = GetDccPeerHostmask(senderNick, protocolFields);
        var network = ProfileFor(session)?.DisplayName ?? session.Features.NetworkName ?? session.State.DisplayName;
        if (!_dcc.Requests.TryAddIncoming(
                session.State.Id,
                network,
                sender,
                offer!,
                sessionEvent.ReceivedAt,
                new IrcNameComparer(session.State.CaseMapping),
                out var request,
                peerHostmask: peerHostmask))
        {
            var limitMessage =
                $"Ignored DCC request from {sender}: the pending incoming DCC request limit has been reached";

            return sessionEvent with
            {
                BufferId = session.State.StatusBuffer.Id,
                Kind = SessionEventKind.Error,
                Text = limitMessage,
                Presentation = null,
                Fields = WithFields(
                    protocolFields,
                    ("event", "dcc.limited"),
                    ("message", limitMessage),
                    ("dcc.state", "limited"))
            };
        }
        ScheduleDccExpiration(request);
        _dcc.PruneTerminalRuntimes();
        var destination = request.Offer.Type == DccRequestType.Chat
            ? ActiveBufferFor(session) ?? session.State.StatusBuffer
            : SelectDccFileOutputBuffer(session, _windowStates.ActiveBufferFor(session.State.Id));
        _dcc.SetNotificationBuffer(request.Id, destination.Id);
        var windowNumber = BufferNumber(destination.Id);
        EchoDccRequestInActiveBuffer(session, destination.Id, request, windowNumber);
        var description = request.Offer.Type == DccRequestType.Send
            ? $"DCC {DccProtocolName(request.Offer)} request #{request.Id} from {request.Sender}: {request.Offer.Filename} ({FormatFileSize(request.Offer.Size ?? 0)}) from {DccEndpoint(request.Offer)}"
            : $"DCC {DccProtocolName(request.Offer)} request #{request.Id} from {request.Sender} - Use: /dcc accept|reject {request.Id}";
        return sessionEvent with
        {
            BufferId = destination.Id,
            Kind = SessionEventKind.Status,
            Text = description,
            Presentation = request.Offer.Type == DccRequestType.Send ? DccRequestPresentation(request) : null,
            Fields = WithFields(protocolFields,
                ("message", description),
                ("dcc.id", request.Id.ToString(CultureInfo.InvariantCulture)),
                ("dcc.network", network),
                ("dcc.direction", "incoming"),
                ("dcc.state", "pending"),
                ("dcc.expires", request.ExpiresAt.ToString("O", CultureInfo.InvariantCulture)))
        };
    }

    private static string? GetDccPeerHostmask(
        string? nickname,
        IReadOnlyDictionary<string, string?> fields)
    {
        var username = fields.GetValueOrDefault("username");
        var host = fields.GetValueOrDefault("host");
        return !string.IsNullOrWhiteSpace(nickname) &&
            !string.IsNullOrWhiteSpace(username) &&
            !string.IsNullOrWhiteSpace(host)
                ? $"{nickname}!{username}@{host}"
                : null;
    }

    private SessionEvent RouteDccControlEvent(IrcNetworkSession session, SessionEvent sessionEvent)
    {
        var fields = sessionEvent.Fields!;
        var raw = fields.GetValueOrDefault("dcc.raw");
        var sender = fields.GetValueOrDefault("nick") ?? "unknown";
        var destination = session.State.StatusBuffer;
        string? error = raw is null ? "The DCC resume payload is missing" : null;
        DccResumeMessage? control = null;
        if (raw is null || !DccResumeParser.TryParse(raw, out control, out error))
        {
            return sessionEvent with
            {
                BufferId = destination.Id,
                Kind = SessionEventKind.Error,
                Text = $"Invalid DCC resume message from {sender}: {error}",
                Fields = WithFields(fields, ("dcc.state", "invalid"))
            };
        }

        if (control!.Operation == DccResumeOperation.Resume)
        {
            var request = _dcc.Requests.Snapshot().FirstOrDefault(candidate =>
                DccResumeMatches(candidate, session, sender, control, DccRequestDirection.Outgoing));
            var outgoing = request is null ? null : _dcc.OutgoingSend(request.Id);
            if (request is null || outgoing is null ||
                !CanResumeOutgoingFile(outgoing, control.Position) ||
                !(outgoing.TrySetResumeOffset(control.Position) || outgoing.ResumeOffset == control.Position))
            {
                return sessionEvent with
                {
                    BufferId = destination.Id,
                    Kind = SessionEventKind.Error,
                    Text = $"Unable to resume DCC SEND from {sender}: no matching transfer at that position",
                    Fields = WithFields(fields, ("dcc.state", "unmatched"))
                };
            }

            destination = DccNotificationBufferFor(session, request.Id);
            var accept = DccResumeParser.Format(
                DccResumeOperation.Accept,
                control.Filename,
                control.Port,
                control.Position,
                control.PassiveToken);
            StartSessionWork(
                session,
                "DCC resume acknowledgement",
                () => SendDccControlAsync(session, sender, accept, request.Id));
            return sessionEvent with
            {
                BufferId = destination.Id,
                Kind = SessionEventKind.Status,
                Text = $"DCC RESUME request #{request.Id} from {sender} accepted at {FormatFileSize(control.Position)}",
                Fields = WithFields(fields,
                    ("dcc.id", request.Id.ToString(CultureInfo.InvariantCulture)),
                    ("dcc.direction", "outgoing"), ("dcc.state", "accepted"))
            };
        }

        var peerHostmask = GetDccPeerHostmask(fields.GetValueOrDefault("nick"), fields);
        var comparer = new IrcNameComparer(session.State.CaseMapping);
        DccRequest? acceptedRequest = null;
        PendingDccResume? pending = null;
        foreach (var candidate in _dcc.Requests.Snapshot())
        {
            if (_dcc.PendingResume(candidate.Id) is not { } candidatePending ||
                !DccResumeMatches(candidate, session, sender, control, DccRequestDirection.Incoming) ||
                peerHostmask is null ||
                !comparer.Equals(candidate.PeerHostmask, peerHostmask) ||
                candidatePending.Position != control.Position ||
                !_dcc.TakePendingResume(candidate.Id, candidatePending))
                continue;
            acceptedRequest = candidate;
            pending = candidatePending;
            break;
        }
        if (acceptedRequest is null || pending is null)
        {
            return sessionEvent with
            {
                BufferId = destination.Id,
                Kind = SessionEventKind.Error,
                Text = $"Unmatched DCC ACCEPT from {sender}",
                Fields = WithFields(fields, ("dcc.state", "unmatched"))
            };
        }

        destination = DccNotificationBufferFor(session, acceptedRequest.Id);
        _dcc.TrackTask(acceptedRequest.Id, ContinueIncomingDccResumeAsync(acceptedRequest, pending.Target));
        return sessionEvent with
        {
            BufferId = destination.Id,
            Kind = SessionEventKind.Status,
            Text = $"DCC RESUME request #{acceptedRequest.Id} accepted by {sender} at {FormatFileSize(control.Position)}",
            Fields = WithFields(fields,
                ("dcc.id", acceptedRequest.Id.ToString(CultureInfo.InvariantCulture)),
                ("dcc.direction", "incoming"), ("dcc.state", "accepted"))
        };
    }

    private static bool DccResumeMatches(
        DccRequest request,
        IrcNetworkSession session,
        string sender,
        DccResumeMessage control,
        DccRequestDirection direction)
    {
        if (request.NetworkSessionId != session.State.Id || request.Direction != direction ||
            request.State != DccRequestState.Pending || request.Offer.Type != DccRequestType.Send ||
            !new IrcNameComparer(session.State.CaseMapping).Equals(request.Sender, sender) ||
            !string.Equals(request.Offer.Filename, control.Filename, StringComparison.Ordinal))
            return false;
        return request.Offer.IsPassiveRequest
            ? control.IsPassive &&
                string.Equals(request.Offer.PassiveToken, control.PassiveToken, StringComparison.Ordinal)
            : !control.IsPassive && request.Offer.Port == control.Port;
    }

    private static bool CanResumeOutgoingFile(OutgoingDccSend outgoing, long position)
    {
        if (position <= 0 || position >= outgoing.ExpectedBytes) return false;
        try
        {
            var info = new FileInfo(outgoing.FilePath);
            return info.Length == outgoing.ExpectedBytes && info.LastWriteTimeUtc == outgoing.LastWriteTimeUtc;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task SendDccControlAsync(
        IrcNetworkSession session,
        string target,
        string payload,
        int requestId)
    {
        try
        {
            await session.SendAsync("PRIVMSG", [target, $"\u0001{payload}\u0001"],
                cancellationToken: _lifetime.Token);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or
            OperationCanceledException or ObjectDisposedException)
        {
            if (_dcc.Requests.TryTransition(requestId, DccRequestState.Failed,
                    exception.Message, out var failed))
            {
                CancelDccExpiration(requestId);
                CancelDccTransfer(requestId);
                PublishDccState(failed!, $"DCC RESUME request #{requestId} failed: {exception.Message}");
            }
        }
    }

    private async Task ContinueIncomingDccResumeAsync(DccRequest request, DccDownloadTarget target)
    {
        CommandResult result = request.Offer.IsPassiveRequest
            ? await StartIncomingPassiveDccSendAsync(request, _lifetime.Token, target)
            : StartIncomingDccSend(request, target);
        if (!result.Succeeded)
        {
            _dcc.Requests.TryGet(request.Id, out var current);
            PublishDccState(current ?? request,
                result.Message ?? $"DCC RESUME request #{request.Id} could not start");
        }
    }

    internal static bool PassiveResponseMatches(
        DccRequest request,
        NetworkSessionId sessionId,
        string sender,
        DccOffer response,
        IrcCaseMapping caseMapping)
    {
        if (request.NetworkSessionId != sessionId || request.Direction != DccRequestDirection.Outgoing ||
            request.State != DccRequestState.Pending || !request.Offer.IsPassiveRequest ||
            !response.IsPassiveResponse || request.Offer.Type != response.Type ||
            request.Offer.IsSecure != response.IsSecure ||
            !string.Equals(request.Offer.PassiveToken, response.PassiveToken, StringComparison.Ordinal) ||
            !new IrcNameComparer(caseMapping).Equals(request.Sender, sender))
            return false;
        return response.Type != DccRequestType.Send ||
            string.Equals(request.Offer.Filename, response.Filename, StringComparison.Ordinal) &&
            request.Offer.Size == response.Size;
    }

    private BufferState? ActiveBufferFor(IrcNetworkSession session)
    {
        return _windowStates.ActiveBufferFor(session.State.Id) is { } activeBufferId &&
            session.State.TryGetBuffer(activeBufferId, out var activeBuffer)
                ? activeBuffer
                : null;
    }

    private BufferState SelectDccFileOutputBuffer(IrcNetworkSession session, BufferId? activeBufferId) =>
        _outputRouting.DestinationFor("dcc") switch
    {
        OutputDestination.Dedicated => DccBuffer(session),
        OutputDestination.Active when activeBufferId is { } bufferId &&
            session.State.TryGetBuffer(bufferId, out var buffer) => buffer!,
        _ => session.State.StatusBuffer
    };

    private void EchoDccRequestInActiveBuffer(
        IrcNetworkSession sourceSession,
        BufferId destination,
        DccRequest request,
        int windowNumber)
    {
        var alertBuffer = ActiveBufferFor(sourceSession) ?? sourceSession.State.StatusBuffer;
        if (alertBuffer.Id == destination) return;

        var type = DccProtocolName(request.Offer);
        var text = request.Offer.Type == DccRequestType.Chat
            ? $"DCC {type} request #{request.Id} from {request.Sender} - Use: /dcc accept|reject {request.Id}"
            : $"DCC {type} request #{request.Id} from {request.Sender} (window {windowNumber})";
        OnSessionEvent(new SessionEvent(
            sourceSession.State.Id,
            alertBuffer.Id,
            SessionEventKind.Status,
            text,
            DateTimeOffset.Now,
            new Dictionary<string, string?>
            {
                ["event"] = "dcc.alert",
                ["dcc.id"] = request.Id.ToString(CultureInfo.InvariantCulture),
                ["dcc.type"] = request.Offer.Type.ToString().ToLowerInvariant(),
                ["dcc.direction"] = request.Direction.ToString().ToLowerInvariant(),
                ["dcc.state"] = "pending",
                ["dcc.network"] = request.Network,
                ["dcc.sender"] = request.Sender,
                ["suppressActivity"] = "true"
            }));
    }

    private static IReadOnlyDictionary<string, string?> WithFields(
        IReadOnlyDictionary<string, string?> fields,
        params (string Key, string? Value)[] additions)
    {
        var result = new Dictionary<string, string?>(fields, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in additions) result[key] = value;
        return result;
    }

    private void ScheduleDccExpiration(DccRequest request)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _dcc.SetExpiration(request.Id, cancellation);
        _dcc.TrackTask(request.Id, ExpireDccRequestAsync(request, cancellation));
    }

    private async Task ExpireDccRequestAsync(DccRequest request, CancellationTokenSource cancellation)
    {
        try
        {
            var delay = request.ExpiresAt - DateTimeOffset.Now;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellation.Token);
            if (_dcc.Requests.TryTransition(request.Id, DccRequestState.Expired, "The request expired", out var expired))
            {
                CancelPendingDccResume(request.Id);
                await StopDccChatListenerAsync(request.Id);
                if (request.Offer.Type == DccRequestType.Send)
                {
                    CancelDccTransfer(request.Id);
                    if (request.Offer.IsPassiveRequest) CleanupUnstartedPassiveSend(request.Id);
                }
                if (DccChatBufferFor(request.Id) is { } chatBuffer &&
                    FindSession(request.NetworkSessionId) is { } chatSession)
                {
                    OnSessionEvent(new SessionEvent(
                        chatSession.State.Id,
                        chatBuffer.Id,
                        SessionEventKind.Status,
                        $"DCC {DccProtocolName(request.Offer)} request #{request.Id} expired",
                        DateTimeOffset.Now,
                        new Dictionary<string, string?>
                        {
                            ["event"] = "dcc.chat.state",
                            ["dcc.id"] = request.Id.ToString(CultureInfo.InvariantCulture),
                            ["dcc.state"] = "expired"
                        }));
                }
                PublishDccState(expired!, $"DCC request #{request.Id} from {request.Sender} expired");
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _dcc.TakeExpiration(request.Id, cancellation);
            cancellation.Dispose();
        }
    }

    private void CancelDccExpiration(int id)
    {
        var cancellation = _dcc.TakeExpiration(id);
        DccCoordinator.CancelLifetime(cancellation);
    }

    private void InvalidateDccRequests(IrcNetworkSession session, string reason)
    {
        _dcc.ClearXdccRequests(session.State.Id);
        foreach (var request in _dcc.Requests.Invalidate(session.State.Id, reason))
        {
            CancelDccExpiration(request.Id);
            CancelPendingDccResume(request.Id);
            CancelDccChatConnection(request.Id);
            _ = StopDccChatListenerAsync(request.Id);
            if (request.Offer.Type == DccRequestType.Send)
            {
                CancelDccTransfer(request.Id);
                if (request.Offer.IsPassiveRequest) CleanupUnstartedPassiveSend(request.Id);
            }
            PublishDccState(request, $"DCC request #{request.Id} from {request.Sender} is no longer valid because the connection closed");
        }
    }

    private void PublishDccState(DccRequest request, string text)
    {
        if (FindSession(request.NetworkSessionId) is not { } session) return;
        var destination = request.Offer.Type == DccRequestType.Chat
            ? DccChatBufferFor(request.Id) ?? DccNotificationBufferFor(session, request.Id)
            : DccNotificationBufferFor(session, request.Id);
        var fields = new Dictionary<string, string?>
        {
            ["event"] = "dcc.state",
            ["dcc.id"] = request.Id.ToString(CultureInfo.InvariantCulture),
            ["dcc.type"] = request.Offer.Type.ToString().ToLowerInvariant(),
            ["dcc.state"] = request.State.ToString().ToLowerInvariant(),
            ["dcc.direction"] = request.Direction.ToString().ToLowerInvariant(),
            ["dcc.network"] = request.Network,
            ["nick"] = request.Sender,
            ["dcc.sender"] = request.Sender,
            ["dcc.filename"] = request.Offer.Filename,
            ["dcc.address"] = request.Offer.Address,
            ["dcc.port"] = request.Offer.Port.ToString(CultureInfo.InvariantCulture),
            ["dcc.size"] = request.Offer.Size?.ToString(CultureInfo.InvariantCulture),
            ["dcc.token"] = request.Offer.PassiveToken,
            ["dcc.secure"] = request.Offer.IsSecure ? "true" : "false",
            ["dcc.reason"] = request.StateReason
        };
        if (request.Offer.Type == DccRequestType.Send && DccRequestRegistry.IsTerminal(request.State))
        {
            fields["history.replaceKey"] = DccProgressHistoryKey(request.Id);
            fields["history.finalKey"] = DccProgressHistoryKey(request.Id);
        }
        OnSessionEvent(new SessionEvent(
            session.State.Id,
            destination.Id,
            SessionEventKind.Status,
            text,
            DateTimeOffset.Now,
            fields));

        if (DccRequestRegistry.IsTerminal(request.State))
        {
            _dcc.ClearNotificationBuffer(request.Id);
        }
    }

    private static string DccProgressHistoryKey(int requestId) =>
        $"dcc.transfer.{requestId.ToString(CultureInfo.InvariantCulture)}";

    private BufferState DccNotificationBufferFor(IrcNetworkSession session, int requestId)
    {
        if (_dcc.NotificationBufferId(requestId) is { } bufferId &&
            session.State.TryGetBuffer(bufferId, out var buffer))
        {
            return buffer!;
        }
        return session.State.StatusBuffer;
    }
}
