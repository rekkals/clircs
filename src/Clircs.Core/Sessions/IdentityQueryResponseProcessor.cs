using Clircs.Protocol;
using Clircs.State;
using System.Net;

namespace Clircs.Sessions;

internal sealed class IdentityQueryResponseProcessor
{
    private const int MaximumWhoRows = 4_096;
    private const int MaximumWhowasRows = 1_024;
    private const int MaximumPendingWhowasNicknames = 16;
    private const int MaximumWhoisExtraFields = 64;
    private const int MaximumPendingWhoisResults = 16;
    private readonly NetworkSessionState _state;
    private readonly ServerFeatures _features;
    private readonly SessionEventBuilder _events;
    private readonly object _whoGate = new();
    private readonly Queue<WhoRequest> _whoRequests = [];
    private readonly List<WhoResultRow> _untrackedWhoResults = [];
    private bool _untrackedWhoTruncated;
    private readonly Dictionary<Guid, WhoisRequest> _whoisRequests = [];
    private Dictionary<string, Queue<Guid>> _whoisRequestsByNick;
    private Dictionary<string, WhoisResult> _whoisResults;
    private Dictionary<string, WhowasHistory> _whowasResults;

    public IdentityQueryResponseProcessor(
        NetworkSessionState state,
        ServerFeatures features,
        SessionEventBuilder events)
    {
        _state = state;
        _features = features;
        _events = events;
        _whoisRequestsByNick = new Dictionary<string, Queue<Guid>>(NameComparer());
        _whoisResults = new Dictionary<string, WhoisResult>(NameComparer());
        _whowasResults = new Dictionary<string, WhowasHistory>(NameComparer());
    }

