using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Clircs.Commands;
using Clircs.Dcc;
using Clircs.Identity;
using Clircs.Networking;
using Clircs.Protocol;
using Clircs.Sessions;
using Clircs.State;

namespace Clircs.ConsoleClient;

// Owns server connections, network profiles, windows, and autojoin commands.
internal sealed partial class ClientApplication
{
    private async ValueTask<CommandResult> ServerAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        const string usage =
            "Usage: /server <host|profile> [port|number] [--tls] [--new] [--password]";

        if (input.Arguments.Count == 0)
        {
            return CommandResult.Failure(usage);
        }

        var useTls = input.Arguments.Contains("--tls", StringComparer.OrdinalIgnoreCase);
        var wantsNew = input.Arguments.Contains("--new", StringComparer.OrdinalIgnoreCase);
        var promptPassword = input.Arguments.Contains("--password", StringComparer.OrdinalIgnoreCase);
        var unknownOption = input.Arguments.FirstOrDefault(argument => argument.StartsWith("--", StringComparison.Ordinal) &&
            !argument.Equals("--tls", StringComparison.OrdinalIgnoreCase) &&
            !argument.Equals("--new", StringComparison.OrdinalIgnoreCase) &&
            !argument.Equals("--password", StringComparison.OrdinalIgnoreCase));
        if (unknownOption is not null)
        {
            return CommandResult.Failure($"Unknown /server option: {unknownOption}");
        }

        var positional = input.Arguments.Where(argument => !argument.StartsWith("--", StringComparison.Ordinal)).ToArray();
        if (positional.Length is < 1 or > 2)
        {
            return CommandResult.Failure(usage);
        }

