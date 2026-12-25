using System.Globalization;
using Clircs.Protocol;
using Clircs.State;

namespace Clircs.Sessions;

internal sealed class ChannelListResponseProcessor(
    NetworkSessionState state,
    ServerFeatures features,
    SessionEventBuilder events)
{
    private const int MaximumDisplayedMasks = 1_024;
    private const int MaximumPendingOutsideReports = 16;

    private static readonly IReadOnlyDictionary<string, char> EntryNumerics =
        new Dictionary<string, char>(StringComparer.Ordinal)
        {
            ["367"] = 'b',
            ["348"] = 'e',
            ["346"] = 'I',
            ["344"] = 'R',
            ["728"] = 'q'
        };

    private static readonly IReadOnlyDictionary<string, char> EndNumerics =
        new Dictionary<string, char>(StringComparer.Ordinal)
        {
            ["368"] = 'b',
            ["349"] = 'e',
            ["347"] = 'I',
            ["345"] = 'R',
            ["729"] = 'q'
        };

    private readonly List<PendingRequest> _pendingRequests = [];
    private readonly List<OutsideReport> _outsideReports = [];
    private bool _outsideReportLimitReached;

    public bool TryBeginRequest(string channelName, char mode, out Guid requestId)
    {
        var comparer = new IrcNameComparer(state.CaseMapping);
        if (_pendingRequests.Any(request =>
                request.Mode == mode &&
                comparer.Equals(request.ChannelName, channelName)))
        {
            requestId = default;
            return false;
        }

        requestId = Guid.NewGuid();
        _pendingRequests.Add(new PendingRequest(requestId, channelName, mode));
        return true;
    }

    public void CancelRequest(Guid requestId)
    {
        _pendingRequests.RemoveAll(request => request.Id == requestId);
    }

    public void Reset()
    {
        _pendingRequests.Clear();
        _outsideReports.Clear();
        _outsideReportLimitReached = false;
    }

    public bool TryProcess(IrcMessage message, DateTimeOffset now, out IReadOnlyList<SessionEvent> results)
    {
        if (message.Command is "344" or "345" &&
            features.DaemonFamily != IrcDaemonFamily.IrcNet)
        {
            results = [];
            return false;
        }

        if (EntryNumerics.TryGetValue(message.Command, out var entryMode))
        {
            results = [];
            return TryAddEntry(message, entryMode);
        }

        if (EndNumerics.TryGetValue(message.Command, out var endMode))
        {
            results = Complete(message, endMode, now);
            return true;
        }

        results = [];
        return false;
    }

    private bool TryAddEntry(IrcMessage message, char mode)
    {
        if (message.Parameters.Count < 3) return true;

        var channelName = message.Parameters[1];
        var maskIndex = mode == 'q' && message.Parameters.Count >= 4 &&
            message.Parameters[2].Length == 1 && message.Parameters[2][0] == 'q'
                ? 3
                : 2;
        if (maskIndex >= message.Parameters.Count) return true;

        var setBy = maskIndex + 1 < message.Parameters.Count
            ? message.Parameters[maskIndex + 1]
            : null;
        DateTimeOffset? setAt = null;
        if (maskIndex + 2 < message.Parameters.Count &&
            long.TryParse(message.Parameters[maskIndex + 2], NumberStyles.None, CultureInfo.InvariantCulture,
                out var timestamp))
        {
            try
            {
                setAt = DateTimeOffset.FromUnixTimeSeconds(timestamp).ToLocalTime();
            }
            catch (ArgumentOutOfRangeException)
            {
                setAt = null;
            }
        }

        var entry = new ChannelListEntry(mode, message.Parameters[maskIndex], setBy, setAt);
        var report = FindOutsideReport(channelName, mode);
        if (report is null &&
            state.TryGetChannel(channelName, out var channel) &&
            channel is { IsJoined: true })
        {
            if (!channel.IsChannelListSynchronizing(mode))
            {
                channel.BeginChannelListSynchronization(mode);
            }

            channel.AddChannelListEntry(entry);
            return true;
        }

        if (report is null)
        {
            if (_outsideReportLimitReached || _outsideReports.Count >= MaximumPendingOutsideReports)
            {
                _outsideReportLimitReached = true;
                return false;
            }

            report = new OutsideReport(channelName, mode);
            _outsideReports.Add(report);
        }

        if (report.Entries.Count < MaximumDisplayedMasks || report.Entries.ContainsKey(entry.Mask))
        {
            report.Entries[entry.Mask] = entry;
        }
        else
        {
            report.Truncated = true;
        }

        return true;
    }

    private IReadOnlyList<SessionEvent> Complete(IrcMessage message, char mode, DateTimeOffset now)
    {
        if (message.Parameters.Count < 2) return [];

        var channelName = message.Parameters[1];
        var requestId = CompleteRequest(channelName, mode);
        var report = FindOutsideReport(channelName, mode);
        state.TryGetChannel(channelName, out var channel);
        IReadOnlyCollection<ChannelListEntry> entries = [];
        var buffer = state.StatusBuffer;
        if (report is not null)
        {
            entries = report.Entries.Values.ToArray();
            _outsideReports.Remove(report);
        }
        else if (channel is { IsJoined: true })
        {
            if (!channel.IsChannelListSynchronizing(mode))
            {
                channel.BeginChannelListSynchronization(mode);
            }

            channel.CompleteChannelListSynchronization(mode);
            entries = channel.ChannelList(mode);
            if (state.TryGetBuffer(channelName, out var existingBuffer))
            {
                buffer = existingBuffer!;
            }
        }

        var description = Description(mode);
        var fields = SessionEventBuilder.Fields(
            ("numeric", message.Command),
            ("channel", channelName),
            ("listMode", mode.ToString()),
            ("outputFamily", requestId is null ? null : "channel-list"),
            ("outputRequestId", requestId?.ToString("D")),
            ("outputEnd", "true"));

        if (entries.Count == 0)
        {
            var text = channel is not { IsJoined: true } && _outsideReportLimitReached
                ? string.Join(' ', message.Parameters.Skip(1))
                : $"No {description.PluralLower} set";
            return [events.Create(buffer, SessionEventKind.Server, text, now, fields)];
        }

        var rows = entries
            .Take(MaximumDisplayedMasks)
            .Select(entry => (IReadOnlyList<string>)
            [
                entry.Mask,
                string.IsNullOrWhiteSpace(entry.SetBy) ? "unknown" : entry.SetBy,
                entry.SetAt?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "unknown"
            ]).ToArray();
        var noun = entries.Count == 1 ? description.SingularLower : description.PluralLower;
        var countText = report is { Truncated: true }
            ? $"Showing {rows.Length:N0} {noun} (partial result)"
            : $"{entries.Count} {noun}";
        var presentation = new PresentationBlock(
            description.Title,
            Table: new PresentationTable(
                ["Mask", "Set by", "Set"],
                rows,
                PreserveColumns: new HashSet<int> { 0 },
                MaximumWidths: [PresentationTable.UnboundedWidth, 28, 19]),
            Summary: rows.Length < entries.Count
                ? $"Showing {rows.Length:N0} of {entries.Count:N0} {noun} (partial result)"
                : countText,
            TitleHighlight: channelName);

        return
        [
            events.Create(buffer, SessionEventKind.Server,
                $"{description.TitleText} {channelName}: {countText}", now, fields, presentation)
        ];
    }

    private OutsideReport? FindOutsideReport(string channelName, char mode)
    {
        var comparer = new IrcNameComparer(state.CaseMapping);
        return _outsideReports.Find(report =>
            report.Mode == mode && comparer.Equals(report.ChannelName, channelName));
    }

    private Guid? CompleteRequest(string channelName, char mode)
    {
        var comparer = new IrcNameComparer(state.CaseMapping);
        var index = _pendingRequests.FindIndex(request =>
            request.Mode == mode &&
            comparer.Equals(request.ChannelName, channelName));

        if (index < 0)
        {
            return null;
        }

        var requestId = _pendingRequests[index].Id;
        _pendingRequests.RemoveAt(index);
        return requestId;
    }

    private static ListDescription Description(char mode) => mode switch
    {
        'b' => new("BANS:", "Bans", "ban", "bans"),
        'e' => new("BAN EXCEPTIONS:", "Ban exceptions", "ban exception", "ban exceptions"),
        'I' => new("INVITE EXCEPTIONS:", "Invite exceptions", "invite exception", "invite exceptions"),
        'R' => new("REOP LIST:", "Reop list", "reop entry", "reop entries"),
        'q' => new("QUIETS:", "Quiets", "quiet", "quiets"),
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private sealed record PendingRequest(Guid Id, string ChannelName, char Mode);

    private sealed record OutsideReport(string ChannelName, char Mode)
    {
        public OrderedDictionary<string, ChannelListEntry> Entries { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public bool Truncated { get; set; }
    }

    private sealed record ListDescription(
        string Title,
        string TitleText,
        string SingularLower,
        string PluralLower);
}
