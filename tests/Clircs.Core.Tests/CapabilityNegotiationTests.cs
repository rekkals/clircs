using System.Text;
using System.Threading.Channels;
using Clircs.ConsoleClient;
using Clircs.Identity;
using Clircs.Infrastructure;
using Clircs.Networking;
using Clircs.Protocol;
using Clircs.Sessions;
using Clircs.Users;

namespace Clircs.Core.Tests;

internal static class CapabilityNegotiationTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("CAP negotiation requests supported capabilities without SASL", SupportedCapabilitiesAreRequestedWithoutSaslAsync);
        suite.Add("CAP negotiation accepts a multiline capability list", MultilineCapabilityListIsCollectedAsync);
        suite.Add("CAP negotiation continues when multi-prefix is rejected", RejectedMultiPrefixIsNonfatalAsync);
        suite.Add("split CAP ACK applies capabilities only after the final line", SplitAckWaitsForCompleteReplyAsync);
        suite.Add("CAP DEL prevents a pending ACK from restoring withdrawn capabilities", DelCancelsPendingRequestAsync);
        suite.Add("echo tracking follows the negotiated capability lifetime", EchoTrackingFollowsCapabilityLifetimeAsync);
        suite.Add("outbound echo tracking resets before reconnect", OutboundEchoTrackingResetsBeforeReconnectAsync);
        suite.Add("CAP NEW waits for an outstanding capability request", NewWaitsForOutstandingRequestAsync);
        suite.Add("CAP NAK discards partial ACK and later stray ACK", NakDiscardsPartialAckAsync);
        suite.Add("CAP NAK listing one capability rejects the entire request", NakSubsetRejectsWholeRequestAsync);
        suite.Add("incoming chat continues while an automatic MODE write is pending", IncomingChatDoesNotWaitForAutomaticModeAsync);
        suite.Add("queued join policies skip a stale member and send the rest", QueuedJoinPoliciesSkipStaleMemberAsync);
        suite.Add("servers without CAP support complete ordinary registration", UnsupportedCapabilityNegotiationIsNonfatalAsync);
        suite.Add("CAP NEW can enable supported capabilities after registration", NewCapabilitiesAreRequestedAsync);
        suite.Add("server-time timestamps require capability acknowledgement", NegotiatedServerTimeControlsTimestampsAsync);
        suite.Add("message-tags does not enable server-time semantics", MessageTagsDoesNotEnableServerTimeAsync);
        suite.Add("tagged CAP messages stop strict registration", TaggedCapabilityMessagesStopStrictRegistrationAsync);
        suite.Add("one-attempt tolerance permits tagged CAP registration", ToleratedTaggedCapabilityMessagesCompleteRegistrationAsync);
        suite.Add("tagged CAP tolerance resets before the next connection", TaggedCapabilityToleranceIsOneShotAsync);
        suite.Add("tolerance does not permit other tagged registration messages", ToleranceRejectsNonCapabilityMessagesAsync);
        suite.Add("unnegotiated tagged messages close the connection", UnnegotiatedTaggedMessagesCloseConnectionAsync);
        suite.Add("CAP DEL makes later tagged messages fatal", DeletedTagCapabilitiesAreFatalAsync);
    }

    private static async ValueTask SupportedCapabilitiesAreRequestedWithoutSaslAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var session = Session(transport);
        var connecting = session.ConnectAsync(timeout.Token).AsTask();

        await AssertRegistrationStartAsync(transport, timeout.Token);
        transport.Receive(":server CAP * LS :away-notify echo-message message-tags multi-prefix server-time");
        Assert.Equal(
            "CAP REQ :multi-prefix echo-message message-tags server-time",
            await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server CAP TestNick ACK :multi-prefix echo-message message-tags server-time");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server 001 TestNick :Welcome");
        await connecting;

        Assert.Equal(IrcConnectionState.Online, session.ConnectionState);
        await DisconnectAsync(session, transport, timeout.Token);
    }

    private static async ValueTask MultilineCapabilityListIsCollectedAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var session = Session(transport);
        var connecting = session.ConnectAsync(timeout.Token).AsTask();

        await AssertRegistrationStartAsync(transport, timeout.Token);
        transport.Receive(":server CAP * LS * :away-notify echo-message account-notify message-tags");
        transport.Receive(":server CAP * LS :multi-prefix server-time");
        Assert.Equal(
            "CAP REQ :multi-prefix echo-message message-tags server-time",
            await transport.NextSentAsync(timeout.Token));
        transport.Receive(
            ":server CAP TestNick ACK :multi-prefix echo-message message-tags server-time");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server 001 TestNick :Welcome");
        await connecting;

        await DisconnectAsync(session, transport, timeout.Token);
    }

    private static async ValueTask NakDiscardsPartialAckAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var connection = new IrcClientConnection(new ScriptedTransportFactory(transport));
        var strayAckProcessed = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        connection.MessageReceived += message =>
        {
            if (message.Command == "CAP" &&
                message.Parameters.Count >= 3 &&
                message.Parameters[1] == "ACK" &&
                message.Parameters[^1] == "multi-prefix echo-message")
            {
                strayAckProcessed.TrySetResult(true);
            }

            return ValueTask.CompletedTask;
        };

        await connection.ConnectAsync(
            new IrcConnectionOptions(
                new IrcEndpoint("irc.example.test", 6667, useTls: false),
                new IrcIdentity(["TestNick"], "test", "TestUser")),
            timeout.Token);
        await AssertRegistrationStartAsync(transport, timeout.Token);

        transport.Receive(":server CAP * LS :multi-prefix echo-message");
        Assert.Equal(
            "CAP REQ :multi-prefix echo-message",
            await transport.NextSentAsync(timeout.Token));

        transport.Receive(":server CAP TestNick ACK :multi-prefix");
        transport.Receive(":server CAP TestNick NAK :multi-prefix echo-message");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));

        Assert.False(connection.IsCapabilityEnabled("multi-prefix"));
        Assert.False(connection.IsCapabilityEnabled("echo-message"));

        transport.Receive(":server 001 TestNick :Welcome");
        transport.Receive(":server CAP TestNick ACK :multi-prefix echo-message");
        await strayAckProcessed.Task.WaitAsync(timeout.Token);

        Assert.False(connection.IsCapabilityEnabled("multi-prefix"));
        Assert.False(connection.IsCapabilityEnabled("echo-message"));
        Assert.False(transport.HasPendingSentLines);

        await connection.DisconnectAsync("done", timeout.Token);
        Assert.Equal("QUIT done", await transport.NextSentAsync(timeout.Token));
    }

    private static async ValueTask NakSubsetRejectsWholeRequestAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var connection = new IrcClientConnection(new ScriptedTransportFactory(transport));

        await connection.ConnectAsync(
            new IrcConnectionOptions(
                new IrcEndpoint("irc.example.test", 6667, useTls: false),
                new IrcIdentity(["TestNick"], "test", "TestUser")),
            timeout.Token);
        await AssertRegistrationStartAsync(transport, timeout.Token);

        transport.Receive(":server CAP * LS :multi-prefix echo-message");
        Assert.Equal(
            "CAP REQ :multi-prefix echo-message",
            await transport.NextSentAsync(timeout.Token));

        transport.Receive(":server CAP TestNick NAK :echo-message");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));

        Assert.False(connection.IsCapabilityEnabled("multi-prefix"));
        Assert.False(connection.IsCapabilityEnabled("echo-message"));

        await connection.DisconnectAsync("done", timeout.Token);
        Assert.Equal("QUIT done", await transport.NextSentAsync(timeout.Token));
    }

    private static async ValueTask SplitAckWaitsForCompleteReplyAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var connection = new IrcClientConnection(new ScriptedTransportFactory(transport));
        var firstAckProcessed = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        connection.MessageReceived += message =>
        {
            if (message.Command == "CAP" &&
                message.Parameters.Count >= 3 &&
                message.Parameters[1] == "ACK" &&
                message.Parameters[^1] == "multi-prefix echo-message")
            {
                firstAckProcessed.TrySetResult(true);
            }

            return ValueTask.CompletedTask;
        };

        await connection.ConnectAsync(
            new IrcConnectionOptions(
                new IrcEndpoint("irc.example.test", 6667, useTls: false),
                new IrcIdentity(["TestNick"], "test", "TestUser")),
            timeout.Token);
        await AssertRegistrationStartAsync(transport, timeout.Token);

        transport.Receive(":server CAP * LS :multi-prefix echo-message message-tags server-time");
        Assert.Equal(
            "CAP REQ :multi-prefix echo-message message-tags server-time",
            await transport.NextSentAsync(timeout.Token));

        transport.Receive(":server CAP TestNick ACK :multi-prefix echo-message");
        await firstAckProcessed.Task.WaitAsync(timeout.Token);

        Assert.False(connection.IsCapabilityEnabled("multi-prefix"));
        Assert.False(connection.IsCapabilityEnabled("echo-message"));
        Assert.False(transport.HasPendingSentLines);

        transport.Receive(":server CAP TestNick ACK :message-tags server-time");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));

        Assert.True(connection.IsCapabilityEnabled("multi-prefix"));
        Assert.True(connection.IsCapabilityEnabled("echo-message"));
        Assert.True(connection.IsCapabilityEnabled("message-tags"));
        Assert.True(connection.IsCapabilityEnabled("server-time"));

        await connection.DisconnectAsync("done", timeout.Token);
        Assert.Equal("QUIT done", await transport.NextSentAsync(timeout.Token));
    }

    private static async ValueTask DelCancelsPendingRequestAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var connection = new IrcClientConnection(new ScriptedTransportFactory(transport));

        await connection.ConnectAsync(
            new IrcConnectionOptions(
                new IrcEndpoint("irc.example.test", 6667, useTls: false),
                new IrcIdentity(["TestNick"], "test", "TestUser")),
            timeout.Token);
        await AssertRegistrationStartAsync(transport, timeout.Token);

        transport.Receive(":server CAP * LS :multi-prefix echo-message");
        Assert.Equal(
            "CAP REQ :multi-prefix echo-message",
            await transport.NextSentAsync(timeout.Token));

        transport.Receive(":server CAP TestNick ACK :multi-prefix");
        transport.Receive(":server CAP TestNick DEL :multi-prefix");
        transport.Receive(":server CAP TestNick ACK :echo-message");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));

        Assert.False(connection.IsCapabilityEnabled("multi-prefix"));
        Assert.False(connection.IsCapabilityEnabled("echo-message"));

        transport.Receive(":server 001 TestNick :Welcome");
        transport.Receive(":server CAP TestNick NEW :multi-prefix");
        Assert.Equal("CAP REQ multi-prefix", await transport.NextSentAsync(timeout.Token));

        transport.Receive(":server CAP TestNick ACK :multi-prefix");
        transport.Receive("PING :probe");
        Assert.Equal("PONG probe", await transport.NextSentAsync(timeout.Token));

        Assert.True(connection.IsCapabilityEnabled("multi-prefix"));

        await connection.DisconnectAsync("done", timeout.Token);
        Assert.Equal("QUIT done", await transport.NextSentAsync(timeout.Token));
    }

    private static async ValueTask RejectedMultiPrefixIsNonfatalAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var session = Session(transport);
        var connecting = session.ConnectAsync(timeout.Token).AsTask();

        await AssertRegistrationStartAsync(transport, timeout.Token);
        transport.Receive(":server CAP * LS :multi-prefix");
        Assert.Equal("CAP REQ multi-prefix", await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server CAP TestNick NAK :multi-prefix");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server 001 TestNick :Welcome");
        await connecting;

        Assert.Equal(IrcConnectionState.Online, session.ConnectionState);
        await DisconnectAsync(session, transport, timeout.Token);
    }

    private static async ValueTask IncomingChatDoesNotWaitForAutomaticModeAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var releaseMode = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new ScriptedTransport((line, token) => line == "MODE #test"
            ? releaseMode.Task.WaitAsync(token)
            : Task.CompletedTask);
        await using var session = Session(transport);
        session.SetFloodControlEnabled(false);
        var connecting = session.ConnectAsync(timeout.Token).AsTask();

        await AssertRegistrationStartAsync(transport, timeout.Token);
        transport.Receive(":server 421 TestNick CAP :Unknown command");
        transport.Receive(":server 001 TestNick :Welcome");
        await connecting;

        try
        {
            transport.Receive(":TestNick!test@example JOIN #test");
            Assert.Equal("MODE #test", await transport.NextSentAsync(timeout.Token));

            var received = NextMessageAsync(session, "history while MODE waits", timeout.Token);
            transport.Receive(":Other!user@example PRIVMSG #test :history while MODE waits");
            await received;
        }
        finally
        {
            releaseMode.TrySetResult();
        }

        await DisconnectAsync(session, transport, timeout.Token);
    }

    private static async ValueTask QueuedJoinPoliciesSkipStaleMemberAsync()
    {
        using var temporary = new UserDirectoryTests.TemporaryDirectory();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new ScriptedTransport((line, cancellationToken) => line == "PING policy-test"
            ? release.Task.WaitAsync(cancellationToken)
            : Task.CompletedTask);
        var session = Session(transport);
        var profile = new NetworkProfile(
            NetworkProfileId.New(), "TestNet", [session.Options.Endpoint], session.Options.Identity);
        new NetworkProfileStore(Path.Combine(temporary.Path, "networks.toml")).Add(profile);
        var users = new NetworkUserDirectory(profile.Id);
        const UserRole autoOp = UserRole.OperatorEligible | UserRole.AutoOp;
        users.Add("Alice", "Alice!test@example.test", autoOp);
        users.Add("Bob", "Bob!test@example.test", autoOp);
        new UserDirectoryStore(Path.Combine(temporary.Path, "users")).Save(users);

        await using var application = new ClientApplication(temporary.Path);
        application.RegisterSession(session, session.Options, profile.Id);
        session.SetFloodControlEnabled(false);
        var connecting = session.ConnectAsync(token).AsTask();
        await AssertRegistrationStartAsync(transport, token);
        transport.Receive(":server 421 TestNick CAP :Unknown command");
        transport.Receive(":server 001 TestNick :Welcome");
        await connecting;

        var channel = session.State.GetOrCreateChannel("#test");
        channel.NamesSynchronized = true;
        channel.WhoSynchronized = true;
        channel.SetMemberPrefix(session.CurrentNickname, 'o', adding: true);
        var alice = channel.GetOrAddMember("Alice", "test", "example.test");
        var bob = channel.GetOrAddMember("Bob", "test", "example.test");

        try
        {
            var holding = session.SendAsync("PING", ["policy-test"], cancellationToken: token).AsTask();
            Assert.Equal("PING policy-test", await transport.NextSentAsync(token));

            var policies = application.ApplyUserPoliciesAsync(session, channel, [("Alice", alice), ("Bob", bob)]);
            Assert.False(policies.IsCompleted);
            Assert.True(channel.RemoveMember("Alice"));
            channel.GetOrAddMember("Alice", "test", "example.test");

            release.TrySetResult();
            await Task.WhenAll(holding, policies).WaitAsync(token);
            Assert.Equal("MODE #test +o Bob", await transport.NextSentAsync(token));
            Assert.False(transport.HasPendingSentLines);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private static async ValueTask UnsupportedCapabilityNegotiationIsNonfatalAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var session = Session(transport);
        var events = new List<SessionEvent>();
        session.EventRaised += events.Add;
        var connecting = session.ConnectAsync(timeout.Token).AsTask();

        await AssertRegistrationStartAsync(transport, timeout.Token);
        transport.Receive(":server 421 TestNick CAP :Unknown command");
        transport.Receive(":server 001 TestNick :Welcome");
        await connecting;

        Assert.Equal(IrcConnectionState.Online, session.ConnectionState);
        Assert.False(events.Any(item => item.Text.Contains("[421]", StringComparison.Ordinal)));
        Assert.False(events.Any(item => item.Text.Contains("Unknown command", StringComparison.Ordinal)));
        await DisconnectAsync(session, transport, timeout.Token);
    }

    private static async ValueTask NewWaitsForOutstandingRequestAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var connection = new IrcClientConnection(new ScriptedTransportFactory(transport));
        var secondNewProcessed = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        connection.MessageReceived += message =>
        {
            if (message.Command == "CAP" &&
                message.Parameters.Count >= 3 &&
                message.Parameters[1] == "NEW" &&
                message.Parameters[^1] == "message-tags server-time")
            {
                secondNewProcessed.TrySetResult(true);
            }

            return ValueTask.CompletedTask;
        };

        await connection.ConnectAsync(
            new IrcConnectionOptions(
                new IrcEndpoint("irc.example.test", 6667, useTls: false),
                new IrcIdentity(["TestNick"], "test", "TestUser")),
            timeout.Token);
        await AssertRegistrationStartAsync(transport, timeout.Token);

        transport.Receive(":server CAP * LS :away-notify");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server 001 TestNick :Welcome");

        transport.Receive(":server CAP TestNick NEW :multi-prefix echo-message");
        Assert.Equal(
            "CAP REQ :multi-prefix echo-message",
            await transport.NextSentAsync(timeout.Token));

        transport.Receive(":server CAP TestNick NEW :message-tags server-time");
        await secondNewProcessed.Task.WaitAsync(timeout.Token);
        Assert.False(transport.HasPendingSentLines);

        transport.Receive(":server CAP TestNick ACK :multi-prefix echo-message");
        Assert.Equal(
            "CAP REQ :message-tags server-time",
            await transport.NextSentAsync(timeout.Token));

        Assert.True(connection.IsCapabilityEnabled("multi-prefix"));
        Assert.True(connection.IsCapabilityEnabled("echo-message"));
        Assert.False(connection.IsCapabilityEnabled("message-tags"));
        Assert.False(connection.IsCapabilityEnabled("server-time"));

        transport.Receive(":server CAP TestNick ACK :message-tags server-time");
        transport.Receive("PING :probe");
        Assert.Equal("PONG probe", await transport.NextSentAsync(timeout.Token));

        Assert.True(connection.IsCapabilityEnabled("message-tags"));
        Assert.True(connection.IsCapabilityEnabled("server-time"));

        await connection.DisconnectAsync("done", timeout.Token);
        Assert.Equal("QUIT done", await transport.NextSentAsync(timeout.Token));
    }

    private static async ValueTask NewCapabilitiesAreRequestedAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var session = Session(transport);
        var connecting = session.ConnectAsync(timeout.Token).AsTask();

        await AssertRegistrationStartAsync(transport, timeout.Token);
        transport.Receive(":server CAP * LS :away-notify");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server 001 TestNick :Welcome");
        await connecting;

        transport.Receive(":server CAP TestNick NEW :away-notify echo-message message-tags multi-prefix server-time");
        Assert.Equal(
            "CAP REQ :multi-prefix echo-message message-tags server-time",
            await transport.NextSentAsync(timeout.Token));
        transport.Receive(
            ":server CAP TestNick ACK :multi-prefix echo-message message-tags server-time");
        await DisconnectAsync(session, transport, timeout.Token);
    }

    private static async ValueTask NegotiatedServerTimeControlsTimestampsAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var session = Session(transport);
        var connecting = session.ConnectAsync(timeout.Token).AsTask();

        await AssertRegistrationStartAsync(transport, timeout.Token);
        transport.Receive(":server CAP * LS :server-time");
        Assert.Equal(
            "CAP REQ server-time",
            await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server CAP TestNick ACK :server-time");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server 001 TestNick :Welcome");
        await connecting;

        var received = NextMessageAsync(
            session,
            "historical",
            timeout.Token);
        transport.Receive(
            "@time=2020-01-02T03:04:05.678Z " +
            ":Other!user@example PRIVMSG TestNick :historical");

        var sessionEvent = await received;
        var expected = new DateTimeOffset(
            2020, 1, 2, 3, 4, 5, 678, TimeSpan.Zero);

        Assert.Equal(expected.ToLocalTime(), sessionEvent.Timestamp);
        Assert.True(sessionEvent.ReceivedAt > sessionEvent.Timestamp);

        await DisconnectAsync(session, transport, timeout.Token);
    }

    private static async ValueTask MessageTagsDoesNotEnableServerTimeAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var session = Session(transport);
        var events = new List<SessionEvent>();
        session.EventRaised += events.Add;
        var connecting = session.ConnectAsync(timeout.Token).AsTask();

        await AssertRegistrationStartAsync(transport, timeout.Token);
        transport.Receive(":server CAP * LS :message-tags");
        Assert.Equal(
            "CAP REQ message-tags",
            await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server CAP TestNick ACK :message-tags");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server 001 TestNick :Welcome");
        await connecting;

        transport.Receive(
            "@example=value :Other!user@example TAGMSG TestNick");

        var received = NextMessageAsync(
            session,
            "current",
            timeout.Token);
        transport.Receive(
            "@time=2020-01-02T03:04:05.678Z " +
            ":Other!user@example PRIVMSG TestNick :current");

        var sessionEvent = await received;

        Assert.Equal(sessionEvent.ReceivedAt, sessionEvent.Timestamp);
        Assert.False(events.Any(item =>
            item.Text.Contains("TAGMSG", StringComparison.OrdinalIgnoreCase)));

        await DisconnectAsync(session, transport, timeout.Token);
    }

    private static async ValueTask TaggedCapabilityMessagesStopStrictRegistrationAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var session = Session(transport);
        var disconnected = new TaskCompletionSource<SessionDisconnectInfo>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        session.Disconnected += (_, info) => disconnected.TrySetResult(info);
        var connecting = session.ConnectAsync(timeout.Token).AsTask();

        await AssertRegistrationStartAsync(transport, timeout.Token);
        transport.Receive(
            "@time=2026-10-07T12:00:00.000Z " +
            ":server CAP * LS :message-tags");

        var failure = await Assert.ThrowsAsync<IrcCapabilityException>(
            () => connecting);
        var info = await disconnected.Task.WaitAsync(timeout.Token);

        Assert.True(failure.DuringRegistration);
        Assert.Equal("CAP", failure.Command);
        Assert.Equal(
            "Received message tags before tag support was negotiated",
            failure.Message);
        Assert.False(info.RetryRecommended);
        Assert.False(info.AnnounceToBuffers);
        Assert.True(info.Exception is IrcCapabilityException);
        Assert.Equal(IrcConnectionState.Failed, session.ConnectionState);
    }

    private static async ValueTask ToleratedTaggedCapabilityMessagesCompleteRegistrationAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var session = Session(transport);
        var connecting = session.ConnectAsync(
            timeout.Token,
            tolerateTaggedCapabilityMessages: true).AsTask();

        await AssertRegistrationStartAsync(transport, timeout.Token);
        transport.Receive(
            "@time=2026-10-07T12:00:00.000Z " +
            ":server CAP * LS :message-tags");
        Assert.Equal(
            "CAP REQ message-tags",
            await transport.NextSentAsync(timeout.Token));

        transport.Receive(
            "@time=2026-10-07T12:00:00.000Z " +
            ":server CAP TestNick ACK :message-tags");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));

        transport.Receive(":server 001 TestNick :Welcome");
        await connecting;

        var received = NextMessageAsync(session, "delivered", timeout.Token);
        transport.Receive(
            "@example=value " +
            ":Other!user@example PRIVMSG TestNick :delivered");
        await received;

        Assert.Equal(IrcConnectionState.Online, session.ConnectionState);
        await DisconnectAsync(session, transport, timeout.Token);
    }

    private static async ValueTask EchoTrackingFollowsCapabilityLifetimeAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var session = Session(transport);
        var connecting = session.ConnectAsync(timeout.Token).AsTask();

        await AssertRegistrationStartAsync(transport, timeout.Token);
        transport.Receive(":server CAP * LS :echo-message");
        Assert.Equal(
            "CAP REQ echo-message",
            await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server CAP TestNick ACK :echo-message");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server 001 TestNick :Welcome");
        await connecting;

        await session.SendMessageAsync(
            "#clirc",
            "before-del",
            timeout.Token);
        Assert.Equal(
            "PRIVMSG #clirc before-del",
            await transport.NextSentAsync(timeout.Token));

        var capDelProcessed = NextMessageAsync(
            session,
            "cap-del-processed",
            timeout.Token);
        transport.Receive(":server CAP TestNick DEL :echo-message");
        transport.Receive(
            ":Other!user@example PRIVMSG TestNick :cap-del-processed");
        await capDelProcessed;

        var clearedEcho = NextMessageAsync(
            session,
            "before-del",
            timeout.Token);
        transport.Receive(
            ":TestNick!test@example PRIVMSG #clirc :before-del");
        await clearedEcho;

        await session.SendMessageAsync(
            "#clirc",
            "after-del",
            timeout.Token);
        Assert.Equal(
            "PRIVMSG #clirc after-del",
            await transport.NextSentAsync(timeout.Token));

        var untrackedSelfMessage = NextMessageAsync(
            session,
            "after-del",
            timeout.Token);
        transport.Receive(
            ":TestNick!test@example PRIVMSG #clirc :after-del");
        await untrackedSelfMessage;

        await DisconnectAsync(session, transport, timeout.Token);
    }

    private static async ValueTask OutboundEchoTrackingResetsBeforeReconnectAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var firstTransport = new ScriptedTransport();
        var secondTransport = new ScriptedTransport();
        await using var session = new IrcNetworkSession(
            "test",
            new IrcConnectionOptions(
                new IrcEndpoint("irc.example.test", 6667, useTls: false),
                new IrcIdentity(["TestNick"], "test", "TestUser")),
            new ScriptedTransportFactory(firstTransport, secondTransport));

        var firstConnection = session.ConnectAsync(timeout.Token).AsTask();

        await AssertRegistrationStartAsync(firstTransport, timeout.Token);
        firstTransport.Receive(":server CAP * LS :echo-message");
        Assert.Equal(
            "CAP REQ echo-message",
            await firstTransport.NextSentAsync(timeout.Token));
        firstTransport.Receive(":server CAP TestNick ACK :echo-message");
        Assert.Equal(
            "CAP END",
            await firstTransport.NextSentAsync(timeout.Token));
        firstTransport.Receive(":server 001 TestNick :Welcome");
        await firstConnection;

        await session.SendMessageAsync(
            "#clirc",
            "from-old-connection",
            timeout.Token);
        Assert.Equal(
            "PRIVMSG #clirc from-old-connection",
            await firstTransport.NextSentAsync(timeout.Token));

        var reconnecting = session.ReconnectAsync(
            cancellationToken: timeout.Token).AsTask();
        Assert.Equal(
            "QUIT Reconnecting",
            await firstTransport.NextSentAsync(timeout.Token));

        await AssertRegistrationStartAsync(secondTransport, timeout.Token);
        secondTransport.Receive(":server CAP * LS :echo-message");
        Assert.Equal(
            "CAP REQ echo-message",
            await secondTransport.NextSentAsync(timeout.Token));
        secondTransport.Receive(":server CAP TestNick ACK :echo-message");
        Assert.Equal(
            "CAP END",
            await secondTransport.NextSentAsync(timeout.Token));
        secondTransport.Receive(":server 001 TestNick :Welcome");
        await reconnecting;

        var selfMessage = NextMessageAsync(
            session,
            "from-old-connection",
            timeout.Token);
        secondTransport.Receive(
            ":TestNick!test@example PRIVMSG #clirc :from-old-connection");
        await selfMessage;

        await DisconnectAsync(session, secondTransport, timeout.Token);
    }

    private static async ValueTask TaggedCapabilityToleranceIsOneShotAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var firstTransport = new ScriptedTransport();
        var secondTransport = new ScriptedTransport();
        await using var session = new IrcNetworkSession(
            "test",
            new IrcConnectionOptions(
                new IrcEndpoint("irc.example.test", 6667, useTls: false),
                new IrcIdentity(["TestNick"], "test", "TestUser")),
            new ScriptedTransportFactory(firstTransport, secondTransport));

        var firstConnection = session.ConnectAsync(
            timeout.Token,
            tolerateTaggedCapabilityMessages: true).AsTask();

        await AssertRegistrationStartAsync(firstTransport, timeout.Token);
        firstTransport.Receive(
            "@time=2026-10-07T12:00:00.000Z " +
            ":server CAP * LS :message-tags");
        Assert.Equal(
            "CAP REQ message-tags",
            await firstTransport.NextSentAsync(timeout.Token));
        firstTransport.Receive(
            "@time=2026-10-07T12:00:00.000Z " +
            ":server CAP TestNick ACK :message-tags");
        Assert.Equal(
            "CAP END",
            await firstTransport.NextSentAsync(timeout.Token));
        firstTransport.Receive(":server 001 TestNick :Welcome");
        await firstConnection;

        var reconnecting = session.ReconnectAsync(
            cancellationToken: timeout.Token).AsTask();
        Assert.Equal(
            "QUIT Reconnecting",
            await firstTransport.NextSentAsync(timeout.Token));

        await AssertRegistrationStartAsync(secondTransport, timeout.Token);
        secondTransport.Receive(
            "@time=2026-10-07T12:00:00.000Z " +
            ":server CAP * LS :message-tags");

        var failure = await Assert.ThrowsAsync<IrcCapabilityException>(
            () => reconnecting);

        Assert.True(failure.DuringRegistration);
        Assert.Equal("CAP", failure.Command);
        Assert.Equal(IrcConnectionState.Failed, session.ConnectionState);
    }

    private static async ValueTask ToleranceRejectsNonCapabilityMessagesAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var session = Session(transport);
        var disconnected = new TaskCompletionSource<SessionDisconnectInfo>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        session.Disconnected += (_, info) => disconnected.TrySetResult(info);
        var connecting = session.ConnectAsync(
            timeout.Token,
            tolerateTaggedCapabilityMessages: true).AsTask();

        await AssertRegistrationStartAsync(transport, timeout.Token);
        transport.Receive(
            "@time=2026-10-07T12:00:00.000Z " +
            ":server NOTICE AUTH :Registration notice");

        var failure = await Assert.ThrowsAsync<IrcCapabilityException>(
            () => connecting);
        var info = await disconnected.Task.WaitAsync(timeout.Token);

        Assert.True(failure.DuringRegistration);
        Assert.Equal("NOTICE", failure.Command);
        Assert.False(info.RetryRecommended);
        Assert.Equal(IrcConnectionState.Failed, session.ConnectionState);
    }

    private static async ValueTask UnnegotiatedTaggedMessagesCloseConnectionAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var session = Session(transport);
        var events = new List<SessionEvent>();
        var disconnected = new TaskCompletionSource<SessionDisconnectInfo>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        session.EventRaised += events.Add;
        session.Disconnected += (_, info) => disconnected.TrySetResult(info);
        var connecting = session.ConnectAsync(timeout.Token).AsTask();

        await AssertRegistrationStartAsync(transport, timeout.Token);
        transport.Receive(":server CAP * LS :message-tags server-time");
        Assert.Equal(
            "CAP REQ :message-tags server-time",
            await transport.NextSentAsync(timeout.Token));
        transport.Receive(
            ":server CAP TestNick NAK :message-tags server-time");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server 001 TestNick :Welcome");
        await connecting;

        transport.Receive(
            "@time=2020-01-02T03:04:05.678Z " +
            ":Other!user@example PRIVMSG TestNick :rejected");

        var info = await disconnected.Task.WaitAsync(timeout.Token);
        var failure = info.Exception as IrcCapabilityException;

        Assert.True(failure is not null);
        Assert.False(failure!.DuringRegistration);
        Assert.Equal("PRIVMSG", failure.Command);
        Assert.Equal(
            "Received unnegotiated message tags on PRIVMSG",
            failure.Message);
        Assert.False(info.RetryRecommended);
        Assert.True(info.AnnounceToBuffers);
        Assert.Equal(IrcConnectionState.Failed, session.ConnectionState);
        Assert.False(events.Any(item =>
            item.Fields?.GetValueOrDefault("message") == "rejected"));
    }

    private static async ValueTask DeletedTagCapabilitiesAreFatalAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new ScriptedTransport();
        await using var session = Session(transport);
        var disconnected = new TaskCompletionSource<SessionDisconnectInfo>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        session.Disconnected += (_, info) => disconnected.TrySetResult(info);
        var connecting = session.ConnectAsync(timeout.Token).AsTask();

        await AssertRegistrationStartAsync(transport, timeout.Token);
        transport.Receive(":server CAP * LS :message-tags server-time");
        Assert.Equal(
            "CAP REQ :message-tags server-time",
            await transport.NextSentAsync(timeout.Token));
        transport.Receive(
            ":server CAP TestNick ACK :message-tags server-time");
        Assert.Equal("CAP END", await transport.NextSentAsync(timeout.Token));
        transport.Receive(":server 001 TestNick :Welcome");
        await connecting;

        transport.Receive(
            ":server CAP TestNick DEL :message-tags server-time");
        transport.Receive(
            "@time=2020-01-02T03:04:05.678Z " +
            ":Other!user@example PRIVMSG TestNick :rejected-after-del");

        var info = await disconnected.Task.WaitAsync(timeout.Token);
        var failure = info.Exception as IrcCapabilityException;

        Assert.True(failure is not null);
        Assert.False(failure!.DuringRegistration);
        Assert.Equal("PRIVMSG", failure.Command);
        Assert.False(info.RetryRecommended);
        Assert.Equal(IrcConnectionState.Failed, session.ConnectionState);
    }

    private static Task<SessionEvent> NextMessageAsync(
        IrcNetworkSession session,
        string text,
        CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<SessionEvent>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        session.EventRaised += sessionEvent =>
        {
            if (sessionEvent.Fields?.GetValueOrDefault("message") == text)
            {
                completion.TrySetResult(sessionEvent);
            }
        };

        return completion.Task.WaitAsync(cancellationToken);
    }

    private static async Task AssertRegistrationStartAsync(
        ScriptedTransport transport,
        CancellationToken cancellationToken)
    {
        Assert.Equal("CAP LS 302", await transport.NextSentAsync(cancellationToken));
        Assert.Equal("NICK TestNick", await transport.NextSentAsync(cancellationToken));
        Assert.Equal("USER test 0 * :TestUser", await transport.NextSentAsync(cancellationToken));
    }

    private static async Task DisconnectAsync(
        IrcNetworkSession session,
        ScriptedTransport transport,
        CancellationToken cancellationToken)
    {
        await session.DisconnectAsync("done", cancellationToken);
        Assert.Equal("QUIT done", await transport.NextSentAsync(cancellationToken));
    }

    private static IrcNetworkSession Session(ScriptedTransport transport) => new(
        "test",
        new IrcConnectionOptions(
            new IrcEndpoint("irc.example.test", 6667, useTls: false),
            new IrcIdentity(["TestNick"], "test", "TestUser")),
        new ScriptedTransportFactory(transport));

    private sealed class ScriptedTransportFactory(
        params ScriptedTransport[] transports) : IIrcTransportFactory
    {
        private readonly Queue<ScriptedTransport> _transports = new(transports);

        public ValueTask<IIrcTransport> ConnectAsync(
            IrcTransportOptions options,
            CancellationToken cancellationToken)
        {
            if (!_transports.TryDequeue(out var transport))
            {
                throw new InvalidOperationException(
                    "No scripted transport remains for this connection attempt.");
            }

            return new ValueTask<IIrcTransport>(transport);
        }
    }

    private sealed class ScriptedTransport(
        Func<string, CancellationToken, Task>? waitForWrite = null) : IIrcTransport
    {
        private readonly Channel<byte[]> _received = Channel.CreateUnbounded<byte[]>();
        private readonly Channel<string> _sent = Channel.CreateUnbounded<string>();

        public string RemoteDescription => "scripted server";

        public void Receive(string line) =>
            _received.Writer.TryWrite(Encoding.UTF8.GetBytes(line + "\r\n"));

        public ValueTask<string> NextSentAsync(CancellationToken cancellationToken) =>
            _sent.Reader.ReadAsync(cancellationToken);

        public bool HasPendingSentLines => _sent.Reader.TryPeek(out _);

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            var bytes = await _received.Reader.ReadAsync(cancellationToken);
            bytes.CopyTo(buffer);
            return bytes.Length;
        }

        public async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
        {
            var line = Encoding.UTF8.GetString(bytes.Span).TrimEnd('\r', '\n');
            if (line.StartsWith("PING clircs-lag-", StringComparison.Ordinal))
            {
                Receive($"PONG {line[5..]}");
                return;
            }

            await _sent.Writer.WriteAsync(line, cancellationToken);
            if (waitForWrite is not null)
            {
                await waitForWrite(line, cancellationToken);
            }
        }

        public ValueTask CloseAsync(CancellationToken cancellationToken)
        {
            _received.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