        var profile = _profileStore.Find(positional[0]);
        IrcConnectionOptions options;
        string? displayName = null;
        NetworkProfileId? profileId = null;
        if (profile is not null)
        {
            if (useTls)
            {
                return CommandResult.Failure(
                    "A saved profile already defines TLS. Use /server <profile> [number] [--new].");
            }
            if (!profile.IsConfigured)
            {
                return CommandResult.Failure(
                    $"Network profile {profile.DisplayName} has no server endpoint. " +
                    $"Configure one with /network server add {profile.DisplayName} <host> [port] [--tls].");
            }

            var endpointIndex = 0;
            if (positional.Length == 2)
            {
                if (!int.TryParse(
                        positional[1],
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var serverNumber) ||
                    serverNumber < 1 ||
                    serverNumber > profile.Endpoints.Count)
                {
                    return CommandResult.Failure(
                        $"Server number must be from 1 through {profile.Endpoints.Count} " +
                        $"for {profile.DisplayName}.");
                }

                endpointIndex = serverNumber - 1;
            }

            try
            {
                options = ConnectionOptionsForProfile(
                    profile,
                    CurrentIdentity(),
                    endpointIndex);
            }
            catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException or ArgumentException)
            {
                return CommandResult.Failure(exception.Message);
            }
            displayName = profile.DisplayName;
            profileId = profile.Id;
        }
        else
        {
            var port = useTls ? 6697 : 6667;
            if (positional.Length == 2 && (!int.TryParse(positional[1], out port) || port is < 1 or > 65535))
            {
                return CommandResult.Failure("The server port must be a number from 1 through 65535.");
            }

            options = new IrcConnectionOptions(
                new IrcEndpoint(positional[0], port, useTls),
                new IrcIdentity([_preferences.Nickname, _preferences.AlternateNickname], _preferences.Username, _preferences.RealName));
        }
        if (promptPassword)
        {
            var password = _presenter.ReadSecret("Server password (Esc cancels): ");
            if (password is null)
            {
                return CommandResult.Failure("Connection canceled.");
            }
            options = options with { Password = password };
        }

        var connectionRoute = options;
        try
        {
            options = ApplyProfileServerPassword(profile, options);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or InvalidDataException or ArgumentException)
        {
            return CommandResult.Failure(exception.Message);
        }

        RememberRecentConnection(connectionRoute, profileId);
        var active = ActiveSession();
        int? replacementConnectionPosition = null;
        if (!wantsNew && active is not null)
        {
            replacementConnectionPosition =
                _windowStates.ConnectionPosition(active.State.Id);
            await CloseSessionAsync(active, "Changing servers");
        }

        await StartSessionAsync(
            options,
            cancellationToken,
            displayName,
            profileId,
            replacementConnectionPosition,
            connectionRoute: connectionRoute);
        return CommandResult.Success();
    }

    private ValueTask<CommandResult> NetworkAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        var sessions = SessionsSnapshot();
        var profiles = _profileStore.Entries;
        var operation = input.Arguments.Count == 0 ? "status" : input.Arguments[0].ToLowerInvariant();
        switch (operation)
        {
            case "list":
                if (sessions.Length == 0)
                {
                    return ValueTask.FromResult(CommandResult.Success(
                        "No live network sessions. Use /network profiles to inspect saved profiles."));
                }

                var networkRows = sessions.Select((session, index) => (IReadOnlyList<string>)new[]
                {
                    (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    _windowStates.IsActiveSession(session.State.Id) ? "*" : string.Empty,
                    session.Features.NetworkName ?? session.State.DisplayName,
                    ConnectionStatusLabel(session),
                    session.State.ServerName is { } serverName
                        ? session.State.BouncerName is { } bouncerName
                            ? FormatStatusServerField(serverName, bouncerName, session.State.ClientTransportTls)
                            : $"{serverName}{(session.State.ClientTransportTls ? " (TLS)" : string.Empty)}"
                        : session.Options.Endpoint.ToString(),
                    session.CurrentNickname
                }).ToArray();
                return ValueTask.FromResult(CommandResult.Success(new PresentationBlock(
                    "Networks",
                    Table: new PresentationTable(
                        ["No.", "", "Network", "State", "Server", "Nick"],
                        networkRows),
                    Summary: null)));
            case "profiles":
                if (input.Arguments.Count != 1)
                {
                    return ValueTask.FromResult(CommandResult.Failure("Usage: /network profiles"));
                }
                if (profiles.Count == 0)
                {
                    return ValueTask.FromResult(CommandResult.Success("No saved network profiles."));
                }
                var profileRows = NetworkProfileRows(
                    profiles,
                    _networkCredentials.HasServerPassword);
                return ValueTask.FromResult(CommandResult.Success(new PresentationBlock(
                    "Network Profiles",
                    Table: new PresentationTable(
                        ["Name", "No.", "Server", "SASL", "Saved password"],
                        profileRows))));
            case "status":
                if (input.Arguments.Count > 2)
                {
                    return ValueTask.FromResult(CommandResult.Failure("Usage: /network status [name|number]"));
                }

                if (input.Arguments.Count <= 1)
                {
                    var activeStatusSession = ActiveSession();
                    return ValueTask.FromResult(activeStatusSession is null
                        ? CommandResult.Failure("No active network session.")
                        : SessionStatus(activeStatusSession));
                }

                var statusSelector = input.Arguments[1];
                var statusMatches = FindNetworkStatusMatches(
                    statusSelector,
                    sessions,
                    session => ProfileFor(session)?.DisplayName);

                if (statusMatches.Length > 1)
                {
                    var choices = string.Join(", ", statusMatches.Select(index =>
                        $"{(index + 1).ToString(CultureInfo.InvariantCulture)} ({sessions[index].State.DisplayName})"));
                    return ValueTask.FromResult(CommandResult.Failure(
                        $"More than one connection matches '{statusSelector}': {choices}. " +
                        "Use /network status <number> with a connection number from /network list."));
                }

                if (statusMatches.Length == 1)
                {
                    return ValueTask.FromResult(SessionStatus(sessions[statusMatches[0]]));
                }

                var statusProfile = _profileStore.Find(statusSelector);
                return ValueTask.FromResult(statusProfile is null
                    ? CommandResult.Failure("No matching live network session or saved profile.")
                    : ProfileStatus(statusProfile));
            case "add":
                var addArguments = input.Arguments.Skip(1).ToArray();
                var addTls = addArguments.Contains("--tls", StringComparer.OrdinalIgnoreCase);
                var badOption = addArguments.FirstOrDefault(argument => argument.StartsWith("--", StringComparison.Ordinal) &&
                    !argument.Equals("--tls", StringComparison.OrdinalIgnoreCase));
                var addPositionals = addArguments.Where(argument => !argument.StartsWith("--", StringComparison.Ordinal)).ToArray();
                if (badOption is not null || addPositionals.Length is < 2 or > 3)
                {
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Usage: /network add <name> <host> [port] [--tls]"));
                }

                var addPort = addTls ? 6697 : 6667;
                if (addPositionals.Length == 3 &&
                    (!int.TryParse(addPositionals[2], out addPort) || addPort is < 1 or > 65535))
                {
                    return ValueTask.FromResult(CommandResult.Failure("The server port must be a number from 1 through 65535."));
                }

                try
                {
                    var endpoint = new IrcEndpoint(addPositionals[1], addPort, addTls);
                    var existing = _profileStore.Find(addPositionals[0]);
                    if (existing is not null)
                    {
                        if (existing.IsConfigured)
                        {
                            return ValueTask.FromResult(CommandResult.Failure(
                                $"A configured network profile named '{existing.DisplayName}' already exists."));
                        }
                        var configured = existing.WithEndpoint(endpoint);
                        _profileStore.Replace(configured);
                        return ValueTask.FromResult(CommandResult.Success(
                            $"Configured network profile {configured.DisplayName}. Connect with /server {configured.DisplayName}."));
                    }
                    var added = new NetworkProfile(
                        NetworkProfileId.New(),
                        addPositionals[0],
                        [endpoint],
                        new IrcIdentity([_preferences.Nickname, _preferences.AlternateNickname], _preferences.Username, _preferences.RealName));
                    _profileStore.Add(added);
                    return ValueTask.FromResult(CommandResult.Success(
                        $"Saved network profile {added.DisplayName}. Connect with /server {added.DisplayName}."));
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    return ValueTask.FromResult(CommandResult.Failure(exception.Message));
                }
            case "server":
                return ValueTask.FromResult(ConfigureNetworkServer(input, sessions));
            case "username":
                return ValueTask.FromResult(ConfigureNetworkUsername(input));
            case "usermodes":
                return ValueTask.FromResult(ConfigureNetworkUserModes(input));
            case "getnick":
                return ValueTask.FromResult(ConfigureNetworkGetnick(input));
            case "hide":
            case "show":
                return ValueTask.FromResult(
                    ConfigureChannelEventFilter(input, sessions, hide: operation == "hide"));
            case "remove":
                if (input.Arguments.Count != 2)
                {
                    return ValueTask.FromResult(CommandResult.Failure("Usage: /network remove <profile>"));
                }

                var removeProfile = _profileStore.Find(input.Arguments[1]);
                if (removeProfile is null)
                {
                    return ValueTask.FromResult(CommandResult.Failure($"No saved network profile matches '{input.Arguments[1]}'."));
                }

                if (_liveSessions.UsesProfile(removeProfile.Id))
                {
                    return ValueTask.FromResult(CommandResult.Failure(
                        $"Disconnect live sessions using {removeProfile.DisplayName} before removing its profile."));
                }

                try
                {
                    _fishKeys.RemoveProfile(removeProfile.Id);
                    _profileStore.Remove(removeProfile.DisplayName);
                    _networkCredentials.Remove(removeProfile.Id);
                    return ValueTask.FromResult(CommandResult.Success($"Removed network profile {removeProfile.DisplayName}."));
                }
                catch (Exception exception) when (
                    exception is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    return ValueTask.FromResult(CommandResult.Failure(exception.Message));
                }
            case "sasl":
                return ValueTask.FromResult(ConfigureNetworkSasl(input));
            case "password":
                return ValueTask.FromResult(ConfigureNetworkPassword(input));
            default:
                return ValueTask.FromResult(CommandResult.Failure(
                    "Usage: /network [list|profiles|status|add|server|username|usermodes|" +
                    "getnick|remove|password|sasl|hide|show] [arguments]"));
        }
    }

    private CommandResult ConfigureChannelEventFilter(
        CommandInput input,
        IReadOnlyList<IrcNetworkSession> sessions,
        bool hide)
    {
        if (input.Arguments.Count < 3 || string.IsNullOrWhiteSpace(input.Arguments[1]))
        {
            var operation = hide ? "hide" : "show";
            return CommandResult.Failure(
                $"Usage: /network {operation} <profile> <channel> [<join|part|quit|nick> ...]");
        }

        var profile = _profileStore.Find(input.Arguments[1]);
        if (profile is null)
        {
            return CommandResult.Failure(
                $"No saved network profile matches '{input.Arguments[1]}'.");
        }

        var session = sessions.FirstOrDefault(candidate =>
            candidate.ConnectionState == IrcConnectionState.Online &&
            ProfileIdFor(candidate) == profile.Id);

        var channel = input.Arguments[2];
        if (channel.Length < 2 ||
            channel.IndexOfAny([' ', ',', '\a', '\r', '\n', '\0']) >= 0 ||
            !(session?.Features.IsChannel(channel) ?? (channel[0] is '#' or '&' or '+' or '!')))
        {
            return CommandResult.Failure($"'{channel}' is not a valid channel name.");
        }

        if (session is not null &&
            session.State.TryGetBuffer(channel, out var buffer) &&
            buffer is { Kind: BufferKind.Channel })
        {
            channel = buffer.Name;
        }

        var families = ChannelEventFamily.None;
        foreach (var name in input.Arguments.Skip(3))
        {
            var family = name.ToLowerInvariant() switch
            {
                "join" => ChannelEventFamily.Join,
                "part" => ChannelEventFamily.Part,
                "quit" => ChannelEventFamily.Quit,
                "nick" => ChannelEventFamily.Nick,
                _ => ChannelEventFamily.None
            };

            if (family == ChannelEventFamily.None)
            {
                return CommandResult.Failure(
                    $"Unknown event family '{name}'. Use join, part, quit, or nick.");
            }

            families |= family;
        }

        var caseMapping = session?.State.CaseMapping ?? IrcCaseMapping.Ascii;

        if (_channelEventFilters.LoadError is { } loadError)
        {
            return CommandResult.Failure(loadError);
        }

        if (families == ChannelEventFamily.None)
        {
            var hidden = _channelEventFilters.GetHidden(profile.Id, channel, caseMapping);
            var listed = hide ? hidden : ChannelEventFamily.All & ~hidden;
            var label = hide ? "Hidden" : "Shown";
            return CommandResult.Success(
                $"{label} events in {channel} on {profile.DisplayName}: {FormatChannelEventFamilies(listed)}");
        }

        try
        {
            var hidden = _channelEventFilters.ChangeHidden(
                profile.Id, channel, caseMapping, families, hide);
            return CommandResult.Success(
                $"Hidden events in {channel} on {profile.DisplayName}: {FormatChannelEventFamilies(hidden)}");
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return CommandResult.Failure(
                $"Could not change channel event filters. {exception.Message}");
        }
    }

    private static string FormatChannelEventFamilies(ChannelEventFamily families) =>
        families == ChannelEventFamily.All
            ? "join, part, quit, nick"
            : families.ToString().ToLowerInvariant();

    internal static int[] FindNetworkStatusMatches(
        string selector,
        IReadOnlyList<IrcNetworkSession> sessions,
        Func<IrcNetworkSession, string?> profileNameFor)
    {
        if (int.TryParse(
                selector,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var number) &&
            number >= 1 && number <= sessions.Count)
        {
            return [number - 1];
        }

        var matches = new List<int>();
        for (var index = 0; index < sessions.Count; index++)
        {
            var session = sessions[index];
            if (session.State.DisplayName.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(session.Features.NetworkName, selector, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(profileNameFor(session), selector, StringComparison.OrdinalIgnoreCase) ||
                session.State.Id.ToString().StartsWith(selector, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(index);
            }
        }

        return matches.ToArray();
    }

    private CommandResult ConfigureNetworkServer(
        CommandInput input,
        IReadOnlyList<IrcNetworkSession> sessions)
    {
        const string usage =
            "Usage: /network server add <profile> <host> [port] [--tls] | " +
            "/network server remove <profile> <number>";

        if (input.Arguments.Count < 2)
        {
            return CommandResult.Failure(usage);
        }

        return input.Arguments[1].ToLowerInvariant() switch
        {
            "add" => AddNetworkServer(input),
            "remove" => RemoveNetworkServer(input, sessions),
            _ => CommandResult.Failure(usage)
        };
    }

    private CommandResult AddNetworkServer(CommandInput input)
    {
        const string usage =
            "Usage: /network server add <profile> <host> [port] [--tls]";

        var arguments = input.Arguments.Skip(2).ToArray();
        var useTls = arguments.Contains("--tls", StringComparer.OrdinalIgnoreCase);
        var unknownOption = arguments.FirstOrDefault(argument =>
            argument.StartsWith("--", StringComparison.Ordinal) &&
            !argument.Equals("--tls", StringComparison.OrdinalIgnoreCase));
        var positional = arguments
            .Where(argument => !argument.StartsWith("--", StringComparison.Ordinal))
            .ToArray();

        if (unknownOption is not null || positional.Length is < 2 or > 3)
        {
            return CommandResult.Failure(usage);
        }

        var profile = _profileStore.Find(positional[0]);
        if (profile is null)
        {
            return CommandResult.Failure(
                $"No saved network profile matches '{positional[0]}'.");
        }

        var port = useTls ? 6697 : 6667;
        if (positional.Length == 3 &&
            (!int.TryParse(positional[2], out port) || port is < 1 or > 65535))
        {
            return CommandResult.Failure(
                "The server port must be a number from 1 through 65535.");
        }

        try
        {
            var endpoint = new IrcEndpoint(positional[1], port, useTls);
            if (profile.Endpoints.Any(existing =>
                existing.Port == endpoint.Port &&
                existing.UseTls == endpoint.UseTls &&
                existing.Host.Equals(endpoint.Host, StringComparison.OrdinalIgnoreCase)))
            {
                return CommandResult.Failure(
                    $"{endpoint} is already configured for {profile.DisplayName}.");
            }

            var updated = profile.WithEndpoint(endpoint);
            _profileStore.Replace(updated);

            return CommandResult.Success(
                $"Added server {updated.Endpoints.Count} ({endpoint}) to {updated.DisplayName}.");
        }
        catch (Exception exception) when (
            exception is ArgumentException or
            InvalidOperationException or
            IOException or
            UnauthorizedAccessException)
        {
            return CommandResult.Failure(exception.Message);
        }
    }

    private CommandResult RemoveNetworkServer(
        CommandInput input,
        IReadOnlyList<IrcNetworkSession> sessions)
    {
        const string usage = "Usage: /network server remove <profile> <number>";

        if (input.Arguments.Count != 4 ||
            !input.Arguments[1].Equals("remove", StringComparison.OrdinalIgnoreCase))
        {
            return CommandResult.Failure(usage);
        }

        var profile = _profileStore.Find(input.Arguments[2]);
        if (profile is null)
        {
            return CommandResult.Failure(
                $"No saved network profile matches '{input.Arguments[2]}'.");
        }

        if (profile.Endpoints.Count == 0)
        {
            return CommandResult.Failure(
                $"Network profile {profile.DisplayName} has no server endpoints.");
        }

        if (!int.TryParse(
                input.Arguments[3],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var serverNumber) ||
            serverNumber < 1 ||
            serverNumber > profile.Endpoints.Count)
        {
            return CommandResult.Failure(
                $"Server number must be from 1 through {profile.Endpoints.Count} for {profile.DisplayName}.");
        }

        var endpoint = profile.Endpoints[serverNumber - 1];
        var endpointIsLive = sessions.Any(session =>
            ProfileIdFor(session) == profile.Id &&
            session.Options.Endpoint.Port == endpoint.Port &&
            session.Options.Endpoint.UseTls == endpoint.UseTls &&
            session.Options.Endpoint.Host.Equals(
                endpoint.Host,
                StringComparison.OrdinalIgnoreCase));

        if (endpointIsLive)
        {
            return CommandResult.Failure(
                $"Disconnect the session using {endpoint} before removing that server from {profile.DisplayName}.");
        }

        try
        {
            var updated = profile.WithoutEndpoint(endpoint);
            _profileStore.Replace(updated);

            var unconfigured = updated.IsConfigured
                ? string.Empty
                : " The profile now has no server endpoints.";

            return CommandResult.Success(
                $"Removed server {serverNumber} ({endpoint}) from {profile.DisplayName}.{unconfigured}");
        }
        catch (Exception exception) when (
            exception is ArgumentException or
            InvalidOperationException or
            IOException or
            UnauthorizedAccessException)
        {
            return CommandResult.Failure(exception.Message);
        }
    }

    internal static IReadOnlyList<IReadOnlyList<string>> NetworkProfileRows(
        IEnumerable<NetworkProfile> profiles,
        Func<NetworkProfileId, bool> hasServerPassword)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var profile in profiles)
        {
            var sasl = profile.Sasl is null
                ? "off"
                : $"{profile.Sasl.Mechanism} ({(profile.Sasl.Required ? "required" : "optional")})";
            var servers = profile.IsConfigured
                ? profile.Endpoints.Select(endpoint => endpoint.ToString()).ToArray()
                : ["[no server configured]"];

            rows.Add(
            [
                profile.DisplayName,
                profile.IsConfigured ? "1" : string.Empty,
                servers[0],
                sasl,
                hasServerPassword(profile.Id) ? "yes" : "no"
            ]);

            rows.AddRange(servers.Skip(1).Select((server, index) => (IReadOnlyList<string>)
            [
                string.Empty,
                (index + 2).ToString(CultureInfo.InvariantCulture),
                server,
                string.Empty,
                string.Empty
            ]));
        }

        return rows;
    }

    // Only bare global restores inheritance; quoted "global" is a literal username.
    private static bool IsGlobalInheritanceRequest(CommandInput input)
    {
        var raw = input.RawArguments.TrimEnd();
        return input.Arguments.Count == 3 &&
            input.Arguments[2].Equals("global", StringComparison.OrdinalIgnoreCase) &&
            raw.Length >= 7 &&
            raw.EndsWith("global", StringComparison.OrdinalIgnoreCase) &&
            char.IsWhiteSpace(raw[^7]);
    }

    private CommandResult ConfigureNetworkUsername(CommandInput input)
    {
        const string usage = "Usage: /network username [profile [username|global]]";

        if (input.Arguments.Count is < 1 or > 3)
        {
            return CommandResult.Failure(usage);
        }

        var profile = ActiveSession() is { } session ? ProfileFor(session) : null;
        if (input.Arguments.Count > 1)
        {
            profile = _profileStore.Find(input.Arguments[1]);
        }
        if (profile is null)
        {
            return CommandResult.Failure(input.Arguments.Count == 1
                ? "No active saved network profile."
                : $"No saved network profile matches '{input.Arguments[1]}'.");
        }

        if (input.Arguments.Count < 3)
        {
            var username = profile.UsernameOverride ?? _preferences.Username;
            var source = profile.UsernameOverride is null ? "global" : "profile";
            return CommandResult.Success(
                $"Username for {profile.DisplayName}: {username} ({source}).");
        }

        var requested = IsGlobalInheritanceRequest(input) ? null : input.Arguments[2];
        if (requested is not null && string.IsNullOrWhiteSpace(requested))
        {
            return CommandResult.Failure(usage);
        }

        try
        {
            var updated = profile.WithUsernameOverride(requested);
            _profileStore.Replace(updated);

            return updated.UsernameOverride is null
                ? CommandResult.Success(
                    $"{updated.DisplayName} now uses the global username {_preferences.Username}; reconnect to apply")
                : CommandResult.Success(
                    $"Username for {updated.DisplayName} set to {updated.UsernameOverride}; reconnect to apply");
        }
        catch (Exception exception) when (
            exception is ArgumentException or
            InvalidOperationException or
            IOException or
            UnauthorizedAccessException)
        {
            return CommandResult.Failure(exception.Message);
        }
    }

    private static string? NicknameLengthError(
        IrcNetworkSession session,
        string nickname) =>
        session.Features.NicknameLengthLimit is { } limit &&
        IrcTextEncoding.Encode(nickname).Length > limit
            ? $"Nickname '{nickname}' exceeds the server's limit of {limit.ToString(CultureInfo.InvariantCulture)} characters."
            : null;

    private CommandResult ConfigureNetworkGetnick(CommandInput input)
    {
        const string usage = "Usage: /network getnick <profile> [nick|off]";
        if (input.Arguments.Count is < 2 or > 3)
            return CommandResult.Failure(usage);

        var profile = _profileStore.Find(input.Arguments[1]);
        if (profile is null)
        {
            return CommandResult.Failure(
                $"No saved network profile matches '{input.Arguments[1]}'.");
        }

        if (input.Arguments.Count == 2)
        {
            var matches = SessionsSnapshot()
                .Select((session, index) => (Session: session, Number: index + 1))
                .Where(match => ProfileIdFor(match.Session) == profile.Id)
                .ToArray();

            if (matches.Length > 1)
            {
                return CommandResult.Success(new PresentationBlock(
                    $"Getnick: {profile.DisplayName}",
                    matches.Select(match => new PresentationField(
                        $"Connection {match.Number.ToString(CultureInfo.InvariantCulture)}",
                        FormatGetnickStatus(
                            profile.GetnickTarget,
                            RuntimeFor(match.Session)?.Getnick.Snapshot().Paused == true)))
                        .ToArray()));
            }

            var paused = matches.Length == 1 &&
                RuntimeFor(matches[0].Session)?.Getnick.Snapshot().Paused == true;
            return CommandResult.Success(
                $"Getnick for {profile.DisplayName}: {FormatGetnickStatus(profile.GetnickTarget, paused)}.");
        }

        var target = IsGetnickOff(input) ? null : input.Arguments[2];
        if (target is not null)
        {
            foreach (var session in SessionsSnapshot())
            {
                if (ProfileIdFor(session) != profile.Id ||
                    session.ConnectionState != IrcConnectionState.Online) continue;

                if (NicknameLengthError(session, target) is { } error)
                    return CommandResult.Failure(error);
            }
        }
        try
        {
            var updated = profile.WithGetnickTarget(target);
            _profileStore.Replace(updated);

            foreach (var session in SessionsSnapshot())
            {
                if (ProfileIdFor(session) != updated.Id) continue;
                var runtime = RuntimeFor(session);
                if (runtime is null) continue;

                var online = session.ConnectionState == IrcConnectionState.Online;
                runtime.Getnick.Configure(
                    updated.GetnickTarget,
                    online ? session.CurrentNickname : null,
                    online ? session.Features.NicknameLengthLimit : null);
                if (online)
                {
                    StartNotifyMonitor(session);
                    ScheduleNotifyRefresh(session, retryRejectedMonitor: true);
                }
            }

            return CommandResult.Success(
                $"Getnick for {updated.DisplayName}: {FormatGetnickStatus(updated.GetnickTarget)}.");
        }
        catch (Exception exception) when (
            exception is ArgumentException or
            InvalidOperationException or
            IOException or
            UnauthorizedAccessException)
        {
            return CommandResult.Failure(exception.Message);
        }
    }

    // Only bare off disables getnick; quoted "off" is a literal nickname.
    internal static bool IsGetnickOff(CommandInput input)
    {
        var raw = input.RawArguments.TrimEnd();
        return input.Arguments.Count == 3 &&
            input.Arguments[2].Equals("off", StringComparison.OrdinalIgnoreCase) &&
            raw.Length >= 4 &&
            raw.EndsWith("off", StringComparison.OrdinalIgnoreCase) &&
            char.IsWhiteSpace(raw[^4]);
    }

    private CommandResult ConfigureNetworkUserModes(CommandInput input)
    {
        const string usage = "Usage: /network usermodes [profile [modes|global]]";

        if (input.Arguments.Count is < 1 or > 3)
        {
            return CommandResult.Failure(usage);
        }

        var profile = ActiveSession() is { } session ? ProfileFor(session) : null;
        if (input.Arguments.Count > 1)
        {
            profile = _profileStore.Find(input.Arguments[1]);
        }
        if (profile is null)
        {
            return CommandResult.Failure(input.Arguments.Count == 1
                ? "No active saved network profile."
                : $"No saved network profile matches '{input.Arguments[1]}'.");
        }
        if (input.Arguments.Count < 3)
        {
            var modes = profile.UserModesOverride ?? _preferences.UserModes;
            var displayedModes = modes.Length == 0 ? "not set" : modes;
            var source = profile.UserModesOverride is null ? "global" : "profile";
            return CommandResult.Success(
                $"User modes for {profile.DisplayName}: {displayedModes} ({source}).");
        }

        string? requested = null;
        if (!IsGlobalInheritanceRequest(input))
        {
            try
            {
                requested = NetworkProfile.NormalizeUserModes(input.Arguments[2]);
            }
            catch (ArgumentException exception)
            {
                return CommandResult.Failure(exception.Message);
            }

            if (requested.Length == 0)
            {
                return CommandResult.Failure(usage);
            }

        }

        try
        {
            var updated = profile.WithUserModesOverride(requested);
            _profileStore.Replace(updated);

            if (updated.UserModesOverride is null)
            {
                var global = _preferences.UserModes.Length == 0
                    ? "no automatic user modes"
                    : _preferences.UserModes;
                return CommandResult.Success(
                    $"{updated.DisplayName} now uses the global user modes ({global}); reconnect to apply");
            }

            return CommandResult.Success(
                $"User modes for {updated.DisplayName} set to {updated.UserModesOverride}; reconnect to apply");
        }
        catch (Exception exception) when (
            exception is ArgumentException or
            InvalidOperationException or
            IOException or
            UnauthorizedAccessException)
        {
            return CommandResult.Failure(exception.Message);
        }
    }

    internal CommandResult ConfigureNetworkPassword(CommandInput input)
    {
        const string usage = "Usage: /network password <profile> [set|clear]";
        if (input.Arguments.Count is < 2 or > 3)
        {
            return CommandResult.Failure(usage);
        }

        var profile = _profileStore.Find(input.Arguments[1]);
        if (profile is null)
        {
            return CommandResult.Failure(
                $"No saved network profile matches '{input.Arguments[1]}'.");
        }
        if (_networkCredentials.LoadError is { } loadError)
        {
            return CommandResult.Failure(loadError);
        }

        if (input.Arguments.Count == 2)
        {
            var status = _networkCredentials.HasServerPassword(profile.Id)
                ? "yes"
                : "no";
            return CommandResult.Success(
                $"Saved password for {profile.DisplayName}: {status}");
        }

        var action = input.Arguments[2].ToLowerInvariant();
        if (action is not ("set" or "clear"))
        {
            return CommandResult.Failure(usage);
        }

        try
        {
            if (action == "clear")
            {
                return CommandResult.Success(
                    _networkCredentials.RemoveServerPassword(profile.Id)
                        ? $"Saved password cleared for {profile.DisplayName}"
                        : $"No saved password for {profile.DisplayName}");
            }

            var password = _presenter.ReadSecret(
                $"Server password or bouncer login for {profile.DisplayName} (Esc cancels): ");
            if (password is null)
            {
                return CommandResult.Failure("Password configuration canceled");
            }
            if (password.Length == 0)
            {
                return CommandResult.Failure(
                    "Password cannot be empty; use /network password <profile> clear to remove it");
            }

            _networkCredentials.SetServerPassword(profile.Id, password);
            return CommandResult.Success(
                $"Password saved for {profile.DisplayName}");
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or
            IOException or UnauthorizedAccessException)
        {
            return CommandResult.Failure(exception.Message);
        }
    }

    private CommandResult ConfigureNetworkSasl(CommandInput input)
    {
        if (input.Arguments.Count < 2 || input.Arguments.Count > 5)
        {
            return CommandResult.Failure(
                "Usage: /network sasl <profile> [<account> [required|optional]|plain <account> [required|optional]|external <certificate.pfx> [required|optional]|off]");
        }

        var profile = _profileStore.Find(input.Arguments[1]);
        if (profile is null)
        {
            return CommandResult.Failure($"No saved network profile matches '{input.Arguments[1]}'");
        }

        if (input.Arguments.Count == 2)
        {
            if (profile.Sasl is null)
            {
                return CommandResult.Success($"SASL is off for {profile.DisplayName}");
            }
            return CommandResult.Success(new PresentationBlock(
                $"SASL: {profile.DisplayName}",
                profile.Sasl.Mechanism == SaslMechanisms.Plain
                    ? [
                        new PresentationField("Mechanism", SaslMechanisms.Plain),
                        new PresentationField("Account", profile.Sasl.Username!),
                        new PresentationField("Failure policy", profile.Sasl.Required ? "disconnect" : "continue unidentified"),
                        new PresentationField("Password", _networkCredentials.HasSaslSecret(profile.Id) ? "encrypted and saved" : "missing")
                    ]
                    : [
                        new PresentationField("Mechanism", SaslMechanisms.External),
                        new PresentationField("Certificate", profile.Sasl.ClientCertificatePath!),
                        new PresentationField("Authorization identity", profile.Sasl.AuthorizationIdentity ?? "certificate identity"),
                        new PresentationField("Failure policy", profile.Sasl.Required ? "disconnect" : "continue unidentified"),
                        new PresentationField("Certificate password", _networkCredentials.HasSaslSecret(profile.Id) ? "encrypted and saved" : "missing")
                    ]));
        }

        if (input.Arguments[2].Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            if (input.Arguments.Count != 3)
            {
                return CommandResult.Failure("Usage: /network sasl <profile> off");
            }
            try
            {
                _profileStore.Replace(profile.WithSasl(null));
                _networkCredentials.RemoveSaslSecret(profile.Id);
                return CommandResult.Success($"SASL disabled for {profile.DisplayName}");
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                return CommandResult.Failure(exception.Message);
            }
        }

        var explicitMechanism = input.Arguments[2].ToLowerInvariant();
        var isExternal = explicitMechanism == "external";
        var isExplicitPlain = explicitMechanism == "plain";
        var valueIndex = isExternal || isExplicitPlain ? 3 : 2;
        if (input.Arguments.Count <= valueIndex)
        {
            return CommandResult.Failure(isExternal
                ? "Usage: /network sasl <profile> external <certificate.pfx> [required|optional]"
                : "Usage: /network sasl <profile> plain <account> [required|optional]");
        }
        var policyIndex = valueIndex + 1;
        if (input.Arguments.Count > policyIndex + 1)
            return CommandResult.Failure("Too many SASL configuration arguments");
        var policy = input.Arguments.Count == policyIndex + 1 ? input.Arguments[policyIndex].ToLowerInvariant() : "required";
        if (policy is not ("required" or "optional"))
        {
            return CommandResult.Failure(
                isExternal
                    ? "Usage: /network sasl <profile> external <certificate.pfx> [required|optional]"
                    : "Usage: /network sasl <profile> [plain] <account> [required|optional]");
        }
        if (!profile.IsConfigured || profile.Endpoints.Any(endpoint => !endpoint.UseTls))
        {
            return CommandResult.Failure($"SASL {(isExternal ? "EXTERNAL" : "PLAIN")} requires every server endpoint in the profile to use TLS");
        }

        SaslProfileSettings settings;
        try
        {
            settings = isExternal
                ? SaslProfileSettings.External(Path.GetFullPath(input.Arguments[valueIndex]), required: policy == "required").Validate()
                : new SaslProfileSettings(input.Arguments[valueIndex], policy == "required").Validate();
        }
        catch (ArgumentException exception)
        {
            return CommandResult.Failure(exception.Message);
        }

        var secret = _presenter.ReadSecret(isExternal
            ? "PKCS#12 certificate password (blank if none; Esc cancels): "
            : $"SASL password for {settings.Username} (Esc cancels): ");
        if (secret is null) return CommandResult.Failure("SASL configuration canceled");

        string? certificateFingerprint = null;
        if (isExternal)
        {
            try
            {
                using var certificate = X509CertificateLoader.LoadPkcs12FromFile(
                    settings.ClientCertificatePath!, secret, X509KeyStorageFlags.EphemeralKeySet);
                if (!certificate.HasPrivateKey)
                    return CommandResult.Failure("The TLS client certificate does not contain a private key");
                certificateFingerprint = Convert.ToHexString(SHA256.HashData(certificate.RawData));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
            {
                return CommandResult.Failure($"Could not load the TLS client certificate: {exception.Message}");
            }
        }

        string? previousSecret = null;
        try
        {
            previousSecret = _networkCredentials.GetSaslSecret(profile.Id);
            _networkCredentials.SetSaslSecret(profile.Id, secret, allowEmpty: isExternal);
            try
            {
                _profileStore.Replace(profile.WithSasl(settings));
            }
            catch
            {
                if (previousSecret is null) _networkCredentials.RemoveSaslSecret(profile.Id);
                else _networkCredentials.SetSaslSecret(profile.Id, previousSecret, allowEmpty: true);
                throw;
            }
            return isExternal
                ? CommandResult.Success(new PresentationBlock(
                    $"SASL EXTERNAL: {profile.DisplayName}",
                    [
                        new PresentationField("Certificate", settings.ClientCertificatePath!),
                        new PresentationField("SHA-256 fingerprint", certificateFingerprint!),
                        new PresentationField("Failure policy", policy),
                        new PresentationField("Next", "Associate the fingerprint with your IRC account, then reconnect")
                    ]))
                : CommandResult.Success(
                    $"SASL PLAIN configured for {profile.DisplayName} as {settings.Username} ({policy}); reconnect to authenticate");
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return CommandResult.Failure(exception.Message);
        }
    }

    private static int ProfileEndpointIndex(
        NetworkProfile profile,
        IrcEndpoint endpoint)
    {
        for (var index = 0; index < profile.Endpoints.Count; index++)
        {
            var candidate = profile.Endpoints[index];
            if (candidate.Port == endpoint.Port &&
                candidate.UseTls == endpoint.UseTls &&
                candidate.Host.Equals(endpoint.Host, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return 0;
    }

    internal IrcConnectionOptions ApplyProfileServerPassword(
        NetworkProfile? profile,
        IrcConnectionOptions options)
    {
        if (profile is null || options.Password is not null) return options;

        try
        {
            return (options with
            {
                Password = _networkCredentials.GetServerPassword(profile.Id)
            }).Validate();
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidOperationException(
                $"Saved password for {profile.DisplayName} could not be decrypted; " +
                "use /network password <profile> set to replace it or clear to remove it",
                exception);
        }
    }

    private IrcConnectionOptions ConnectionOptionsForProfile(
        NetworkProfile profile,
        IrcIdentity identity,
        int endpointIndex = 0) =>
        ApplyProfileSasl(
            profile,
            profile.CreateConnectionOptions(identity, endpointIndex));

    private IrcConnectionOptions ApplyProfileSasl(NetworkProfile profile, IrcConnectionOptions options)
    {
        if (profile.Sasl is null) return options with { Sasl = null };
        var secret = _networkCredentials.GetSaslSecret(profile.Id);
        if (secret is null)
        {
            throw new InvalidOperationException(
                $"SASL {profile.Sasl.Mechanism} is configured for {profile.DisplayName}, but its encrypted secret is missing; configure SASL again");
        }
        return (options with
        {
            Sasl = profile.Sasl.Mechanism == SaslMechanisms.Plain
                ? new SaslAuthentication(profile.Sasl.Username!, secret, profile.Sasl.Required)
                : SaslAuthentication.External(
                    new TlsClientCertificate(profile.Sasl.ClientCertificatePath!, secret),
                    profile.Sasl.AuthorizationIdentity,
                    profile.Sasl.Required)
        }).Validate();
    }

    private async ValueTask<CommandResult> DisconnectAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        var session = ActiveSession();
        if (session is null)
        {
            return CommandResult.Failure("Not connected.");
        }

        var reason = input.RawArguments.Length == 0 ? "Leaving" : input.RawArguments;
        CancelReconnect(session.State.Id);
        await session.DisconnectAsync(reason, cancellationToken);
        return CommandResult.Success();
    }

    private async ValueTask<CommandResult> ReconnectAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        var active = ActiveSession();
        if (input.Arguments.Count == 1 && input.Arguments[0].Equals("cancel", StringComparison.OrdinalIgnoreCase))
        {
            if (active is null)
            {
                return CommandResult.Failure("No network session is available.");
            }
            return CancelReconnect(active.State.Id)
                ? CommandResult.Success("Automatic reconnect canceled. The network session remains offline.")
                : CommandResult.Failure("This network is not waiting to reconnect.");
        }
        var tolerateTaggedCapabilityMessages =
            input.Arguments.Count == 1 &&
            input.Arguments[0].Equals("tolerate", StringComparison.OrdinalIgnoreCase);

        if (input.Arguments.Count != 0 && !tolerateTaggedCapabilityMessages)
        {
            return CommandResult.Failure("Usage: /reconnect [cancel|tolerate]");
        }
        var recent = RecentConnectionSnapshot();
        var profileId = active is not null ? ProfileIdFor(active) : recent?.ProfileId;
        var profile = profileId is { } id ? _profileStore.Find(id) : null;
        var rememberedOptions = active?.Options ?? recent?.Options;
        IrcConnectionOptions? options;
        IrcConnectionOptions? connectionRoute = null;
        try
        {
            if (active is not null)
            {
                options = ConnectionRouteFor(active);
            }
            else
            {
                var endpointIndex = profile is null || rememberedOptions is null
                    ? 0
                    : ProfileEndpointIndex(profile, rememberedOptions.Endpoint);

                connectionRoute = profile is null
                    ? rememberedOptions
                    : ConnectionOptionsForProfile(
                        profile,
                        CurrentIdentity(),
                        endpointIndex);
                options = connectionRoute is null
                    ? null
                    : ApplyProfileServerPassword(profile, connectionRoute);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException or ArgumentException)
        {
            return CommandResult.Failure(exception.Message);
        }
        if (options is null)
        {
            return CommandResult.Failure("No server to reconnect to. Use /server to connect.");
        }

        if (active is not null)
        {
            CancelReconnect(active.State.Id);
            var reconnectOptions = options;
            StartSessionWork(
                active,
                "manual reconnect",
                () => ReconnectSessionManuallyAsync(
                    active,
                    reconnectOptions,
                    cancellationToken,
                    tolerateTaggedCapabilityMessages));
            return CommandResult.Success("Reconnecting.");
        }

        await StartSessionAsync(
            options,
            cancellationToken,
            profile?.DisplayName,
            profile?.Id,
            tolerateTaggedCapabilityMessages: tolerateTaggedCapabilityMessages,
            connectionRoute: connectionRoute);
        return CommandResult.Success();
    }

    private async Task ReconnectSessionManuallyAsync(
        IrcNetworkSession session,
        IrcConnectionOptions options,
        CancellationToken cancellationToken,
        bool tolerateTaggedCapabilityMessages)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        timeout.CancelAfter(ConnectionAttemptTimeout);
        try
        {
            await ReconnectSessionAsync(
                session,
                options,
                timeout.Token,
                tolerateTaggedCapabilityMessages);
            PublishStatus(session, SessionEventKind.Status, "Reconnected.");
        }
        catch (OperationCanceledException) when (
            cancellationToken.IsCancellationRequested || _lifetime.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException)
        {
            if (FindSession(session.State.Id) is not null)
            {
                PublishStatus(session, SessionEventKind.Error, "Reconnect failed: Connection timed out.");
            }
        }
        catch (IrcCapabilityException)
        {
            // The disconnect path already rendered the complete CAP error.
        }
        catch (Exception exception) when (IsExpectedConnectionFailure(exception))
        {
            if (FindSession(session.State.Id) is not null)
            {
                PublishStatus(
                    session,
                    SessionEventKind.Error,
                    $"Reconnect failed: {NormalizeConnectionFailure(exception)}");
            }
        }
    }

    private async ValueTask<CommandResult> QuitAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        if (_backupInProgress)
        {
            return CommandResult.Failure("A backup is in progress. Try /quit again when it finishes.");
        }

        _exitRequested = true;
        await CloseAllSessionsAsync(ResolveQuitMessage(input.RawArguments.Length == 0 ? null : input.RawArguments));
        return CommandResult.Success("Goodbye.");
    }

    private async ValueTask<CommandResult> NickAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        if (input.Arguments.Count != 1)
        {
            return CommandResult.Failure("Usage: /nick <nick>");
        }

        var session = ActiveSession();
        var requestedNickname = input.Arguments[0];
        if (session is null)
        {
            _preferences.Nickname = requestedNickname;
            return CommandResult.Success($"Default nickname set to {_preferences.Nickname}.");
        }

        if (NicknameLengthError(session, requestedNickname) is { } error)
        {
            return CommandResult.Failure(error);
        }

        var getnick = RuntimeFor(session)?.Getnick;
        var change = getnick?.BeginManualChange(requestedNickname);
        try
        {
            await session.SendNicknameAsync(requestedNickname, cancellationToken);
        }
        catch
        {
            getnick?.CancelManualChange(change);
            throw;
        }
        return CommandResult.Success();
    }

    private async ValueTask<CommandResult> OperAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        if (input.Arguments.Count != 1)
        {
            return CommandResult.Failure("Usage: /oper <name>");
        }

        var session = RequireSession(out var failure);
        if (session is null)
        {
            return failure;
        }

        var password = _presenter.ReadSecret($"IRC operator password for {input.Arguments[0]}: ");
        if (string.IsNullOrEmpty(password))
        {
            return CommandResult.Failure("IRC operator authentication canceled");
        }

        await session.SendOperAsync(
            input.Arguments[0],
            password,
            cancellationToken);
        return CommandResult.Success();
    }

    private async ValueTask<CommandResult> AwayAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        var session = RequireSession(out var failure);
        if (session is null)
        {
            return failure;
        }

        var message = input.RawArguments;
        if (message.Length == 0)
        {
            var configured = _preferences.AwayMessage;
            message = configured.ToLowerInvariant() switch
            {
                "default" => "default settings enthusiast",
                "random" => _quotes.Next(),
                _ => configured
            };
        }

        await session.SendAsync("AWAY", [message], cancellationToken: cancellationToken);
        return CommandResult.Success();
    }

    private async ValueTask<CommandResult> BackAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        var session = RequireSession(out var failure);
        if (session is null)
        {
            return failure;
        }

        await session.SendAsync("AWAY", [string.Empty], cancellationToken: cancellationToken);
        return CommandResult.Success();
    }

    private ValueTask<CommandResult> AwayMessagesAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        var session = RequireSession(out var failure);
        if (session is null) return ValueTask.FromResult(failure);
        try
        {
            var inbox = AwayInbox(session);
            var inboxKey = inbox.Key;
            var inboxName = inbox.Name;
            var operation = input.Arguments.Count == 0 ? "list" : input.Arguments[0].ToLowerInvariant();
            switch (operation)
            {
                case "list":
                    {
                        if (input.Arguments.Count > 2)
                        {
                            return ValueTask.FromResult(CommandResult.Failure(
                                "Usage: /messages list [nick]"));
                        }

                        var entries = inbox.Store.ForInbox(inboxKey);
                        return ValueTask.FromResult(input.Arguments.Count == 2
                            ? BuildAwaySenderIndex(entries, inboxName, input.Arguments[1])
                            : BuildAwayMessageIndex(entries, inboxName));
                    }
                case "window":
                    {
                        if (input.Arguments.Count != 1)
                        {
                            return ValueTask.FromResult(CommandResult.Failure(
                                "Usage: /messages window"));
                        }

                        if (session.State.TryGetBuffer("=messages", out var existing) &&
                            existing is not null)
                        {
                            return ValueTask.FromResult(SwitchTo(session, existing));
                        }

                        var result = BuildAwayMessageIndex(
                            inbox.Store.ForInbox(inboxKey), inboxName);
                        if (result.Presentation is null)
                        {
                            return ValueTask.FromResult(result);
                        }

                        var buffer = AwayMessagesBuffer(session);
                        SwitchTo(session, buffer);
                        DisplayCommandResult(
                            result, new CommandContext(session.State.Id, buffer.Id));
                        return ValueTask.FromResult(CommandResult.Success());
                    }
                case "read":
                    {
                        if (input.Arguments.Count != 3 ||
                            !long.TryParse(input.Arguments[2], NumberStyles.None,
                                CultureInfo.InvariantCulture, out var number) ||
                            number < 1)
                        {
                            return ValueTask.FromResult(CommandResult.Failure(
                                "Usage: /messages read <nick> <number>"));
                        }

                        var nickname = input.Arguments[1];
                        var entry = inbox.Store.Read(inboxKey, nickname, number);
                        if (entry is null)
                        {
                            return ValueTask.FromResult(CommandResult.Failure(
                                $"No saved away message {number} from {nickname} for {inboxName}."));
                        }

                        DisplayAwayMessage(session, context, entry);
                        return ValueTask.FromResult(CommandResult.Success());
                    }
                case "delete":
                    {
                        const string usage = "Usage: /messages delete <nick> <number|all>";
                        if (input.Arguments.Count != 3)
                        {
                            return ValueTask.FromResult(CommandResult.Failure(usage));
                        }

                        var nickname = input.Arguments[1];
                        long? number = null;
                        if (!input.Arguments[2].Equals("all", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!long.TryParse(input.Arguments[2], NumberStyles.None,
                                    CultureInfo.InvariantCulture, out var parsedNumber) ||
                                parsedNumber < 1)
                            {
                                return ValueTask.FromResult(CommandResult.Failure(usage));
                            }
                            number = parsedNumber;
                        }

                        var removed = inbox.Store.Delete(inboxKey, nickname, number);
                        if (number is { } selected)
                        {
                            return ValueTask.FromResult(CommandResult.Success(removed == 0
                                ? $"No saved away message {selected} from {nickname} for {inboxName}."
                                : $"Deleted saved away message {selected} from {nickname}."));
                        }

                        return ValueTask.FromResult(CommandResult.Success(removed == 0
                            ? $"No saved away messages from {nickname} for {inboxName}."
                            : $"Deleted {removed} saved away message{(removed == 1 ? string.Empty : "s")} from {nickname}."));
                    }
                case "clear":
                    {
                        if (input.Arguments.Count != 1)
                        {
                            return ValueTask.FromResult(CommandResult.Failure("Usage: /messages clear"));
                        }
                        var removed = inbox.Store.Delete(inboxKey);
                        return ValueTask.FromResult(CommandResult.Success(
                            removed == 0 ? $"No saved away messages for {inboxName}." :
                            $"Deleted {removed} saved away message{(removed == 1 ? string.Empty : "s")} for {inboxName}."));
                    }
                default:
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Usage: /messages [list|read|delete|clear|window] [arguments]"));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return ValueTask.FromResult(CommandResult.Failure(exception.Message));
        }
    }

    private static CommandResult BuildAwayMessageIndex(
        IReadOnlyList<AwayMessageEntry> entries,
        string inboxName)
    {
        if (entries.Count == 0)
        {
            return CommandResult.Success($"No saved away messages for {inboxName}.");
        }

        var rows = entries
            .GroupBy(entry => entry.Nickname, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => (IReadOnlyList<string>)new[]
            {
                group.Key,
                group.Count().ToString(CultureInfo.InvariantCulture),
                group.Count(entry => !entry.Read).ToString(CultureInfo.InvariantCulture),
                group.Max(entry => entry.ReceivedAt).ToLocalTime()
                    .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            }).ToArray();

        return CommandResult.Success(new PresentationBlock(
            $"Messages: {inboxName}",
            Table: new PresentationTable(
                ["Nick", "Messages", "Unread", "Last received"], rows)));
    }

    private static CommandResult BuildAwaySenderIndex(
        IReadOnlyList<AwayMessageEntry> entries,
        string inboxName,
        string nickname)
    {
        var messages = entries
            .Where(entry => entry.Nickname.Equals(nickname, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (messages.Length == 0)
        {
            return CommandResult.Failure(
                $"No saved away messages from {nickname} for {inboxName}.");
        }

        var rows = messages.Select(entry => (IReadOnlyList<string>)new[]
        {
            entry.Number.ToString(CultureInfo.InvariantCulture),
            entry.ReceivedAt.ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            entry.Read ? "no" : "yes",
            entry.Type,
            entry.Text
        }).ToArray();

        var last = messages[^1];
        var address = last.Username is null && last.Host is null
            ? last.Nickname
            : $"{last.Nickname}!{last.Username ?? "*"}@{last.Host ?? "*"}";

        return CommandResult.Success(new PresentationBlock(
            $"Messages: {inboxName}/{last.Nickname}",
            [new PresentationField("Address", address)],
            new PresentationTable(
                ["No.", "Received", "Unread", "Type", "Preview"],
                rows,
                PreserveColumns: new HashSet<int> { 4 },
                KeepAllColumns: true)));
    }

    private void DisplayAwayMessage(
        IrcNetworkSession session,
        CommandContext context,
        AwayMessageEntry entry)
    {
        _applicationEvents.Dispatch(() =>
        {
            var buffer = BufferFor(session, context.BufferId) ?? session.State.StatusBuffer;
            const string source = "[Messages] ";
            var received = entry.ReceivedAt.ToLocalTime().ToString("F");
            var suffix = $" ({received})";
            var isAction = entry.Type == "action";
            var body = TerminalTextSanitizer.Sanitize(isAction
                ? $"* {entry.Nickname} {entry.Text}"
                : $"<{entry.Nickname}> {entry.Text}");

            var formatted = new IrcFormattedText(source + body + suffix,
            [
                new IrcTextRun(source,
                    new IrcTextStyle { ForegroundRole = TextColorRole.Accent }),
                new IrcTextRun(body,
                    new IrcTextStyle
                    {
                        ForegroundRole = isAction ? TextColorRole.Action : TextColorRole.Normal
                    }),
                new IrcTextRun(suffix,
                    new IrcTextStyle { ForegroundRole = TextColorRole.Dim })
            ]);

            var sessionEvent = new SessionEvent(
                session.State.Id,
                buffer.Id,
                SessionEventKind.Server,
                formatted.PlainText,
                DateTimeOffset.Now,
                new Dictionary<string, string?>
                {
                    ["event"] = "messages.read",
                    ["clientResult"] = "true"
                },
                FormattedContent: formatted);

            StoredWindowEvent stored;
            lock (_windowTransactionGate)
            {
                if (_liveSessions.Find(session.State.Id) != session ||
                    !session.State.TryGetBuffer(buffer.Id, out _)) return;

                stored = StoreWindowEventUnsafe(
                    sessionEvent, buffer.Name, isReplay: false, trackUnread: false);
            }

            if (!stored.Stored) return;
            if (stored.IsActive && !stored.IsScrolled)
            {
                if (stored.Replaced) RedrawActiveBuffer();
                else PresentWindowEvent(sessionEvent, buffer.Name, stored.DateChange);
            }
            if (stored.IsActive) RefreshWindowChrome();
        });
    }

    private static BufferState AwayMessagesBuffer(IrcNetworkSession session) =>
        session.State.GetOrCreateBuffer(BufferKind.Results, "=messages");

    private (AwayMessageStore Store, string Key, string Name) AwayInbox(
        IrcNetworkSession session)
    {
        var runtime = _liveSessions.Runtime(session)
            ?? throw new InvalidOperationException("The network session is closed.");

        if (runtime.ProfileId is { } profileId)
        {
            var name = _profileStore.Find(profileId)?.DisplayName
                ?? session.State.DisplayName;
            return (_awayMessageStore, $"profile:{profileId}", name);
        }

        return (
            runtime.TemporaryAwayMessages,
            $"session:{session.State.Id}",
            session.State.DisplayName);
    }

    private void RecordAwayMessage(SessionEvent sessionEvent)
    {
        if (!_preferences.AwayLogging ||
            sessionEvent.Kind is not (SessionEventKind.Message or SessionEventKind.Action) ||
            sessionEvent.Fields?.GetValueOrDefault("private") != "true" ||
            sessionEvent.Fields.GetValueOrDefault("replay") == "true" ||
            sessionEvent.Fields.GetValueOrDefault("nick") is not { } nickname ||
            sessionEvent.Fields.GetValueOrDefault("message") is not { } message ||
            FindSession(sessionEvent.NetworkSessionId) is not { } session ||
            !session.State.IsAway)
        {
            return;
        }
        try
        {
            var inbox = AwayInbox(session);
            var scheduleSave = inbox.Store.Add(new AwayMessageEntry(
                Guid.NewGuid(),
                inbox.Key,
                inbox.Name,
                nickname,
                sessionEvent.Fields.GetValueOrDefault("username"),
                sessionEvent.Fields.GetValueOrDefault("host"),
                sessionEvent.Kind == SessionEventKind.Action ? "action" : "message",
                message,
                sessionEvent.Timestamp,
                Read: false));

            if (scheduleSave)
            {
                var delay = Task.Delay(TimeSpan.FromSeconds(1), _applicationWork.Token);
                _applicationWork.TryStart(
                    "save away inbox",
                    async () =>
                    {
                        await delay.ConfigureAwait(false);
                        if (_awayMessageStore.CompleteScheduledSave() is { } error)
                        {
                            DisplayCommandResult(
                                CommandResult.Failure($"Could not save away messages: {error}"),
                                new CommandContext(null, _localStatusBuffer.Id));
                        }
                    },
                    LogUnexpectedApplicationWorkFailure);
            }

            var acknowledge = _sessionTransientState.TryAcknowledgeAwaySender(
                session.State.Id,
                nickname,
                new IrcNameComparer(session.State.CaseMapping));
            if (acknowledge)
            {
                StartSessionWork(
                    session,
                    "away-message acknowledgement",
                    () => AcknowledgeAwayMessageAsync(session, nickname));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            PublishStatus(session, SessionEventKind.Error, $"Could not record away message: {exception.Message}");
        }
    }

    private async Task AcknowledgeAwayMessageAsync(IrcNetworkSession session, string nickname)
    {
        try
        {
            await session.SendNoticeAsync(
                nickname,
                "I am away. Your message has been recorded.",
                SessionWorkToken(session),
                echoLocally: false,
                priority: IrcOutboundPriority.Automation);
        }
        catch (OperationCanceledException) when (SessionWorkToken(session).IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            PublishStatus(session, SessionEventKind.Error,
                $"Could not acknowledge the away message from {nickname}: {exception.Message}");
        }
    }

    private ValueTask<CommandResult> BufferAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        var entries = OrderedBuffers().ToArray();
        if (entries.Length == 0)
        {
            return ValueTask.FromResult(CommandResult.Failure("Not connected."));
        }

        if (input.Arguments.Count == 0)
        {
            var rows = entries.Select(entry => (IReadOnlyList<string>)new[]
            {
                BufferNumber(entry.Buffer.Id).ToString(),
                _windowStates.IsActiveBuffer(entry.Buffer.Id) ? "*" : string.Empty,
                entry.Session?.Features.NetworkName ??
                    (entry.Session is null ? "none" : "unknown"),
                entry.Session is { } session
                    ? ProfileFor(session)?.DisplayName ?? "none"
                    : "none",
                WindowTarget(entry.Buffer),
                ActivitySuffix(entry.Buffer.Id).Trim()
            }).ToArray();
            return ValueTask.FromResult(CommandResult.Success(new PresentationBlock(
                "Active Windows",
                Table: new PresentationTable(
                    ["No.", "", "Network", "Profile", "Window", "Activity"],
                    rows,
                    KeepAllColumns: true,
                    MaximumWidths:
                    [
                        5,
                        1,
                        32,
                        32,
                        32,
                        PresentationTable.UnboundedWidth
                    ]))));
        }

        (IrcNetworkSession? Session, BufferState Buffer)? selected = null;
        if (int.TryParse(input.Arguments[0], out var number) && number >= 1)
        {
            var match = entries.FirstOrDefault(entry => BufferNumber(entry.Buffer.Id) == number);
            if (match.Buffer is not null)
            {
                selected = match;
            }
        }
        else
        {
            selected = FindBuffer(input.Arguments[0]);
        }

        return ValueTask.FromResult(selected is null
            ? CommandResult.Failure($"No window matches '{input.Arguments[0]}'.")
            : SwitchTo(selected.Value.Session, selected.Value.Buffer));
    }

    private ValueTask<CommandResult> NextBufferAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        ValueTask.FromResult(MoveBuffer(1));

    internal static string WindowTarget(BufferState buffer) =>
        buffer.Kind == BufferKind.Status ? "(status)" : buffer.Name;

    private ValueTask<CommandResult> PreviousBufferAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        ValueTask.FromResult(MoveBuffer(-1));

    internal enum BufferCloseAction
    {
        Refuse,
        CloseImmediately,
        PartThenClose
    }

    internal static BufferCloseAction CloseActionFor(BufferKind kind, bool joinedChannel) => kind switch
    {
        BufferKind.Status => BufferCloseAction.Refuse,
        BufferKind.Channel when joinedChannel => BufferCloseAction.PartThenClose,
        _ => BufferCloseAction.CloseImmediately
    };

    private async ValueTask<CommandResult> CloseBufferAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        var force = input.Arguments.Count == 1 &&
            input.Arguments[0].Equals("--force", StringComparison.OrdinalIgnoreCase);
        if (input.Arguments.Count != 0 && !force)
        {
            return CommandResult.Failure("Usage: /close [--force]");
        }
        var active = ActiveBuffer();
        if (active is null)
        {
            return CommandResult.Failure("No active window.");
        }

        var session = ActiveSession();
        if (session is null)
        {
            if (active.Kind != BufferKind.Script)
            {
                return CommandResult.Failure("The local status window cannot be closed.");
            }

            CloseLocalBuffer(null, active);
            return CommandResult.Success();
        }
        if (active.Kind == BufferKind.Status)
        {
            var reconnecting = _liveSessions.IsReconnecting(session.State.Id);
            var busy = reconnecting || session.ConnectionState is not
                (IrcConnectionState.Disconnected or IrcConnectionState.Failed);
            if (busy && !force)
            {
                return CommandResult.Failure(
                    "This network session is connected. Use /close --force to disconnect it and close all associated windows.");
            }

            await CloseSessionAsync(session, ResolveQuitMessage(null));
            RedrawActiveBuffer();
            return CommandResult.Success();
        }
        var joinedChannel = active.Kind == BufferKind.Channel &&
            session.State.TryGetChannel(active.Name, out var channel) &&
            channel!.TryGetMember(session.CurrentNickname, out _);
        var action = CloseActionFor(active.Kind, joinedChannel);
        if (active.Kind == BufferKind.DccChat)
        {
            await CloseDccChatBufferAsync(session, active);
            return CommandResult.Success();
        }
        if (action == BufferCloseAction.PartThenClose)
        {
            await session.SendAsync("PART", [active.Name], cancellationToken: cancellationToken);
            return CommandResult.Success();
        }

        CloseLocalBuffer(session, active);
        return CommandResult.Success();
    }

    private void CloseLocalBuffer(IrcNetworkSession? session, BufferState buffer)
    {
        lock (_windowTransactionGate)
        {
            if (_windowStates.IsActiveBuffer(buffer.Id))
            {
                SelectPreviousBufferUnsafe(buffer.Id, session);
            }

            _windowStates.Remove(buffer.Id);
            session?.State.RemoveBuffer(buffer.Id);
            _scriptWindows.Remove(buffer.Id);
        }

        CancelWindowReads(buffer.Id);
        _presenter.ForgetInputHistory(buffer.Id);
        RedrawActiveBuffer();
    }

    private async Task CloseDccChatBufferAsync(IrcNetworkSession session, BufferState buffer)
    {
        if (_dcc.RequestIdForChatBuffer(buffer.Id) is not { } requestId)
        {
            CloseLocalBuffer(session, buffer);
            return;
        }

        if (_dcc.Requests.TryGet(requestId, out var request))
        {
            if (request!.State is DccRequestState.Pending or DccRequestState.Connecting)
            {
                CancelDccExpiration(requestId);
                CancelDccChatConnection(requestId);
                await StopDccChatListenerAsync(requestId);
                if (_dcc.Requests.TryTransition(requestId, DccRequestState.Cancelled,
                        $"The DCC {DccProtocolName(request.Offer)} request was canceled locally", out var cancelled))
                {
                    PublishDccState(cancelled!,
                        $"DCC {DccProtocolName(request.Offer)} request #{requestId} with {request.Sender} was canceled");
                }
            }
            else if (request.State == DccRequestState.Connected)
            {
                await EndDccChatAsync(requestId, DccRequestState.Closed,
                    $"DCC {DccProtocolName(request.Offer)} closed locally");
            }
        }
        _dcc.ClearChatBuffer(requestId, buffer.Id);
        CloseLocalBuffer(session, buffer);
    }

    private void SelectPreviousBufferUnsafe(
        BufferId closingBufferId,
        IrcNetworkSession? fallbackSession)
    {
        var entries = OrderedBuffers();
        var closingNumber = _windowStates.NumberOr(closingBufferId, int.MaxValue);
        var candidates = entries
            .Where(entry => entry.Buffer.Id != closingBufferId)
            .Select(entry => (
                entry.Session,
                entry.Buffer,
                Number: BufferNumber(entry.Buffer.Id)))
            .ToArray();
        var previous = candidates
            .Where(candidate => candidate.Number < closingNumber)
            .OrderByDescending(candidate => candidate.Number)
            .FirstOrDefault();

        if (previous.Buffer is not null)
        {
            ActivateWindowUnsafe(previous.Session, previous.Buffer);
            return;
        }

        if (fallbackSession is not null)
        {
            _windowStates.Activate(
                fallbackSession.State.Id, fallbackSession.State.StatusBuffer.Id);
            return;
        }

        var first = candidates.OrderBy(candidate => candidate.Number).FirstOrDefault();
        if (first.Buffer is not null)
        {
            ActivateWindowUnsafe(first.Session, first.Buffer);
        }
        else
        {
            _windowStates.ActivateLocal(_localStatusBuffer.Id);
        }
    }

    private ValueTask<CommandResult> ClearAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        if (input.Arguments.Count == 0)
        {
            _presenter.Clear();
            return ValueTask.FromResult(CommandResult.Success());
        }

        if (input.Arguments.Count == 1 &&
            input.Arguments[0].Equals("activity", StringComparison.OrdinalIgnoreCase))
        {
            _windowStates.ClearActivity();
            return ValueTask.FromResult(CommandResult.Success());
        }

        return ValueTask.FromResult(
            CommandResult.Failure("Usage: /clear [activity]"));
    }

    private async ValueTask<CommandResult> NotifyAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        var session = RequireSession(out var failure);
        if (session is null) return failure;
        var profile = ProfileFor(session);
        if (profile is null)
        {
            return CommandResult.Failure(
                "Notify requires a saved network profile. Set one up with /network add <name> <host> [port] [--tls], then connect with /server <name>.");
        }

        if (input.Arguments.Count == 0 || input.Arguments.Count == 1 && input.Arguments[0].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            var online = _liveSessions.Runtime(session)?.Notify.OnlineSnapshot(IrcNameComparerFor(session)) ?? [];
            return profile.NotifyNicknames.Count == 0
                ? CommandResult.Success($"No notify entries for {profile.DisplayName}.")
                : CommandResult.Success(new PresentationBlock(
                    $"Notify: {profile.DisplayName}",
                    profile.NotifyNicknames.OrderBy(nick => nick, StringComparer.OrdinalIgnoreCase)
                        .Select(nick => new PresentationField(nick, online.Contains(nick) ? "online" : "offline")).ToArray()));
        }

        var operation = input.Arguments[0].ToLowerInvariant();
        IReadOnlyList<string> nicknames;
        if (operation is "add" or "remove") nicknames = input.Arguments.Skip(1).ToArray();
        else return CommandResult.Failure("Usage: /notify [list|add <nick...>|remove <nick...>]");

        if (nicknames.Count == 0 || nicknames.Any(nick => !IsValidNotifyNickname(session, nick)))
            return CommandResult.Failure("Notify entries must be individual nicknames without spaces, commas, or channel prefixes.");

        var updated = profile.NotifyNicknames.ToList();
        if (operation is "add")
        {
            foreach (var nickname in nicknames)
                if (!updated.Contains(nickname, StringComparer.OrdinalIgnoreCase)) updated.Add(nickname);
        }
        else updated.RemoveAll(existing => nicknames.Contains(existing, StringComparer.OrdinalIgnoreCase));

        try
        {
            profile = profile.WithNotify(updated);
            _profileStore.Replace(profile);
            foreach (var otherSession in SessionsSnapshot())
            {
                if (ReferenceEquals(otherSession, session) ||
                    ProfileIdFor(otherSession) != profile.Id ||
                    otherSession.ConnectionState != IrcConnectionState.Online) continue;

                StartNotifyMonitor(otherSession);
                ScheduleNotifyRefresh(otherSession, retryRejectedMonitor: true);
            }

            var runtime = RuntimeFor(session);
            if (runtime is not null && session.ConnectionState == IrcConnectionState.Online)
            {
                await runtime.Notify.RefreshAsync(
                    token => RequestNotifyStatusAsync(session, runtime.Notify, token).AsTask(),
                    cancellationToken,
                    retryRejectedMonitor: true);
            }
            StartNotifyMonitor(session);
            return CommandResult.Success($"Notify list for {profile.DisplayName}: " +
                (profile.NotifyNicknames.Count == 0 ? "empty" : string.Join(", ", profile.NotifyNicknames)));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        { return CommandResult.Failure(exception.Message); }
    }

    private static bool IsValidNotifyNickname(IrcNetworkSession session, string nickname) =>
        !string.IsNullOrWhiteSpace(nickname) && nickname.Length <= 64 && !session.Features.IsChannel(nickname) &&
        nickname.IndexOfAny([' ', ',', '\r', '\n', '\0']) < 0;

    private async ValueTask<CommandResult> AcceptAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        var remove = input.Name.Equals("unaccept", StringComparison.OrdinalIgnoreCase);
        var usage = $"Usage: {HelpUsageOverrides[input.Name]}";
        if (remove && input.Arguments.Count == 0)
            return CommandResult.Failure(usage);

        var session = RequireSession(out var failure);
        if (session is null) return failure;
        if (session.ConnectionState != IrcConnectionState.Online)
            return CommandResult.Failure("Not connected to a server");

        var entries = input.Arguments
            .SelectMany(argument => argument.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToArray();

        if (!remove && (input.Arguments.Count == 0 || entries is ["*"]))
        {
            await session.SendAsync("ACCEPT", ["*"], IrcOutboundPriority.Interactive, cancellationToken);
            return CommandResult.Success();
        }

        if (entries.Length == 0)
            return CommandResult.Failure(usage);

        for (var index = 0; index < entries.Length; index++)
        {
            var entry = entries[index];
            var hasPrefix = entry[0] is '+' or '-';
            if (remove && hasPrefix)
                return CommandResult.Failure(usage);

            var nickname = hasPrefix ? entry[1..] : entry;
            if (nickname.Length == 0 ||
                nickname[0] is '*' or '+' or '-' ||
                nickname.Any(char.IsWhiteSpace) ||
                !IsValidNotifyNickname(session, nickname))
            {
                return CommandResult.Failure(usage);
            }

            entries[index] = remove || entry[0] == '-'
                ? $"-{nickname}"
                : nickname;
        }

        var nicknames = string.Join(',', entries);
        await session.SendAsync("ACCEPT", [nicknames], IrcOutboundPriority.Interactive, cancellationToken);
        return CommandResult.Success();
    }

    private ValueTask<CommandResult> AutojoinAddAliasAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken) =>
        AutojoinAsync(
            context,
            new CommandInput("autojoin", ["add", .. input.Arguments], $"add {input.RawArguments}".TrimEnd()),
            cancellationToken);

    private async ValueTask<CommandResult> AutojoinRemoveAliasAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        if (input.Arguments.Count == 0 && ActiveChannel() is null)
        {
            return await HelpAsync(
                context,
                new CommandInput("help", ["rj"], "rj"),
                cancellationToken);
        }

        return await AutojoinAsync(
            context,
            new CommandInput("autojoin", ["remove", .. input.Arguments], $"remove {input.RawArguments}".TrimEnd()),
            cancellationToken);
    }

    private async ValueTask<CommandResult> AutojoinAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        const string usage =
            "Usage: /autojoin [list|add|remove|run|clear] [arguments]";
        var operation = input.Arguments.Count == 0 ? "list" : input.Arguments[0].ToLowerInvariant();
        if (operation is not ("list" or "add" or "remove" or "run" or "clear"))
        {
            return CommandResult.Failure(usage);
        }

        var session = RequireSession(out var failure);
        if (session is null)
        {
            return failure;
        }

        var profile = ProfileFor(session);
        if (profile is null)
        {
            return CommandResult.Failure(
                "Autojoin requires a saved network profile. Set one up with /network add <name> <host> [port] [--tls], then connect with /server <name>.");
        }
        switch (operation)
        {
            case "list":
                return profile.AutojoinChannels.Count == 0
                    ? CommandResult.Success($"{profile.DisplayName} has no autojoin channels.")
                    : CommandResult.Success($"Autojoin for {profile.DisplayName}: {string.Join(", ", profile.AutojoinChannels)}");
            case "add":
                var addChannel = input.Arguments.Count > 1 ? input.Arguments[1] : ActiveChannel();
                if (input.Arguments.Count > 2 || addChannel is null || !session.Features.IsChannel(addChannel))
                {
                    return CommandResult.Failure("Usage: /autojoin add [channel]");
                }

                var alreadySaved = profile.AutojoinChannels.Contains(addChannel, StringComparer.OrdinalIgnoreCase);
                if (!alreadySaved)
                {
                    var saved = SaveAutojoin(profile, [.. profile.AutojoinChannels, addChannel],
                        $"Added {addChannel} to autojoin for {profile.DisplayName}.");
                    if (!saved.Succeeded)
                    {
                        return saved;
                    }
                }

                var joined = session.State.TryGetChannel(addChannel, out _);
                if (session.ConnectionState == IrcConnectionState.Online && !joined)
                {
                    await SendJoinAsync(session, [addChannel], IrcOutboundPriority.Interactive, cancellationToken,
                        ActiveBuffer()?.Id ?? session.State.StatusBuffer.Id);
                    return CommandResult.Success(alreadySaved
                        ? $"{addChannel} is already in autojoin for {profile.DisplayName}; joining it now."
                        : $"Added {addChannel} to autojoin for {profile.DisplayName}; joining it now.");
                }

                return CommandResult.Success(alreadySaved
                    ? $"{addChannel} is already in autojoin for {profile.DisplayName}."
                    : $"Added {addChannel} to autojoin for {profile.DisplayName}.");
            case "remove":
                var removeChannel = input.Arguments.Count > 1 ? input.Arguments[1] : ActiveChannel();
                if (input.Arguments.Count > 2 || removeChannel is null)
                {
                    return CommandResult.Failure("Usage: /autojoin remove [channel]");
                }

                if (!profile.AutojoinChannels.Contains(removeChannel, StringComparer.OrdinalIgnoreCase))
                {
                    return CommandResult.Failure($"{removeChannel} is not in autojoin for {profile.DisplayName}.");
                }

                return SaveAutojoin(
                    profile,
                    profile.AutojoinChannels.Where(channel => !channel.Equals(removeChannel, StringComparison.OrdinalIgnoreCase)),
                    $"Removed {removeChannel} from autojoin for {profile.DisplayName}.");
            case "run":
                if (input.Arguments.Count != 1)
                {
                    return CommandResult.Failure("Usage: /autojoin run");
                }

                await RunAutojoinAsync(session, profile, cancellationToken);
                return CommandResult.Success();
            case "clear":
                if (input.Arguments.Count != 1)
                {
                    return CommandResult.Failure("Usage: /autojoin clear");
                }

                return SaveAutojoin(profile, [], $"Cleared autojoin for {profile.DisplayName}.");
            default:
                return CommandResult.Failure(usage);
        }
    }

}
