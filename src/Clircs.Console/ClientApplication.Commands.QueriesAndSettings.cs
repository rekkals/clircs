using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Clircs.Commands;
using Clircs.Dcc;
using Clircs.Networking;
using Clircs.Protocol;
using Clircs.Scripting;
using Clircs.Sessions;
using Clircs.State;
using Clircs.Transport;

namespace Clircs.ConsoleClient;

// Owns IRC queries, settings, themes, scripts, and debug commands.
internal sealed partial class ClientApplication
{
    private ValueTask<CommandResult> NamesAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        var arguments = input.Arguments.Count == 0 && ActiveChannel() is { } channel
            ? [channel]
            : input.Arguments;

        return SendNamesAsync(arguments, cancellationToken);
    }

    private ValueTask<CommandResult> WhoAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SendWhoAsync(input.Arguments.Count == 0 && ActiveChannel() is { } channel ? [channel] : input.Arguments, cancellationToken);

    private ValueTask<CommandResult> IrcOpsAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        const string usage = "Usage: /ircops [channel]";
        if (input.Arguments.Count > 1)
        {
            return ValueTask.FromResult(CommandResult.Failure(usage));
        }

        var session = RequireSession(out var failure);
        if (session is null) return ValueTask.FromResult(failure);

        var channelName = input.Arguments.Count == 1
            ? input.Arguments[0]
            : ActiveChannel();
        if (string.IsNullOrWhiteSpace(channelName) ||
            !session.Features.IsChannel(channelName))
        {
            return ValueTask.FromResult(CommandResult.Failure(usage));
        }

        return SendWhoAsync([channelName], cancellationToken, operatorsOnly: true);
    }

    private async ValueTask<CommandResult> ClonesAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        if (input.Arguments.Count > 1)
            return CommandResult.Failure("Usage: /clones [channel]");
        var session = RequireSession(out var failure);
        if (session is null) return failure;
        var channelName = input.Arguments.Count == 1 ? input.Arguments[0] : ActiveChannel();
        if (string.IsNullOrWhiteSpace(channelName) || !session.Features.IsChannel(channelName))
            return CommandResult.Failure("Usage: /clones [channel]");
        if (!session.State.TryGetChannel(channelName, out var channel))
            return CommandResult.Failure($"You are not joined to {channelName}.");

        try
        {
            await RefreshCloneDataAsync(session, channel!, cancellationToken);
            return ClonePresentation(channel!);
        }
        catch (TimeoutException)
        {
            return CommandResult.Failure($"Clone scan for {channelName} timed out.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            return CommandResult.Failure($"Clone scan failed: {exception.Message}");
        }
    }

    private ValueTask<CommandResult> WhoisAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SendWhoisAsync(input.Arguments, includeIdle: false, cancellationToken);

    private ValueTask<CommandResult> IdleWhoisAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SendWhoisAsync(input.Arguments, includeIdle: true, cancellationToken);

    private ValueTask<CommandResult> WhowasAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SendRoutedSimpleAsync("WHOWAS", "whowas", input.Arguments, "Usage: /whowas <nick> [count]", cancellationToken);

    private ValueTask<CommandResult> MotdAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SendSimpleAsync("MOTD", input.Arguments, null, cancellationToken, allowEmpty: true);

    private ValueTask<CommandResult> LinksAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SendRoutedSimpleAsync("LINKS", "links", input.Arguments, "Usage: /links [server-mask]", cancellationToken, allowEmpty: true);

    private ValueTask<CommandResult> StatsAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        if (input.Arguments.Count is < 1 or > 2 ||
            input.Arguments[0].Length != 1)
        {
            return ValueTask.FromResult(
                CommandResult.Failure("Usage: /stats <selector> [server]"));
        }

        return SendSimpleAsync(
            "STATS",
            input.Arguments,
            "Usage: /stats <selector> [server]",
            cancellationToken);
    }

    private ValueTask<CommandResult> ListAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken) =>
        SendRoutedSimpleAsync("LIST", "list", input.Arguments, "Usage: /list [filters]", cancellationToken, allowEmpty: true);

    private ValueTask<CommandResult> DnsAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        if (input.Arguments.Count != 1)
        {
            return ValueTask.FromResult(CommandResult.Failure("Usage: /dns <nick|hostname|IP>"));
        }

        var requested = input.Arguments[0].Trim();
        var session = context.NetworkSessionId is { } sessionId ? FindSession(sessionId) : null;
        var target = session is null
            ? requested
            : ResolveDnsLookupTarget(session.State, requested);
        if (session is not null)
        {
            StartSessionWork(
                session,
                $"DNS lookup for {target}",
                () => ResolveDnsAsync(context, session, target, SessionWorkToken(session)));
        }
        else
        {
            _applicationWork.TryStart(
                $"DNS lookup for {target}",
                () => ResolveDnsAsync(context, null, target, _applicationWork.Token),
                LogUnexpectedApplicationWorkFailure);
        }

        return ValueTask.FromResult(CommandResult.Success());
    }

    private async Task ResolveDnsAsync(
        CommandContext context,
        IrcNetworkSession? session,
        string target,
        CancellationToken cancellationToken)
    {
        string text;
        try
        {
            var entry = await Dns.GetHostEntryAsync(target, cancellationToken).ConfigureAwait(false);
            text = DnsResultText(target, entry);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception) when (
            exception is SocketException or ArgumentException or InvalidOperationException)
        {
            text = $"Unable to resolve {target}";
        }

        if (session is not null && context.BufferId is { } bufferId)
        {
            OnSessionEvent(new SessionEvent(
                session.State.Id,
                bufferId,
                SessionEventKind.ChannelSync,
                text,
                DateTimeOffset.Now,
                new Dictionary<string, string?>
                {
                    ["outputFamily"] = "dns"
                }));
            return;
        }

        DisplayCommandResult(CommandResult.Success(text), context);
    }

    internal static string ResolveDnsLookupTarget(NetworkSessionState state, string requested)
    {
        var comparer = new IrcNameComparer(state.CaseMapping);
        var hosts = state.Channels
            .SelectMany(channel => channel.Members)
            .Where(member => comparer.Equals(member.Nickname, requested))
            .Select(member => member.Host)
            .Where(host => !string.IsNullOrWhiteSpace(host))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return hosts.Length == 1 ? hosts[0]! : requested;
    }

    internal static string DnsResultText(string requested, IPHostEntry entry)
    {
        string result;
        if (IPAddress.TryParse(requested, out _))
        {
            result = entry.HostName;
        }
        else
        {
            result = string.Join(", ", entry.AddressList
                .Distinct()
                .Select(address => address.ToString()));
        }
        return string.IsNullOrWhiteSpace(result)
            ? $"Unable to resolve {requested}"
            : $"DNS: Resolved {requested} to {result}";
    }

    private ValueTask<CommandResult> SetAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        var settingName = CommandLineParser.ReadArgument(input.RawArguments, out var settingTail);
        if (string.Equals(settingName, "highlight", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(CommandLineParser.ReadArgument(settingTail, out var expression), "regex",
                StringComparison.OrdinalIgnoreCase))
        {
            input = input with { Arguments = ["highlight", "regex", expression] };
        }
        else
        {
            input = (CommandInput)CommandLineParser.Parse($"/set {input.RawArguments}");
        }

        if (input.Arguments.Count == 0)
        {
            var fields = new List<PresentationField>
            {
                new("nickname", _preferences.Nickname),
                new("altnick", _preferences.AlternateNickname),
                new("username", _preferences.Username),
                new("realname", _preferences.RealName),
                new("usermodes", _preferences.UserModes.Length == 0 ? "not set" : _preferences.UserModes),

                new("awaymsg", _preferences.AwayMessage),
                new("kickmsg", _preferences.DefaultKickMessage ?? "random"),
                new("quitmsg", _preferences.DefaultQuitMessage ?? "default"),

                new("banmask", BanmaskFormatter.Name(_preferences.BanmaskStyle)),
                new("showhosts", _preferences.ShowHosts ? "on" : "off"),
                new("stripcodes", _preferences.StripCodes ? "on" : "off"),
                new("clonedetect", _preferences.CloneDetection ? "on" : "off"),
                new("kickrejoin", _preferences.AutoRejoinOnKick ? "on" : "off"),
                new("datechange", _preferences.DateChange ? "on" : "off"),
                new("highlight", HighlightSettingValue),
                new("awaylog", _preferences.AwayLogging ? "on" : "off"),
                new("startup", _preferences.Startup ? "on" : "off"),
                new("floodcontrol", _preferences.FloodControl ? "on" : "off"),

                new("reconnect.network", _preferences.NetworkReconnect ? "on" : "off"),
                new("reconnect.kill", _preferences.KillReconnect ? "on" : "off"),
                new("reconnect.limit", _preferences.ReconnectLimit.ToString(CultureInfo.InvariantCulture)),

                new("onjoin.users", _preferences.OnJoinUsers ? "on" : "off"),
                new("onjoin.topic", _preferences.OnJoinTopic ? "on" : "off"),
                new("onjoin.created", _preferences.OnJoinCreated ? "on" : "off"),
                new("onjoin.modes", _preferences.OnJoinModes ? "on" : "off"),
                new("onjoin.sync", _preferences.OnJoinSync ? "on" : "off"),

                new("status.lagmeter", _preferences.LagMeter ? "on" : "off"),
                new("status.tls", _preferences.StatusTls ? "on" : "off"),
                new("status.bouncer", _preferences.StatusBouncer ? "on" : "off"),
                new("status.chanmodes", _preferences.StatusChannelModes ? "on" : "off"),
                new("status.usermodes", _preferences.StatusUserModes ? "on" : "off"),
                new("status.totals", _preferences.StatusTotals ? "on" : "off"),

                new("dcc.address", _preferences.DccAddress),
                new("dcc.ports", _preferences.DccPorts.ToString()),
                new("dcc.downloads", _preferences.DccDownloads),
                new("xdcc.auto", _preferences.XdccAuto ? "on" : "off"),
                new("auth.schat", _preferences.AuthSchat ? "on" : "off"),
                new("auth.ssend", _preferences.AuthSsend ? "on" : "off")
            };
            fields.AddRange(OutputRoutingCoordinator.SettingOrder
                .Where(_outputRouting.Supports)
                .Select(key => new PresentationField(
                    $"{key}.display",
                    FormatOutputDestination(_outputRouting.DestinationFor(key)))));
            return ValueTask.FromResult(CommandResult.Success(
                new PresentationBlock("Client Settings", fields, AutoFieldColumns: true)));
        }

        var requestedSetting = input.Arguments[0];
        var setting = requestedSetting.ToLowerInvariant();
        if (input.Arguments.Count == 1)
        {
            if (CurrentSettingValue(setting) is { } currentValue)
            {
                return ValueTask.FromResult(CommandResult.Success(
                    $"{setting} is {currentValue}."));
            }

            return ValueTask.FromResult(CommandResult.Failure(
                "Usage: /set [setting [value]]. Use /help set for the available settings."));
        }

        var value = input.RawArguments[(input.RawArguments.IndexOf(' ') + 1)..];
        var clearingUserModes = setting == "usermodes" &&
            input.Arguments.Count == 2 &&
            input.Arguments[1].Equals("none", StringComparison.OrdinalIgnoreCase);
        if (setting is "awaymsg" or "kickmsg" or "quitmsg")
        {
            value = TerminalTextSanitizer.Sanitize(value).Trim();
            if (value.Equals("random", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                value = value.ToLowerInvariant();
            }
        }
        var previousSettings = CaptureAppearanceSettings();
        switch (setting)
        {
            case "nickname":
                _preferences.Nickname = value;
                break;
            case "altnick":
                _preferences.AlternateNickname = value;
                break;
            case "username":
                _preferences.Username = value;
                break;
            case "realname":
                _preferences.RealName = value;
                break;
            case "usermodes":
                try
                {
                    _preferences.UserModes = NetworkProfile.NormalizeUserModes(
                        clearingUserModes ? string.Empty : value);
                }
                catch (ArgumentException exception)
                {
                    return ValueTask.FromResult(CommandResult.Failure(exception.Message));
                }
                break;
            case "awaymsg":
                _preferences.AwayMessage = value;
                break;
            case "kickmsg":
            case "quitmsg":
                if (value.Length > 300)
                {
                    return ValueTask.FromResult(CommandResult.Failure(
                        "A default message cannot exceed 300 characters."));
                }

                if (setting == "kickmsg")
                {
                    _preferences.DefaultKickMessage = value;
                }
                else
                {
                    _preferences.DefaultQuitMessage = value;
                }
                break;
            case "banmask":
                if (!BanmaskFormatter.TryParse(value, out var requestedBanmask))
                {
                    return ValueTask.FromResult(CommandResult.Failure(
                        "banmask must be nick, host, userhost, full, or wildcard."));
                }
                _preferences.BanmaskStyle = requestedBanmask;
                value = BanmaskFormatter.Name(_preferences.BanmaskStyle);
                break;
            case "highlight":
                if (input.Arguments[1].Equals("regex", StringComparison.OrdinalIgnoreCase))
                {
                    var pattern = input.Arguments[2];
                    if (pattern.Length == 0)
                    {
                        return ValueTask.FromResult(CommandResult.Success(
                            _preferences.HighlightRegex is { } regex
                                ? $"Highlight regex is {TerminalTextSanitizer.Sanitize(regex.ToString())}"
                                : $"No regex set (highlight is {HighlightSettingValue})."));
                    }

                    try
                    {
                        _preferences.HighlightRegex = AppearanceSettings.CreateHighlightRegex(pattern);
                    }
                    catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
                    {
                        return ValueTask.FromResult(CommandResult.Failure(
                            $"Cannot set highlight regex: {TerminalTextSanitizer.Sanitize(exception.Message)}"));
                    }

                    value = "regex";
                    break;
                }

                if (!TryParseOnOff(value, out var highlightNickname))
                {
                    return ValueTask.FromResult(CommandResult.Failure("Usage: /set highlight [on|off|regex [expression]]"));
                }

                _preferences.HighlightNickname = highlightNickname;
                _preferences.HighlightRegex = null;
                break;
            case "awaylog":
                if (!TryParseOnOff(value, out var awayLogging))
                {
                    return ValueTask.FromResult(CommandResult.Failure(
                        "awaylog must be on or off."));
                }
                _preferences.AwayLogging = awayLogging;
                break;
            case "status.lagmeter":
            case "status.tls":
            case "status.bouncer":
            case "status.chanmodes":
            case "status.usermodes":
            case "status.totals":
                if (!TryParseOnOff(value, out var statusEnabled))
                {
                    return ValueTask.FromResult(CommandResult.Failure(
                        $"{setting} must be on or off."));
                }
                switch (setting)
                {
                    case "status.lagmeter":
                        _preferences.LagMeter = statusEnabled;
                        break;
                    case "status.tls":
                        _preferences.StatusTls = statusEnabled;
                        break;
                    case "status.bouncer":
                        _preferences.StatusBouncer = statusEnabled;
                        break;
                    case "status.chanmodes":
                        _preferences.StatusChannelModes = statusEnabled;
                        break;
                    case "status.usermodes":
                        _preferences.StatusUserModes = statusEnabled;
                        break;
                    case "status.totals":
                        _preferences.StatusTotals = statusEnabled;
                        break;
                }
                break;
            case "startup":
                if (!TryParseOnOff(value, out var startup))
                {
                    return ValueTask.FromResult(CommandResult.Failure("startup must be on or off."));
                }
                _preferences.Startup = startup;
                break;
            case "datechange":
                if (!TryParseOnOff(value, out var dateChange))
                {
                    return ValueTask.FromResult(CommandResult.Failure("datechange must be on or off."));
                }
                _preferences.DateChange = dateChange;
                break;
            case "clonedetect":
                if (!TryParseOnOff(value, out var cloneDetection))
                {
                    return ValueTask.FromResult(CommandResult.Failure("clonedetect must be on or off."));
                }
                _preferences.CloneDetection = cloneDetection;
                break;
            case "onjoin.users":
            case "onjoin.topic":
            case "onjoin.created":
            case "onjoin.modes":
            case "onjoin.sync":
                if (!TryParseOnOff(value, out var onJoinEnabled))
                {
                    return ValueTask.FromResult(CommandResult.Failure(
                        $"{setting} must be on or off."));
                }
                switch (setting)
                {
                    case "onjoin.users":
                        _preferences.OnJoinUsers = onJoinEnabled;
                        break;
                    case "onjoin.topic":
                        _preferences.OnJoinTopic = onJoinEnabled;
                        break;
                    case "onjoin.created":
                        _preferences.OnJoinCreated = onJoinEnabled;
                        break;
                    case "onjoin.modes":
                        _preferences.OnJoinModes = onJoinEnabled;
                        break;
                    case "onjoin.sync":
                        _preferences.OnJoinSync = onJoinEnabled;
                        break;
                }
                break;
            case "kickrejoin":
                if (!TryParseOnOff(value, out var autoRejoin))
                {
                    return ValueTask.FromResult(CommandResult.Failure("kickrejoin must be on or off."));
                }
                _preferences.AutoRejoinOnKick = autoRejoin;
                break;
            case "reconnect.network":
                if (!TryParseOnOff(value, out var networkReconnect))
                {
                    return ValueTask.FromResult(CommandResult.Failure("reconnect.network must be on or off."));
                }
                _preferences.NetworkReconnect = networkReconnect;
                break;
            case "reconnect.kill":
                if (!TryParseOnOff(value, out var killReconnect))
                {
                    return ValueTask.FromResult(CommandResult.Failure("reconnect.kill must be on or off."));
                }
                _preferences.KillReconnect = killReconnect;
                break;
            case "reconnect.limit":
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var reconnectLimit) ||
                    reconnectLimit < 0)
                {
                    return ValueTask.FromResult(CommandResult.Failure(
                        "reconnect.limit must be a nonnegative whole number."));
                }
                _preferences.ReconnectLimit = reconnectLimit;
                break;
            case "floodcontrol":
                if (!TryParseOnOff(value, out var floodControl))
                {
                    return ValueTask.FromResult(CommandResult.Failure("floodcontrol must be on or off."));
                }

                _preferences.FloodControl = floodControl;
                value = floodControl ? "on" : "off";
                break;
            case "dcc.address":
                if (!IsValidDccAddressSetting(value))
                {
                    return ValueTask.FromResult(CommandResult.Failure(
                        "dcc.address must be auto, an IPv4 or IPv6 address, or a hostname without spaces."));
                }
                _preferences.DccAddress = value.Equals("auto", StringComparison.OrdinalIgnoreCase)
                    ? "auto"
                    : value.ToLowerInvariant();
                value = _preferences.DccAddress;
                break;
            case "dcc.ports":
                if (!DccPortRange.TryParse(value, out var dccPorts))
                {
                    return ValueTask.FromResult(CommandResult.Failure(
                        "dcc.ports must be random, one port, or a range such as 50000-50009."));
                }
                _preferences.DccPorts = dccPorts;
                value = _preferences.DccPorts.ToString();
                break;
            case "dcc.downloads":
                try
                {
                    var expanded = Environment.ExpandEnvironmentVariables(value.Trim());
                    if (string.IsNullOrWhiteSpace(expanded) || expanded.IndexOfAny(['\r', '\n', '\0']) >= 0)
                    {
                        throw new ArgumentException("The download folder is empty or invalid.");
                    }
                    _preferences.DccDownloads = Path.GetFullPath(expanded);
                    value = _preferences.DccDownloads;
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    return ValueTask.FromResult(CommandResult.Failure($"dcc.downloads is invalid: {exception.Message}"));
                }
                break;
            case "xdcc.auto":
                if (!TryParseOnOff(value, out var xdccAuto))
                {
                    return ValueTask.FromResult(CommandResult.Failure(
                        "xdcc.auto must be on or off."));
                }

                _preferences.XdccAuto = xdccAuto;
                value = xdccAuto ? "on" : "off";
                break;
            case "auth.schat":
            case "auth.ssend":
                if (!TryParseOnOff(value, out var requireCertificate))
                {
                    return ValueTask.FromResult(CommandResult.Failure($"{setting} must be on or off."));
                }

                if (setting == "auth.schat")
                {
                    _preferences.AuthSchat = requireCertificate;
                }
                else
                {
                    _preferences.AuthSsend = requireCertificate;
                }

                value = requireCertificate ? "on" : "off";
                break;
            case "who.display":
            case "whois.display":
            case "whowas.display":
            case "names.display":
            case "ctcp.display":
            case "notice.display":
            case "snotice.display":
            case "notify.display":
            case "wallops.display":
            case "invite.display":
            case "links.display":
            case "list.display":
            case "dcc.display":
            case "callerid.display":
                if (!TryParseOutputDestination(value, out var destination))
                {
                    return ValueTask.FromResult(CommandResult.Failure(
                        $"{setting} must be active, status, or window."));
                }

                _outputRouting.TrySetDestination(
                    setting[..^".display".Length],
                    destination);
                break;
            case "showhosts":
                if (!TryParseOnOff(value, out var showHosts))
                {
                    return ValueTask.FromResult(CommandResult.Failure("showhosts must be on or off."));
                }

                _preferences.ShowHosts = showHosts;
                _presenter.SetShowHosts(showHosts);
                value = showHosts ? "on" : "off";
                break;
            case "stripcodes":
                if (!TryParseOnOff(value, out var stripCodes))
                {
                    return ValueTask.FromResult(CommandResult.Failure("stripcodes must be on or off."));
                }
                _preferences.StripCodes = stripCodes;
                value = stripCodes ? "on" : "off";
                break;
            default:
                return ValueTask.FromResult(CommandResult.Failure(
                    $"Unknown setting: {requestedSetting}. Use /help set for the available settings."));
        }

        try
        {
            SaveAppearanceSettings();
            if (setting == "floodcontrol")
            {
                foreach (var session in SessionsSnapshot())
                {
                    session.SetFloodControlEnabled(_preferences.FloodControl);
                }
            }
            if (setting == "xdcc.auto" && !_preferences.XdccAuto)
            {
                _dcc.ClearXdccRequests();
            }
            return ValueTask.FromResult(CommandResult.Success(
                clearingUserModes
                    ? "Automatic user modes cleared."
                    : $"{setting} changed to {value}."));
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            ApplyAppearanceSettings(previousSettings);
            return ValueTask.FromResult(CommandResult.Failure(exception.Message));
        }
        finally
        {
            if (setting == "status.lagmeter")
            {
                foreach (var session in SessionsSnapshot())
                {
                    session.SetLagMeasurementEnabled(_preferences.LagMeter);
                }
            }

            if (setting.StartsWith("status.", StringComparison.Ordinal))
            {
                _applicationEvents.Dispatch(RefreshWindowChrome);
            }
            else if (setting == "datechange")
            {
                _applicationEvents.Dispatch(() => RedrawActiveBuffer());
            }
            else if (setting == "stripcodes" && _preferences.StripCodes != previousSettings.StripCodes)
            {
                _applicationEvents.Dispatch(() =>
                {
                    _presenter.SetStripCodes(_preferences.StripCodes);
                    RedrawActiveBuffer();
                });
            }
        }
    }

    private ValueTask<CommandResult> ThemeAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        if (input.Arguments.Count == 0)
        {
            return ValueTask.FromResult(CommandResult.Success(
                $"Current theme: {_presenter.Theme.Name}"));
        }

        if (input.Arguments.Count == 1 && input.Arguments[0].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            return ValueTask.FromResult(CommandResult.Success(ThemeOverview(
                _presenter.Theme.Name,
                _themeManager.Themes.Select(theme => theme.Name))));
        }

        if (input.Arguments.Count == 1 && input.Arguments[0].Equals("reload", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var currentName = _presenter.Theme.Name;
                _themeManager.Reload();
                var fellBack = false;
                if (_themeManager.TryGet(currentName, out var reloadedTheme))
                {
                    _presenter.SetTheme(reloadedTheme!);
                }
                else
                {
                    _themeManager.TryGet("clircs", out reloadedTheme);
                    _presenter.SetTheme(reloadedTheme!);
                    fellBack = true;
                }
                RedrawActiveBuffer();
                SaveAppearanceSettings();
                return ValueTask.FromResult(CommandResult.Success(
                    $"Reloaded themes from {_themeManager.DirectoryPath}." +
                    (fellBack ? $" Theme '{currentName}' is unavailable, using clircs." : string.Empty) +
                    (_themeManager.Errors.Count == 0 ? string.Empty : $" {_themeManager.Errors.Count} theme(s) had errors:\n{string.Join('\n', _themeManager.Errors)}")));
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return ValueTask.FromResult(CommandResult.Failure(exception.Message));
            }
        }

        if (input.Arguments.Count == 2 && input.Arguments[0].Equals("load", StringComparison.OrdinalIgnoreCase))
        {
            var requested = input.Arguments[1];
            if (_themeManager.TryGet(requested, out var theme))
            {
                _presenter.SetTheme(theme!);
                RedrawActiveBuffer();
                try
                {
                    SaveAppearanceSettings();
                    return ValueTask.FromResult(CommandResult.Success($"Theme set to {theme!.Name}."));
                }
                catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    return ValueTask.FromResult(CommandResult.Failure(exception.Message));
                }
            }
            return ValueTask.FromResult(CommandResult.Failure($"No theme named '{requested}'. Use /theme list."));
        }

        return ValueTask.FromResult(CommandResult.Failure("Usage: /theme [load <name>|reload|list]"));
    }

    internal static PresentationBlock ThemeOverview(string current, IEnumerable<string> themes)
    {
        var available = themes
            .Where(theme => !theme.Equals(current, StringComparison.OrdinalIgnoreCase))
            .OrderBy(theme => theme, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new PresentationBlock(
            "Theme",
            [
                new PresentationField("Current", current),
                new PresentationField("Available", available.Length == 0 ? "none" : string.Join(", ", available))
            ],
            Summary: "Use: /theme load <name> | /theme reload");
    }

    private ValueTask<CommandResult> TlsAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        if (input.Arguments.Count == 0)
        {
            var session = ActiveSession();
            if (session is null || session.ConnectionState != IrcConnectionState.Online)
            {
                return ValueTask.FromResult(CommandResult.Failure("Not connected."));
            }

            var status = $"Server TLS: {ServerTlsStatus(session)}";
            if (session.State.BouncerName is not null)
            {
                var bouncerTls = session.State.ClientTransportTls ? "enabled" : "disabled";
                status += $" | Bouncer TLS: {bouncerTls}";
            }

            return ValueTask.FromResult(CommandResult.Success(status));
        }

        if (input.Arguments.Count == 1 && input.Arguments[0].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            var pins = _tlsCertificatePolicy.Pins;
            if (pins.Count == 0)
            {
                return ValueTask.FromResult(CommandResult.Success("No TLS certificates are currently trusted."));
            }

            var now = DateTimeOffset.UtcNow;
            var fields = new List<PresentationField>();
            for (var index = 0; index < pins.Count; index++)
            {
                var pin = pins[index];
                var validity = pin.ValidFromUtc is null || pin.ValidUntilUtc is null
                    ? "validity unavailable (pin created by an older clircs build)"
                    : now < pin.ValidFromUtc.Value
                        ? "not yet valid"
                        : now > pin.ValidUntilUtc.Value ? "expired" : "currently valid";
                fields.Add(new PresentationField($"Certificate {index + 1}", $"{pin.Host}:{pin.Port}"));
                fields.Add(new PresentationField("Status", validity));
                fields.Add(new PresentationField("Subject", TerminalTextSanitizer.Sanitize(pin.Subject)));
                fields.Add(new PresentationField("Issuer", TerminalTextSanitizer.Sanitize(pin.Issuer ?? "unavailable")));
                fields.Add(new PresentationField("Valid from", pin.ValidFromUtc?.ToString("yyyy-MM-dd HH:mm:ss 'UTC'") ?? "unavailable"));
                fields.Add(new PresentationField("Valid until", pin.ValidUntilUtc?.ToString("yyyy-MM-dd HH:mm:ss 'UTC'") ?? "unavailable"));
                fields.Add(new PresentationField("SHA-256", FormatTlsFingerprint(pin.Sha256Fingerprint)));
                fields.Add(new PresentationField("Trusted on", pin.TrustedAtUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'")));
                fields.Add(new PresentationField("Revoke", $"/tls forget {pin.Host} {pin.Port}"));
            }
            return ValueTask.FromResult(CommandResult.Success(new PresentationBlock("Trusted TLS Certificates", fields)));
        }

        if (input.Arguments.Count == 3 &&
            input.Arguments[0].Equals("forget", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(input.Arguments[2], out var port) &&
            port is >= 1 and <= 65535)
        {
            try
            {
                return ValueTask.FromResult(_tlsCertificatePolicy.Forget(input.Arguments[1], port)
                    ? CommandResult.Success($"Forgot the TLS certificate pin for {input.Arguments[1]}:{port}.")
                    : CommandResult.Failure($"No TLS certificate pin exists for {input.Arguments[1]}:{port}."));
            }
            catch (InvalidOperationException exception)
            {
                return ValueTask.FromResult(CommandResult.Failure(exception.Message));
            }
        }

        return ValueTask.FromResult(CommandResult.Failure("Usage: /tls [list|forget <host> <port>]"));
    }

    private async ValueTask<CommandResult> ScriptAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        var operation = input.Arguments.Count == 0 ? string.Empty : input.Arguments[0].ToLowerInvariant();
        try
        {
            switch (operation)
            {
                case "list" when input.Arguments.Count == 1:
                {
                    var scripts = _scriptManager.List();
                    if (scripts.Count == 0)
                    {
                        return CommandResult.Success($"No scripts installed. Script directory: {_scriptManager.ScriptsDirectory}");
                    }

                    var rows = scripts.Select(script => (IReadOnlyList<string>)new[]
                    {
                        script.Id,
                        script.Name,
                        script.Version,
                        script.Status,
                        FormatPermissions(script.GrantedPermissions)
                    }).ToArray();

                    return CommandResult.Success(new PresentationBlock(
                        "Scripts",
                        Table: new PresentationTable(
                            ["ID", "Name", "Version", "Status", "Permissions"],
                            rows,
                            KeepAllColumns: true,
                            MaximumWidths:
                            [
                                32,
                                32,
                                32,
                                32,
                                PresentationTable.UnboundedWidth
                            ])));
                }

                case "info" when input.Arguments.Count == 2:
                {
                    var scriptId = input.Arguments[1];
                    var script = _scriptManager.List().FirstOrDefault(candidate =>
                        candidate.Id.Equals(scriptId, StringComparison.OrdinalIgnoreCase));
                    if (script is null)
                    {
                        return CommandResult.Failure($"Script '{scriptId}' was not found.");
                    }

                    return CommandResult.Success(new PresentationBlock(
                        "Script Info",
                        [
                            new("ID", script.Id),
                            new("Name", script.Name),
                            new("Version", script.Version),
                            new("Status", script.Status),
                            new("Requested", FormatPermissions(script.RequestedPermissions, ", ")),
                            new("Granted", FormatPermissions(script.GrantedPermissions, ", "))
                        ]));
                }

                case "load" when input.Arguments.Count == 2:
                {
                    var script = await _scriptManager.LoadAsync(input.Arguments[1], cancellationToken);
                    return CommandResult.Success($"Loaded {script.Name} {script.Version} ({script.Id}).");
                }

                case "unload" when input.Arguments.Count == 2:
                    return await _scriptManager.UnloadAsync(input.Arguments[1], cancellationToken)
                        ? CommandResult.Success($"Unloaded script '{input.Arguments[1]}'.")
                        : CommandResult.Failure($"Script '{input.Arguments[1]}' is not loaded.");

                case "reload" when input.Arguments.Count == 2:
                {
                    var script = await _scriptManager.ReloadAsync(input.Arguments[1], cancellationToken);
                    return CommandResult.Success($"Reloaded {script.Name} {script.Version} ({script.Id}).");
                }

                case "errors":
                {
                    var fields = new List<PresentationField>();
                    try
                    {
                        var manifestIssues = _scriptManager.GetManifestIssues();
                        if (manifestIssues.Count > 0)
                        {
                            fields.Add(PresentationField.Section("Invalid manifests"));
                            foreach (var (path, message) in manifestIssues.OrderBy(
                                issue => issue.Key, StringComparer.OrdinalIgnoreCase))
                            {
                                fields.Add(new("File", TerminalTextSanitizer.Sanitize(path)));
                                fields.Add(new("Issue", TerminalTextSanitizer.Sanitize(message)));
                            }
                        }
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        fields.Add(new("Manifest scan", TerminalTextSanitizer.Sanitize(exception.Message)));
                    }

                    var errors = _scriptManager.Errors.TakeLast(20).ToArray();
                    if (errors.Length > 0)
                    {
                        fields.Add(PresentationField.Section("Recent script failures", blankLineBefore: fields.Count > 0));
                        var today = DateTime.Today;
                        foreach (var error in errors)
                        {
                            var occurredAt = error.Timestamp.ToLocalTime();
                            var timeFormat = occurredAt.Date == today ? "HH:mm:ss" : "yyyy-MM-dd HH:mm:ss";
                            var detail = $"{error.ScriptId} ({error.Operation}): {error.Message}";
                            fields.Add(new(
                                occurredAt.ToString(timeFormat, CultureInfo.InvariantCulture),
                                TerminalTextSanitizer.Sanitize(detail)));
                        }
                    }

                    return fields.Count == 0
                        ? CommandResult.Success("No script errors.")
                        : CommandResult.Success(new PresentationBlock("Script Errors", Fields: fields));
                }

                case "permissions" when input.Arguments.Count is 1 or 2:
                {
                    var scripts = _scriptManager.List();
                    if (input.Arguments.Count == 2)
                    {
                        scripts = scripts.Where(script => script.Id.Equals(input.Arguments[1], StringComparison.OrdinalIgnoreCase)).ToArray();
                    }

                    if (scripts.Count == 0)
                    {
                        return CommandResult.Failure("No matching installed script.");
                    }

                    var fields = new List<PresentationField>();
                    foreach (var script in scripts)
                    {
                        if (fields.Count > 0)
                        {
                            fields.Add(new PresentationField(string.Empty, string.Empty));
                        }

                        fields.Add(new PresentationField("ID", script.Id));
                        fields.Add(new PresentationField(
                            "Requested", FormatPermissions(script.RequestedPermissions)));
                        fields.Add(new PresentationField(
                            "Granted", FormatPermissions(script.GrantedPermissions)));
                    }

                    return CommandResult.Success(new PresentationBlock(
                        "Script Permissions",
                        Fields: fields));
                }

                case "permissions" when input.Arguments.Count == 4:
                {
                    if (!Enum.TryParse<ScriptPermission>(input.Arguments[2], true, out var permission))
                    {
                        return CommandResult.Failure($"Unknown script permission '{input.Arguments[2]}'.");
                    }

                    var enabled = input.Arguments[3].Equals("on", StringComparison.OrdinalIgnoreCase);
                    if (!enabled && !input.Arguments[3].Equals("off", StringComparison.OrdinalIgnoreCase))
                    {
                        return CommandResult.Failure("Permission state must be on or off.");
                    }

                    await _scriptManager.SetPermissionAsync(input.Arguments[1], permission, enabled, cancellationToken);
                    return CommandResult.Success(
                        $"{FormatPermission(permission)} permission {(enabled ? "granted to" : "revoked from")} '{input.Arguments[1]}'.");
                }
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return CommandResult.Failure(exception.Message);
        }

        return CommandResult.Failure(
            "Usage: /script <list|info|load|unload|reload|errors|permissions> [arguments]");
    }

    private static string FormatPermissions(IReadOnlyList<ScriptPermission> permissions, string separator = ",") =>
        permissions.Count == 0
            ? "none"
            : string.Join(separator, permissions.Select(FormatPermission));

    private static string FormatPermission(ScriptPermission permission) => permission.ToString().ToLowerInvariant();

    private void PrintScriptOutput(string scriptId, string text) =>
        _presenter.Result($"[{scriptId}] {TerminalTextSanitizer.Sanitize(text)}");

    private IDisposable RegisterScriptCommand(ScriptCommandRegistration registration)
    {
        var definition = CreateScriptCommandDefinition(registration);
        _commands.Register(definition);
        return new CallbackDisposable(() => _commands.Unregister(definition));
    }

    internal static CommandDefinition CreateScriptCommandDefinition(ScriptCommandRegistration registration)
    {
        var name = CommandLineParser.NormalizeName(registration.Name);
        var fields = new List<PresentationField>
        {
            new("Script", registration.ScriptId)
        };
        var topics = new Dictionary<string, PresentationBlock>(StringComparer.OrdinalIgnoreCase);
        var unindexedTopics = new List<string>();
        var help = registration.Help;
        if (help is not null)
        {
            fields.AddRange(help.Fields);
            foreach (var topic in help.Topics)
            {
                var usage = topic.Value.Usage ?? $"/{name} {topic.Key} [arguments]";
                if (topic.Value.IndexLabel is { } label)
                {
                    fields.Add(new PresentationField(label, usage));
                }
                else
                {
                    unindexedTopics.Add(topic.Key);
                }

                var topicFields = new List<PresentationField>();
                if (usage.Length > 0)
                {
                    topicFields.Add(new PresentationField("Usage", usage));
                }
                topicFields.Add(new PresentationField("Description", topic.Value.Description));
                topicFields.Add(new PresentationField("Script", registration.ScriptId));
                topicFields.AddRange(topic.Value.Fields);

                topics.Add(topic.Key, new PresentationBlock(
                    "HELP:",
                    topicFields,
                    TitleHighlight: $"/{name} {topic.Key}"));
            }
        }

        if (unindexedTopics.Count > 0)
        {
            fields.Add(new PresentationField(
                "Topics",
                string.Join(", ", unindexedTopics.Order(StringComparer.OrdinalIgnoreCase))));
        }

        return new CommandDefinition(
            name,
            registration.Aliases,
            help?.Usage ?? $"/{name} [arguments]",
            registration.Summary,
            registration.Handler,
            extendedHelp: fields,
            topicHelp: topics.Count == 0
                ? null
                : requested => topics.GetValueOrDefault(requested),
            argumentMode: registration.ArgumentMode)
        {
            HasSubcommandHelpIndex = topics.Count > unindexedTopics.Count
        };
    }

    private void QueueScriptCommand(
        string scriptId,
        CommandContext context,
        string commandLine,
        bool allowRaw,
        bool allowRead)
    {
        _ = ExecuteQueuedScriptCommandAsync(scriptId, context, commandLine, allowRaw, allowRead);
    }

    private async Task ExecuteQueuedScriptCommandAsync(
        string scriptId,
        CommandContext context,
        string commandLine,
        bool allowRaw,
        bool allowRead)
    {
        try
        {
            var parsed = _commands.Parse(commandLine);
            if (parsed is not CommandInput command)
            {
                PrintScriptOutput(scriptId, "Only slash commands may be requested");
                return;
            }

            if (!ScriptCommandRequestPolicy.IsAllowed(_commands, command, allowRaw, allowRead))
            {
                PrintScriptOutput(scriptId, $"Command /{command.Name} is not available to scripts");
                return;
            }

            if (context.NetworkSessionId is null && context.BufferId is null)
            {
                PrintScriptOutput(scriptId, "Command request has no originating network or window");
                return;
            }

            var result = await _commandExecution.ExecuteAsync(context, command, _lifetime.Token);
            if (result.Presentation is not null || !string.IsNullOrWhiteSpace(result.Message))
            {
                DisplayCommandResult(result, context);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedCommandFailure(exception))
        {
            PrintScriptOutput(scriptId, $"Command request failed: {exception.Message}");
        }
        catch (Exception exception)
        {
            LogUnexpectedCommandFailure(commandLine, context, exception);
            PrintScriptOutput(scriptId, "Command request failed unexpectedly; details were written to the clircs error log");
        }
    }

    private void SetScriptHeader(string scriptId, ScriptHeaderContribution contribution)
    {
        lock (_scriptHeaderGate)
        {
            _scriptHeaders[(scriptId, contribution.Id)] = contribution with
            {
                Text = TerminalTextSanitizer.Sanitize(contribution.Text)
            };
        }
        RefreshWindowChrome();
    }

    private void ClearScriptHeader(string scriptId, string itemId)
    {
        lock (_scriptHeaderGate)
        {
            _scriptHeaders.Remove((scriptId, itemId));
        }
        RefreshWindowChrome();
    }

    private void ClearScriptHeaders(string scriptId)
    {
        lock (_scriptHeaderGate)
        {
            foreach (var key in _scriptHeaders.Keys.Where(key =>
                key.ScriptId.Equals(scriptId, StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                _scriptHeaders.Remove(key);
            }
        }
        RefreshWindowChrome();
    }

    private bool ConfirmScriptPermissions(ScriptPermissionRequest request)
    {
        var context = _commandExecution.CurrentContext ?? CaptureCommandContext();
        List<PresentationField> fields =
        [
            new("ID", request.Id),
            new("Name", request.Name),
            new("Version", request.Version),
            new("Requested", FormatPermissions(request.RequestedPermissions)),
            new("Granted", FormatPermissions(request.GrantedPermissions)),
            new("New", FormatPermissions(request.NewPermissions))
        ];

        if (request.NewPermissions.Contains(ScriptPermission.Read))
        {
            fields.Add(new("Read", "This script can read any file your Windows account can read."));
        }

        DisplayCommandResult(
            CommandResult.Success(new PresentationBlock("Load Script", fields)),
            context);

        var response = _presenter.ReadPrompt(
            "Grant new permissions and load script? [y/N] ")?.Trim();

        return string.Equals(response, "y", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(response, "yes", StringComparison.OrdinalIgnoreCase);
    }

    private string? ReadScriptSecret(string scriptId, string label) =>
        _presenter.ReadSecret($"[{scriptId}] {TerminalTextSanitizer.Sanitize(label)} (Esc cancels): ");

    private ValueTask<CommandResult> DebugAsync(CommandContext context, CommandInput input, CancellationToken cancellationToken)
    {
        if (input.Arguments.Count != 0)
        {
            return ValueTask.FromResult(CommandResult.Failure("Usage: /debug"));
        }

        var session = RequireSession(out var failure);
        if (session is null)
        {
            return ValueTask.FromResult(failure);
        }

        var buffer = session.State.GetOrCreateBuffer(BufferKind.Diagnostics, "=debug");
        SwitchTo(session, buffer);
        _presenter.Result(
            "Warning: Using /debug can expose passwords and other secrets.",
            success: false);
        return ValueTask.FromResult(CommandResult.Success());
    }

    internal static string FormatWireDebugLine(IrcWireLine wireLine)
    {
        var direction = wireLine.Direction == IrcWireDirection.Received ? "<<" : ">>";
        var visible = new StringBuilder(wireLine.Line.Length);
        foreach (var character in wireLine.Line)
        {
            if (TerminalTextSanitizer.IsBidirectionalControl(character))
            {
                visible.Append($"\\u{(int)character:X4}");
            }
            else if (character < ' ' || character == '\u007f')
            {
                visible.Append($"\\x{(int)character:X2}");
            }
            else
            {
                visible.Append(character);
            }
        }
        return $"{direction} {visible}";
    }

    private async ValueTask<CommandResult> SendSimpleAsync(
        string command,
        IReadOnlyList<string> arguments,
        string? usage,
        CancellationToken cancellationToken,
        bool allowEmpty = false)
    {
        var session = RequireSession(out var failure);
        if (session is null)
        {
            return failure;
        }

        if (!allowEmpty && arguments.Count == 0)
        {
            return CommandResult.Failure(usage ?? $"Usage: /{command.ToLowerInvariant()} <arguments>");
        }

        await session.SendAsync(command, arguments, cancellationToken: cancellationToken);
        return CommandResult.Success();
    }

    private async ValueTask<CommandResult> SendNamesAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var session = RequireSession(out var failure);
        if (session is null)
        {
            return failure;
        }

        if (arguments.Count != 1)
        {
            return CommandResult.Failure("Usage: /names [channel]");
        }

        var channelName = arguments[0];
        if (session.State.TryGetChannel(channelName, out var channel) &&
            channel is { NamesSynchronized: false })
        {
            return CommandResult.Failure($"The member list for {channel.Name} is not ready yet.");
        }

        if (!session.TryBeginNamesRequest(channelName, out var requestId))
        {
            return CommandResult.Failure($"Cannot request NAMES for {channelName} yet. Wait for a pending NAMES reply to finish.");
        }

        TrackOutputRequest(session, "names", requestId);
        try
        {
            await session.SendAsync(
                "NAMES",
                [channelName],
                cancellationToken: cancellationToken);
            return CommandResult.Success();
        }
        catch
        {
            session.CancelChannelQueryRequest(requestId);
            CancelOutputRequest(session, "names", requestId);
            throw;
        }
    }

    private async ValueTask<CommandResult> SendWhoAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        bool operatorsOnly = false)
    {
        var session = RequireSession(out var failure);
        if (session is null) return failure;
        if (arguments.Count == 0) return CommandResult.Failure("Usage: /who [channel|nick|mask]");

        var requestId = Guid.NewGuid();
        TrackOutputRequest(session, "who", requestId);
        try
        {
            await session.SendWhoAsync(
                requestId,
                arguments,
                cancellationToken: cancellationToken,
                operatorsOnly: operatorsOnly);
            return CommandResult.Success();
        }
        catch
        {
            CancelOutputRequest(session, "who", requestId);
            throw;
        }
    }

    private async ValueTask<CommandResult> SendWhoisAsync(
        IReadOnlyList<string> arguments,
        bool includeIdle,
        CancellationToken cancellationToken)
    {
        var session = RequireSession(out var failure);
        if (session is null) return failure;
        if (arguments.Count != 1)
        {
            return CommandResult.Failure(includeIdle ? "Usage: /iwhois <nick>" : "Usage: /whois <nick>");
        }

        var nickname = arguments[0];
        var wireArguments = includeIdle ? new[] { nickname, nickname } : new[] { nickname };
        var requestId = session.BeginWhoisRequest(nickname, includeIdle);
        TrackOutputRequest(session, "whois", requestId);
        try
        {
            await session.SendAsync("WHOIS", wireArguments, cancellationToken: cancellationToken);
            return CommandResult.Success();
        }
        catch
        {
            session.CancelWhoisRequest(requestId);
            CancelOutputRequest(session, "whois", requestId);
            throw;
        }
    }

    private async ValueTask<CommandResult> SendRoutedSimpleAsync(
        string command,
        string family,
        IReadOnlyList<string> arguments,
        string usage,
        CancellationToken cancellationToken,
        bool allowEmpty = false)
    {
        var session = RequireSession(out var failure);
        if (session is null)
        {
            return failure;
        }

        if (!allowEmpty && arguments.Count == 0)
        {
            return CommandResult.Failure(usage);
        }

        if (!TryTrackExclusiveOutputRequest(session, family))
        {
            return CommandResult.Failure($"A {command} request is already in progress");
        }
        try
        {
            await session.SendAsync(command, arguments, cancellationToken: cancellationToken);
            return CommandResult.Success();
        }
        catch
        {
            CancelOutputRequest(session, family);
            throw;
        }
    }

}
