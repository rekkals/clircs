using Clircs.ConsoleClient;
using Clircs.Identity;
using Clircs.Sessions;
using Clircs.State;
using Clircs.Networking;

namespace Clircs.Core.Tests;

internal static class LoggingTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("logging rules inherit and persist target overrides", RulesPersist);
        suite.Add("event logger writes daily UTF-8 files by window kind", WritesDailyFilesAsync);
        suite.Add("log paths keep distinct channel names separate", DistinctChannelLogPathsAsync);
        suite.Add("log paths escape special and long names", EscapesLogPathSegmentsAsync);
        suite.Add("event logger retains a burst larger than its former queue", RetainsLargeBurstAsync);
        suite.Add("log checkpoints flush queued entries and allow continued logging", FlushesWithoutStoppingAsync);
        suite.Add("log checkpoints report write failures and allow recovery", ReportsFlushFailureAndRecoversAsync);
        suite.Add("log checkpoints handle cancellation and a stopped writer", HandlesUnavailableFlushAsync);
        suite.Add("log formatter records semantic events but skips startup UI", FormatsSemanticEvents);
        suite.Add("logging status shows network and effective window rules", StatusPresentationIsReadable);
        suite.Add("session logging stays isolated and expires with its session", SessionRulesAreTemporary);
        suite.Add("session logs are stored apart from profile logs", WritesSessionFilesAsync);
        suite.Add("concurrent manual connections get separate log folders", ConcurrentSessionsGetSeparateFoldersAsync);
    }

    private static void RulesPersist()
    {
        using var temporary = new TemporaryDirectory();
        var path = Path.Combine(temporary.Path, "logging.json");
        var id = NetworkProfileId.New();
        var store = new LoggingSettingsStore(path);

        Assert.False(store.IsEnabled(id, "#clircs"));
        store.SetNetwork(id, "EFnet", true);
        Assert.True(store.IsEnabled(id, "#clircs"));
        store.SetTarget(id, "EFnet", "#clircs", false);
        Assert.False(store.IsEnabled(id, "#clircs"));
        Assert.True(store.IsEnabled(id, "#other"));
        Assert.True(store.IsEnabled(id, "=whois"));
        Assert.False(store.IsEnabled(id, "=whois", windowRule: true));
        store.SetTarget(id, "EFnet", "=whois", false);
        store.SetTarget(id, "EFnet", "=whois", true, windowRule: true);

        var reloaded = new LoggingSettingsStore(path);
        Assert.False(reloaded.IsEnabled(id, "#clircs"));
        Assert.True(reloaded.IsEnabled(id, "#other"));
        Assert.False(reloaded.IsEnabled(id, "=whois"));
        Assert.True(reloaded.IsEnabled(id, "=WHOIS", windowRule: true));
        reloaded.SetNetwork(id, "EFnet", false);
        Assert.True(reloaded.TargetOverride(id, "#clircs") is null);
        Assert.True(reloaded.IsEnabled(id, "=whois", windowRule: true));
    }

    private static async ValueTask WritesDailyFilesAsync()
    {
        using var temporary = new TemporaryDirectory();
        var timestamp = new DateTimeOffset(2026, 7, 28, 12, 34, 56, TimeSpan.Zero);
        var writer = new EventLogWriter(temporary.Path);
        writer.Enqueue("EFnet", BufferKind.Channel, "#clircs", timestamp, ["<slakker> hello"]);
        writer.Enqueue("EFnet", BufferKind.Query, "rekkals", timestamp, ["<rekkals> hi"]);
        writer.Enqueue("EFnet", BufferKind.Status, "status", timestamp, ["Connected."]);
        writer.Enqueue("EFnet", BufferKind.Diagnostics, "=debug", timestamp, [">> CAP LS 302"]);
        writer.Enqueue("EFnet", BufferKind.DccChat, "=whois", timestamp, ["DCC chat"]);
        writer.Enqueue("EFnet", BufferKind.Results, "=whois", timestamp, ["WHOIS results"]);
        writer.Enqueue("EFnet", BufferKind.Script, "=rosc.clients", timestamp, ["Client connected"]);
        await writer.DisposeAsync();

        var channel = Path.Combine(temporary.Path, "EFnet", "#clircs", "2026-07-28.log");
        var query = Path.Combine(temporary.Path, "EFnet", "queries", "rekkals", "2026-07-28.log");
        var status = Path.Combine(temporary.Path, "EFnet", "status", "2026-07-28.log");
        var debug = Path.Combine(temporary.Path, "EFnet", "debug", "2026-07-28.log");
        var dccChat = Path.Combine(temporary.Path, "EFnet", "=whois", "2026-07-28.log");
        var results = Path.Combine(temporary.Path, "EFnet", "windows", "=whois", "2026-07-28.log");
        var script = Path.Combine(temporary.Path, "EFnet", "windows", "=rosc.clients", "2026-07-28.log");
        Assert.True(File.Exists(channel));
        Assert.True(File.Exists(query));
        Assert.True(File.Exists(status));
        Assert.True(File.Exists(debug));
        Assert.Equal("[12:34:56] DCC chat", File.ReadAllText(dccChat).Trim());
        Assert.Equal("[12:34:56] WHOIS results", File.ReadAllText(results).Trim());
        Assert.Equal("[12:34:56] Client connected", File.ReadAllText(script).Trim());
        Assert.Equal("[12:34:56] <slakker> hello", File.ReadAllText(channel).Trim());
        Assert.Equal("[12:34:56] >> CAP LS 302", File.ReadAllText(debug).Trim());
    }

    private static async ValueTask DistinctChannelLogPathsAsync()
    {
        using var temporary = new TemporaryDirectory();
        var timestamp = new DateTimeOffset(2026, 9, 27, 12, 34, 56, TimeSpan.Zero);
        var writer = new EventLogWriter(temporary.Path);

        writer.Enqueue("EFnet", BufferKind.Channel, "#a/b", timestamp, ["slash channel"]);
        writer.Enqueue("EFnet", BufferKind.Channel, "#a_b", timestamp, ["underscore channel"]);
        await writer.DisposeAsync();

        var slashPath = Path.Combine(
            temporary.Path, "EFnet", "#a,2Fb", "2026-09-27.log");
        var underscorePath = Path.Combine(
            temporary.Path, "EFnet", "#a_b", "2026-09-27.log");

        Assert.Equal("[12:34:56] slash channel", File.ReadAllText(slashPath).Trim());
        Assert.Equal("[12:34:56] underscore channel", File.ReadAllText(underscorePath).Trim());
    }

    private static async ValueTask EscapesLogPathSegmentsAsync()
    {
        using var temporary = new TemporaryDirectory();
        await using var writer = new EventLogWriter(temporary.Path);
        var timestamp = new DateTimeOffset(2026, 9, 27, 12, 34, 56, TimeSpan.Zero);
        const string date = "2026-09-27.log";

        Assert.Equal(
            Path.Combine(temporary.Path, "EFnet", "#chat,2E", date),
            writer.PathFor("EFnet", BufferKind.Channel, "#chat.", timestamp));

        Assert.Equal(
            Path.Combine(temporary.Path, ",43ON", "status", date),
            writer.PathFor("CON", BufferKind.Status, "status", timestamp));
        Assert.Equal(
            Path.Combine(temporary.Path, ",2C43ON", "status", date),
            writer.PathFor(",43ON", BufferKind.Status, "status", timestamp));

        Assert.Equal(
            Path.Combine(temporary.Path, "EFnet", "#caf,C3,A9", date),
            writer.PathFor("EFnet", BufferKind.Channel, "#café", timestamp));

        var longA = writer.PathFor(
            "EFnet", BufferKind.Channel, "#" + new string('a', 180) + "x", timestamp);
        var longB = writer.PathFor(
            "EFnet", BufferKind.Channel, "#" + new string('a', 180) + "y", timestamp);

        Assert.False(string.Equals(longA, longB, StringComparison.OrdinalIgnoreCase));
        Assert.True(Path.GetFileName(Path.GetDirectoryName(longA)!).Length <= 120);
        Assert.True(Path.GetFileName(Path.GetDirectoryName(longB)!).Length <= 120);
    }

    private static async ValueTask RetainsLargeBurstAsync()
    {
        const int eventCount = 5_000;
        using var temporary = new TemporaryDirectory();
        var timestamp = new DateTimeOffset(2026, 8, 25, 12, 34, 56, TimeSpan.Zero);
        var writer = new EventLogWriter(temporary.Path);
        for (var index = 0; index < eventCount; index++)
        {
            Assert.Equal(ResourceQueueWriteResult.Accepted, writer.Enqueue(
                "EFnet", BufferKind.Channel, "#clircs", timestamp, [$"<flooder> line {index}"]));
        }
        await writer.DisposeAsync();

        var path = Path.Combine(temporary.Path, "EFnet", "#clircs", "2026-08-25.log");
        var lines = File.ReadAllLines(path);
        Assert.Equal(eventCount, lines.Length);
        Assert.True(lines[0].EndsWith("line 0", StringComparison.Ordinal));
        Assert.True(lines[^1].EndsWith($"line {eventCount - 1}", StringComparison.Ordinal));
    }

    private static async ValueTask FlushesWithoutStoppingAsync()
    {
        using var temporary = new TemporaryDirectory();
        await using var writer = new EventLogWriter(temporary.Path);
        var timestamp = new DateTimeOffset(2026, 10, 21, 12, 34, 56, TimeSpan.Zero);
        const int eventCount = 600;

        for (var index = 0; index < eventCount; index++)
        {
            Assert.Equal(ResourceQueueWriteResult.Accepted, writer.Enqueue(
                "EFnet", BufferKind.Channel, "#clircs", timestamp,
                [$"line {index}: café こんにちは 😀"]));
        }

        Assert.Equal(ResourceQueueWriteResult.Accepted, writer.EnqueueSession(
            new IrcEndpoint("irc.example.test", 6667, false),
            NetworkSessionId.New(), BufferKind.Status, "status", timestamp,
            ["session entry"]));

        await writer.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var channelPath = Path.Combine(
            temporary.Path, "EFnet", "#clircs", "2026-10-21.log");
        var sessionPath = Path.Combine(
            temporary.Path, "session", "irc.example.test_6667",
            "status", "2026-10-21.log");
        var lines = File.ReadAllLines(channelPath);

        Assert.Equal(eventCount, lines.Length);
        for (var index = 0; index < eventCount; index++)
        {
            Assert.Equal($"[12:34:56] line {index}: café こんにちは 😀", lines[index]);
        }
        Assert.Equal("[12:34:56] session entry", File.ReadAllText(sessionPath).Trim());

        Assert.Equal(ResourceQueueWriteResult.Accepted, writer.Enqueue(
            "EFnet", BufferKind.Channel, "#clircs", timestamp, ["after checkpoint"]));
        await writer.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));

        lines = File.ReadAllLines(channelPath);
        Assert.Equal(eventCount + 1, lines.Length);
        Assert.Equal("[12:34:56] after checkpoint", lines[^1]);
    }

    private static async ValueTask ReportsFlushFailureAndRecoversAsync()
    {
        using var temporary = new TemporaryDirectory();
        var blockedDirectory = Path.Combine(temporary.Path, "EFnet");
        File.WriteAllText(blockedDirectory, "A file prevents creation of the log directory.");

        await using var writer = new EventLogWriter(temporary.Path);
        var errors = new List<string>();
        writer.ErrorRaised += errors.Add;
        var timestamp = new DateTimeOffset(2026, 10, 21, 12, 34, 56, TimeSpan.Zero);

        Assert.Equal(ResourceQueueWriteResult.Accepted, writer.Enqueue(
            "EFnet", BufferKind.Channel, "#clircs", timestamp, ["cannot write"]));

        var failure = await Assert.ThrowsAsync<IOException>(() =>
            writer.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(failure.InnerException is IOException or UnauthorizedAccessException);
        Assert.Equal(1, errors.Count);
        Assert.True(errors[0].StartsWith("Logging failed:", StringComparison.Ordinal));

        File.Delete(blockedDirectory);
        Assert.Equal(ResourceQueueWriteResult.Accepted, writer.Enqueue(
            "EFnet", BufferKind.Channel, "#clircs", timestamp, ["recovered"]));
        await writer.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var path = Path.Combine(
            temporary.Path, "EFnet", "#clircs", "2026-10-21.log");
        Assert.Equal("[12:34:56] recovered", File.ReadAllText(path).Trim());
        Assert.Equal(1, errors.Count);
    }

    private static async ValueTask HandlesUnavailableFlushAsync()
    {
        using var temporary = new TemporaryDirectory();
        await using var writer = new EventLogWriter(temporary.Path);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            writer.FlushAsync(cancellation.Token));

        var timestamp = new DateTimeOffset(2026, 10, 21, 12, 34, 56, TimeSpan.Zero);
        Assert.Equal(ResourceQueueWriteResult.Accepted, writer.Enqueue(
            "EFnet", BufferKind.Status, "status", timestamp, ["still logging"]));
        await writer.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var path = Path.Combine(
            temporary.Path, "EFnet", "status", "2026-10-21.log");
        Assert.Equal("[12:34:56] still logging", File.ReadAllText(path).Trim());

        await writer.DisposeAsync();
        await Assert.ThrowsAsync<IOException>(() =>
            writer.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ResourceQueueWriteResult.Completed, writer.Enqueue(
            "EFnet", BufferKind.Status, "status", timestamp, ["too late"]));
    }

    private static void FormatsSemanticEvents()
    {
        var session = NetworkSessionId.New();
        var buffer = BufferId.New();
        var message = new SessionEvent(
            session,
            buffer,
            SessionEventKind.Message,
            "ignored",
            DateTimeOffset.Now,
            new Dictionary<string, string?>
            {
                ["nick"] = "slakker",
                ["message"] = "hello",
                ["nickPrefix"] = "@"
            });
        Assert.Equal("<@slakker> hello", TranscriptFormatter.FormatLines(message).Single());

        var presentation = message with
        {
            Kind = SessionEventKind.Server,
            Presentation = new PresentationBlock(
                "WHOIS: slakker",
                [new PresentationField("Address", "~slakker@example.net")])
        };
        Assert.Equal("WHOIS: slakker,Address  ~slakker@example.net",
            string.Join(',', TranscriptFormatter.FormatLines(presentation)));

        var startup = message with
        {
            Fields = new Dictionary<string, string?> { ["event"] = "startup" }
        };
        Assert.Equal(0, TranscriptFormatter.FormatLines(startup).Count);

        var debug = message with
        {
            Kind = SessionEventKind.Diagnostic,
            Text = ">> AUTHENTICATE payload"
        };
        Assert.Equal(">> AUTHENTICATE payload", TranscriptFormatter.FormatLines(debug).Single());

        var transientProgress = message with
        {
            Kind = SessionEventKind.Status,
            Text = "DCC SEND #4: 50%",
            Fields = new Dictionary<string, string?>
            {
                ["history.transientKey"] = "dcc.transfer.4"
            }
        };
        Assert.Equal(0, TranscriptFormatter.FormatLines(transientProgress).Count);

        var themedJoin = message with
        {
            Kind = SessionEventKind.Join,
            Text = "themed output is irrelevant",
            Fields = new Dictionary<string, string?>
            {
                ["nick"] = "slakker",
                ["username"] = "~slakker",
                ["host"] = "example.net",
                ["channel"] = "#clircs"
            }
        };
        Assert.Equal("--> slakker [~slakker@example.net] joined #clircs",
            TranscriptFormatter.FormatLines(themedJoin).Single());
    }

    private static void StatusPresentationIsReadable()
    {
        var channel = new BufferState(
            BufferId.New(), NetworkSessionId.New(), BufferKind.Channel, "#ereet");
        var overridden = ClientApplication.LoggingStatusText(
            "EFnet", channel, networkEnabled: false, windowOverride: true);
        Assert.Equal("Logging is enabled for #ereet (EFnet)", overridden);

        var inherited = ClientApplication.LoggingStatusText(
            "EFnet", channel, networkEnabled: true, windowOverride: null);
        Assert.Equal("Network logging is enabled for EFnet", inherited);

        var query = channel with { Kind = BufferKind.Query, Name = "rekkals" };
        var disabled = ClientApplication.LoggingStatusText(
            "EFnet", query, networkEnabled: true, windowOverride: false);
        Assert.Equal("Logging is disabled for rekkals (EFnet)", disabled);
    }

    private static void SessionRulesAreTemporary()
    {
        var settings = new SessionLoggingSettings();
        var first = NetworkSessionId.New();
        var second = NetworkSessionId.New();

        settings.Set(first, "#clircs", true);
        Assert.True(settings.IsEnabled(first, "#CLIRCS"));
        Assert.False(settings.IsEnabled(second, "#clircs"));

        settings.Set(first, "=whois", true, windowRule: true);
        Assert.True(settings.IsEnabled(first, "=whois", windowRule: true));
        Assert.False(settings.IsEnabled(first, "=whois"));
        Assert.False(settings.IsEnabled(second, "=whois", windowRule: true));

        settings.ClearSession(first);
        Assert.False(settings.IsEnabled(first, "#clircs"));
        Assert.False(settings.IsEnabled(first, "=whois", windowRule: true));
    }

    private static async ValueTask WritesSessionFilesAsync()
    {
        using var temporary = new TemporaryDirectory();
        var timestamp = new DateTimeOffset(2026, 9, 23, 12, 34, 56, TimeSpan.Zero);
        var endpoint = new IrcEndpoint("irc.example.test", 6667, false);
        var sessionId = NetworkSessionId.New();
        var writer = new EventLogWriter(temporary.Path);

        writer.Enqueue("EFnet", BufferKind.Channel, "#clircs", timestamp, ["profile line"]);
        writer.EnqueueSession(
            endpoint, sessionId, BufferKind.Channel, "#clircs", timestamp, ["session line"]);
        await writer.DisposeAsync();

        var profilePath = Path.Combine(
            temporary.Path, "EFnet", "#clircs", "2026-09-23.log");
        var sessionPath = Path.Combine(
            temporary.Path, "session", "irc.example.test_6667",
            "#clircs", "2026-09-23.log");

        Assert.Equal("[12:34:56] profile line", File.ReadAllText(profilePath).Trim());
        Assert.Equal("[12:34:56] session line", File.ReadAllText(sessionPath).Trim());
    }

    private static async ValueTask ConcurrentSessionsGetSeparateFoldersAsync()
    {
        using var temporary = new TemporaryDirectory();
        var timestamp = new DateTimeOffset(2026, 9, 23, 12, 34, 56, TimeSpan.Zero);
        var endpoint = new IrcEndpoint("irc.example.test", 6667, false);
        var first = NetworkSessionId.New();
        var second = NetworkSessionId.New();
        var third = NetworkSessionId.New();
        var writer = new EventLogWriter(temporary.Path);

        writer.EnqueueSession(endpoint, first, BufferKind.Status, "status", timestamp, ["first"]);
        writer.EnqueueSession(endpoint, second, BufferKind.Status, "status", timestamp, ["second"]);
        writer.ReleaseSession(first);
        writer.EnqueueSession(endpoint, third, BufferKind.Status, "status", timestamp, ["third"]);
        await writer.DisposeAsync();

        var basePath = Path.Combine(
            temporary.Path, "session", "irc.example.test_6667", "status", "2026-09-23.log");
        var secondPath = Path.Combine(
            temporary.Path, "session", "irc.example.test_6667_2", "status", "2026-09-23.log");

        var baseLines = File.ReadAllLines(basePath);
        Assert.Equal(2, baseLines.Length);
        Assert.Equal("[12:34:56] first", baseLines[0]);
        Assert.Equal("[12:34:56] third", baseLines[1]);
        Assert.Equal("[12:34:56] second", File.ReadAllText(secondPath).Trim());
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"clircs-logging-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
