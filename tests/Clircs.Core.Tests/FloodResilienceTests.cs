using System.Diagnostics;
using Clircs.ConsoleClient;
using Clircs.Identity;
using Clircs.Networking;
using Clircs.Protocol;
using Clircs.Sessions;
using Clircs.State;

namespace Clircs.Core.Tests;

internal static class FloodResilienceTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("automated IRC output is paced after a small burst", OutboundTrafficIsPacedAsync);
        suite.Add("turning floodcontrol off releases queued IRC output", TurningFloodControlOffReleasesQueuedOutputAsync);
        suite.Add("IRC output queue rejects excess pending work", OutboundQueueIsBoundedAsync);
        suite.Add("canceled queued IRC output is discarded without interrupting an active write", CanceledQueuedOutputIsNotSentAsync);
        suite.Add("WHO replies follow outbound write order", WhoRepliesFollowWriteOrderAsync);
        suite.Add("automatic CTCP replies have sender and network limits", AutomaticCtcpRepliesAreLimited);
        suite.Add("scrollback reports and enforces its emergency resource boundary", EmergencyScrollbackLimitIsExplicit);
        suite.Add("old window scrollback remains available until the ordinary limit", OldWindowScrollbackIsRetainedUntilOrdinaryLimit);
        suite.Add("all window scrollback shares an application emergency boundary", TotalWindowScrollbackIsBounded);
        suite.Add("bottom viewport selection measures only visible history", BottomViewportSelectionIsLocal);
        suite.Add("automatic query creation has a hard resource limit", AutomaticQueriesAreBounded);
    }

    private static async ValueTask OutboundTrafficIsPacedAsync()
    {
        var transport = new RecordingTransport();
        await using var scheduler = new IrcOutboundScheduler(
            transport,
            burstTokens: 2,
            tokenInterval: TimeSpan.FromMilliseconds(80),
            floodControlEnabled: () => true);
        await scheduler.EnqueueAsync("one\r\n"u8.ToArray(), IrcOutboundPriority.Automation, CancellationToken.None);
        await scheduler.EnqueueAsync("two\r\n"u8.ToArray(), IrcOutboundPriority.Automation, CancellationToken.None);
        var stopwatch = Stopwatch.StartNew();
        await scheduler.EnqueueAsync("three\r\n"u8.ToArray(), IrcOutboundPriority.Automation, CancellationToken.None);
        Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(55), "The post-burst IRC line was not paced.");
    }

    private static async ValueTask TurningFloodControlOffReleasesQueuedOutputAsync()
    {
        var transport = new RecordingTransport();
        var floodControlEnabled = true;
        await using var scheduler = new IrcOutboundScheduler(
            transport,
            burstTokens: 1,
            tokenInterval: TimeSpan.FromSeconds(10),
            floodControlEnabled: () => Volatile.Read(ref floodControlEnabled));

        await scheduler.EnqueueAsync("automated\r\n"u8.ToArray(), IrcOutboundPriority.Automation, CancellationToken.None);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var pending = scheduler.Enqueue(
            "automated after burst\r\n"u8.ToArray(), IrcOutboundPriority.Automation, timeout.Token);
        Volatile.Write(ref floodControlEnabled, false);
        scheduler.FloodControlChanged();

        await pending.WaitAsync(timeout.Token);
        await scheduler.EnqueueAsync("interactive\r\n"u8.ToArray(), IrcOutboundPriority.Interactive, timeout.Token);
    }

    private static async ValueTask OutboundQueueIsBoundedAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        var token = timeout.Token;
        var transport = new BlockingTransport();
        await using var scheduler = new IrcOutboundScheduler(
            transport,
            queueLimit: 2,
            criticalQueueLimit: 1,
            burstTokens: 100,
            tokenInterval: TimeSpan.FromMilliseconds(1));

        var active = scheduler.EnqueueAsync(
            "active\r\n"u8.ToArray(), IrcOutboundPriority.Interactive, token).AsTask();
        await transport.WriteStarted.Task.WaitAsync(token);
        var pendingOne = scheduler.EnqueueAsync(
            "one\r\n"u8.ToArray(), IrcOutboundPriority.Interactive, token).AsTask();
        var pendingTwo = scheduler.EnqueueAsync(
            "two\r\n"u8.ToArray(), IrcOutboundPriority.Interactive, token).AsTask();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await scheduler.EnqueueAsync("excess\r\n"u8.ToArray(), IrcOutboundPriority.Interactive, token));
        Assert.True(exception.Message.Contains("queue is full", StringComparison.OrdinalIgnoreCase));

        var bufferId = BufferId.New();
        var waiting = scheduler.EnqueueChatWhenSpaceAvailableAsync(
            "waiting\r\n"u8.ToArray(), bufferId, token, static () => { }, static () => { });
        var canceled = scheduler.EnqueueChatWhenSpaceAvailableAsync(
            "canceled\r\n"u8.ToArray(), bufferId, cancellation.Token, static () => { }, static () => { });
        Assert.False(waiting.IsCompleted);
        Assert.False(canceled.IsCompleted);

        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => canceled.WaitAsync(token));
        Assert.True(canceled.IsCanceled);

        transport.Release.TrySetResult();
        await Task.WhenAll(active, pendingOne, pendingTwo, waiting).WaitAsync(token);
        Assert.True(transport.WrittenLines.SequenceEqual(
            ["active\r\n", "one\r\n", "two\r\n", "waiting\r\n"]));
    }

    private static async ValueTask CanceledQueuedOutputIsNotSentAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        var transport = new BlockingTransport();
        await using var scheduler = new IrcOutboundScheduler(transport);

        var active = scheduler.EnqueueAsync(
            "PING :active\r\n"u8.ToArray(), IrcOutboundPriority.Automation,
            cancellation.Token, cancelBeforeSend: true).AsTask();
        await transport.WriteStarted.Task.WaitAsync(timeout.Token);
        var queued = scheduler.EnqueueAsync(
            "NICK stale\r\n"u8.ToArray(), IrcOutboundPriority.Automation,
            cancellation.Token, cancelBeforeSend: true).AsTask();

        cancellation.Cancel();
        transport.Release.TrySetResult();
        await active.WaitAsync(timeout.Token);
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => queued.WaitAsync(timeout.Token));
        await scheduler.EnqueueAsync(
            "PING :after\r\n"u8.ToArray(), IrcOutboundPriority.Automation, timeout.Token);
        Assert.True(transport.WrittenLines.SequenceEqual(["PING :active\r\n", "PING :after\r\n"]));
    }

    private static async ValueTask WhoRepliesFollowWriteOrderAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        var transport = new BlockingTransport();
        await using var scheduler = new IrcOutboundScheduler(transport);
        var state = new NetworkSessionState(NetworkSessionId.New(), "test", IrcCaseMapping.Rfc1459);
        var processor = new IrcSessionProcessor(state, "me");

        var active = scheduler.EnqueueAsync(
            "PING hold\r\n"u8.ToArray(), IrcOutboundPriority.Critical, token).AsTask();
        await transport.WriteStarted.Task.WaitAsync(token);

        var automaticId = Guid.NewGuid();
        var manualId = Guid.NewGuid();
        var automatic = scheduler.EnqueueAsync(
            "WHO #clirc\r\n"u8.ToArray(), IrcOutboundPriority.Automation, token,
            beforeWrite: () => processor.BeginWhoRequest(automaticId, ["#clirc"], automatic: true)).AsTask();
        var manual = scheduler.EnqueueAsync(
            "WHO #clirc o\r\n"u8.ToArray(), IrcOutboundPriority.Interactive, token,
            beforeWrite: () => processor.BeginWhoRequest(manualId, ["#clirc", "o"], automatic: false)).AsTask();
        transport.Release.TrySetResult();
        await Task.WhenAll(active, automatic, manual).WaitAsync(token);

        Assert.True(transport.WrittenLines.SequenceEqual(
            ["PING hold\r\n", "WHO #clirc o\r\n", "WHO #clirc\r\n"]));
        var end = IrcMessageParser.Parse(":server 315 me #clirc :End of WHO");
        var manualReply = processor.Process(end).Single();
        var automaticReply = processor.Process(end).Single();
        Assert.Equal(manualId.ToString("D"), manualReply.Fields!["outputRequestId"]!);
        Assert.Equal(automaticId.ToString("D"), automaticReply.Fields!["outputRequestId"]!);
    }

    private static void AutomaticCtcpRepliesAreLimited()
    {
        var limiter = new AutomaticCtcpReplyLimiter();
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < 5; index++)
            Assert.True(limiter.TryAcquire("nick!user@host", now, out _));
        Assert.False(limiter.TryAcquire("nick!user@host", now, out var report));
        Assert.True(report);

        for (var index = 0; index < 15; index++)
            Assert.True(limiter.TryAcquire($"bot{index}!user@host", now, out _));
        Assert.False(limiter.TryAcquire("distributed!user@host", now, out _));

        Assert.True(limiter.TryAcquire("nick!user@host", now.AddSeconds(10), out _));
    }

    private static void EmergencyScrollbackLimitIsExplicit()
    {
        var session = NetworkSessionId.New();
        var buffer = BufferId.New();
        var now = DateTimeOffset.UtcNow;
        var history = Enumerable.Range(0, 6)
            .Select(index => Message(session, buffer, $"bot{index}", now))
            .ToList();

        Assert.True(ScrollbackRetention.EnforceEmergencyLimit(history, maximumEntries: 5));
        Assert.Equal(5, history.Count);
        Assert.True(history[0].Text.Contains("bot1", StringComparison.Ordinal));
        Assert.False(ScrollbackRetention.EnforceEmergencyLimit(history, maximumEntries: 5));
    }

    private static void OldWindowScrollbackIsRetainedUntilOrdinaryLimit()
    {
        var states = new WindowStateRegistry();
        var session = NetworkSessionId.New();
        var buffer = BufferId.New();
        var historical = DateTimeOffset.UtcNow.AddDays(-30);
        WindowStateRegistry.WindowEventStoreResult result = default;

        for (var index = 0; index <= ScrollbackRetention.MaximumEntries; index++)
        {
            result = states.StoreEvent(
                Message(session, buffer, $"bot{index}", historical),
                1,
                _ => 1,
                false,
                false);
        }

        var history = states.HistorySnapshot(buffer);
        Assert.Equal(ScrollbackRetention.MaximumEntries, history.Length);
        Assert.True(history[0].Text.Contains("bot1", StringComparison.Ordinal));
        Assert.True(history[^1].Text.Contains($"bot{ScrollbackRetention.MaximumEntries}", StringComparison.Ordinal));
        Assert.False(result.EmergencyLimitReached);
        Assert.False(result.TotalEmergencyLimitReached);
    }

    private static void BottomViewportSelectionIsLocal()
    {
        var history = Enumerable.Range(0, 250_000).ToArray();
        var measured = 0;
        var selected = ViewportHistory.SelectRows(history, 0, 30, _ =>
        {
            measured++;
            return 1;
        });

        Assert.Equal(30, selected.Count);
        Assert.Equal(30, measured);
        Assert.Equal(249_970, selected[0].Item);
        Assert.Equal(249_999, selected[^1].Item);
    }

    private static void TotalWindowScrollbackIsBounded()
    {
        var states = new WindowStateRegistry();
        var session = NetworkSessionId.New();
        var first = BufferId.New();
        var second = BufferId.New();
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < 8; index++)
        {
            states.AppendHistory(Message(session, first, $"old{index}", now.AddMinutes(-1)));
            states.AppendHistory(Message(session, second, $"new{index}", now));
        }

        Assert.True(states.EnforceTotalHistoryLimit(maximumEntries: 12, minimumEntriesPerWindow: 4));
        var firstHistory = states.HistorySnapshot(first);
        Assert.Equal(12, firstHistory.Length + states.HistorySnapshot(second).Length);
        Assert.Equal(4, firstHistory.Length);
        Assert.True(firstHistory[0].Text.Contains("old4", StringComparison.Ordinal));
        Assert.False(states.EnforceTotalHistoryLimit(maximumEntries: 12, minimumEntriesPerWindow: 4));
    }

    private static void AutomaticQueriesAreBounded()
    {
        var state = new NetworkSessionState(NetworkSessionId.New(), "test", IrcCaseMapping.Rfc1459);
        var processor = new IrcSessionProcessor(state, "me");
        SessionEvent? final = null;
        for (var index = 0; index <= 100; index++)
        {
            final = processor.Process(IrcMessageParser.Parse(
                $":bot{index}!user@host PRIVMSG me :flood")).Single();
        }

        Assert.Equal(100, state.Buffers.Count(buffer => buffer.Kind == BufferKind.Query));
        Assert.Equal(state.StatusBuffer.Id, final!.BufferId);
    }

    private static SessionEvent Message(NetworkSessionId session, BufferId buffer, string nick, DateTimeOffset now) =>
        new(session, buffer, SessionEventKind.Message, $"<{nick}> flood", now,
            new Dictionary<string, string?>
            {
                ["nick"] = nick,
                ["username"] = "user",
                ["host"] = "host"
            });

    private sealed class RecordingTransport : IIrcTransport
    {
        public string RemoteDescription => "test";
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) => new(0);
        public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask CloseAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class BlockingTransport : IIrcTransport
    {
        public TaskCompletionSource WriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> WrittenLines { get; } = [];
        public string RemoteDescription => "test";
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) => new(0);
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
        {
            WriteStarted.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            WrittenLines.Add(IrcTextEncoding.Decode(bytes.Span));
        }
        public ValueTask CloseAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
