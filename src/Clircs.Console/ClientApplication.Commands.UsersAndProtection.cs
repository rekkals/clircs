using Clircs.Commands;
using Clircs.Networking;
using Clircs.Protection;
using Clircs.Protocol;
using Clircs.Sessions;
using Clircs.State;
using Clircs.Users;
using System.Text;
using System.Text.RegularExpressions;

namespace Clircs.ConsoleClient;

// Owns user directories, mass operations, and channel and personal protection commands.
internal sealed partial class ClientApplication
{
    private ValueTask<CommandResult> AddUserAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        AddUserRecordAsync(input, UserRole.None);

    private ValueTask<CommandResult> AddBotAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        AddUserRecordAsync(input, UserRole.Bot);

    private ValueTask<CommandResult> AddUserRecordAsync(CommandInput input, UserRole initialRoles)
    {
        var usage = AddUserUsage(initialRoles);
        if (!TryGetUserDirectory(out var session, out var directory, out var failure))
        {
            return ValueTask.FromResult(failure);
        }

        if (input.Arguments.Count is < 1 or > 2)
        {
            return ValueTask.FromResult(CommandResult.Failure(usage));
        }

        try
        {
            string? mask = null;
            try
            {
                if (input.Arguments.Count == 1)
                {
                    (mask, _) = ResolveUserMask(session!, input.Arguments[0]);
                }
                else if (input.Arguments.Count == 2)
                {
                    (mask, _) = ResolveUserMask(session!, input.Arguments[1]);
                }
            }
            catch (InvalidOperationException)
            {
                return ValueTask.FromResult(CommandResult.Failure(usage));
            }

            var user = directory!.Add(input.Arguments[0], mask, initialRoles);
            SaveUserDirectory(directory);
            return ValueTask.FromResult(CommandResult.Success(
                $"Added {user.Handle} to {ProfileFor(session!)!.DisplayName}." +
                (mask is null ? string.Empty : $" Hostmask: {mask}.")));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return ValueTask.FromResult(CommandResult.Failure(exception.Message));
        }
    }

    internal static string AddUserUsage(UserRole initialRoles) =>
        initialRoles == UserRole.Bot
            ? "Usage: /addbot <handle> [hostmask|nick]"
            : "Usage: /adduser <handle> [hostmask|nick]";

    private ValueTask<CommandResult> RemoveUserAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        if (!TryGetUserDirectory(out _, out var directory, out var failure))
        {
            return ValueTask.FromResult(failure);
        }

        if (input.Arguments.Count != 1)
        {
            return ValueTask.FromResult(CommandResult.Failure("Usage: /remuser <handle>"));
        }

        if (!directory!.Remove(input.Arguments[0]))
        {
            return ValueTask.FromResult(CommandResult.Failure($"No user named '{input.Arguments[0]}'."));
        }