    public Guid BeginWho(
        IReadOnlyList<string> arguments,
        bool automatic,
        Guid? requestId = null,
        bool operatorsOnly = false)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var target = arguments.Count == 0 ? "*" : arguments[0];
        var input = arguments.Count == 0 ? target : string.Join(' ', arguments);
        var kind = _features.IsChannel(target)
            ? WhoRequestKind.Channel
            : target.Equals("0", StringComparison.Ordinal) || target.IndexOfAny(['*', '?']) >= 0
                ? WhoRequestKind.Broad
                : WhoRequestKind.Single;
        var request = new WhoRequest(requestId ?? Guid.NewGuid(), input, target, kind, automatic)
        {
            OperatorsOnly = operatorsOnly
        };
        lock (_whoGate) _whoRequests.Enqueue(request);
        return request.Id;
    }

    public void CancelWho(Guid requestId)
    {
        lock (_whoGate)
        {
            if (_whoRequests.Count == 0) return;
            var retained = _whoRequests.Where(request => request.Id != requestId).ToArray();
            _whoRequests.Clear();
            foreach (var request in retained) _whoRequests.Enqueue(request);
        }
    }

    public Guid BeginWhois(string nickname, bool automatic)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nickname);
        var request = new WhoisRequest(Guid.NewGuid(), nickname, automatic);
        _whoisRequests.Add(request.Id, request);
        if (!_whoisRequestsByNick.TryGetValue(nickname, out var requests))
        {
            requests = [];
            _whoisRequestsByNick.Add(nickname, requests);
        }
        requests.Enqueue(request.Id);
        return request.Id;
    }

    public void CancelWhois(Guid requestId)
    {
        if (!_whoisRequests.Remove(requestId, out var request) ||
            !_whoisRequestsByNick.TryGetValue(request.Nickname, out var requests)) return;
        var retained = requests.Where(id => id != requestId).ToArray();
        requests.Clear();
        foreach (var id in retained) requests.Enqueue(id);
        if (requests.Count == 0) _whoisRequestsByNick.Remove(request.Nickname);
    }

    public void Reset()
    {
        lock (_whoGate)
        {
            _whoRequests.Clear();
            _untrackedWhoResults.Clear();
            _untrackedWhoTruncated = false;
        }

        _whoisRequests.Clear();
        _whoisRequestsByNick = new Dictionary<string, Queue<Guid>>(NameComparer());
        _whoisResults = new Dictionary<string, WhoisResult>(NameComparer());
        _whowasResults = new Dictionary<string, WhowasHistory>(NameComparer());
    }

    public void ReindexNames()
    {
        _whoisRequestsByNick = Reindex(_whoisRequestsByNick, NameComparer());
        _whoisResults = Reindex(_whoisResults, NameComparer());
        _whowasResults = Reindex(_whowasResults, NameComparer());
    }

    public bool TryProcess(
        IrcMessage message,
        DateTimeOffset now,
        out IReadOnlyList<SessionEvent> sessionEvents)
    {
        var results = new List<SessionEvent>();
        switch (message.Command)
        {
            case "352":
                ApplyWho(message);
                if (message.Parameters.Count >= 8) AddWhoResult(message);
                break;
            case "315":
                CompleteWho(message, now, results);
                break;
            case "314":
                CollectWhowas(message);
                break;
            case "406":
                // The following 369 completes the WHOWAS
                break;
            case "369":
                var whowas = CompleteWhowas(message, now);
                if (whowas is not null) results.Add(whowas);
                break;
            case "401":
                CompleteMissingWhois(message, now, results);
                break;
            case "344" when
                _features.DaemonFamily == IrcDaemonFamily.IrcNet &&
                message.Parameters.Count >= 2 &&
                _features.IsChannel(message.Parameters[1]):
                sessionEvents = [];
                return false;
            case "301" when
                message.Parameters.Count < 3 ||
                PeekWhoisRequest(message.Parameters[1]) is null &&
                !_whoisResults.ContainsKey(message.Parameters[1]):
                sessionEvents = [];
                return false;
            case var command when IsWhoisNumeric(command):
                var whois = ProcessWhois(message, now);
                if (whois is not null) results.Add(whois);
                break;
            default:
                sessionEvents = [];
                return false;
        }

        sessionEvents = results;
        return true;
    }

    public bool TryCollectUnknownWhois(IrcMessage message)
    {
        if (!message.Command.All(char.IsDigit) || message.Parameters.Count < 3) return false;
        var nick = message.Parameters[1];
        if (PeekWhoisRequest(nick) is null) return false;

        var result = GetOrCreateWhoisResult(nick);
        result.AddExtra($"Info ({message.Command})",
            CleanWhoisText(string.Join(' ', message.Parameters.Skip(2))));
        return true;
    }

    private void CompleteMissingWhois(IrcMessage message, DateTimeOffset now, ICollection<SessionEvent> results)
    {
        var missingNick = message.Parameters.Count >= 2 ? message.Parameters[1] : "unknown";
        var request = PeekWhoisRequest(missingNick);
        _whoisResults.Remove(missingNick);
        CompleteWhoisRequest(missingNick);
        if (request?.Automatic == true) return;
        var reason = message.Parameters.Count >= 3 &&
            !string.IsNullOrWhiteSpace(message.Parameters[^1])
            ? message.Parameters[^1]
            : "No such nick/channel";
        results.Add(_events.Status(
            SessionEventKind.Error,
            $"{reason}: {missingNick}",
            now,
            SessionEventBuilder.Fields(
                ("outputFamily", "whois"), ("outputTarget", missingNick),
                ("outputRequestId", request?.Id.ToString("D")),
                ("numeric", "401"), ("outputEnd", "true"))));
    }

    private void CompleteWho(IrcMessage message, DateTimeOffset now, ICollection<SessionEvent> results)
    {
        if (message.Parameters.Count >= 2 && _state.TryGetChannel(message.Parameters[1], out var whoChannel))
        {
            whoChannel!.WhoSynchronized = true;
        }
        var responseTarget = message.Parameters.Count >= 2 ? message.Parameters[1] : "*";
        WhoRequest? request;
        WhoResultRow[] rows;
        bool truncated;
        lock (_whoGate)
        {
            _whoRequests.TryDequeue(out request);
            rows = (request?.Rows ?? _untrackedWhoResults).ToArray();
            truncated = request?.Truncated ?? _untrackedWhoTruncated;
            _untrackedWhoResults.Clear();
            _untrackedWhoTruncated = false;
        }

        request ??= new WhoRequest(Guid.Empty, responseTarget, responseTarget,
            _features.IsChannel(responseTarget) ? WhoRequestKind.Channel :
            responseTarget.Equals("0", StringComparison.Ordinal) || responseTarget.IndexOfAny(['*', '?']) >= 0
                ? WhoRequestKind.Broad : WhoRequestKind.Single,
            Automatic: false);
        if (request.OperatorsOnly)
        {
            var noun = rows.Length == 1 ? "IRC operator" : "IRC operators";
            var summary = truncated
                ? $"Showing {rows.Length:N0} IRC operators (partial result)"
                : $"{rows.Length} {noun}";

            results.Add(_events.Status(
                SessionEventKind.Server,
                rows.Length == 0
                    ? $"No visible IRC operators in {request.Target}"
                    : $"IRC operators in {request.Target}: {summary}",
                now,
                SessionEventBuilder.Fields(
                    ("outputFamily", "who"), ("outputTarget", request.Target),
                    ("outputRequestId", request.Id == Guid.Empty ? null : request.Id.ToString("D")),
                    ("numeric", "315"), ("outputEnd", "true"),
                    ("clientResult", rows.Length == 0 ? "true" : null),
                    ("automatic", request.Automatic ? "true" : null)),
                rows.Length == 0 ? null : new PresentationBlock(
                    "IRC operators:",
                    Table: new PresentationTable(
                        ["Nick", "Address", "Server"],
                        rows.Select(row => (IReadOnlyList<string>)new[]
                        {
                            row.Nick, row.UserHost, row.Server
                        }).ToArray(),
                        KeepAllColumns: true,
                        MaximumWidths:
                        [
                            24,
                            PresentationTable.UnboundedWidth,
                            PresentationTable.UnboundedWidth
                        ]),
                    Summary: summary,
                    TitleHighlight: request.Target)));
            return;
        }
        var partialSummary = truncated ? $"Showing {rows.Length:N0} users (partial result)" : null;
        var here = rows.Count(row => row.Status.StartsWith("here", StringComparison.Ordinal));
        var away = rows.Length - here;
        PresentationBlock presentation;
        if (rows.Length == 0)
        {
            presentation = new PresentationBlock("WHO:", Summary: "No matching users.", TitleHighlight: request.Input);
        }
        else if (request.Kind == WhoRequestKind.Single)
        {
            presentation = new PresentationBlock(
                "WHO:", Table: WhoTable(rows, includeChannel: true), Summary: partialSummary, TitleHighlight: request.Input);
        }
        else
        {
            var operators = rows.Count(row => row.Status.EndsWith('*'));
            var noun = rows.Length == 1 ? "user" : "users";
            presentation = new PresentationBlock(
                "WHO:",
                Table: WhoTable(rows, includeChannel: request.Kind != WhoRequestKind.Channel),
                Summary: partialSummary ?? $"{rows.Length} {noun}: {here} here, {away} away, {operators} IRC operators",
                TitleHighlight: request.Input);
        }
        var resultText = partialSummary ?? $"{rows.Length} result(s)";
        results.Add(_events.Status(
            SessionEventKind.Server,
            $"WHO {request.Input}: {resultText}",
            now,
            SessionEventBuilder.Fields(
                ("outputFamily", "who"), ("outputTarget", request.Target),
                ("outputRequestId", request.Id == Guid.Empty ? null : request.Id.ToString("D")),
                ("numeric", "315"), ("outputEnd", "true"),
                ("automatic", request.Automatic ? "true" : null)),
            presentation));
    }

    private void AddWhoResult(IrcMessage message)
    {
        lock (_whoGate)
        {
            _whoRequests.TryPeek(out var request);
            var flags = message.Parameters[6];
            if (request?.OperatorsOnly == true && !flags.Contains('*')) return;

            var rows = request?.Rows ?? _untrackedWhoResults;
            if (rows.Count >= MaximumWhoRows)
            {
                if (request is null) _untrackedWhoTruncated = true;
                else request.Truncated = true;
                return;
            }

            var target = message.Parameters[1];
            var status = flags.Contains('G') ? "away" : "here";
            if (flags.Contains('*')) status += "*";
            var privilege = new string(flags.Where(symbol => _features.TryGetPrefixMode(symbol, out _)).ToArray());
            var realName = ParseWhoRealName(message.Parameters[7]);
            rows.Add(new WhoResultRow(
                message.Parameters[5], status, privilege, target,
                $"{message.Parameters[2]}@{message.Parameters[3]}", message.Parameters[4], realName));
        }
    }

    private void ApplyWho(IrcMessage message)
    {
        if (message.Parameters.Count < 7) return;
        var channelName = message.Parameters[1];
        if (!_features.IsChannel(channelName) || !_state.TryGetChannel(channelName, out var channel)) return;
        var realName = message.Parameters.Count >= 8
            ? ParseWhoRealName(message.Parameters[7])
            : null;
        var member = channel!.GetOrAddMember(
            message.Parameters[5], message.Parameters[2], message.Parameters[3], realName);
        foreach (var symbol in message.Parameters[6])
        {
            if (_features.TryGetPrefixMode(symbol, out var mode)) member.AddPrefixMode(mode);
        }
    }

    private static string FormatWhoNick(WhoResultRow row) => $"{row.Privilege.FirstOrDefault()}" switch
    {
        "\0" => row.Nick,
        var prefix => prefix + row.Nick
    };

    private static string FormatWhoStatus(WhoResultRow row) =>
        row.Status.EndsWith('*') ? $"{row.Status.TrimEnd('*')} (IRCop)" : row.Status;

    private static PresentationTable WhoTable(IReadOnlyList<WhoResultRow> rows, bool includeChannel)
    {
        includeChannel = includeChannel && rows.Any(row => row.Channel != "*");
        var includeServer = rows.Any(row => row.Server != "*");

        var columns = new List<string> { "Nick", "Status", "Address" };
        var maximumWidths = new List<int> { 24, 12, PresentationTable.UnboundedWidth };
        if (includeChannel)
        {
            columns.Add("Channel");
            maximumWidths.Add(20);
        }
        if (includeServer)
        {
            columns.Add("Server");
            maximumWidths.Add(28);
        }
        columns.Add("Name");
        maximumWidths.Add(PresentationTable.UnboundedWidth);

        return new PresentationTable(
            columns,
            rows.Select(row =>
            {
                var cells = new List<string>(columns.Count)
                {
                FormatWhoNick(row), FormatWhoStatus(row), row.UserHost
                };
                if (includeChannel) cells.Add(row.Channel == "*" ? string.Empty : row.Channel);
                if (includeServer) cells.Add(row.Server);
                cells.Add(row.RealName);
                return (IReadOnlyList<string>)cells;
            }).ToArray(),
            KeepAllColumns: true,
            MaximumWidths: maximumWidths);
    }

    private WhoisResult GetOrCreateWhoisResult(string nick)
    {
        if (!_whoisResults.TryGetValue(nick, out var result))
        {
            result = new WhoisResult(nick);
            _whoisResults.Add(nick, result);
        }

        return result;
    }

    private SessionEvent? ProcessWhois(IrcMessage message, DateTimeOffset now)
    {
        if (message.Parameters.Count < 2) return null;
        var nick = message.Parameters[1];
        var request = PeekWhoisRequest(nick);
        if (message.Command == "312" && request is null &&
            _whowasResults.TryGetValue(nick, out var history))
        {
            if (history.Truncated) return null;

            var current = history.Rows[^1];
            history.Rows[^1] = current with
            {
                Server = message.Parameters.Count >= 3 ? message.Parameters[2] : null,
                Seen = message.Parameters.Count >= 4 ? message.Parameters[3] : null
            };
            return null;
        }

        if (request is null &&
            (message.Command == "318" || _whoisResults.Count >= MaximumPendingWhoisResults) &&
            !_whoisResults.ContainsKey(nick))
        {
            return null;
        }

        var result = GetOrCreateWhoisResult(nick);

        switch (message.Command)
        {
            case "311" when message.Parameters.Count >= 6:
                result.Nick = message.Parameters[1];
                result.User = message.Parameters[2];
                result.Host = message.Parameters[3];
                result.RealName = message.Parameters[5];
                break;
            case "312" when message.Parameters.Count >= 4:
                result.Server = message.Parameters[2];
                result.ServerInfo = message.Parameters[3];
                break;
            case "319" when message.Parameters.Count >= 3 &&
                !string.IsNullOrWhiteSpace(message.Parameters[2]):
                result.ChannelChunks.Add(message.Parameters[2]);
                break;
            case "301" when message.Parameters.Count >= 3: result.Away = message.Parameters[2]; break;
            case "313" when message.Parameters.Count >= 3 &&
                !string.IsNullOrWhiteSpace(message.Parameters[2]):
                result.AddExtra("Staff", $"{message.Parameters[1]} {message.Parameters[2]}");
                break;
            case "330" when message.Parameters.Count >= 3: result.Account = message.Parameters[2]; break;
            case "307": result.Registered = true; break;
            case "335": result.Bot = true; break;
            case "275" or "671": result.Secure = true; break;
            case "320" when _features.DaemonFamily == IrcDaemonFamily.IrcNet:
                result.Secure = true;
                break;
            case "320" when message.Parameters.Count >= 3:
                result.AddExtra("Info", message.Parameters[^1]);
                break;
            case "338" when message.Parameters.Count >= 5 &&
                IPAddress.TryParse(message.Parameters[3], out _):
                result.ActualHost = NormalizeActualConnection([message.Parameters[2], message.Parameters[3]]);
                break;
            case "338" when message.Parameters.Count >= 3:
                result.ActualHost = NormalizeActualConnection([message.Parameters[2]]);
                break;
            case "378" when message.Parameters.Count >= 3:
                result.ActualHost = NormalizeActualConnection(message.Parameters.Skip(2));
                break;
            case "276" when message.Parameters.Count >= 3:
                result.AddExtra("Certificate", CleanWhoisText(message.Parameters[^1]));
                break;
            case "379" when message.Parameters.Count >= 3:
                var (modes, authFlags) = NormalizeWhoisModes(message.Parameters.Skip(2));
                if (modes is not null) result.AddExtra("Modes", modes);
                if (authFlags is not null) result.AddExtra("Auth flags", authFlags);
                break;
            case "344" when message.Parameters.Count >= 3:
                result.AddExtra("Country", CleanWhoisText(message.Parameters[^1]));
                break;
            case "569" when message.Parameters.Count >= 3:
                result.AddExtra("ASN", CleanWhoisText(message.Parameters[^1]));
                break;
            case "350" when message.Parameters.Count >= 3:
                result.AddExtra("Gateway", CleanWhoisText(message.Parameters[^1]));
                break;
            case "651" when message.Parameters.Count >= 3:
                result.AddExtra("Private channels", CleanWhoisText(message.Parameters[^1]));
                break;
            case "308" or "309" or "310" or "337" or "339" when message.Parameters.Count >= 3:
                result.AddExtra("Info", CleanWhoisText(message.Parameters[^1]));
                break;
            case "317" when message.Parameters.Count >= 4:
                if (long.TryParse(message.Parameters[2], out var idle)) result.IdleSeconds = idle;
                if (long.TryParse(message.Parameters[3], out var signOn))
                    result.SignOn = DateTimeOffset.FromUnixTimeSeconds(signOn).ToLocalTime();
                break;
            case "318":
                return CompleteWhois(nick, result, now);
        }
        return null;
    }

    private SessionEvent? CompleteWhois(string nick, WhoisResult result, DateTimeOffset now)
    {
        var request = PeekWhoisRequest(nick);
        _whoisResults.Remove(nick);
        CompleteWhoisRequest(nick);
        if (request?.Automatic == true) return null;
        var fields = new List<PresentationField>();
        Add("Address", result.User is null || result.Host is null ? null : $"{result.User}@{result.Host}");
        Add("Name", result.RealName);
        Add("Channels", string.Join(' ', result.ChannelChunks));
        var serverText = result.Server is null
            ? null
            : result.ServerInfo is null ? result.Server : $"{result.Server} [{result.ServerInfo}]";
        if (result.Secure && string.IsNullOrWhiteSpace(serverText))
            Add("Secure", "yes");
        else
            Add("Server", result.Secure ? $"{serverText} [TLS]" : serverText);
        if (result.Away is not null) Add("Away", result.Away);
        Add("Idle", result.IdleSeconds is null ? null : FormatElapsed(result.IdleSeconds.Value));
        Add("Sign-on", result.SignOn?.ToString("yyyy-MM-dd HH:mm:ss"));
        Add("Account", result.Account);
        if (result.Registered) Add("Registered", "yes");
        if (result.Bot) Add("Bot", "yes");
        if (result.ActualHost is not null && !result.ActualHost.Equals(result.Host, StringComparison.OrdinalIgnoreCase))
            Add("Real host", result.ActualHost);
        foreach (var extra in result.Extra) Add(extra.Label, extra.Value);
        var emptyResult = fields.Count == 0;
        var summary = result.ExtrasTruncated
            ? $"Showing {result.Extra.Count} extra fields (partial result)"
            : null;
        return _events.Status(
            SessionEventKind.Server,
            summary is null
                ? $"WHOIS {result.Nick}"
                : $"WHOIS {result.Nick}: {summary}",
            now,
            SessionEventBuilder.Fields(
                ("outputFamily", "whois"), ("outputTarget", result.Nick),
                ("outputRequestId", request?.Id.ToString("D")),
                ("numeric", "318"), ("outputEnd", "true")),
            emptyResult ? null : new PresentationBlock(
                "WHOIS:",
                fields,
                Summary: summary,
                TitleHighlight: result.Nick));

        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) fields.Add(new PresentationField(label, value));
        }
    }

    private void CollectWhowas(IrcMessage message)
    {
        if (message.Parameters.Count < 6) return;
        var nick = message.Parameters[1];
        if (!_whowasResults.TryGetValue(nick, out var history))
        {
            if (_whowasResults.Count >= MaximumPendingWhowasNicknames) return;

            history = new WhowasHistory();
            _whowasResults.Add(nick, history);
        }

        if (history.Rows.Count >= MaximumWhowasRows)
        {
            history.Truncated = true;
            return;
        }

        history.Rows.Add(new WhowasResult(
            nick, $"{message.Parameters[2]}@{message.Parameters[3]}", message.Parameters[5]));
    }

    private SessionEvent? CompleteWhowas(IrcMessage message, DateTimeOffset now)
    {
        if (message.Parameters.Count < 2) return null;
        var nick = message.Parameters[1];
        if (!_whowasResults.Remove(nick, out var history))
        {
            return _events.Status(
                SessionEventKind.Error,
                $"No WHOWAS history found: {nick}",
                now,
                SessionEventBuilder.Fields(
                    ("outputFamily", "whowas"), ("outputTarget", nick),
                    ("numeric", "369"), ("outputEnd", "true")));
        }

        var results = history.Rows;
        var partialSummary = history.Truncated
            ? $"Showing {results.Count:N0} entries (partial result)"
            : null;

        PresentationBlock presentation;
        if (results.Count == 1)
        {
            var result = results[0];
            var fields = new List<PresentationField>
            {
                new("Address", result.Address),
                new("Name", result.RealName)
            };
            if (result.Server is not null) fields.Add(new PresentationField("Server", result.Server));
            if (result.Seen is not null) fields.Add(new PresentationField("Seen", result.Seen));
            presentation = new PresentationBlock("WHOWAS:", fields, TitleHighlight: nick);
        }
        else
        {
            var includeServer = results.Any(result => !string.IsNullOrWhiteSpace(result.Server));
            var includeSeen = results.Any(result => !string.IsNullOrWhiteSpace(result.Seen));
            var columns = new List<string> { "Nick", "Address", "Name" };
            var maximumWidths = new List<int> { 24, 40, 32 };

            if (includeServer)
            {
                columns.Add("Server");
                maximumWidths.Add(28);
            }

            if (includeSeen)
            {
                columns.Add("Seen");
                maximumWidths.Add(28);
            }

            presentation = new PresentationBlock(
                "WHOWAS:",
                Table: new PresentationTable(
                    columns,
                    results.Select(result =>
                    {
                        var cells = new List<string>(columns.Count) { result.Nick, result.Address, result.RealName };
                        if (includeServer) cells.Add(result.Server ?? string.Empty);
                        if (includeSeen) cells.Add(result.Seen ?? string.Empty);
                        return (IReadOnlyList<string>)cells;
                    }).ToArray(),
                    KeepAllColumns: true,
                    MaximumWidths: maximumWidths),
                Summary: partialSummary,
                TitleHighlight: nick);
        }
        return _events.Status(
            SessionEventKind.Server,
            partialSummary is null ? $"WHOWAS {nick}" : $"WHOWAS {nick}: {partialSummary}",
            now,
            SessionEventBuilder.Fields(
                ("outputFamily", "whowas"), ("outputTarget", nick),
                ("numeric", "369"), ("outputEnd", "true")),
            presentation);
    }

    private WhoisRequest? PeekWhoisRequest(string nickname)
    {
        if (!_whoisRequestsByNick.TryGetValue(nickname, out var requests)) return null;
        while (requests.Count > 0)
        {
            if (_whoisRequests.TryGetValue(requests.Peek(), out var request)) return request;
            requests.Dequeue();
        }
        _whoisRequestsByNick.Remove(nickname);
        return null;
    }

    private void CompleteWhoisRequest(string nickname)
    {
        if (!_whoisRequestsByNick.TryGetValue(nickname, out var requests) || requests.Count == 0) return;
        _whoisRequests.Remove(requests.Dequeue());
        if (requests.Count == 0) _whoisRequestsByNick.Remove(nickname);
    }

    private IEqualityComparer<string> NameComparer() => new IrcNameComparer(_state.CaseMapping);

    private static Dictionary<string, TValue> Reindex<TValue>(
        Dictionary<string, TValue> source,
        IEqualityComparer<string> comparer)
    {
        var reindexed = new Dictionary<string, TValue>(comparer);
        foreach (var (key, value) in source) reindexed[key] = value;
        return reindexed;
    }

    private static bool IsWhoisNumeric(string command) => command is
        "275" or "276" or "301" or "307" or "308" or "309" or "310" or "311" or "312" or "313" or
        "317" or "318" or "319" or "320" or "330" or "335" or "337" or "338" or "339" or "344" or
        "350" or "378" or "379" or "569" or "651" or "671";

    private static string CleanWhoisText(string value)
    {
        var cleaned = value.Trim();
        foreach (var prefix in new[] { "is ", "has ", "was " })
        {
            if (cleaned.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return cleaned[prefix.Length..];
        }
        return cleaned;
    }

    private static string NormalizeActualConnection(IEnumerable<string> parameters)
    {
        var text = string.Join(' ', parameters).Trim();
        foreach (var prefix in new[]
        {
            "is connecting from ", "is actually using host ", "actually using host ",
            "is actually ", "actually "
        })
        {
            if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            text = text[prefix.Length..];
            break;
        }
        var values = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value =>
            {
                var at = value.LastIndexOf('@');
                return (at >= 0 ? value[(at + 1)..] : value).Trim('[', ']', '(', ')');
            })
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return string.Join(" [", values.Select((value, index) => index == 0 ? value : value + "]"));
    }

    private static (string? Modes, string? AuthFlags) NormalizeWhoisModes(IEnumerable<string> parameters)
    {
        var text = string.Join(' ', parameters).Trim();
        foreach (var prefix in new[] { "is using modes ", "using modes " })
        {
            if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            text = text[prefix.Length..];
            break;
        }
        const string authMarker = " authflags:";
        var authIndex = text.IndexOf(authMarker, StringComparison.OrdinalIgnoreCase);
        var modes = (authIndex < 0 ? text : text[..authIndex]).Trim();
        var authFlags = authIndex < 0 ? null : text[(authIndex + authMarker.Length)..].Trim();
        if (authFlags is "" or "[none]" || authFlags?.Equals("none", StringComparison.OrdinalIgnoreCase) == true)
            authFlags = null;
        return (modes.Length == 0 ? null : modes, authFlags);
    }

    private string ParseWhoRealName(string trailing)
    {
        var separator = trailing.IndexOf(' ');
        if (separator < 0)
        {
            return string.Empty;
        }

        var realName = trailing[(separator + 1)..];
        if (_features.DaemonFamily != IrcDaemonFamily.IrcNet)
        {
            return realName;
        }

        var serverIdSeparator = realName.IndexOf(' ');
        if (serverIdSeparator <= 0 ||
            !ServerFeatures.IsIrcNetServerId(realName[..serverIdSeparator]))
        {
            return realName;
        }

        return realName[(serverIdSeparator + 1)..];
    }

    private static string FormatElapsed(long seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
        var parts = new List<string>();
        if (span.Days > 0) parts.Add($"{span.Days}d");
        if (span.Hours > 0) parts.Add($"{span.Hours}h");
        if (span.Minutes > 0) parts.Add($"{span.Minutes}m");
        parts.Add($"{span.Seconds}s");
        return string.Join(' ', parts);
    }

    private enum WhoRequestKind { Single, Channel, Broad }

    private sealed record WhoRequest(
        Guid Id, string Input, string Target, WhoRequestKind Kind, bool Automatic)
    {
        public bool OperatorsOnly { get; init; }
        public List<WhoResultRow> Rows { get; } = [];
        public bool Truncated { get; set; }
    }

    private sealed record WhoResultRow(
        string Nick, string Status, string Privilege, string Channel,
        string UserHost, string Server, string RealName);

    private sealed record WhoisRequest(Guid Id, string Nickname, bool Automatic);

    private sealed class WhowasHistory
    {
        public List<WhowasResult> Rows { get; } = [];
        public bool Truncated { get; set; }
    }

    private sealed record WhowasResult(
        string Nick, string Address, string RealName, string? Server = null, string? Seen = null);

    private sealed class WhoisResult(string nick)
    {
        public string Nick { get; set; } = nick;
        public string? User { get; set; }
        public string? Host { get; set; }
        public string? RealName { get; set; }
        public List<string> ChannelChunks { get; } = [];
        public string? Server { get; set; }
        public string? ServerInfo { get; set; }
        public string? Away { get; set; }
        public long? IdleSeconds { get; set; }
        public DateTimeOffset? SignOn { get; set; }
        public string? Account { get; set; }
        public bool Registered { get; set; }
        public bool Bot { get; set; }
        public bool Secure { get; set; }
        public string? ActualHost { get; set; }
        private readonly List<PresentationField> _extra = [];

        public IReadOnlyList<PresentationField> Extra => _extra;
        public bool ExtrasTruncated { get; private set; }

        public void AddExtra(string label, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;

            if (_extra.Count >= MaximumWhoisExtraFields)
            {
                ExtrasTruncated = true;
                return;
            }

            _extra.Add(new PresentationField(label, value));
        }
    }
}
