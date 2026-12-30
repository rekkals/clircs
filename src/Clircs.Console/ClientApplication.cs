using System.Diagnostics;
using Clircs.Commands;
using Clircs.Dcc;
using Clircs.Identity;
using Clircs.Infrastructure;
using Clircs.Networking;
using Clircs.Scripting;
using Clircs.Sessions;
using Clircs.Transport;

namespace Clircs.ConsoleClient;

/// <summary>
/// Composes and coordinates the console client's application-level services and runtime dependencies.
/// </summary>
internal sealed partial class ClientApplication : IAsyncDisposable
{
    internal static readonly TimeSpan ConnectionAttemptTimeout = TimeSpan.FromSeconds(60);
    private static readonly IReadOnlyDictionary<string, string> ServiceTargets =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["nickserv"] = "NickServ",
            ["chanserv"] = "ChanServ",
            ["memoserv"] = "MemoServ",
            ["operserv"] = "OperServ",
            ["hostserv"] = "HostServ",
            ["botserv"] = "BotServ",
            ["limitserv"] = "LimitServ"
        };
    private static readonly IReadOnlyDictionary<string, string> HelpUsageOverrides =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["help"] = "/help [command]",
            ["about"] = "/about",
            ["config"] = "/config",
            ["backup"] = "/backup <command> [arguments]",
            ["logging"] = "/logging [command] [arguments]",
            ["read"] = "/read <file> [--say] [--lines <number|start-end>] [--delay <milliseconds>]",
            ["network"] = "/network [command] [arguments]",
            ["disconnect"] = "/disconnect [reason]",
            ["reconnect"] = "/reconnect [cancel|tolerate]",
            ["quit"] = "/quit [reason]",
            ["nick"] = "/nick <nick>",
            ["away"] = "/away [message]",
            ["back"] = "/back",
            ["messages"] = "/messages [command] [arguments]",
            ["window"] = "/window [number|name]",
            ["clear"] = "/clear [activity]",
            ["close"] = "/close [--force]",
            ["autojoin"] = "/autojoin [command] [arguments]",
            ["aj"] = "/aj [channel]",
            ["rj"] = "/rj [channel]",
            ["say"] = "/say <message>",
            ["msg"] = "/msg <target> <message>",
            ["notice"] = "/notice <target> <message>",
            ["me"] = "/me <action>",
            ["describe"] = "/describe <target> <action>",
            ["ame"] = "/ame <action>",
            ["amsg"] = "/amsg <message>",
            ["query"] = "/query <nick> [message]",
            ["ctcp"] = "/ctcp <nick> <command> [arguments]",
            ["raw"] = "/raw <IRC command>",
            ["wallops"] = "/wallops <message>",
            ["sv"] = "/sv",
            ["time"] = "/time",
            ["uptime"] = "/uptime [say]",
            ["part"] = "/part [channel] [reason]",
            ["cycle"] = "/cycle [channel] [reason]",
            ["topic"] = "/topic [channel] [topic]",
            ["rt"] = "/rt [channel]",
            ["mode"] = "/mode [target] [modes] [arguments]",
            ["op"] = "/op <nick> [nick...]",
            ["deop"] = "/deop <nick> [nick...]",
            ["voice"] = "/voice <nick> [nick...]",
            ["devoice"] = "/devoice <nick> [nick...]",
            ["kick"] = "/kick [channel] <nick> [reason]",
            ["ban"] = "/ban <nick|hostmask>",
            ["banlist"] = "/banlist [channel]",
            ["addban"] = "/addban <nick|hostmask> <channel[,channel...]|*> [reason]",
            ["bans"] = "/bans [profile|channel]",
            ["remban"] = "/remban <hostmask> <channel[,channel...]|*>",
            ["kickban"] = "/kickban <nick> [reason]",
            ["tban"] = "/tban <nick|hostmask> <duration>",
            ["mmode"] = "/mmode <+mode|-mode> <nick> [nick...]",
            ["ufind"] = "/ufind [channel]",
            ["filterkick"] = "/filterkick <wildcard> [reason]",
            ["filterkickban"] = "/filterkickban <wildcard> [reason]",
            ["findnickkick"] = "/findnickkick <wildcard> [reason]",
            ["kicknonops"] = "/kicknonops [reason]",
            ["comchan"] = "/comchan <nick>",
            ["cop"] = "/cop <nick>",
            ["cban"] = "/cban <nick>",
            ["ckick"] = "/ckick <nick> [reason]",
            ["ckb"] = "/ckb <nick> [reason]",
            ["massinvite"] = "/massinvite <channel>",
            ["inviteall"] = "/inviteall <nick>",
            ["wall"] = "/wall <message>",
            ["wallmsg"] = "/wallmsg <message>",
            ["voicenotice"] = "/voicenotice <message>",
            ["nonopnotice"] = "/nonopnotice <message>",
            ["voicemsg"] = "/voicemsg <message>",
            ["nonopmsg"] = "/nonopmsg <message>",
            ["userwall"] = "/userwall <message>",
            ["users"] = "/users",
            ["names"] = "/names [channel]",
            ["join"] = "/join <channels> [keys]",
            ["invite"] = "/invite <nick> [channel]",
            ["exceptlist"] = "/exceptlist [channel]",
            ["invitelist"] = "/invitelist [channel]",
            ["quietlist"] = "/quietlist [channel]",
            ["xdcc"] = "/xdcc <command> [arguments]",
            ["unban"] = "/unban <hostmask>",
            ["appendtopic"] = "/appendtopic <text>",
            ["adduser"] = "/adduser <handle> [hostmask|nick]",
            ["addbot"] = "/addbot <handle> [hostmask|nick]",
            ["remuser"] = "/remuser <handle>",
            ["addhost"] = "/addhost <handle> <hostmask|nick>",
            ["remhost"] = "/remhost <handle> <hostmask>",
            ["chattr"] = "/chattr <handle> <flags> [channel]",
            ["addchan"] = "/addchan <handle> <channel>",
            ["remchan"] = "/remchan <handle> <channel>",
            ["chinfo"] = "/chinfo <handle> [channel] <text|none>",
            ["uwhois"] = "/uwhois <handle|nick>",
            ["ignore"] = "/ignore [nick|hostmask [--regex <pattern>] [duration]]",
            ["unignore"] = "/unignore <nick|hostmask> [--regex <pattern>]",
            ["notify"] = "/notify [command] [arguments]",
            ["accept"] = "/accept [nick,...]",
            ["unaccept"] = "/unaccept <nick,...>",
            ["cprot"] = "/cprot [command] [arguments]",
            ["pprot"] = "/pprot [command] [arguments]",
            ["server"] = "/server <host|profile> [port|number] [--tls] [--new] [--password]",
            ["clones"] = "/clones [channel]",
            ["who"] = "/who [channel|nick|mask]",
            ["ircops"] = "/ircops [channel]",
            ["whois"] = "/whois <nick>",
            ["iwhois"] = "/iwhois <nick>",
            ["whowas"] = "/whowas <nick> [count]",
            ["motd"] = "/motd [server]",
            ["links"] = "/links [server-mask]",
            ["stats"] = "/stats <selector> [server]",
            ["list"] = "/list [filters]",
            ["dns"] = "/dns <nick|hostname|IP>",
            ["nickserv"] = "/nickserv <command> [arguments]",
            ["chanserv"] = "/chanserv <command> [arguments]",
            ["memoserv"] = "/memoserv <command> [arguments]",
            ["operserv"] = "/operserv <command> [arguments]",
            ["hostserv"] = "/hostserv <command> [arguments]",
            ["botserv"] = "/botserv <command> [arguments]",
            ["oper"] = "/oper <name>",
            ["limitserv"] = "/limitserv <command> [arguments]",
            ["dcc"] = "/dcc <command> [arguments]",
            ["set"] = "/set [setting [value]]",
            ["theme"] = "/theme [command] [arguments]",
            ["tls"] = "/tls [command] [arguments]",
            ["script"] = "/script <command> [arguments]"
        };
    private readonly long _startedTimestamp = Stopwatch.GetTimestamp();
    private readonly CommandRegistry _commands = new();
    private readonly CommandExecutionCoordinator _commandExecution;
    private readonly ConsolePresenter _presenter = new();
    private readonly string _dataDirectory;
    private readonly string _textDirectory;
    private readonly BackupManager _backupManager;
    private readonly BackupRestorePhase? _recoveredRestore;
    private readonly LoggingSettingsStore _loggingStore;
    private readonly ChannelEventFilterStore _channelEventFilters;
    private readonly SessionLoggingSettings _sessionLogging = new();
    private readonly EventLogWriter _logWriter;
    private readonly TlsCertificatePromptPolicy _tlsCertificatePolicy;
    private readonly NetworkProfileStore _profileStore;
    private readonly NetworkCredentialStore _networkCredentials;
    private readonly FishKeyStore _fishKeys;
    private readonly SdccLocalCertificateStore _sdccLocalCertificate;
    private readonly ScriptManager _scriptManager;
    private readonly UserDirectoryStore _userDirectoryStore;
    private readonly ThemeManager _themeManager;
    private readonly AppearanceSettingsStore _appearanceStore;
    private readonly AwayMessageStore _awayMessageStore;
    private readonly ProtectionSettingsStore _protectionStore;
    private readonly UserAndChannelPolicyCoordinator _userAndChannelPolicy = new();
    private readonly QuoteProvider _quotes;
    // Coordinates the few operations that must update a core IRC buffer and its
    // terminal window as one transaction. WindowStateRegistry protects its own data.
    private readonly object _windowTransactionGate = new();
    private readonly SerializedEventDispatcher<Action> _applicationEvents;
    private readonly InboundSessionEventPump<QueuedSessionEvent> _inboundSessionEvents;
    private readonly InboundResourceCircuitBreaker _inboundResourceCircuitBreaker = new();
    private readonly LiveNetworkSessionRegistry _liveSessions = new();
    private readonly WindowStateRegistry _windowStates = new();
    private readonly ScriptWindowRegistry _scriptWindows = new();
    private readonly OutputRoutingCoordinator _outputRouting = new();
    private readonly ChannelSynchronizationCoordinator _channelSynchronization = new();
    private readonly SessionTransientState _sessionTransientState = new();
    private readonly DccCoordinator _dcc = new();
    private readonly ClientPreferences _preferences;
    private readonly object _scriptHeaderGate = new();
    private readonly Dictionary<(string ScriptId, string ItemId), ScriptHeaderContribution> _scriptHeaders = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SessionWorkTracker _applicationWork;
    private RecentConnection? _recentConnection;
    private PreparedBackupRestore? _pendingRestore;
    private volatile bool _backupInProgress;
    private bool _exitRequested;
    public ClientApplication(
        string? dataDirectory = null,
        BackupRestorePhase? recoveredRestore = null)
    {
        _recoveredRestore = recoveredRestore;
        _applicationWork = new SessionWorkTracker(_lifetime.Token);
        _applicationEvents = new SerializedEventDispatcher<Action>(action => action());
        _inboundSessionEvents = new InboundSessionEventPump<QueuedSessionEvent>(
            OnSessionEvents,
            exception => LogUnexpectedApplicationWorkFailure("inbound IRC event delivery", exception));
        _commandExecution = new CommandExecutionCoordinator(_commands);
        _presenter.SetResizeHandler(ResizeActiveViewport);
        _windowStates.ActivateLocal(_localStatusBuffer.Id);
        dataDirectory ??= ClientDataDirectory.Resolve();
        _dataDirectory = dataDirectory;
        _textDirectory = System.IO.Path.Combine(System.IO.Path.GetFullPath(dataDirectory), "text");
        _preferences = new ClientPreferences(
            CreateDefaultNickname(),
            CreateDefaultUsername(),
            DefaultDccDownloadDirectory(dataDirectory));
        _backupManager = new BackupManager(dataDirectory);
        _loggingStore = new LoggingSettingsStore(System.IO.Path.Combine(dataDirectory, "logging.json"));
        _channelEventFilters = new ChannelEventFilterStore(
            System.IO.Path.Combine(dataDirectory, "channel-event-filters.json"));
        _logWriter = new EventLogWriter(System.IO.Path.Combine(dataDirectory, "logs"));
        _logWriter.ErrorRaised += OnLogWriterError;
        _tlsCertificatePolicy = new TlsCertificatePromptPolicy(
            _presenter,
            System.IO.Path.Combine(dataDirectory, "trusted-certificates.json"));
        _profileStore = new NetworkProfileStore(System.IO.Path.Combine(dataDirectory, "networks.toml"));
        _networkCredentials = new NetworkCredentialStore(System.IO.Path.Combine(dataDirectory, "network-secrets.json"));
        _fishKeys = new FishKeyStore(System.IO.Path.Combine(dataDirectory, "fish-keys.json"));
        _sdccLocalCertificate = new SdccLocalCertificateStore(dataDirectory);
        _userDirectoryStore = new UserDirectoryStore(System.IO.Path.Combine(dataDirectory, "users"));
        _themeManager = new ThemeManager(System.IO.Path.Combine(dataDirectory, "themes"));
        _appearanceStore = new AppearanceSettingsStore(System.IO.Path.Combine(dataDirectory, "appearance.json"));
        _awayMessageStore = new AwayMessageStore(System.IO.Path.Combine(dataDirectory, "away-messages.json"));
        _protectionStore = new ProtectionSettingsStore(System.IO.Path.Combine(dataDirectory, "protection.json"));
        _quotes = new QuoteProvider(
            _textDirectory,
            System.IO.Path.Combine(AppContext.BaseDirectory, "text", "quotes.txt"));
        var appearance = _appearanceStore.Load();
        if (!string.IsNullOrWhiteSpace(appearance.Nickname)) _preferences.Nickname = appearance.Nickname;
        if (!string.IsNullOrWhiteSpace(appearance.AlternateNickname)) _preferences.AlternateNickname = appearance.AlternateNickname;
        else _preferences.AlternateNickname = $"{_preferences.Nickname}_";
        if (!string.IsNullOrWhiteSpace(appearance.Username)) _preferences.Username = appearance.Username;
        if (!string.IsNullOrWhiteSpace(appearance.RealName)) _preferences.RealName = appearance.RealName;
        _preferences.AwayMessage = appearance.AwayMessage;
        _preferences.UserModes = appearance.UserModes;
        if (_themeManager.TryGet(appearance.Theme, out var selectedTheme))
        {
            _presenter.SetTheme(selectedTheme!);
        }
        else
        {
            _presenter.SetTheme(TerminalTheme.BuiltIns["clircs"]);
        }
        _preferences.ShowHosts = appearance.ShowHosts;
        _preferences.StripCodes = appearance.StripCodes;
        foreach (var route in appearance.OutputRoutes)
        {
            if (_outputRouting.Supports(route.Key) && TryParseOutputDestination(route.Value, out var destination))
            {
                _outputRouting.TrySetDestination(route.Key, destination);
            }
        }
        _preferences.AutoRejoinOnKick = appearance.AutoRejoinOnKick;
        _preferences.OnJoinUsers = appearance.OnJoinUsers;
        _preferences.OnJoinTopic = appearance.OnJoinTopic;
        _preferences.OnJoinCreated = appearance.OnJoinCreated;
        _preferences.OnJoinSync = appearance.OnJoinSync;
        _preferences.OnJoinModes = appearance.OnJoinModes;
        _preferences.DefaultKickMessage = appearance.DefaultKickMessage;
        _preferences.DefaultQuitMessage = appearance.DefaultQuitMessage;
        _preferences.HighlightNickname = appearance.HighlightNickname;
        _preferences.HighlightRegex = appearance.HighlightRegex;
        _preferences.LagMeter = appearance.LagMeter;
        _preferences.StatusTls = appearance.StatusTls;
        _preferences.StatusChannelModes = appearance.StatusChannelModes;
        _preferences.StatusUserModes = appearance.StatusUserModes;
        _preferences.StatusBouncer = appearance.StatusBouncer;
        _preferences.StatusTotals = appearance.StatusTotals;
        _preferences.DateChange = appearance.DateChange;
        _preferences.Startup = appearance.Startup;
        _preferences.CloneDetection = appearance.CloneDetection;
        _preferences.NetworkReconnect = appearance.NetworkReconnect;
        _preferences.FloodControl = appearance.FloodControl;
        _preferences.KillReconnect = appearance.KillReconnect;
        _preferences.ReconnectLimit = appearance.ReconnectLimit;
        _preferences.AwayLogging = appearance.AwayLogging;
        _preferences.DccAddress = appearance.DccAddress;
        if (DccPortRange.TryParse(appearance.DccPorts, out var dccPorts)) _preferences.DccPorts = dccPorts;
        _preferences.DccDownloads = ResolveDccDownloadDirectory(appearance.DccDownloads, dataDirectory);
        _preferences.XdccAuto = appearance.XdccAuto;
        _preferences.AuthSchat = appearance.AuthSchat;
        _preferences.AuthSsend = appearance.AuthSsend;
        if (BanmaskFormatter.TryParse(appearance.DefaultBanmask, out var banmaskStyle)) _preferences.BanmaskStyle = banmaskStyle;
        _presenter.SetShowHosts(_preferences.ShowHosts);
        _presenter.SetStripCodes(_preferences.StripCodes);
        _scriptManager = new ScriptManager(
            dataDirectory,
            new ScriptHostServices(
                PrintScriptOutput,
                RegisterScriptCommand,
                QueueScriptCommand,
                SetScriptHeader,
                ClearScriptHeader,
                ClearScriptHeaders,
                ReadScriptSecret,
                ConfirmScriptPermissions,
                CreateScriptWindowHostServices()),
            System.IO.Path.Combine(AppContext.BaseDirectory, "scripts"));
        RegisterCommands();
    }

    public async Task RunAsync(StartupConnectionRequest startupRequest)
    {
        var startupProfiles = new List<NetworkProfile>(startupRequest.ProfileNames.Count);
        foreach (var name in startupRequest.ProfileNames)
        {
            var profile = _profileStore.Find(name);
            if (profile is null)
            {
                Console.Error.WriteLine(
                    _profileStore.LoadError ?? $"No saved network profile matches '{name}'.");
                Environment.ExitCode = 1;
                return;
            }

            startupProfiles.Add(profile);
        }

        _presenter.EnterFullScreen();
        _windowStates.ReplaceHistory(
            _localStatusBuffer.Id,
            _preferences.Startup ? [LocalStartupEvent()] : []);
        RedrawActiveBuffer();
        var startupContext = CaptureCommandContext();
        if (_recoveredRestore == BackupRestorePhase.RolledBack)
        {
            DisplayCommandResult(
                CommandResult.Success(
                    "Recovered an interrupted backup restore. " +
                    "The data from before that restore is back in place."),
                startupContext);
        }
        else if (_recoveredRestore == BackupRestorePhase.Committed)
        {
            DisplayCommandResult(
                CommandResult.Success(
                    "Finished cleanup from the previous backup restore."),
                startupContext);
        }
        if (_profileStore.LoadError is not null)
        {
            DisplayCommandResult(
                CommandResult.Failure(_profileStore.LoadError),
                startupContext);
        }
        foreach (var error in _themeManager.Errors)
        {
            DisplayCommandResult(
                CommandResult.Failure($"Theme not loaded: {error}"),
                startupContext);
        }
        if (_appearanceStore.LoadError is not null)
        {
            DisplayCommandResult(
                CommandResult.Failure(_appearanceStore.LoadError),
                startupContext);
        }
        if (_awayMessageStore.LoadError is not null)
        {
            DisplayCommandResult(
                CommandResult.Failure(_awayMessageStore.LoadError),
                startupContext);
        }
        if (_protectionStore.LoadError is not null)
        {
            DisplayCommandResult(
                CommandResult.Failure(_protectionStore.LoadError),
                startupContext);
        }
        if (_loggingStore.LoadError is not null)
        {
            DisplayCommandResult(
                CommandResult.Failure(_loggingStore.LoadError),
                startupContext);
        }
        if (_channelEventFilters.LoadError is { } filterLoadError)
        {
            DisplayCommandResult(CommandResult.Failure(filterLoadError), startupContext);
        }
        foreach (var error in await _scriptManager.RestoreLoadedAsync(_lifetime.Token))
        {
            DisplayCommandResult(
                CommandResult.Failure(error),
                startupContext);
        }
        Console.CancelKeyPress += OnCancelKeyPress;

        try
        {
            if (!_exitRequested && !_lifetime.IsCancellationRequested &&
                (startupRequest.Endpoint is not null || startupProfiles.Count > 0))
            {
                await StartRequestedConnectionsAsync(startupRequest, startupProfiles);
            }
            _applicationWork.TryStart(
                "window clock refresh",
                () => RefreshWindowClockAsync(_applicationWork.Token),
                LogUnexpectedApplicationWorkFailure);

            while (!_exitRequested && !_lifetime.IsCancellationRequested)
            {
                RefreshWindowChrome();
                var line = _presenter.ReadLine(
                    Prompt(), NicknameMatches, ScrollActiveViewport, ResizeActiveViewport,
                    historyKey: _windowStates.ActiveBufferId,
                    shouldStoreInHistory: ShouldStoreInputInHistory);
                if (line is null)
                {
                    break;
                }

                try
                {
                    var context = CaptureCommandContext();
                    var result = await ExecuteInputAsync(
                        context, line, _lifetime.Token);
                    DisplayCommandResult(result, context);
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception) when (IsExpectedCommandFailure(exception))
                {
                    DisplayCommandResult(CommandResult.Failure(exception.Message), CaptureCommandContext());
                }
                catch (Exception exception)
                {
                    var context = CaptureCommandContext();
                    LogUnexpectedCommandFailure(line, context, exception);
                    DisplayCommandResult(
                        CommandResult.Failure("Command failed unexpectedly; details were written to the clircs error log"),
                        context);
                }
            }
        }
        finally
        {
            Console.CancelKeyPress -= OnCancelKeyPress;
            await CloseAllSessionsAsync(ResolveQuitMessage(null));
            await _applicationWork.StopAndWaitAsync();
        }
    }

    public PreparedBackupRestore? TakePendingRestore()
    {
        var prepared = _pendingRestore;
        _pendingRestore = null;
        return prepared;
    }

    internal static bool ShouldStoreInputInHistory(string line)
    {
        try
        {
            if (CommandLineParser.Parse(line, static name => name == "fish"
                    ? CommandArgumentMode.Text
                    : CommandArgumentMode.Tokenized) is not CommandInput command)
            {
                return true;
            }

            if (command.Name == "fish")
            {
                return false;
            }

            if (!ServiceTargets.ContainsKey(command.Name))
            {
                return true;
            }

            return !ServiceCommandPrivacy.Apply(
                command.Name,
                command.RawArguments.Trim(),
                command.Arguments).ContainsSensitiveData;
        }
        catch (CommandLineException)
        {
            return true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        try
        {
            await CloseAllSessionsAsync(ResolveQuitMessage(null));
            await _applicationWork.StopAndWaitAsync();
            await _inboundSessionEvents.CompleteAsync();
            _applicationEvents.Complete();
            await _scriptManager.DisposeAsync();
            await _logWriter.DisposeAsync();
        }
        finally
        {
            try
            {
                TakePendingRestore()?.Dispose();
            }
            finally
            {
                _presenter.ExitFullScreen();
            }
        }
        _applicationWork.Dispose();
        _lifetime.Dispose();

        try
        {
            _awayMessageStore.Flush();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not save away messages: {exception.Message}");
        }
    }

    internal ValueTask<CommandResult> ExecuteInputAsync(
        CommandContext context,
        string line,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(line);

        var parsed = _commands.Parse(line);
        if (parsed is ChatInput chat)
        {
            return _commandExecution.ExecuteAsync(
                context,
                token => SubmitChatInputAsync(context, chat.Text, token),
                cancellationToken);
        }

        return _commandExecution.ExecuteAsync(
            context,
            (CommandInput)parsed,
            cancellationToken);
    }

    private void DisplayCommandResult(CommandResult result, CommandContext? context = null) =>
        _applicationEvents.Dispatch(() => DisplayCommandResultCore(result, context));

    private void DisplayCommandWarning(string message, CommandContext context) =>
    _applicationEvents.Dispatch(() =>
        DisplayCommandResultCore(
            CommandResult.Success(message), context, warning: true));

    private void DisplayCommandResultCore(CommandResult result, CommandContext? context, bool warning = false)
    {
        if (result.Presentation is null && string.IsNullOrEmpty(result.Message)) return;
        var message = result.Presentation is null
            ? FormatLocalCommandResult(result.Message ?? string.Empty)
            : result.Message ?? string.Empty;

        var local = context?.NetworkSessionId is null &&
            context?.BufferId is not null;
        var session = local ? null : SessionFor(context?.NetworkSessionId);
        var buffer = local
            ? ResolveWindowContext(context).Buffer
            : BufferFor(session, context?.BufferId);
        if (!local && session is not null && buffer is null)
        {
            buffer = session.State.StatusBuffer;
        }
        if (buffer is null)
        {
            if (local && result.Succeeded) return;
            if (result.Presentation is not null) _presenter.Presentation(result.Presentation);
            else if (warning) _presenter.Warning(message);
            else if (result.Succeeded) _presenter.LocalResult(message);
            else _presenter.Result(message, success: false);
            return;
        }

        var fields = result.Succeeded && result.Presentation is null
            ? new Dictionary<string, string?> { ["clientResult"] = "true" }
            : null;

        if (warning)
        {
            fields ??= new Dictionary<string, string?>();
            fields["clientWarning"] = "true";
        }

        var sessionEvent = new SessionEvent(
            buffer.NetworkSessionId,
            buffer.Id,
            result.Succeeded ? SessionEventKind.Server : SessionEventKind.Error,
            message,
            DateTimeOffset.Now,
            fields,
            Presentation: result.Presentation);
        StoredWindowEvent stored;
        lock (_windowTransactionGate)
        {
            var destinationExists = local
                ? buffer.Id == _localStatusBuffer.Id ||
                    _scriptWindows.Find(buffer.Id) is not null
                : session is not null && session.State.TryGetBuffer(buffer.Id, out _);
            stored = destinationExists
                ? StoreWindowEventUnsafe(
                    sessionEvent,
                    buffer.Name,
                    isReplay: false,
                    trackUnread: false,
                    assignNumber: buffer.Id != _localStatusBuffer.Id)
                : new StoredWindowEvent(false, false, false, false);
        }
        if (!stored.Stored)
        {
            if (!result.Succeeded)
            {
                if (result.Presentation is not null) _presenter.Presentation(result.Presentation);
                else _presenter.Result(message, success: false);
            }
            return;
        }
        if (stored.IsActive && !stored.IsScrolled)
        {
            if (stored.Replaced) RedrawActiveBuffer();
            else PresentWindowEvent(sessionEvent, buffer.Name, stored.DateChange);
        }
        if (stored.IsActive) RefreshWindowChrome();
    }

    internal static string FormatLocalCommandResult(string message)
    {
        var trimmed = message.TrimEnd();
        return trimmed.EndsWith(".", StringComparison.Ordinal) &&
               !trimmed.EndsWith("..", StringComparison.Ordinal)
            ? trimmed[..^1]
            : trimmed;
    }

    private StoredWindowEvent StoreWindowEventUnsafe(
        SessionEvent sessionEvent,
        string bufferName,
        bool isReplay,
        bool trackUnread,
        bool assignNumber = true)
    {
        var incomingRows = _presenter.MeasureEventRows(sessionEvent, bufferName);
        var result = _windowStates.StoreEvent(
            sessionEvent,
            incomingRows,
            previous => _presenter.MeasureEventRows(previous, bufferName),
            isReplay,
            trackUnread,
            assignNumber,
            dateChange: _preferences.DateChange);
        return new StoredWindowEvent(
            result.Stored,
            result.Replaced,
            result.IsActive,
            result.IsScrolled,
            result.EmergencyLimitReached,
            result.TotalEmergencyLimitReached,
            result.DateChange);
    }

    private readonly record struct StoredWindowEvent(
        bool Stored,
        bool Replaced,
        bool IsActive,
        bool IsScrolled,
        bool EmergencyLimitReached = false,
        bool TotalEmergencyLimitReached = false,
        SessionEvent? DateChange = null);

    private sealed record RecentConnection(IrcConnectionOptions Options, NetworkProfileId? ProfileId);

}