        SaveUserDirectory(directory);
        return ValueTask.FromResult(CommandResult.Success($"Removed user '{input.Arguments[0]}'"));
    }

    private ValueTask<CommandResult> AddHostAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        if (!TryGetUserDirectory(out var session, out var directory, out var failure))
        {
            return ValueTask.FromResult(failure);
        }

        if (input.Arguments.Count != 2)
        {
            return ValueTask.FromResult(CommandResult.Failure("Usage: /addhost <handle> <hostmask|nick>"));
        }

        try
        {
            var user = directory!.Find(input.Arguments[0]);
            if (user is null)
            {
                return ValueTask.FromResult(CommandResult.Failure($"No user named '{input.Arguments[0]}'."));
            }

            var (mask, derivation) = ResolveUserMask(session!, input.Arguments[1]);
            directory.AddHostmask(user, mask, session!.State.CaseMapping);
            SaveUserDirectory(directory);
            return ValueTask.FromResult(CommandResult.Success(
                $"Added {mask} to {user.Handle}." + (derivation is null ? string.Empty : $" {derivation}")));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return ValueTask.FromResult(CommandResult.Failure(exception.Message));
        }
    }

    private ValueTask<CommandResult> RemoveHostAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        if (!TryGetUserDirectory(out _, out var directory, out var failure))
        {
            return ValueTask.FromResult(failure);
        }

        if (input.Arguments.Count != 2)
        {
            return ValueTask.FromResult(CommandResult.Failure("Usage: /remhost <handle> <hostmask>"));
        }

        var user = directory!.Find(input.Arguments[0]);
        if (user is null)
        {
            return ValueTask.FromResult(CommandResult.Failure($"No user named '{input.Arguments[0]}'."));
        }

        if (!user.RemoveHostmask(input.Arguments[1]))
        {
            return ValueTask.FromResult(CommandResult.Failure(
                $"{user.Handle} does not have the hostmask '{input.Arguments[1]}'."));
        }

        SaveUserDirectory(directory);
        return ValueTask.FromResult(CommandResult.Success($"Removed {input.Arguments[1]} from {user.Handle}."));
    }

    private ValueTask<CommandResult> ChangeAttributesAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        if (!TryGetUserDirectory(out var session, out var directory, out var failure))
        {
            return ValueTask.FromResult(failure);
        }

        if (input.Arguments.Count is < 2 or > 3)
        {
            return ValueTask.FromResult(CommandResult.Failure("Usage: /chattr <handle> <flags> [channel]"));
        }

        try
        {
            var user = directory!.Find(input.Arguments[0]);
            if (user is null)
            {
                return ValueTask.FromResult(CommandResult.Failure($"No user named '{input.Arguments[0]}'."));
            }

            var changes = UserRoleParser.ParseChanges(input.Arguments[1]);
            var channel = input.Arguments.Count == 3 ? input.Arguments[2] : null;
            if (channel is not null && (channel.Contains(',') || channel.Any(char.IsWhiteSpace)))
            {
                return ValueTask.FromResult(CommandResult.Failure("/chattr accepts one channel at a time."));
            }

            if (channel is not null && !session!.Features.IsChannel(channel))
            {
                return ValueTask.FromResult(CommandResult.Failure($"'{channel}' is not a channel name on this server."));
            }

            user.ChangeRoles(changes.Add, changes.Remove, channel, session!.State.CaseMapping);
            SaveUserDirectory(directory);
            return ValueTask.FromResult(CommandResult.Success(
                $"{user.Handle} flags{(channel is null ? string.Empty : $" in {channel}")}: " +
                UserRoleParser.FormatFlags(user.EffectiveRoles(channel, session.State.CaseMapping))));
        }
        catch (ArgumentException exception)
        {
            return ValueTask.FromResult(CommandResult.Failure(exception.Message));
        }
    }

    private ValueTask<CommandResult> AddUserChannelAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        ChangeUserChannelAsync(input, adding: true);

    private ValueTask<CommandResult> RemoveUserChannelAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        ChangeUserChannelAsync(input, adding: false);

    private ValueTask<CommandResult> ChangeUserChannelAsync(CommandInput input, bool adding)
    {
        if (!TryGetUserDirectory(out var session, out var directory, out var failure))
        {
            return ValueTask.FromResult(failure);
        }

        if (input.Arguments.Count != 2 || !session!.Features.IsChannel(input.Arguments[1]))
        {
            return ValueTask.FromResult(CommandResult.Failure($"Usage: /{(adding ? "addchan" : "remchan")} <handle> <channel>"));
        }

        var user = directory!.Find(input.Arguments[0]);
        if (user is null)
        {
            return ValueTask.FromResult(CommandResult.Failure($"No user named '{input.Arguments[0]}'."));
        }

        if (adding)
        {
            user.AddChannel(input.Arguments[1], session.State.CaseMapping);
        }
        else if (!user.RemoveChannel(input.Arguments[1], session.State.CaseMapping))
        {
            return ValueTask.FromResult(CommandResult.Failure(
                $"{user.Handle} has no channel settings for {input.Arguments[1]}."));
        }

        SaveUserDirectory(directory);
        return ValueTask.FromResult(CommandResult.Success(
            $"{(adding ? "Added" : "Removed")} {input.Arguments[1]} {(adding ? "for" : "from")} {user.Handle}."));
    }

    private ValueTask<CommandResult> ChangeUserInfoAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        if (!TryGetUserDirectory(out var session, out var directory, out var failure))
        {
            return ValueTask.FromResult(failure);
        }

        if (input.Arguments.Count < 2)
        {
            return ValueTask.FromResult(CommandResult.Failure("Usage: /chinfo <handle> [channel] <text|none>"));
        }

        var user = directory!.Find(input.Arguments[0]);
        if (user is null)
        {
            return ValueTask.FromResult(CommandResult.Failure($"No user named '{input.Arguments[0]}'."));
        }

        var hasChannel = session!.Features.IsChannel(input.Arguments[1]);
        if (hasChannel && input.Arguments.Count < 3)
        {
            return ValueTask.FromResult(CommandResult.Failure("A channel comment requires text."));
        }

        var channel = hasChannel ? input.Arguments[1] : null;
        var text = string.Join(' ', input.Arguments.Skip(hasChannel ? 2 : 1));
        if (text.Equals("none", StringComparison.OrdinalIgnoreCase)) text = string.Empty;
        user.SetComment(text, channel, session.State.CaseMapping);
        SaveUserDirectory(directory);
        return ValueTask.FromResult(CommandResult.Success(text.Length == 0
            ? $"Removed {(channel is null ? "global" : channel)} infoline for {user.Handle}."
            : $"Updated {(channel is null ? "global" : channel)} infoline for {user.Handle}."));
    }

    private ValueTask<CommandResult> UsersAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        if (input.Arguments.Count != 0)
        {
            return ValueTask.FromResult(CommandResult.Failure("Usage: /users"));
        }

        if (!TryGetUserDirectory(out var session, out var directory, out var failure))
        {
            return ValueTask.FromResult(failure);
        }

        var users = directory!.Users;
        if (users.Count == 0)
        {
            return ValueTask.FromResult(CommandResult.Success("The active network user directory is empty."));
        }

        var network = ProfileFor(session!)?.DisplayName ?? session!.Features.NetworkName ?? session.State.DisplayName;
        var visibleMasks = session!.State.Channels
            .SelectMany(channel => channel.Members)
            .Select(member => member.FullMask)
            .OfType<string>()
            .Where(mask => !string.IsNullOrWhiteSpace(mask))
            .ToArray();
        var rows = users
            .OrderBy(user => user.Handle, StringComparer.OrdinalIgnoreCase)
            .SelectMany(user => UserRows(user, visibleMasks, session.State.CaseMapping))
            .ToArray();
        return ValueTask.FromResult(CommandResult.Success(new PresentationBlock(
            "USERS:",
            Table: new PresentationTable(["Handle", "Masks", "Flags", "Channels"], rows),
            Summary: $"{users.Count} user{(users.Count == 1 ? string.Empty : "s")}",
            TitleHighlight: network)));
    }

    private ValueTask<CommandResult> UserSummaryAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        if (!TryGetUserDirectory(out var session, out var directory, out var failure))
        {
            return ValueTask.FromResult(failure);
        }

        var users = directory!.Users;
        var network = ProfileFor(session!)?.DisplayName ?? session!.Features.NetworkName ?? session.State.DisplayName;
        if (users.Count == 0)
        {
            return ValueTask.FromResult(CommandResult.Success($"No users are defined for {network}."));
        }

        var summaries = new (string Label, UserRole? Role)[]
        {
            ("Users", null),
            ("Bots", UserRole.Bot),
            ("Operator eligible", UserRole.OperatorEligible),
            ("Voice eligible", UserRole.VoiceEligible),
            ("Auto-op", UserRole.AutoOp),
            ("Auto-voice", UserRole.AutoVoice),
            ("Friends", UserRole.Protected),
            ("Deop", UserRole.Deop),
            ("Kick on join", UserRole.KickOnJoin),
        };
        var grid = summaries.Select(summary =>
            $"{summary.Label}: {(summary.Role is null ? users.Count : users.Count(user => user.Roles.HasFlag(summary.Role.Value)))}").ToArray();
        return ValueTask.FromResult(CommandResult.Success(new PresentationBlock(
            $"User Summary: {network}",
            Grid: grid)));
    }

    private ValueTask<CommandResult> IgnoreAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        if (!TryGetIgnoreDirectory(out var session, out var directory, out var persistent, out var failure))
        {
            return ValueTask.FromResult(failure);
        }

        var network = ProfileFor(session!)?.DisplayName
            ?? session!.Features.NetworkName
            ?? session.State.DisplayName;

        var scope = persistent ? network : $"{network} (this session only)";

        var runtime = _liveSessions.Runtime(session!);
        if (input.Arguments.Count == 0)
        {
            var entries = directory!.IgnoreEntries;
            var now = DateTimeOffset.UtcNow;
            var temporaryEntries = runtime?.GetTemporaryIgnores(now) ?? [];
            if (entries.Count == 0 && temporaryEntries.Length == 0)
            {
                return ValueTask.FromResult(
                    CommandResult.Success($"No ignore entries are defined for {scope}."));
            }

            var hasTemporaryEntries = temporaryEntries.Length > 0;
            var rows = entries
                .Select(entry => hasTemporaryEntries
                    ? (IReadOnlyList<string>)new[] { FormatIgnoreEntry(entry.Sender, entry.Pattern), "" }
                    : new[] { FormatIgnoreEntry(entry.Sender, entry.Pattern) })
                .Concat(temporaryEntries.Select(ignore => (IReadOnlyList<string>)new[]
                {
                    FormatIgnoreEntry(ignore.Entry.Sender, ignore.Entry.Pattern),
                    FormatDuration(TimeSpan.FromSeconds(Math.Ceiling((ignore.ExpiresAt - now).TotalSeconds)))
                }))
                .ToArray();

            return ValueTask.FromResult(CommandResult.Success(new PresentationBlock(
                "IGNORE:",
                Table: new PresentationTable(
                    hasTemporaryEntries ? ["Entry", "Remaining"] : ["Entry"],
                    rows,
                    MaximumWidths: [PresentationTable.UnboundedWidth]),
                Summary: $"{rows.Length} ignore {(rows.Length == 1 ? "entry" : "entries")}",
                TitleHighlight: scope)));
        }

        var usage = $"Usage: {HelpUsageOverrides["ignore"]}";
        if (!TryReadIgnorePattern(input.Arguments, out var pattern, out var durationIndex) ||
            input.Arguments.Count > durationIndex + 1)
        {
            return ValueTask.FromResult(CommandResult.Failure(usage));
        }

        try
        {
            var entry = input.Arguments[0].Trim();
            var label = FormatIgnoreEntry(entry, pattern);
            var mapping = session!.State.CaseMapping;
            if (input.Arguments.Count > durationIndex)
            {
                if (!TryParseDuration(input.Arguments[durationIndex], out var duration))
                {
                    return ValueTask.FromResult(CommandResult.Failure(usage));
                }

                var comparer = new IrcNameComparer(mapping);
                if (directory!.IgnoreEntries.Any(existing => existing.HasKey(entry, pattern, comparer)))
                {
                    return ValueTask.FromResult(
                        CommandResult.Failure($"Ignore entry '{label}' already exists."));
                }

                if (runtime?.TrySetTemporaryIgnore(entry, duration, pattern) != true)
                {
                    return ValueTask.FromResult(
                        CommandResult.Failure("Connect to an IRC server before adding a temporary ignore."));
                }

                return ValueTask.FromResult(CommandResult.Success(
                    $"Ignoring '{label}' for {FormatDuration(duration)} on {network}."));
            }

            directory!.AddIgnore(entry, mapping, pattern);
            if (persistent) SaveUserDirectory(directory);
            runtime?.RemoveTemporaryIgnore(entry, pattern);

            return ValueTask.FromResult(
                CommandResult.Success($"Added ignore entry '{label}' for {scope}."));
        }
        catch (Exception exception) when (pattern is not null && exception is (RegexParseException or NotSupportedException))
        {
            return ValueTask.FromResult(CommandResult.Failure(
                $"Cannot add ignore regex: {TerminalTextSanitizer.Sanitize(exception.Message)}"));
        }
        catch (OverflowException)
        {
            return ValueTask.FromResult(CommandResult.Failure(usage));
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException
            or IOException
            or UnauthorizedAccessException)
        {
            return ValueTask.FromResult(CommandResult.Failure(exception.Message));
        }
    }

    private ValueTask<CommandResult> UnignoreAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        if (!TryGetIgnoreDirectory(out var session, out var directory, out var persistent, out var failure))
        {
            return ValueTask.FromResult(failure);
        }

        if (!TryReadIgnorePattern(input.Arguments, out var pattern, out var nextArgument) ||
            input.Arguments.Count != nextArgument)
        {
            return ValueTask.FromResult(CommandResult.Failure($"Usage: {HelpUsageOverrides["unignore"]}"));
        }

        var network = ProfileFor(session!)?.DisplayName
            ?? session!.Features.NetworkName
            ?? session.State.DisplayName;

        var scope = persistent ? network : $"{network} (this session only)";

        try
        {
            var entry = input.Arguments[0].Trim();
            var label = FormatIgnoreEntry(entry, pattern);
            var removedRegular = directory!.RemoveIgnore(entry, session!.State.CaseMapping, pattern);
            if (removedRegular && persistent) SaveUserDirectory(directory);

            var removedTemporary = _liveSessions.Runtime(session!)?.RemoveTemporaryIgnore(entry, pattern) == true;
            if (!removedRegular && !removedTemporary)
            {
                return ValueTask.FromResult(
                    CommandResult.Failure($"No ignore entry '{label}' exists for {scope}."));
            }

            var removalScope = removedRegular ? scope : network;
            return ValueTask.FromResult(
                CommandResult.Success($"Removed ignore entry '{label}' from {removalScope}."));
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException
            or IOException
            or UnauthorizedAccessException)
        {
            return ValueTask.FromResult(CommandResult.Failure(exception.Message));
        }
    }

    private static bool TryReadIgnorePattern(
        IReadOnlyList<string> arguments, out string? pattern, out int nextArgument)
    {
        pattern = null;
        nextArgument = 1;
        if (arguments.Count == 0 || arguments[0].Equals("--regex", StringComparison.OrdinalIgnoreCase))
            return false;

        if (arguments.Count < 2 || !arguments[1].Equals("--regex", StringComparison.OrdinalIgnoreCase))
            return true;

        if (arguments.Count < 3 || arguments[2].Length == 0) return false;

        pattern = arguments[2];
        nextArgument = 3;
        return true;
    }

    private static string FormatIgnoreEntry(string sender, string? pattern)
    {
        if (pattern is null) return sender;

        var text = TerminalTextSanitizer.Sanitize(pattern);
        var escaped = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character == '"' ||
                (character == '\\' && (index + 1 == text.Length || text[index + 1] is '\\' or '"')))
            {
                escaped.Append('\\');
            }

            escaped.Append(character);
        }

        return $"{sender} --regex \"{escaped}\"";
    }

    private ValueTask<CommandResult> ChannelProtectionAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        var arguments = input.Arguments.ToArray();
        var operation = arguments.Length == 0 ? "status" : arguments[0].ToLowerInvariant();
        var tail = arguments.Skip(1).ToArray();

        try
        {
            if (operation is "on" or "off")
            {
                if (!TryFriendlyChannelScope(tail, out var scope, out var label, out var failure))
                    return ValueTask.FromResult(failure);
                _protectionStore.SetChannelEnabled(scope!, operation == "on");
                return ValueTask.FromResult(CommandResult.Success(
                    $"Channel protection turned {operation} for {label}. " +
                    $"Action: {ChannelActionName(_protectionStore.ChannelSettingsFor(scope!).Action)}."));
            }

            if (operation == "status")
            {
                if (!TryFriendlyChannelScope(tail, out var scope, out var label, out var failure))
                    return ValueTask.FromResult(failure);
                var settings = _protectionStore.ChannelSettingsFor(scope!);
                return ValueTask.FromResult(CommandResult.Success(ChannelProtectionPresentation(
                    $"Channel Protection: {label}", settings)));
            }

            if (operation == "reset")
            {
                if (!TryFriendlyChannelScope(tail, out var scope, out var label, out var failure))
                    return ValueTask.FromResult(failure);

                var changed = _protectionStore.ResetChannel(scope!);
                var message = scope!.Kind == ProtectionScopeKind.Global
                    ? "Global channel protection settings reset to factory defaults."
                    : changed
                        ? $"Channel protection settings reset for {label}."
                        : $"Channel protection settings are already using defaults for {label}.";
                return ValueTask.FromResult(CommandResult.Success(message));
            }

            if (operation == "audit")
            {
                if (tail.Length != 0)
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Usage: /cprot audit"));

                var session = RequireSession(out var failure);
                return ValueTask.FromResult(session is null
                    ? failure
                    : SwitchTo(session, ProtectionAuditBuffer(session, personal: false)));
            }

            if (operation == "counters")
            {
                if (tail.Length != 0)
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Usage: /cprot counters"));

                var session = RequireSession(out var failure);
                if (session is null)
                    return ValueTask.FromResult(failure);

                var now = DateTimeOffset.UtcNow;
                var counters = _userAndChannelPolicy.Counters(session.State.Id, now);
                return ValueTask.FromResult(CommandResult.Success(
                    ProtectionCountersPresentation(
                        "Channel Protection Counters",
                        counters,
                        now,
                        personal: false)));
            }

            if (operation == "exempt")
            {
                if (tail.Length < 2 || !TryParseOnOff(tail[1], out var enabled))
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Usage: /cprot exempt <chanops|friends> <on|off> [scope]"));

                var exemption = tail[0].ToLowerInvariant();
                if (exemption is not ("chanops" or "friends"))
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Channel protection exemption must be chanops or friends."));

                if (!TryFriendlyChannelScope(
                        tail.Skip(2).ToArray(),
                        out var scope,
                        out var label,
                        out var failure))
                {
                    return ValueTask.FromResult(failure);
                }

                if (exemption == "chanops")
                    _protectionStore.SetChannelExemptOperators(scope!, enabled);
                else
                    _protectionStore.SetChannelExemptProtected(scope!, enabled);
                var group = exemption == "chanops"
                    ? "Channel operators"
                    : "Friends";
                return ValueTask.FromResult(CommandResult.Success(enabled
                    ? $"{group} are now exempt from channel protection on {label}."
                    : $"{group} are no longer exempt from channel protection on {label}."));
            }

            if (operation == "action")
            {
                if (tail.Length == 0 || !TryParseChannelProtectionAction(tail[0], out var action))
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Usage: /cprot action <monitor|kick|kickban> [scope]"));
                if (!TryFriendlyChannelScope(tail.Skip(1).ToArray(), out var actionScope, out var actionLabel,
                    out var actionFailure))
                    return ValueTask.FromResult(actionFailure);
                _protectionStore.SetChannelAction(actionScope!, action);
                return ValueTask.FromResult(CommandResult.Success(
                    $"Channel protection action for {actionLabel} changed to {ChannelActionName(action)}."));
            }

            if (operation == "bantime")
            {
                if (tail.Length == 0)
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Usage: /cprot bantime <duration|permanent> [scope]"));
                var permanent = tail[0].Equals("permanent", StringComparison.OrdinalIgnoreCase);
                var banDuration = TimeSpan.Zero;
                if (!permanent && (!TryParseDuration(tail[0], out banDuration) ||
                                   banDuration > TimeSpan.FromDays(30)))
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Ban time must be permanent or from 1 second through 30 days, such as 30m."));
                if (!TryFriendlyChannelScope(tail.Skip(1).ToArray(), out var banScope, out var banLabel,
                    out var banFailure))
                    return ValueTask.FromResult(banFailure);
                var banSeconds = permanent ? 0 : (int)Math.Ceiling(banDuration.TotalSeconds);
                _protectionStore.SetChannelBanSeconds(banScope!, banSeconds);
                return ValueTask.FromResult(CommandResult.Success(
                    $"Channel protection ban time for {banLabel} changed to " +
                    $"{(permanent ? "permanent" : FormatDuration(banDuration))}."));
            }

            var detector = ParseFriendlyProtectionDetector(operation, personal: false);
            if (detector is null)
                return ValueTask.FromResult(CommandResult.Failure(
                    "Unknown channel protection operation or rule. Use /help cprot."));

            if (tail.Length == 0)
                return ValueTask.FromResult(CommandResult.Failure(
                    $"Usage: /cprot {operation} <events> <within> [scope] | /cprot {operation} <off|default> [scope]"));

            if (tail[0].Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryFriendlyChannelScope(tail.Skip(1).ToArray(), out var scope, out var label, out var failure))
                    return ValueTask.FromResult(failure);
                _protectionStore.SetChannelRule(scope!, detector.Value, enabled: false);
                return ValueTask.FromResult(CommandResult.Success(
                    $"{DetectorName(detector.Value)} detection turned off for {label}."));
            }

            if (tail[0].Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryFriendlyChannelScope(tail.Skip(1).ToArray(), out var scope, out var label, out var failure))
                    return ValueTask.FromResult(failure);
                var changed = _protectionStore.ClearChannelRule(scope!, detector.Value);
                var message = scope!.Kind == ProtectionScopeKind.Global
                    ? $"{DetectorName(detector.Value)} reset to its factory default."
                    : changed
                        ? $"{DetectorName(detector.Value)} is now using defaults for {label}."
                        : $"{DetectorName(detector.Value)} is already using defaults for {label}.";
                return ValueTask.FromResult(CommandResult.Success(message));
            }

            if (tail.Length < 2 || !int.TryParse(tail[0], out var count) ||
                !TryFriendlyProtectionDuration(tail[1], out var duration) || duration.TotalSeconds > 3600)
            {
                return ValueTask.FromResult(CommandResult.Failure(
                    $"Usage: /cprot {operation} <events> <within> [scope]"));
            }
            if (!TryFriendlyChannelScope(tail.Skip(2).ToArray(), out var ruleScope, out var ruleLabel, out var ruleFailure))
                return ValueTask.FromResult(ruleFailure);
            var seconds = (int)Math.Ceiling(duration.TotalSeconds);
            _protectionStore.SetChannelRule(ruleScope!, detector.Value, enabled: true, threshold: count, windowSeconds: seconds);
            return ValueTask.FromResult(CommandResult.Success(
                $"{DetectorName(detector.Value)} detection set to {count} in {seconds}s for {ruleLabel}."));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or InvalidOperationException or
            IOException or UnauthorizedAccessException)
        {
            return ValueTask.FromResult(CommandResult.Failure(exception.Message));
        }
    }

    private ValueTask<CommandResult> PersonalProtectionAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        var arguments = input.Arguments.ToArray();
        var operation = arguments.Length == 0 ? "status" : arguments[0].ToLowerInvariant();
        var tail = arguments.Skip(1).ToArray();
        try
        {
            if (operation is "on" or "off")
            {
                if (!TryFriendlyNetworkScope(tail, out var scope, out var label, out var failure))
                    return ValueTask.FromResult(failure);
                _protectionStore.SetPersonalEnabled(scope!, operation == "on");
                return ValueTask.FromResult(CommandResult.Success(
                    $"Personal protection turned {operation} for {label}."));
            }
            if (operation == "status")
            {
                if (!TryFriendlyNetworkScope(tail, out var scope, out var label, out var failure))
                    return ValueTask.FromResult(failure);
                return ValueTask.FromResult(CommandResult.Success(PersonalProtectionPresentation(
                    $"Personal Protection: {label}", _protectionStore.PersonalSettingsFor(scope!))));
            }
            if (operation == "reset")
            {
                if (!TryFriendlyNetworkScope(tail, out var scope, out var label, out var failure))
                    return ValueTask.FromResult(failure);

                var changed = _protectionStore.ResetPersonal(scope!);
                var message = scope!.Kind == ProtectionScopeKind.Global
                    ? "Global personal protection settings reset to factory defaults."
                    : changed
                        ? $"Personal protection settings reset for {label}."
                        : $"Personal protection settings are already using defaults for {label}.";
                return ValueTask.FromResult(CommandResult.Success(message));
            }
            if (operation == "audit")
            {
                if (tail.Length != 0)
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Usage: /pprot audit"));

                var session = RequireSession(out var failure);
                return ValueTask.FromResult(session is null
                    ? failure
                    : SwitchTo(session, ProtectionAuditBuffer(session, personal: true)));
            }
            if (operation == "counters")
            {
                if (tail.Length != 0)
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Usage: /pprot counters"));

                var session = RequireSession(out var failure);
                if (session is null)
                    return ValueTask.FromResult(failure);

                var now = DateTimeOffset.UtcNow;
                var counters = _userAndChannelPolicy.Counters(session.State.Id, now);
                return ValueTask.FromResult(CommandResult.Success(
                    ProtectionCountersPresentation(
                        "Personal Protection Counters",
                        counters,
                        now,
                        personal: true)));
            }
            if (operation == "exempt")
            {
                if (tail.Length < 2 ||
                    !tail[0].Equals("friends", StringComparison.OrdinalIgnoreCase) ||
                    !TryParseOnOff(tail[1], out var enabled))
                {
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Usage: /pprot exempt friends <on|off> [scope]"));
                }

                if (!TryFriendlyNetworkScope(
                        tail.Skip(2).ToArray(),
                        out var scope,
                        out var label,
                        out var failure))
                {
                    return ValueTask.FromResult(failure);
                }

                _protectionStore.SetPersonalExemptProtected(scope!, enabled);
                return ValueTask.FromResult(CommandResult.Success(enabled
                    ? $"Friends are now exempt from personal protection on {label}."
                    : $"Friends are no longer exempt from personal protection on {label}."));
            }
            if (operation == "action")
            {
                if (tail.Length == 0)
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Usage: /pprot action <monitor|ignore> [scope]"));

                var action = tail[0].ToLowerInvariant() switch
                {
                    "monitor" => PersonalProtectionAction.Monitor,
                    "ignore" => PersonalProtectionAction.Ignore,
                    _ => (PersonalProtectionAction?)null
                };
                if (action is null)
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Personal protection action must be monitor or ignore."));

                if (!TryFriendlyNetworkScope(
                        tail.Skip(1).ToArray(),
                        out var actionScope,
                        out var actionLabel,
                        out var actionFailure))
                {
                    return ValueTask.FromResult(actionFailure);
                }

                _protectionStore.SetPersonalAction(actionScope!, action.Value);
                return ValueTask.FromResult(CommandResult.Success(
                    $"Personal protection action for {actionLabel} changed to {PersonalActionName(action.Value)}."));
            }

            if (operation == "ignoretime")
            {
                if (tail.Length == 0 || !TryParseDuration(tail[0], out var ignoreDuration) ||
                    ignoreDuration > TimeSpan.FromDays(1))
                    return ValueTask.FromResult(CommandResult.Failure(
                        "Usage: /pprot ignoretime <duration> [scope] (maximum 1 day)"));
                if (!TryFriendlyNetworkScope(tail.Skip(1).ToArray(), out var ignoreScope, out var ignoreLabel,
                    out var ignoreFailure))
                    return ValueTask.FromResult(ignoreFailure);
                var ignoreSeconds = (int)Math.Ceiling(ignoreDuration.TotalSeconds);
                _protectionStore.SetPersonalIgnoreSeconds(ignoreScope!, ignoreSeconds);
                return ValueTask.FromResult(CommandResult.Success(
                    $"Personal protection ignore time for {ignoreLabel} changed to {FormatDuration(ignoreDuration)}."));
            }

            var detector = ParseFriendlyProtectionDetector(operation, personal: true);
            if (detector is null)
                return ValueTask.FromResult(CommandResult.Failure(
                    "Unknown personal protection operation or rule. Use /help pprot."));
            if (tail.Length == 0)
                return ValueTask.FromResult(CommandResult.Failure(
                    $"Usage: /pprot {operation} <events> <within> [scope] | /pprot {operation} <off|default> [scope]"));

            if (tail[0].Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryFriendlyNetworkScope(tail.Skip(1).ToArray(), out var scope, out var label, out var failure))
                    return ValueTask.FromResult(failure);
                _protectionStore.SetPersonalRule(scope!, detector.Value, enabled: false);
                return ValueTask.FromResult(CommandResult.Success(
                    $"{DetectorName(detector.Value)} detection turned off for {label}."));
            }
            if (tail[0].Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryFriendlyNetworkScope(tail.Skip(1).ToArray(), out var scope, out var label, out var failure))
                    return ValueTask.FromResult(failure);
                var changed = _protectionStore.ClearPersonalRule(scope!, detector.Value);
                var message = scope!.Kind == ProtectionScopeKind.Global
                    ? $"{DetectorName(detector.Value)} reset to its factory default."
                    : changed
                        ? $"{DetectorName(detector.Value)} is now using defaults for {label}."
                        : $"{DetectorName(detector.Value)} is already using defaults for {label}.";
                return ValueTask.FromResult(CommandResult.Success(message));
            }
            if (tail.Length < 2 || !int.TryParse(tail[0], out var count) ||
                !TryFriendlyProtectionDuration(tail[1], out var duration) || duration.TotalSeconds > 3600)
            {
                return ValueTask.FromResult(CommandResult.Failure(
                    $"Usage: /pprot {operation} <events> <within> [scope]"));
            }
            if (!TryFriendlyNetworkScope(tail.Skip(2).ToArray(), out var ruleScope, out var ruleLabel, out var ruleFailure))
                return ValueTask.FromResult(ruleFailure);
            var seconds = (int)Math.Ceiling(duration.TotalSeconds);
            _protectionStore.SetPersonalRule(ruleScope!, detector.Value, enabled: true, threshold: count, windowSeconds: seconds);
            return ValueTask.FromResult(CommandResult.Success(
                $"{DetectorName(detector.Value)} detection set to {count} in {seconds}s for {ruleLabel}."));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or InvalidOperationException or
            IOException or UnauthorizedAccessException)
        {
            return ValueTask.FromResult(CommandResult.Failure(exception.Message));
        }
    }

    private ValueTask<CommandResult> UserWhoisAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        if (!TryGetUserDirectory(out var session, out var directory, out var failure))
        {
            return ValueTask.FromResult(failure);
        }

        if (input.Arguments.Count != 1)
        {
            return ValueTask.FromResult(CommandResult.Failure("Usage: /uwhois <handle|nick>"));
        }

        var user = directory!.Find(input.Arguments[0]);
        string? matchedMask = null;
        if (user is null)
        {
            var member = session!.State.Channels
                .SelectMany(channel => channel.Members)
                .FirstOrDefault(member => new IrcNameComparer(session.State.CaseMapping).Equals(member.Nickname, input.Arguments[0]));
            if (member?.FullMask is not null)
            {
                var match = directory.Match(member.FullMask, session.State.CaseMapping);
                if (match.Conflict)
                {
                    return ValueTask.FromResult(CommandResult.Failure(
                        $"Hostmask conflict between: {string.Join(", ", match.Candidates.Select(candidate => candidate.Handle))}"));
                }

                user = match.User;
                matchedMask = match.Hostmask;
            }
        }

        return user is null
            ? ValueTask.FromResult(CommandResult.Failure("No matching user record."))
            : ValueTask.FromResult(CommandResult.Success(FormatUserRecord(user, matchedMask)));
    }

    private ValueTask<CommandResult> UserFindAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        if (!TryGetUserDirectory(out var session, out var directory, out var failure))
        {
            return ValueTask.FromResult(failure);
        }

        var channelName = input.Arguments.Count == 1 ? input.Arguments[0] : ActiveChannel();
        if (channelName is null || !session!.State.TryGetChannel(channelName, out var channel))
        {
            return ValueTask.FromResult(CommandResult.Failure("Usage: /ufind [channel]"));
        }

        var lines = channel!.Members.Select(member =>
        {
            var match = member.FullMask is null ? null : directory!.Match(member.FullMask, session.State.CaseMapping);
            return match?.Conflict == true
                ? $"{member.Nickname}: CONFLICT ({string.Join(", ", match.Candidates.Select(user => user.Handle))})"
                : match?.User is null ? null : $"{member.Nickname}: {match.User.Handle} via {match.Hostmask}";
        }).Where(line => line is not null).ToArray();
        return ValueTask.FromResult(CommandResult.Success(lines.Length == 0 ? "No visible members match user records." : string.Join(Environment.NewLine, lines!)));
    }

    private static string[] ParseBanScope(string scope)
    {
        var channels = scope.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (channels.Length == 0)
        {
            throw new ArgumentException("Specify a channel, a comma-separated list, or *.");
        }

        return channels;
    }

    private static string FormatBanScope(PolicyBan ban) =>
        ban.Channels.Contains("*") ? "all channels" : string.Join(", ", ban.Channels);

    private async ValueTask<CommandResult> AddPolicyBanAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserDirectory(out var session, out var directory, out var failure))
        {
            return failure;
        }

        if (input.Arguments.Count < 2)
        {
            return CommandResult.Failure("Usage: /addban <nick|hostmask> <channel[,channel...]|*> [reason]");
        }

        try
        {
            var (mask, _) = ResolveUserMask(session!, input.Arguments[0]);
            var channels = ParseBanScope(input.Arguments[1]);
            if (channels.Any(channel => channel != "*" && !session!.Features.IsChannel(channel)))
            {
                return CommandResult.Failure("Use valid channel names or *.");
            }

            var reason = input.Arguments.Count > 2 ? string.Join(' ', input.Arguments.Skip(2)) : null;
            var ban = directory!.AddPolicyBan(mask, channels, reason);
            SaveUserDirectory(directory);

            var networkSession = session!;
            foreach (var joined in networkSession.State.Channels.Where(channel =>
                PolicyAppliesToChannel(ban, channel.Name, networkSession.State.CaseMapping)))
            {
                bool CanEnforce() => CanEnforcePolicyBan(networkSession, joined, directory, ban);
                if (!CanEnforce()) continue;

                var targets = joined.Members
                    .Select(member => (member.Nickname, Member: member, Mask: member.FullMask))
                    .ToArray();

                if (!joined.Bans.Contains(ban.Mask, StringComparer.OrdinalIgnoreCase) &&
                    !await networkSession.SendAutomationIfAsync(
                        "MODE", [joined.Name, "+b", ban.Mask], CanEnforce, cancellationToken))
                {
                    continue;
                }

                foreach (var target in targets)
                {
                    await SendPolicyBanKickAsync(
                        networkSession, joined, directory, ban, target, cancellationToken);
                }
            }

            return CommandResult.Success($"Saved ban {ban.Mask} on {FormatBanScope(ban)}");
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return CommandResult.Failure(exception.Message);
        }
    }

    private bool CanEnforcePolicyBan(
        IrcNetworkSession session,
        ChannelState channel,
        NetworkUserDirectory directory,
        PolicyBan ban) =>
        session.State.TryGetChannel(channel.Name, out var currentChannel) &&
        ReferenceEquals(channel, currentChannel) &&
        channel.TryGetMember(session.CurrentNickname, out var self) &&
        HasOperatorPrivilege(session.Features, self!) &&
        ProfileFor(session)?.Id == directory.NetworkProfileId &&
        _userAndChannelPolicy.IsCurrentDirectory(directory) &&
        directory.PolicyBans.Any(saved => saved.Id == ban.Id);

    private ValueTask<bool> SendPolicyBanKickAsync(
        IrcNetworkSession session,
        ChannelState channel,
        NetworkUserDirectory directory,
        PolicyBan ban,
        (string Nickname, ChannelMemberState Member, string? Mask) target,
        CancellationToken cancellationToken)
    {
        var mapping = session.State.CaseMapping;
        if (target.Mask is not { } fullMask ||
            !NetworkUserDirectory.WildcardMatches(ban.Mask, fullMask, mapping))
        {
            return ValueTask.FromResult(false);
        }

        var comparer = new IrcNameComparer(mapping);
        bool CanWrite() =>
            CanEnforcePolicyBan(session, channel, directory, ban) &&
            !comparer.Equals(target.Nickname, session.CurrentNickname) &&
            channel.TryGetMember(target.Nickname, out var current) &&
            ReferenceEquals(target.Member, current) &&
            target.Member.FullMask == fullMask;

        if (!CanWrite()) return ValueTask.FromResult(false);

        var reason = ban.Reason.Length == 0 ? "Banned" : ban.Reason;
        if (reason.IndexOfAny(['\r', '\n', '\0']) >= 0 ||
            System.Text.Encoding.UTF8.GetByteCount($"KICK {channel.Name} {target.Nickname} :{reason}") >
                IrcLineFramer.MaximumPayloadBytes)
        {
            reason = "Banned";
        }

        return session.SendAutomationIfAsync(
            "KICK", [channel.Name, target.Nickname, reason], CanWrite, cancellationToken);
    }

    private ValueTask<CommandResult> RemovePolicyBanAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserDirectory(out _, out var directory, out var failure))
        {
            return ValueTask.FromResult(failure);
        }

        if (input.Arguments.Count != 2)
        {
            return ValueTask.FromResult(CommandResult.Failure("Usage: /remban <hostmask> <channel[,channel...]|*>"));
        }

        try
        {
            var channels = ParseBanScope(input.Arguments[1]);
            var removed = directory!.RemovePolicyBan(input.Arguments[0], channels);
            if (removed is null)
            {
                return ValueTask.FromResult(CommandResult.Failure("No matching ban."));
            }

            SaveUserDirectory(directory);
            return ValueTask.FromResult(CommandResult.Success(
                $"Removed ban {removed.Mask} on {FormatBanScope(removed)}"));
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return ValueTask.FromResult(CommandResult.Failure(exception.Message));
        }
    }

    private ValueTask<CommandResult> PolicyBansAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        var target = input.Arguments.Count == 0 ? null : input.Arguments[0];
        if (input.Arguments.Count > 1 || (target is not null && string.IsNullOrWhiteSpace(target)))
        {
            return ValueTask.FromResult(CommandResult.Failure("Usage: /bans [profile|channel]"));
        }

        var session = ActiveSession();
        var channel = target is not null &&
            (session?.Features.IsChannel(target) ?? (target[0] is '#' or '&' or '+' or '!'))
            ? target
            : null;

        if (target is null)
        {
            channel = ActiveChannel();
        }

        if (channel is not null &&
            (channel.Length < 2 || channel.IndexOfAny([' ', ',', '\a', '\r', '\n', '\0']) >= 0))
        {
            return ValueTask.FromResult(CommandResult.Failure($"'{channel}' is not a valid channel name."));
        }

        NetworkProfile? profile;
        if (target is not null && channel is null)
        {
            profile = _profileStore.Find(target);
            if (profile is null)
            {
                return ValueTask.FromResult(CommandResult.Failure($"No saved network profile matches '{target}'."));
            }
        }
        else
        {
            profile = session is null ? null : ProfileFor(session);
            if (profile is null)
            {
                return ValueTask.FromResult(CommandResult.Failure(
                    "No current network profile. Use /bans <profile>."));
            }
        }

        try
        {
            var directory = _userAndChannelPolicy.GetDirectory(
                profile.Id, () => _userDirectoryStore.Load(profile.Id));
            var bans = directory.PolicyBans;
            if (channel is not null)
            {
                var mapping = session!.State.CaseMapping;
                bans = bans.Where(ban => PolicyAppliesToChannel(ban, channel, mapping)).ToArray();
            }

            var scope = channel ?? profile.DisplayName;
            if (bans.Count == 0)
            {
                return ValueTask.FromResult(CommandResult.Success($"No saved bans for {scope}"));
            }

            var rows = bans.Select(ban => (IReadOnlyList<string>)new[]
            {
                ban.Mask,
                string.Join(',', ban.Channels),
                ban.Reason
            }).ToArray();

            return ValueTask.FromResult(CommandResult.Success(new PresentationBlock(
                $"Saved Bans: {scope}",
                Table: new PresentationTable(
                    ["Hostmask", "Channels", "Reason"],
                    rows,
                    PreserveColumns: new HashSet<int> { 0, 1 },
                    MaximumWidths:
                    [
                        PresentationTable.UnboundedWidth,
                        PresentationTable.UnboundedWidth,
                        PresentationTable.UnboundedWidth
                    ]))));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or
            InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return ValueTask.FromResult(CommandResult.Failure(exception.Message));
        }
    }

    private ValueTask<CommandResult> UserMassOpAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SetUserSelectedModeAsync('o', true, roles => roles.HasFlag(UserRole.OperatorEligible), cancellationToken);

    private ValueTask<CommandResult> UserMassDeopAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SetUserSelectedModeAsync('o', false, roles => !roles.HasFlag(UserRole.OperatorEligible), cancellationToken);

    private ValueTask<CommandResult> UserMassVoiceAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SetUserSelectedModeAsync('v', true, roles => roles.HasFlag(UserRole.VoiceEligible), cancellationToken);

    private ValueTask<CommandResult> UserMassDevoiceAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SetUserSelectedModeAsync('v', false, roles => !roles.HasFlag(UserRole.VoiceEligible), cancellationToken);

    private ValueTask<CommandResult> FilterKickAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        KickMatchingMembersAsync(input, matchNick: false, setBan: false, nonOperatorsOnly: false, cancellationToken);

    private ValueTask<CommandResult> FilterKickBanAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        KickMatchingMembersAsync(input, matchNick: false, setBan: true, nonOperatorsOnly: false, cancellationToken);

    private ValueTask<CommandResult> FindNickKickAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        KickMatchingMembersAsync(input, matchNick: true, setBan: false, nonOperatorsOnly: false, cancellationToken);

    private ValueTask<CommandResult> KickNonOperatorsAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        KickMatchingMembersAsync(input, matchNick: false, setBan: false, nonOperatorsOnly: true, cancellationToken);

    private async ValueTask<CommandResult> KickMatchingMembersAsync(
        CommandInput input,
        bool matchNick,
        bool setBan,
        bool nonOperatorsOnly,
        CancellationToken cancellationToken)
    {
        if (!TryGetOperatorChannel(out var session, out var channel, out var failure))
        {
            return failure;
        }

        if (!TryGetUserDirectory(out _, out var directory, out failure))
        {
            return failure;
        }

        string pattern;
        string? reason;
        if (nonOperatorsOnly)
        {
            pattern = "*";
            reason = ResolveKickMessage(string.IsNullOrWhiteSpace(input.RawArguments) ? null : input.RawArguments);
        }
        else
        {
            var targetPattern = CommandLineParser.ReadArgument(input.RawArguments, out var suppliedReason);
            if (targetPattern is null)
            {
                return CommandResult.Failure($"Usage: /{(setBan ? "filterkickban" : matchNick ? "findnickkick" : "filterkick")} <wildcard> [reason]");
            }

            pattern = targetPattern;
            reason = ResolveKickMessage(suppliedReason);
        }

        var comparer = new IrcNameComparer(session!.State.CaseMapping);
        var targets = channel!.Members.Where(member =>
        {
            if (comparer.Equals(member.Nickname, session.CurrentNickname) ||
                (nonOperatorsOnly && HasOperatorPrivilege(session.Features, member)))
            {
                return false;
            }

            var value = matchNick ? member.Nickname : member.FullMask;
            if (value is null || !NetworkUserDirectory.WildcardMatches(pattern, value, session.State.CaseMapping))
            {
                return false;
            }

            var match = member.FullMask is null ? null : directory!.Match(member.FullMask, session.State.CaseMapping);
            var roles = match?.User?.EffectiveRoles(channel.Name, session.State.CaseMapping) ?? UserRole.None;
            return match?.Conflict != true && !roles.HasFlag(UserRole.Protected);
        }).Select(member => member.Nickname).ToArray();

        if (targets.Length == 0)
        {
            return CommandResult.Success("No eligible channel members matched.");
        }

        if (setBan)
        {
            if (!pattern.Contains('!') || !pattern.Contains('@'))
            {
                return CommandResult.Failure("/filterkickban requires a nick!user@host wildcard mask.");
            }

            await session.SendAsync("MODE", [channel.Name, "+b", pattern], cancellationToken: cancellationToken);
        }

        foreach (var target in targets)
        {
            await session.SendAsync("KICK", [channel.Name, target, reason ?? target], IrcOutboundPriority.Bulk, cancellationToken);
        }

        return CommandResult.Success(
            $"Queued {targets.Length} kick(s) for matching non-friends in {channel.Name}.");
    }

    private ValueTask<CommandResult> CommonChannelsAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        if (input.Arguments.Count != 1 || string.IsNullOrWhiteSpace(input.Arguments[0]))
            return ValueTask.FromResult(CommandResult.Failure("Usage: /comchan <nick>"));

        var session = RequireSession(out var failure);
        if (session is null) return ValueTask.FromResult(failure);
        if (session.ConnectionState != IrcConnectionState.Online)
            return ValueTask.FromResult(CommandResult.Failure("Not connected to a server"));

        var nickname = input.Arguments[0];
        var ownNickname = session.CurrentNickname;
        var channels = session.State.Channels
            .Where(channel => channel.TryGetMember(ownNickname, out _) &&
                channel.TryGetMember(nickname, out _))
            .Select(channel => channel.Name)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var output = channels.Length == 0
            ? $"No common channels with {nickname}"
            : $"Common channels with {nickname}: {string.Join(' ', channels)}";
        return ValueTask.FromResult(CommandResult.Success(output));
    }

    private ValueTask<CommandResult> CommonOpAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        CommonMemberOperationAsync(input, op: true, ban: false, kick: false, cancellationToken);

    private ValueTask<CommandResult> CommonBanAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        CommonMemberOperationAsync(input, op: false, ban: true, kick: false, cancellationToken);

    private ValueTask<CommandResult> CommonKickAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        CommonMemberOperationAsync(input, op: false, ban: false, kick: true, cancellationToken);

    private ValueTask<CommandResult> CommonKickBanAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        CommonMemberOperationAsync(input, op: false, ban: true, kick: true, cancellationToken);

    private async ValueTask<CommandResult> CommonMemberOperationAsync(
        CommandInput input,
        bool op,
        bool ban,
        bool kick,
        CancellationToken cancellationToken)
    {
        var session = RequireSession(out var failure);
        if (session is null)
        {
            return failure;
        }

        var suppliedReason = string.Empty;
        var nickname = kick
            ? CommandLineParser.ReadArgument(input.RawArguments, out suppliedReason)
            : input.Arguments.FirstOrDefault();

        if (nickname is null)
        {
            return CommandResult.Failure($"Usage: /{(op ? "cop" : ban && kick ? "ckb" : ban ? "cban" : "ckick")} <nick>{(kick ? " [reason]" : string.Empty)}");
        }

        if (!TryGetUserDirectory(out _, out var directory, out failure))
        {
            return failure;
        }

        var reason = kick ? ResolveKickMessage(suppliedReason) : null;
        var eligible = session.State.Channels.Where(channel =>
            channel.TryGetMember(nickname, out _) &&
            channel.TryGetMember(session.CurrentNickname, out var self) &&
            HasOperatorPrivilege(session.Features, self!)).ToArray();
        var changed = 0;
        foreach (var channel in eligible)
        {
            channel.TryGetMember(nickname, out var member);
            if (!op)
            {
                if (member!.FullMask is null)
                {
                    continue;
                }

                var match = directory!.Match(member.FullMask, session.State.CaseMapping);
                var roles = match.User?.EffectiveRoles(channel.Name, session.State.CaseMapping) ?? UserRole.None;
                if (match.Conflict || roles.HasFlag(UserRole.Protected))
                {
                    continue;
                }
            }

            if (op)
            {
                if (!member!.PrefixModes.Contains('o'))
                {
                    await session.SendAsync("MODE", [channel.Name, "+o", member.Nickname], cancellationToken: cancellationToken);
                    changed++;
                }
                continue;
            }

            if (ban)
            {
                if (string.IsNullOrWhiteSpace(member!.Host))
                {
                    continue;
                }

                await session.SendAsync("MODE", [channel.Name, "+b", BanmaskFormatter.Create(member, _preferences.BanmaskStyle)], cancellationToken: cancellationToken);
                if (!kick && member.PrefixModes.Contains('o'))
                {
                    await session.SendAsync("MODE", [channel.Name, "-o", member.Nickname], cancellationToken: cancellationToken);
                }
            }

            if (kick)
            {
                await session.SendAsync("KICK", [channel.Name, member!.Nickname, reason ?? member!.Nickname], IrcOutboundPriority.Bulk, cancellationToken);
            }
            changed++;
        }

        return CommandResult.Success(
            $"Applied the common-channel operation in {changed} eligible channel(s).");
    }

    private async ValueTask<CommandResult> MassInviteAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        var session = RequireSession(out var failure);
        var sourceName = ActiveChannel();
        if (session is null || sourceName is null || input.Arguments.Count != 1 ||
            !session.State.TryGetChannel(sourceName, out var source) ||
            !session.State.TryGetChannel(input.Arguments[0], out var target))
        {
            return session is null ? failure : CommandResult.Failure("Usage from a joined channel: /massinvite <other-joined-channel>");
        }

        if (!target!.TryGetMember(session.CurrentNickname, out var self) || !HasOperatorPrivilege(session.Features, self!))
        {
            return CommandResult.Failure($"You must be an operator in {target.Name}.");
        }

        var comparer = new IrcNameComparer(session.State.CaseMapping);
        var targets = source!.Members
            .Where(member => !comparer.Equals(member.Nickname, session.CurrentNickname))
            .Where(member => !target.TryGetMember(member.Nickname, out _))
            .Select(member => member.Nickname)
            .ToArray();
        foreach (var nickname in targets)
        {
            await session.SendAsync("INVITE", [nickname, target.Name], IrcOutboundPriority.Bulk, cancellationToken);
        }

        return CommandResult.Success($"Queued {targets.Length} invite(s) from {source.Name} to {target.Name}.");
    }

    private async ValueTask<CommandResult> InviteAllAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        var session = RequireSession(out var failure);
        if (session is null)
        {
            return failure;
        }

        if (input.Arguments.Count != 1)
        {
            return CommandResult.Failure("Usage: /inviteall <nick>");
        }

        var nickname = input.Arguments[0];
        var channels = session.State.Channels.Where(channel =>
            !channel.TryGetMember(nickname, out _) &&
            channel.TryGetMember(session.CurrentNickname, out var self) &&
            HasOperatorPrivilege(session.Features, self!)).ToArray();
        foreach (var channel in channels)
        {
            await session.SendAsync("INVITE", [nickname, channel.Name], IrcOutboundPriority.Bulk, cancellationToken);
        }

        return CommandResult.Success($"Queued invites for {nickname} to {channels.Length} channel(s).");
    }

    private ValueTask<CommandResult> OperatorWallAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SendOperatorWallAsync(input.RawArguments, notice: true, cancellationToken);

    private ValueTask<CommandResult> OperatorWallMessageAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SendOperatorWallAsync(input.RawArguments, notice: false, cancellationToken);

    private ValueTask<CommandResult> VoiceNoticeAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SendMemberGroupAsync(input.RawArguments, "voicenotice", notice: true,
            (session, member, _) => member.PrefixModes.Contains('v') || HasOperatorPrivilege(session.Features, member), cancellationToken);

    private ValueTask<CommandResult> VoiceMessageAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SendMemberGroupAsync(input.RawArguments, "voicemsg", notice: false,
            (session, member, _) => member.PrefixModes.Contains('v') || HasOperatorPrivilege(session.Features, member), cancellationToken);

    private ValueTask<CommandResult> NonOperatorNoticeAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SendMemberGroupAsync(input.RawArguments, "nonopnotice", notice: true,
            (session, member, _) => !HasOperatorPrivilege(session.Features, member), cancellationToken);

    private ValueTask<CommandResult> NonOperatorMessageAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SendMemberGroupAsync(input.RawArguments, "nonopmsg", notice: false,
            (session, member, _) => !HasOperatorPrivilege(session.Features, member), cancellationToken);

    private ValueTask<CommandResult> UserWallAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SendMemberGroupAsync(input.RawArguments, "userwall", notice: true,
            (session, member, directory) =>
            {
                if (!HasOperatorPrivilege(session.Features, member))
                {
                    return false;
                }

                var match = member.FullMask is null ? null : directory.Match(member.FullMask, session.State.CaseMapping);
                var roles = match?.User?.EffectiveRoles(ActiveChannel(), session.State.CaseMapping) ?? UserRole.None;
                return match?.Conflict != true && !roles.HasFlag(UserRole.Bot);
            }, cancellationToken);

    private async ValueTask<CommandResult> SendMemberGroupAsync(
        string text,
        string command,
        bool notice,
        Func<IrcNetworkSession, ChannelMemberState, NetworkUserDirectory, bool> predicate,
        CancellationToken cancellationToken)
    {
        var session = RequireSession(out var failure);
        var channelName = ActiveChannel();
        if (session is null || channelName is null || !session.State.TryGetChannel(channelName, out var channel))
        {
            return session is null ? failure : CommandResult.Failure("This command requires an active joined channel.");
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return CommandResult.Failure($"Usage: /{command} <message>");
        }

        if (!channel!.NamesSynchronized)
        {
            return CommandResult.Failure("The channel member list is not ready yet. Try again shortly.");
        }

        if (!TryGetUserDirectory(out _, out var directory, out failure))
        {
            return failure;
        }

        var comparer = new IrcNameComparer(session.State.CaseMapping);
        var targets = channel.Members
            .Where(member => !comparer.Equals(member.Nickname, session.CurrentNickname))
            .Where(member => predicate(session, member, directory!))
            .Select(member => member.Nickname)
            .ToArray();
        foreach (var target in targets)
        {
            await session.SendAsync(
                notice ? "NOTICE" : "PRIVMSG",
                [target, text],
                IrcOutboundPriority.Bulk,
                cancellationToken);
        }

        return CommandResult.Success($"Sent {(notice ? "notices" : "messages")} to {targets.Length} member(s) in {channel.Name}.");
    }

    private async ValueTask<CommandResult> SendOperatorWallAsync(string text, bool notice, CancellationToken cancellationToken)
    {
        var session = RequireSession(out var failure);
        var channelName = ActiveChannel();
        if (session is null || channelName is null || !session.State.TryGetChannel(channelName, out var channel))
        {
            return session is null ? failure : CommandResult.Failure("This command requires an active joined channel.");
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return CommandResult.Failure($"Usage: /{(notice ? "wall" : "wallmsg")} <message>");
        }

        if (!channel!.NamesSynchronized)
        {
            return CommandResult.Failure("The channel member list is not ready yet. Try again shortly.");
        }

        var comparer = new IrcNameComparer(session.State.CaseMapping);
        var targets = channel.Members
            .Where(member => HasOperatorPrivilege(session.Features, member))
            .Where(member => !comparer.Equals(member.Nickname, session.CurrentNickname))
            .Select(member => member.Nickname)
            .ToArray();
        foreach (var target in targets)
        {
            await session.SendAsync(
                notice ? "NOTICE" : "PRIVMSG",
                [target, text],
                IrcOutboundPriority.Bulk,
                cancellationToken);
        }

        return CommandResult.Success($"Sent {(notice ? "notice" : "message")} wall to {targets.Length} operator(s) in {channel.Name}.");
    }

    private async ValueTask<CommandResult> SetUserSelectedModeAsync(
        char mode,
        bool adding,
        Func<UserRole, bool> rolePredicate,
        CancellationToken cancellationToken)
    {
        if (!TryGetOperatorChannel(out var session, out var channel, out var failure))
        {
            return failure;
        }

        if (!TryGetUserDirectory(out _, out var directory, out failure))
        {
            return failure;
        }

        var comparer = new IrcNameComparer(session!.State.CaseMapping);
        var targets = channel!.Members.Where(member =>
        {
            if (comparer.Equals(member.Nickname, session.CurrentNickname) || member.FullMask is null)
            {
                return false;
            }

            var match = directory!.Match(member.FullMask, session.State.CaseMapping);
            var roles = match.User?.EffectiveRoles(channel.Name, session.State.CaseMapping) ?? UserRole.None;
            var currentlySet = member.PrefixModes.Contains(mode);
            return !match.Conflict && rolePredicate(roles) && (adding ? !currentlySet : currentlySet);
        }).Select(member => member.Nickname).ToArray();
        return await SendModeBatchesAsync(session, channel, mode, adding, targets, cancellationToken);
    }

    private bool TryGetUserDirectory(
        out IrcNetworkSession? session,
        out NetworkUserDirectory? directory,
        out CommandResult failure)
    {
        session = ActiveSession();
        directory = null;
        if (session is null)
        {
            failure = CommandResult.Failure("Not connected. Use /server first.");
            return false;
        }

        var profile = ProfileFor(session);
        if (profile is null)
        {
            failure = CommandResult.Failure(
                "User directory commands require a saved network profile. Set one up with /network add <name> <host> [port] [--tls], then connect with /server <name>.");
            return false;
        }

        try
        {
            directory = _userAndChannelPolicy
                .GetDirectory(profile.Id, () => _userDirectoryStore.Load(profile.Id))
                .DeepCopy();

            failure = CommandResult.Success();
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            failure = CommandResult.Failure(exception.Message);
            return false;
        }
    }

    private bool TryGetIgnoreDirectory(
        out IrcNetworkSession? session,
        out NetworkUserDirectory? directory,
        out bool persistent,
        out CommandResult failure)
    {
        session = ActiveSession();
        if (session is not null && ProfileFor(session) is null)
        {
            directory = _userAndChannelPolicy.GetSessionIgnoreDirectory(session.State.Id);
            persistent = false;
            failure = CommandResult.Success();
            return true;
        }

        persistent = true;
        return TryGetUserDirectory(out session, out directory, out failure);
    }

    private void SaveUserDirectory(NetworkUserDirectory directory)
    {
        _userDirectoryStore.Save(directory);
        _userAndChannelPolicy.ReplaceDirectory(directory);
    }

    private static (string Mask, string? Derivation) ResolveUserMask(IrcNetworkSession session, string maskOrNickname)
    {
        if (maskOrNickname.Contains('!') && maskOrNickname.Contains('@'))
        {
            return (maskOrNickname, null);
        }

        var comparer = new IrcNameComparer(session.State.CaseMapping);
        var members = session.State.Channels
            .SelectMany(channel => channel.Members)
            .Where(member => comparer.Equals(member.Nickname, maskOrNickname))
            .GroupBy(member => member.FullMask, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
        if (members.Length != 1 || members[0].Username is null || members[0].Host is null)
        {
            throw new InvalidOperationException(
                $"Cannot determine a hostmask for '{maskOrNickname}'. Specify nick!user@host.");
        }

        return ($"*!{members[0].Username}@{members[0].Host}", $"Derived from {members[0].FullMask}.");
    }

    private static PresentationBlock FormatUserRecord(UserRecord user, string? matchedMask)
    {
        var fields = new List<PresentationField>
        {
            new("Hostmasks", user.Hostmasks.Count == 0 ? "none" : string.Join(", ", user.Hostmasks)),
            new("Flags", UserRoleParser.FormatFlags(user.Roles))
        };
        if (user.ChannelRoles.Count > 0)
        {
            fields.Add(new PresentationField("Channels", string.Join(", ", user.ChannelRoles
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => $"{pair.Key}: {UserRoleParser.FormatFlags(pair.Value)}"))));
        }
        if (user.RememberedSdccCertificate is { } certificate)
        {
            var subject = TerminalTextSanitizer.Sanitize(certificate.Subject);
            fields.Add(new PresentationField(
                "SDCC certificate", string.IsNullOrWhiteSpace(subject) ? "no subject" : subject));
            fields.Add(new PresentationField("Expires", $"{certificate.ValidUntil:u}"));
            fields.Add(new PresentationField("SHA-256", FormatTlsFingerprint(certificate.Sha256Fingerprint)));
        }
        else if (user.Roles.HasFlag(UserRole.Sdcc))
        {
            fields.Add(new PresentationField("SDCC certificate", "none"));
        }
        if (user.Comment.Length > 0) fields.Add(new PresentationField("Infoline", user.Comment));
        if (user.ChannelComments.Count > 0)
        {
            fields.Add(new PresentationField(
                "Channel infolines",
                string.Join(", ", user.ChannelComments
                    .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(pair => $"{pair.Key}: {pair.Value}"))));
        }
        if (matchedMask is not null) fields.Add(new PresentationField("Matched", matchedMask));
        return new PresentationBlock("UWHOIS:", fields, TitleHighlight: user.Handle);
    }

    internal static IReadOnlyList<IReadOnlyList<string>> UserRows(
        UserRecord user,
        IReadOnlyList<string> visibleFullMasks,
        IrcCaseMapping mapping)
    {
        var masks = user.Hostmasks
            .OrderByDescending(mask => visibleFullMasks.Any(fullMask =>
                NetworkUserDirectory.WildcardMatches(mask, fullMask, mapping)))
            .ThenBy(mask => mask, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (masks.Length == 0) masks = ["none"];

        var channels = user.ChannelRoles.Count == 0
            ? "none"
            : string.Join(", ", user.ChannelRoles
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => $"{pair.Key}: {UserRoleParser.FormatFlags(pair.Value)}"));
        return masks.Select((mask, index) => (IReadOnlyList<string>)(index == 0
            ? [user.Handle, mask, UserRoleParser.FormatFlags(user.Roles), channels]
            : [string.Empty, mask, string.Empty, string.Empty])).ToArray();
    }

}
