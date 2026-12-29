using Clircs.ConsoleClient;
using Clircs.Identity;
using Clircs.Protocol;
using Clircs.Protocol.Testing;
using Clircs.Sessions;
using Clircs.State;

namespace Clircs.Core.Tests;

internal static class SessionTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("005 updates only its network's server features", IsupportUpdatesFeatures);
        suite.Add("005 retains only the features clircs uses", IsupportRetainsUsedFeatures);
        suite.Add("005 removals restore safe feature defaults", IsupportRemovalsRestoreDefaults);
        suite.Add("malformed known 005 values do not replace valid negotiated state", MalformedIsupportIsRejectedAtomically);
        suite.Add("CASEMAPPING changes reindex pending IRC nickname state", PendingNamesFollowNegotiatedCaseMapping);
        suite.Add("STATUSMSG channel messages route to the underlying channel", StatusMessageRouting);
        suite.Add("daemon detection is advisory and connection-specific", DaemonDetectionIsAdvisory);
        suite.Add("IRCnet 042 identifies the daemon and formats the unique ID", IrcNetUniqueIdIsFormatted);
        suite.Add("IRCnet 020 formats the pre-registration wait message", IrcNetConnectionWaitIsFormatted);
        suite.Add("numeric 010 formats a server redirect without following it", ServerRedirectIsFormatted);
        suite.Add("IRCnet 043 applies a forced nickname without duplicating its NICK echo", IrcNetForcedNicknameIsAppliedOnce);
        suite.Add("IRCnet 320 becomes TLS state without redefining other WHOIS replies", IrcNetWhoisTlsIsRecognized);
        suite.Add("IRCnet 352 removes its server ID without corrupting ordinary real names", IrcNetWhoServerIdIsRemoved);
        suite.Add("IRCnet 364 removes its server ID without corrupting ordinary descriptions", IrcNetLinksServerIdIsRemoved);
        suite.Add("IRCnet 344/345 produce a reop list without stealing WHOIS country replies", IrcNetReopListDoesNotCollideWithWhoisCountry);
        suite.Add("major daemon registration signatures retain their advertised capabilities", MajorDaemonSignatures);
        suite.Add("major daemon WHOIS transcripts complete without raw numeric leakage", MajorDaemonWhoisTranscripts);
        suite.Add("channel messages route to channel buffers", ChannelMessageRouting);
        suite.Add("channel nickname mentions become highlight activity", ChannelHighlightRouting);
        suite.Add("private messages route to sender query buffers", QueryMessageRouting);
        suite.Add("CTCP ACTION becomes a semantic action", CtcpActionRouting);
        suite.Add("ordinary CTCP requests do not create query buffers", CtcpRequestsDoNotCreateQueries);
        suite.Add("INVITE carries structured personal-protection evidence", InviteCarriesProtectionEvidence);
        suite.Add("numeric 341 becomes a routed invite confirmation", InviteConfirmationIsFormatted);
        suite.Add("remote terminal escape characters are removed", TerminalEscapesAreRemoved);
        suite.Add("remote bidirectional controls cannot reorder terminal output", BidirectionalControlsAreRemoved);
        suite.Add("self nickname changes update session identity", SelfNickUpdatesIdentity);
        suite.Add("nickname failures are formatted without raw numerics", NicknameFailuresAreFormatted);
        suite.Add("channel chat carries the speaker's highest privilege prefix", ChannelChatCarriesPrivilegePrefix);
        suite.Add("MODE events render in the affected channel", ModeEventsRouteToChannel);
        suite.Add("numeric 324 silently syncs joins and correlates manual MODE queries", ModeNumericSynchronizesSilently);
        suite.Add("numeric 325 identifies a channel's unique operator", UniqueChannelOperatorIsFormatted);
        suite.Add("server-confirmed user modes remain synchronized", UserModesRemainSynchronized);
        suite.Add("JOIN failures are formatted without raw numerics", JoinFailuresAreFormatted);
        suite.Add("ISON replies remain internal instead of rendering raw 303", IsonRepliesAreSilent);
        suite.Add("MONITOR replies remain internal instead of rendering raw numerics", MonitorRepliesAreSilent);
        suite.Add("caller-ID permission and ACCEPT replies are formatted", CallerIdRepliesAreFormatted);
        suite.Add("ACCEPT caps entries within a reply line and resets after completion", AcceptCapsAndResets);
        suite.Add("numeric 531 preserves its server-provided explanation", RestrictedMessageErrorPreservesServerText);
        suite.Add("incoming caller-ID blocks are formatted and routed", IncomingCallerIdBlockIsFormatted);
        suite.Add("channel permission errors are formatted without raw numerics", PermissionErrorsAreFormatted);
        suite.Add("numeric 421 becomes a readable unknown-command error", UnknownCommandIsFormatted);
        suite.Add("manual TOPIC replies are correlated without creating joined-channel state", TopicSetterRoutesToChannel);
        suite.Add("numeric 331 clears stale topic state and routes to the channel", NoTopicClearsChannelState);
        suite.Add("numeric 329 renders channel creation time in the channel", ChannelCreationRoutesToChannel);
        suite.Add("automatic join information is distinguished from later output", AutomaticJoinInformationIsMarked);
        suite.Add("LINKS replies produce a formatted table without raw numerics", LinksProducesInformationBox);
        suite.Add("STATS p replies produce a formatted operator table", StatsOperatorsProduceInformationBox);
        suite.Add("LINKS and STATS p cap retained rows and reset after completion", LinksAndStatsOperatorsCapAndReset);
        suite.Add("STATS u preserves server uptime text and suppresses its terminator", StatsUptimePreservesServerText);
        suite.Add("MOTD replies render without numeric prefixes", MotdNumericsAreHidden);
        suite.Add("WHOIS WHO and CTCP replies carry semantic routing fields", ResultRepliesAreTagged);
        suite.Add("away replies suppress duplicates while preserving WHOIS and resetting on disconnect", WhoisAwayFieldContainsMessage);
        suite.Add("nickname WHO uses the labeled table without totals", NicknameWhoUsesTable);
        suite.Add("WHO formatting follows the requested input kind", WhoFormattingFollowsInputKind);
        suite.Add("IRC operator WHO filters display while preserving state and later WHO", IrcOpsFiltersDisplayOnly);
        suite.Add("WHO caps retained rows and resets while applying overflow rows to channel state", WhoCapsAndResets);
        suite.Add("WHOIS idle host and TLS fields are concise", WhoisFieldsAreConcise);
        suite.Add("overlapping WHOIS replies retain their request identities", OverlappingWhoisRequestsRetainIdentity);
        suite.Add("unknown WHOIS numerics retain all significant parameters", UnknownWhoisNumericsAreLossless);
        suite.Add("WHOIS caps extras and untracked results while allowing tracked requests", WhoisCapsAndResets);
        suite.Add("known numerics take precedence over WHOIS extension collection", KnownNumericPrecedesWhoisExtension);
        suite.Add("query response state is discarded on reconnect", QueryResponseStateResetsOnReconnect);
        suite.Add("connection health probes after 90 seconds and waits 120 seconds", ConnectionHealthUsesConservativeDeadlines);
        suite.Add("Solanum connecting-from WHOIS is normalized as an actual host", SolanumWhoisActualHostIsNormalized);
        suite.Add("Plexus WHOIS host and modes are normalized", PlexusWhoisFieldsAreNormalized);
        suite.Add("failed WHOIS does not produce an empty trailing box", FailedWhoisHasNoTrailingBox);
        suite.Add("channel forwarding and URLs are formatted without raw numerics", ForwardAndChannelUrlAreFormatted);
        suite.Add("WHOWAS replies produce a formatted result without raw numerics", WhowasIsFormatted);
        suite.Add("missing WHOWAS history produces one routed error without an information box", MissingWhowasIsFormatted);
        suite.Add("WHOWAS caps pending history and preserves retained row details", WhowasCapsAndResets);
        suite.Add("716 and 717 combine into one routed caller-ID notice", CallerIdNumericsCombine);
        suite.Add("ordinary notices carry configurable notice routing", OrdinaryNoticesAreTagged);
        suite.Add("server notices retain formatting and carry separate routing", ServerNoticesAreTagged);
        suite.Add("bare server notice sources follow connection metadata", BareServerNoticeSourcesFollowMetadata);
        suite.Add("CTCP replies remain separate from server notices", CtcpRepliesRemainSeparateFromServerNotices);
        suite.Add("notice families retain independent connection-scoped routes", NoticeFamiliesRemainConnectionScoped);
        suite.Add("WALLOPS carries configurable routing and sender identity", WallopsIsFormattedAndTagged);
        suite.Add("channel notices remain routed to their channel", ChannelNoticesRemainInChannel);
        suite.Add("traditional IRC colors are parsed without leaking control parameters", IrcColorsAreParsed);
        suite.Add("channel topics retain IRC formatting for history and the topic bar", TopicColorsArePreserved);
        suite.Add("structured IRC output preserves colors while measuring plain text", StructuredOutputPreservesIrcColors);
        suite.Add("outbound echo tracking consumes only exact self echoes", OutboundEchoTrackingIsNarrow);
        suite.Add("outbound echo tracking is clearable and count bounded", OutboundEchoTrackingIsClearableAndBounded);
        suite.Add("echoed self messages use outbound conversation semantics", EchoedSelfMessagesUseOutboundSemantics);
        suite.Add("outbound notices never create conversation buffers", OutboundNoticesDoNotCreateBuffers);
        suite.Add("relay text budgets use visible identity and conservative fallbacks", RelayTextBudgetsUseVisibleIdentityAndFallbacks);
        suite.Add("text segmentation honors byte limits and preserves content", TextSegmentationHonorsByteLimits);
        suite.Add("text segmentation preserves graphemes and word boundaries", TextSegmentationPreservesGraphemesAndWords);
        suite.Add("text segmentation carries IRC formatting across segments", TextSegmentationCarriesFormatting);
        suite.Add("text segmentation rejects impossible byte budgets", TextSegmentationRejectsImpossibleBudgets);
        suite.Add("NAMES and WHO build synchronized channel member state", NamesAndWhoBuildMemberState);
        suite.Add("manual NAMES replies use a simple title and preserve channel state", NamesProducesInformationBox);
        suite.Add("NAMES caps the display and retains all members", NamesDisplayCapPreservesMembers);
        suite.Add("JOIN PART QUIT KICK and NICK maintain channel membership", MembershipEventsMaintainState);
        suite.Add("self kicks use personal wording and semantic fields", SelfKickUsesPersonalWording);
        suite.Add("self KILL messages are formatted and classified", SelfKillIsFormatted);
        suite.Add("server away confirmations synchronize and route to the active window", AwayConfirmationsAreFormattedAndRouted);
        suite.Add("authentication failure is formatted without raw 464", AuthenticationFailureIsFormatted);
        suite.Add("OPER replies preserve server explanations and distinguish numeric 464", OperRepliesAreFormatted);
        suite.Add("numeric 502 becomes a readable user-mode error", UserModeFailureIsFormatted);
        suite.Add("account login and hidden host numerics are formatted and synchronized", AccountAndHiddenHostAreFormatted);
        suite.Add("LIST replies produce a formatted routed channel table", ListProducesChannelTable);
        suite.Add("LIST caps retained results and resets after completion", ListCapsAndResets);
        suite.Add("bouncer metadata separates client and upstream TLS", BouncerMetadataSeparatesTlsHops);
        suite.Add("Irssi Proxy is detected from its registration signature", IrssiProxyIsDetected);
        suite.Add("soju is detected from its 004 server software", SojuIsDetected);
        suite.Add("IRCCloud is detected from its CAP server name", IrcCloudIsDetected);
        suite.Add("shroudBNC is detected from its authentication banner", ShroudBncIsDetected);
        suite.Add("automatic VERSION probes silently collect server features", AutomaticVersionProbeCollectsFeaturesSilently);
        suite.Add("PREFIX CHANMODES and ban changes update channel policy state", ModesAndBansMaintainState);
        suite.Add("channel list numerics produce formatted b e I and q results", ChannelListsAreFormatted);
        suite.Add("channel mode lists cap the display and retain all masks", ChannelListDisplayCapPreservesMasks);
        suite.Add("out-of-channel ban lists cap and release their temporary report", OutsideChannelListCapsAndResets);
        suite.Add("explicit channel list requests carry routing identities", ChannelListRequestsAreCorrelated);
        suite.Add("empty channel lists produce one concise result", EmptyChannelListsAreConcise);
    }

    private static void MalformedIsupportIsRejectedAtomically()
    {
        var (state, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(
            ":server 005 me CASEMAPPING=ascii PREFIX=(qaohv)~&@%+ CHANMODES=beI,k,l,imnpst MODES=6 :supported"));

        processor.Process(IrcMessageParser.Parse(
            ":server 005 me CASEMAPPING=broken PREFIX=(ov)@ CHANMODES=b,k,l MODES=zero :supported"));

        Assert.Equal(IrcCaseMapping.Ascii, state.CaseMapping);
        Assert.Equal(IrcCaseMapping.Ascii, processor.Features.CaseMapping);
        Assert.Equal("(qaohv)~&@%+", processor.Features.Isupport["PREFIX"]!);
        Assert.Equal("beI,k,l,imnpst", processor.Features.Isupport["CHANMODES"]!);
        Assert.Equal("6", processor.Features.Isupport["MODES"]!);
        Assert.Equal('~', processor.Features.PrefixModes['q']);
        Assert.Equal("beI", processor.Features.ChannelModesA);
        Assert.Equal(6, processor.Features.ModesPerCommand);
    }

    private static void PendingNamesFollowNegotiatedCaseMapping()
    {
        var (_, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":server 005 me CASEMAPPING=ascii :supported"));
        var requestId = processor.BeginWhoisRequest("[Alice]");
        processor.Process(IrcMessageParser.Parse(":server 005 me CASEMAPPING=rfc1459 :supported"));
        processor.Process(IrcMessageParser.Parse(":server 311 me {Alice} user host * :Alice Person"));
        var completed = processor.Process(IrcMessageParser.Parse(":server 318 me {Alice} :End of WHOIS"));

        Assert.Equal(1, completed.Count);
        Assert.Equal(requestId.ToString("D"), completed[0].Fields!["outputRequestId"]!);
        Assert.Equal("Alice Person", completed[0].Presentation!.Fields!.Single(field => field.Label == "Name").Value);
    }

    private static void BouncerMetadataSeparatesTlsHops()
    {
        var (state, processor) = CreateProcessor();
        state.ResetForReconnect(clientTransportTls: true);

        processor.Process(IrcMessageParser.Parse(":irc.deft.com 001 me :Welcome"));
        Assert.Equal("irc.deft.com", state.ServerName!);
        Assert.True(state.ClientTransportTls);
        Assert.True(state.UpstreamTls == true);

        processor.Process(IrcMessageParser.Parse(":irc.deft.com 005 me NETWORK=EFNet ZNC=1.10 :are supported"));
        Assert.Equal("ZNC", state.BouncerName!);
        Assert.True(state.UpstreamTls is null);

        processor.BeginWhoisRequest("me", automatic: true);
        Assert.Equal(0, processor.Process(
            IrcMessageParser.Parse(":irc.deft.com 311 me me user host * :Test User")).Count);
        Assert.Equal(0, processor.Process(
            IrcMessageParser.Parse(":irc.deft.com 671 me me :is using a secure connection")).Count);
        Assert.Equal(0, processor.Process(
            IrcMessageParser.Parse(":irc.deft.com 318 me me :End of WHOIS")).Count);
        Assert.True(state.UpstreamTls == true);

        state.ResetForReconnect(clientTransportTls: false);
        Assert.Equal("ZNC", state.BouncerName!);
        Assert.False(state.ClientTransportTls);
        Assert.True(state.UpstreamTls is null);
    }

    private static void IrssiProxyIsDetected()
    {
        var (state, processor) = CreateProcessor();
        state.ResetForReconnect(clientTransportTls: false);

        processor.Process(IrcMessageParser.Parse(
            ":EFNet.proxy 001 me :Welcome to the Internet Relay Network"));

        processor.Process(IrcMessageParser.Parse(
            ":EFNet.proxy 002 me :Your host is irssi-proxy, running version 1.4.5"));

        Assert.Equal("Irssi Proxy", state.BouncerName!);
        Assert.Equal("EFNet", processor.Features.NetworkName!);
        Assert.False(state.ClientTransportTls);
        Assert.True(state.UpstreamTls is null);

        processor.BeginWhoisRequest("me", automatic: true);

        Assert.Equal(0, processor.Process(IrcMessageParser.Parse(
            ":irc.choopa.net 311 me me user host * :Test User")).Count);

        Assert.Equal(0, processor.Process(IrcMessageParser.Parse(
            ":irc.choopa.net 671 me me :is using a secure connection")).Count);

        Assert.Equal(0, processor.Process(IrcMessageParser.Parse(
            ":irc.choopa.net 318 me me :End of WHOIS list.")).Count);

        Assert.True(state.UpstreamTls == true);
    }

    private static void SojuIsDetected()
    {
        var (state, processor) = CreateProcessor();
        state.ResetForReconnect(clientTransportTls: true);

        processor.Process(IrcMessageParser.Parse(
            ":irc.clircs.org 004 me irc.clircs.org soju aiwroO OovaimnqpsrtklbeI"));

        Assert.Equal("soju", state.BouncerName!);
        Assert.True(state.ClientTransportTls);
        Assert.True(state.UpstreamTls is null);
    }

    private static void IrcCloudIsDetected()
    {
        var (state, processor) = CreateProcessor();
        state.ResetForReconnect(clientTransportTls: true);

        processor.Process(IrcMessageParser.Parse(
            ":bnc.irccloud.com CAP * LS :account-tag away-notify batch cap-notify server-time"));

        Assert.Equal("IRCCloud", state.BouncerName!);
        Assert.True(state.ClientTransportTls);
        Assert.True(state.UpstreamTls is null);
    }

    private static void ShroudBncIsDetected()
    {
        var (state, processor) = CreateProcessor();
        state.ResetForReconnect(clientTransportTls: true);

        processor.Process(IrcMessageParser.Parse(
            ":sbnc.beutner.name NOTICE AUTH :*** shroudBNC 1.3.10 - Copyright (C) 2005-2022 Gunnar Beutner"));

        Assert.Equal("shroudBNC", state.BouncerName!);
        Assert.True(state.ClientTransportTls);
        Assert.True(state.UpstreamTls is null);
    }

    private static void AutomaticVersionProbeCollectsFeaturesSilently()
    {
        var (_, processor) = CreateProcessor();

        processor.BeginAutomaticVersionProbe();

        var version = processor.Process(IrcMessageParser.Parse(
            ":irc.deft.com 351 me ircd-ratbox-3.0.10. irc.deft.com :egGHIKMpZ6 TS6ow 1UP"));

        var firstFeatures = processor.Process(IrcMessageParser.Parse(
            ":irc.deft.com 005 me MODES=4 NETWORK=EFnet :are supported by this server"));

        var secondFeatures = processor.Process(IrcMessageParser.Parse(
            ":irc.deft.com 005 me NICKLEN=9 CASEMAPPING=rfc1459 :are supported by this server"));

        Assert.Equal(0, version.Count);
        Assert.Equal(0, firstFeatures.Count);
        Assert.Equal(0, secondFeatures.Count);
        Assert.Equal("EFnet", processor.Features.NetworkName!);
        Assert.Equal(4, processor.Features.ModesPerCommand);
        Assert.True(processor.Features.Supports("NICKLEN"));

        var manualVersion = processor.Process(IrcMessageParser.Parse(
            ":irc.deft.com 351 me ircd-ratbox-3.0.10. irc.deft.com :egGHIKMpZ6 TS6ow 1UP"));

        Assert.Equal(1, manualVersion.Count);
        Assert.Equal(
            "Server version: ircd-ratbox-3.0.10. irc.deft.com egGHIKMpZ6 TS6ow 1UP",
            manualVersion[0].Text);
        Assert.Equal("351", manualVersion[0].Fields!["numeric"]!);
    }

    private static void SelfKillIsFormatted()
    {
        var (state, processor) = CreateProcessor();
        var events = processor.Process(IrcMessageParser.Parse(":OperNick!oper@example KILL me :testing reconnect"));

        Assert.Equal(1, events.Count);
        Assert.Equal(state.StatusBuffer.Id, events[0].BufferId);
        Assert.Equal(SessionEventKind.Error, events[0].Kind);
        Assert.Equal("You were killed by OperNick: testing reconnect", events[0].Text);
        Assert.Equal("kill", events[0].Fields!["event"]!);
        Assert.Equal("OperNick", events[0].Fields!["actor"]!);
    }

    private static void AwayConfirmationsAreFormattedAndRouted()
    {
        var (state, processor) = CreateProcessor();
        var away = processor.Process(IrcMessageParser.Parse(":server 306 me :You have been marked as being away"));
        Assert.True(state.IsAway);
        Assert.Equal("You are now marked away", away[0].Text);
        Assert.False(away[0].Text.Contains("306", StringComparison.Ordinal));
        Assert.Equal("true", away[0].Fields!["routeActive"]!);

        var back = processor.Process(IrcMessageParser.Parse(":server 305 me :You are no longer marked as being away"));
        Assert.False(state.IsAway);
        Assert.Equal("You are no longer marked away", back[0].Text);
        Assert.False(back[0].Text.Contains("305", StringComparison.Ordinal));
        Assert.Equal("true", back[0].Fields!["routeActive"]!);
    }

    private static void AuthenticationFailureIsFormatted()
    {
        var (_, processor) = CreateProcessor();
        var events = processor.Process(IrcMessageParser.Parse(":server 464 me :Password incorrect"));

        Assert.Equal(1, events.Count);
        Assert.Equal(SessionEventKind.Error, events[0].Kind);
        Assert.Equal("Authentication failed: Password incorrect Automatic reconnect was not started", events[0].Text);
        Assert.False(events[0].Text.Contains("[464]", StringComparison.Ordinal));
    }

    private static void OperRepliesAreFormatted()
    {
        var (_, processor) = CreateProcessor();

        processor.BeginOperAttempt();
        var passwordFailure = processor.Process(
            IrcMessageParser.Parse(":server 464 me :Password incorrect"));

        Assert.Equal(1, passwordFailure.Count);
        Assert.Equal(SessionEventKind.Error, passwordFailure[0].Kind);
        Assert.Equal(
            "IRC operator authentication failed: Password incorrect",
            passwordFailure[0].Text);
        Assert.Equal("oper", passwordFailure[0].Fields!["event"]!);
        Assert.Equal("464", passwordFailure[0].Fields!["numeric"]!);

        var registrationFailure = processor.Process(
            IrcMessageParser.Parse(":server 464 me :Password incorrect"));

        Assert.Equal(
            "Authentication failed: Password incorrect Automatic reconnect was not started",
            registrationFailure[0].Text);

        processor.BeginOperAttempt();
        var hostFailure = processor.Process(
            IrcMessageParser.Parse(
                ":server 491 me :Failed to log into the \u0002test\u0002 oper account"));

        Assert.Equal(
            "IRC operator authentication failed: Failed to log into the test oper account",
            hostFailure[0].Text);
        Assert.Equal("491", hostFailure[0].Fields!["numeric"]!);

        processor.BeginOperAttempt();
        var success = processor.Process(
            IrcMessageParser.Parse(":server 381 me :You are now an IRC operator"));

        Assert.Equal(SessionEventKind.Status, success[0].Kind);
        Assert.Equal(
            "IRC operator authentication succeeded: You are now an IRC operator",
            success[0].Text);
        Assert.Equal("381", success[0].Fields!["numeric"]!);
    }

    private static void AccountAndHiddenHostAreFormatted()
    {
        var (state, processor) = CreateProcessor();
        var login = processor.Process(IrcMessageParser.Parse(
            ":server 900 slakker slakker!~slakker@2603:8081::1 slakker :You are now logged in as slakker"));
        var hidden = processor.Process(IrcMessageParser.Parse(
            ":server 396 slakker user/slakker :is now your hidden host (set by services.)"));

        Assert.Equal("Logged in as slakker", login[0].Text);
        Assert.Equal("slakker", state.AccountName!);
        Assert.Equal("~slakker", state.VisibleUsername!);
        Assert.Equal("Hidden host is now user/slakker (set by services)", hidden[0].Text);
        Assert.Equal("user/slakker", state.VisibleHost!);
        Assert.False(login[0].Text.Contains("900", StringComparison.Ordinal));
        Assert.False(hidden[0].Text.Contains("396", StringComparison.Ordinal));
    }

    private static void ListProducesChannelTable()
    {
        var (_, processor) = CreateProcessor();
        Assert.Equal(0, processor.Process(
            IrcMessageParser.Parse(":server 321 me Channel :Users Name")).Count);
        Assert.Equal(0, processor.Process(
            IrcMessageParser.Parse(":server 322 me ##chat 793 :Welcome to chat")).Count);
        Assert.Equal(0, processor.Process(
            IrcMessageParser.Parse(":server 322 me #clircs 12 :Command line IRC")).Count);
        var completed = processor.Process(
            IrcMessageParser.Parse(":server 323 me :End of /LIST"));

        Assert.Equal(1, completed.Count);
        Assert.Equal("list", completed[0].Fields!["outputFamily"]!);
        Assert.Equal("true", completed[0].Fields!["outputEnd"]!);
        Assert.Equal("Channels", completed[0].Presentation!.Title);
        Assert.True(completed[0].Presentation!.Table!.Columns.SequenceEqual(
            new[] { "Channel", "Users", "Topic" }));
        Assert.Equal("##chat", completed[0].Presentation!.Table!.Rows[0][0]);
        Assert.Equal("793", completed[0].Presentation!.Table!.Rows[0][1]);
        Assert.Equal("2 channel(s)", completed[0].Presentation!.Summary!);
        Assert.False(completed[0].Text.Contains("323", StringComparison.Ordinal));
    }

    private static void ListCapsAndResets()
    {
        var (_, processor) = CreateProcessor();
        var end = IrcMessageParser.Parse(":server 323 me :End of /LIST");
        var overflow = IrcMessageParser.Parse(":server 322 me #overflow 1 :Extra");
        var small = IrcMessageParser.Parse(":server 322 me #small 1 :Small result");

        var cases = new[]
        {
        (Topic: "short", ExpectedRows: 25_000),
        (Topic: new string('x', 251), ExpectedRows: 16_384)
    };

        foreach (var (topic, expectedRows) in cases)
        {
            var row = IrcMessageParser.Parse($":server 322 me #test 1 :{topic}");
            for (var index = 0; index < expectedRows; index++)
            {
                processor.Process(row);
            }

            Assert.Equal(0, processor.Process(overflow).Count);
            var partial = processor.Process(end).Single().Presentation!;
            Assert.Equal(expectedRows, partial.Table!.Rows.Count);
            Assert.Equal("#test", partial.Table.Rows[^1][0]);
            Assert.True(partial.Summary!.Contains("partial result", StringComparison.Ordinal));

            processor.Process(small);
            var next = processor.Process(end).Single().Presentation!;
            Assert.Equal("#small", next.Table!.Rows.Single()[0]);
            Assert.Equal("1 channel(s)", next.Summary!);
        }
    }

    private static void UserModeFailureIsFormatted()
    {
        var (_, processor) = CreateProcessor();
        var events = processor.Process(IrcMessageParser.Parse(":server 502 me :Can't change mode for other users"));

        Assert.Equal(1, events.Count);
        Assert.Equal(SessionEventKind.Error, events[0].Kind);
        Assert.Equal("Could not set user modes: Can't change mode for other users", events[0].Text);
        Assert.False(events[0].Text.Contains("[502]", StringComparison.Ordinal));
    }

    private static void IsupportUpdatesFeatures()
    {
        var (state, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":server 005 me CASEMAPPING=ascii CHANTYPES=#&+ MODES=4 NETWORK=TestNet PREFIX=(qaohv)~&@%+ CHANMODES=beI,k,l,imnpst :supported"));

        Assert.Equal(IrcCaseMapping.Ascii, state.CaseMapping);
        Assert.Equal(IrcCaseMapping.Ascii, processor.Features.CaseMapping);
        Assert.Equal("#&+", processor.Features.ChannelTypes);
        Assert.Equal(4, processor.Features.ModesPerCommand);
        Assert.Equal("TestNet", processor.Features.NetworkName!);
        Assert.True(processor.Features.TryGetPrefixMode('~', out var ownerMode));
        Assert.Equal('q', ownerMode);
        Assert.Equal('~', processor.Features.HighestPrefix(new HashSet<char> { 'v', 'q' })!.Value);
        Assert.True(processor.Features.ModeTakesParameter('I', adding: false));
    }

    private static void IsupportRetainsUsedFeatures()
    {
        var (_, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(
            ":server 005 me ACCEPT HOSTLEN=63 STATUSMSG=@+ EXCEPTS TARGMAX=NAMES:1,WHOIS:1 :are supported"));

        Assert.True(processor.Features.Supports("ACCEPT"));
        Assert.True(processor.Features.TryGetIsupportValue("ACCEPT", out var flagValue));
        Assert.True(flagValue is null);
        Assert.True(processor.Features.TryGetIsupportValue("HOSTLEN", out var hostLength));
        Assert.Equal("63", hostLength!);
        Assert.False(processor.Features.Supports("EXCEPTS"));
        Assert.False(processor.Features.TryGetIsupportValue("TARGMAX", out _));
        Assert.Equal("@+", processor.Features.StatusMessagePrefixes);
    }

    private static void IsupportRemovalsRestoreDefaults()
    {
        var (state, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(
            ":server 005 me CASEMAPPING=ascii CHANTYPES=#! MODES=6 PREFIX=(qaohv)~&@%+ STATUSMSG=@+ :supported"));
        processor.Process(IrcMessageParser.Parse(
            ":server 005 me -CASEMAPPING -CHANTYPES -MODES -PREFIX -STATUSMSG :supported"));

        Assert.Equal(IrcCaseMapping.Rfc1459, state.CaseMapping);
        Assert.Equal(IrcCaseMapping.Rfc1459, processor.Features.CaseMapping);
        Assert.Equal("#&", processor.Features.ChannelTypes);
        Assert.Equal(3, processor.Features.ModesPerCommand);
        Assert.Equal(string.Empty, processor.Features.StatusMessagePrefixes);
        Assert.False(processor.Features.Supports("PREFIX"));
        Assert.True(processor.Features.TryGetPrefixMode('@', out var opMode));
        Assert.Equal('o', opMode);
        Assert.False(processor.Features.TryGetPrefixMode('~', out _));

        foreach (var token in new[] { "CHANTYPES=", "CHANTYPES" })
        {
            processor.Process(IrcMessageParser.Parse($":server 005 me {token} :are supported"));
            Assert.True(processor.Features.Supports("CHANTYPES"));
            Assert.Equal(string.Empty, processor.Features.ChannelTypes);
            Assert.False(processor.Features.IsChannel("#clirc"));
            Assert.False(processor.Features.IsChannel("&clirc"));

            processor.Process(IrcMessageParser.Parse(":server 005 me -CHANTYPES :are supported"));
            Assert.Equal("#&", processor.Features.ChannelTypes);
        }
    }

    private static void StatusMessageRouting()
    {
        var (state, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(
            ":server 005 me CHANTYPES=#& PREFIX=(aov)&@+ STATUSMSG=@&+ :are supported"));

        var message = processor.Process(
            IrcMessageParser.Parse(":alice!u@h PRIVMSG @#clirc :operators only"));
        var notice = processor.Process(
            IrcMessageParser.Parse(":alice!u@h NOTICE +#clirc :voiced users"));

        Assert.True(state.TryGetBuffer("#clirc", out var channel));
        Assert.Equal(channel!.Id, message[0].BufferId);
        Assert.Equal(channel.Id, notice[0].BufferId);
        Assert.False(state.TryGetBuffer("@#clirc", out _));
        Assert.False(state.TryGetBuffer("alice", out _));
        Assert.Equal("#clirc", message[0].Fields!["channel"]!);
        Assert.Equal("#clirc", notice[0].Fields!["channel"]!);

        var localMessage = processor.Process(
            IrcMessageParser.Parse(":alice!u@h PRIVMSG &clirc :local chat")).Single();
        var localNotice = processor.Process(
            IrcMessageParser.Parse(":alice!u@h NOTICE @&clirc :local operators only")).Single();

        Assert.True(state.TryGetBuffer("&clirc", out var localChannel));
        Assert.Equal(localChannel!.Id, localMessage.BufferId);
        Assert.Equal(localChannel.Id, localNotice.BufferId);
        Assert.Equal("&clirc", localNotice.Fields!["channel"]!);
    }

    private static void DaemonDetectionIsAdvisory()
    {
        var (_, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(
            ":irc.example 004 me irc.example unrealircd-6.2.6 iowghraAsORTVSxNCWqBzvdHtGp lvhopsmntikrRcaqOALQbSeIKVfMCuzNTGjZ"));
        Assert.Equal(IrcDaemonFamily.Unreal, processor.Features.DaemonFamily);
        Assert.Equal("unrealircd-6.2.6", processor.Features.ServerSoftware!);

        processor.ResetForReconnect("me");
        processor.Process(IrcMessageParser.Parse(
            ":irc.example 005 me IRCD=ngIRCd PREFIX=(qaohv)~&@%+ :supported"));
        Assert.Equal(IrcDaemonFamily.NgIRCd, processor.Features.DaemonFamily);
        Assert.Equal(string.Empty, processor.Features.ServerSoftware ?? string.Empty);
        Assert.True(processor.Features.TryGetPrefixMode('%', out var halfopMode));
        Assert.Equal('h', halfopMode);
    }

    private static void IrcNetUniqueIdIsFormatted()
    {
        var (_, processor) = CreateProcessor();

        processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 004 me ircnet.example 2.12.0-pre aoOirw abeiIklmnoOpqrRstv"));
        Assert.Equal(IrcDaemonFamily.Unknown, processor.Features.DaemonFamily);

        var events = processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 042 me 528TATD51 :your unique ID"));

        Assert.Equal(IrcDaemonFamily.IrcNet, processor.Features.DaemonFamily);
        Assert.Equal(1, events.Count);
        Assert.Equal("Your unique ID: 528TATD51", events[0].Text);
        Assert.Equal("042", events[0].Fields!["numeric"]!);
        Assert.Equal("528TATD51", events[0].Fields!["uniqueId"]!);

        processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 005 me NETWORK=IRCnet :are supported"));
        Assert.Equal(IrcDaemonFamily.IrcNet, processor.Features.DaemonFamily);

        processor.ResetForReconnect("me");
        Assert.Equal(IrcDaemonFamily.Unknown, processor.Features.DaemonFamily);
    }

    private static void IrcNetConnectionWaitIsFormatted()
    {
        var (_, processor) = CreateProcessor();

        var events = processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 020 * :Please wait while we process your connection."));

        Assert.Equal(IrcDaemonFamily.Unknown, processor.Features.DaemonFamily);
        Assert.Equal(1, events.Count);
        Assert.Equal("Please wait while we process your connection.", events[0].Text);
        Assert.Equal("020", events[0].Fields!["numeric"]!);
    }

    private static void ServerRedirectIsFormatted()
    {
        var (_, processor) = CreateProcessor();

        var events = processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 010 * irc2.example 6697 :Please use this Server/Port instead"));

        Assert.Equal(1, events.Count);
        Assert.Equal(
            "Server redirect: use irc2.example:6697",
            events[0].Text);
        Assert.Equal("010", events[0].Fields!["numeric"]!);
        Assert.Equal("irc2.example", events[0].Fields!["server"]!);
        Assert.Equal("6697", events[0].Fields!["port"]!);
    }

    private static void IrcNetForcedNicknameIsAppliedOnce()
    {
        var (state, processor) = CreateProcessor();
        var channelBuffer = state.GetOrCreateBuffer(BufferKind.Channel, "#clircs");
        var channel = state.GetOrCreateChannel("#clircs");
        channel.GetOrAddMember("me", "user", "host");
        var query = state.GetOrCreateBuffer(BufferKind.Query, "Alice");
        var results = state.GetOrCreateBuffer(BufferKind.Results, "=whois");

        var forced = processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 043 me 528TATD51 :nickname collision, forcing nick change to your unique ID."));

        Assert.Equal("528TATD51", processor.CurrentNickname);
        Assert.Equal(4, forced.Count);
        Assert.True(forced.All(entry =>
            entry.Text == "Nickname collision: you are now known as 528TATD51"));
        Assert.True(forced.All(entry => entry.Fields!["numeric"] == "043"));
        Assert.True(forced.Select(entry => entry.BufferId).ToHashSet().SetEquals(
            [state.StatusBuffer.Id, channelBuffer.Id, query.Id, results.Id]));
        Assert.False(channel.TryGetMember("me", out _));
        Assert.True(channel.TryGetMember("528TATD51", out _));

        var echoed = processor.Process(IrcMessageParser.Parse(
            ":me!user@host NICK :528TATD51"));

        Assert.Equal(0, echoed.Count);
        Assert.Equal("528TATD51", processor.CurrentNickname);
        Assert.True(channel.TryGetMember("528TATD51", out _));
    }

    private static void IrcNetWhoisTlsIsRecognized()
    {
        var (state, processor) = CreateProcessor();
        state.ResetForReconnect(clientTransportTls: false);
        processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 042 me 528TATD51 :your unique ID"));

        processor.BeginWhoisRequest("me");
        processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 311 me me user host * :Test User"));
        processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 312 me me ircnet.example :IRCnet server"));
        processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 320 me me :is a Secure Connection (SSL/TLS)"));
        var ircNet = processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 318 me me :End of WHOIS")).Single().Presentation!;

        Assert.True(state.UpstreamTls == true);
        Assert.True(ircNet.Fields!.Single(field => field.Label == "Server").Value
            .EndsWith("[TLS]", StringComparison.Ordinal));
        Assert.False(ircNet.Fields!.Any(field => field.Label == "Info"));

        var (_, other) = CreateProcessor();
        other.BeginWhoisRequest("Alice");
        other.Process(IrcMessageParser.Parse(
            ":server 311 me Alice user host * :Alice Person"));
        other.Process(IrcMessageParser.Parse(
            ":server 312 me Alice server.example :Example server"));
        other.Process(IrcMessageParser.Parse(
            ":server 320 me Alice :has a cloak"));
        var ordinary = other.Process(IrcMessageParser.Parse(
            ":server 318 me Alice :End of WHOIS")).Single().Presentation!;

        Assert.False(ordinary.Fields!.Single(field => field.Label == "Server").Value
            .EndsWith("[TLS]", StringComparison.Ordinal));
        Assert.Equal(
            "has a cloak",
            ordinary.Fields!.Single(field => field.Label == "Info").Value);
    }

    private static void IrcNetWhoServerIdIsRemoved()
    {
        var (state, processor) = CreateProcessor();
        var channel = state.GetOrCreateChannel("#clircs");
        processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 042 me 528TATD51 :your unique ID"));

        processor.BeginWhoRequest(["#clircs"]);
        processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 352 me #clircs ~slakker 72.180.216.223 ircnet.example slakker H :0 528T slakker"));
        var ircNet = processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 315 me #clircs :End of WHO")).Single().Presentation!;

        Assert.Equal("slakker", ircNet.Table!.Rows.Single()[4]);
        Assert.True(channel.TryGetMember("slakker", out var member));
        Assert.Equal("slakker", member!.RealName!);

        var (_, other) = CreateProcessor();
        other.BeginWhoRequest(["Alice"]);
        other.Process(IrcMessageParser.Parse(
            ":server 352 me * user host server Alice H :0 528T slakker"));
        var ordinary = other.Process(IrcMessageParser.Parse(
            ":server 315 me Alice :End of WHO")).Single().Presentation!;

        Assert.Equal("528T slakker", ordinary.Table!.Rows.Single()[4]);
    }

    private static void IrcNetLinksServerIdIsRemoved()
    {
        var (_, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 042 me 528TATD51 :your unique ID"));
        processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 364 me ircnet.example hub.example :1 528T IRCnet server"));
        var ircNet = processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 365 me * :End of LINKS")).Single().Presentation!;

        Assert.Equal("IRCnet server", ircNet.Table!.Rows.Single()[1]);

        var (_, other) = CreateProcessor();
        other.Process(IrcMessageParser.Parse(
            ":server 364 me irc.example hub.example :1 528T IRCnet server"));
        var ordinary = other.Process(IrcMessageParser.Parse(
            ":server 365 me * :End of LINKS")).Single().Presentation!;

        Assert.Equal("528T IRCnet server", ordinary.Table!.Rows.Single()[1]);
    }

    private static void IrcNetReopListDoesNotCollideWithWhoisCountry()
    {
        var (state, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 042 me 528TATD51 :your unique ID"));
        processor.Process(IrcMessageParser.Parse(
            ":me!self@localhost JOIN #clirc"));

        var entry = processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 344 me #clirc Alice!user@host"));
        var completed = processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 345 me #clirc :End of Channel Reop List"));

        Assert.Equal(0, entry.Count);
        Assert.Equal(1, completed.Count);
        Assert.Equal("REOP LIST:", completed[0].Presentation!.Title);
        Assert.Equal("#clirc", completed[0].Presentation!.TitleHighlight!);
        Assert.Equal(
            "Alice!user@host",
            completed[0].Presentation!.Table!.Rows.Single()[0]);
        Assert.Equal("unknown", completed[0].Presentation!.Table!.Rows.Single()[1]);
        Assert.Equal("R", completed[0].Fields!["listMode"]!);
        Assert.Equal(
            1,
            state.GetOrCreateChannel("#clirc").ChannelList('R').Count);

        var (_, other) = CreateProcessor();
        other.BeginWhoisRequest("Alice");
        other.Process(IrcMessageParser.Parse(
            ":server 344 me Alice :United States"));
        var country = other.Process(IrcMessageParser.Parse(
            ":server 318 me Alice :End of WHOIS")).Single().Presentation!;

        Assert.Equal(
            "United States",
            country.Fields!.Single(field => field.Label == "Country").Value);
    }

    private static void MajorDaemonSignatures()
    {
        var signatures = new[]
        {
            (IrcDaemonFamily.Ratbox, "ircd-ratbox-3.0.10", "PREFIX=(ov)@+ CHANMODES=eIbq,k,flj,CFLMPQScgimnprstz STATUSMSG=@+"),
            (IrcDaemonFamily.Solanum, "solanum-1.0", "PREFIX=(ov)@+ CHANMODES=beI,k,l,imnpst STATUSMSG=@+"),
            (IrcDaemonFamily.Hybrid, "ircd-hybrid-8.2.47", "PREFIX=(qaohv)~&@%+ CHANMODES=beI,k,l,imnpst STATUSMSG=~&@%+"),
            (IrcDaemonFamily.Bahamut, "bahamut-2.1.5", "PREFIX=(ohv)@%+ CHANMODES=beI,k,l,imnpst STATUSMSG=@%+"),
            (IrcDaemonFamily.NgIRCd, "ngIRCd-28", "PREFIX=(qaohv)~&@%+ CHANMODES=beI,k,l,imnpst"),
            (IrcDaemonFamily.InspIRCd, "InspIRCd-4.11.0", "PREFIX=(qaohv)~&@%+ CHANMODES=beI,k,l,imnpst STATUSMSG=~&@%+"),
            (IrcDaemonFamily.Unreal, "UnrealIRCd-6.2.6", "PREFIX=(qaohv)~&@%+ CHANMODES=beI,k,l,imnpst STATUSMSG=~&@%+"),
            (IrcDaemonFamily.UndernetIrcu, "u2.10.12.19", "PREFIX=(ov)@+ CHANMODES=b,k,l,imnpst STATUSMSG=@+")
        };

        foreach (var (expected, software, tokens) in signatures)
        {
            var (_, processor) = CreateProcessor();
            processor.Process(IrcMessageParser.Parse(
                $":irc.example 004 me irc.example {software} iowghraAsORTVSxNCWqBzvdHtGp lvhopsmntikrRcaqOALQbSeIKVfMCuzNTGjZ"));
            processor.Process(IrcMessageParser.Parse($":irc.example 005 me {tokens} :are supported"));

            Assert.Equal(expected, processor.Features.DaemonFamily);
            Assert.True(processor.Features.Supports("PREFIX"));
            Assert.True(processor.Features.Supports("CHANMODES"));
            Assert.True(processor.Features.TryGetPrefixMode('@', out var opMode));
            Assert.Equal('o', opMode);
        }
    }

    private static void MajorDaemonWhoisTranscripts()
    {
        var transcripts = new[]
        {
            new[]
            {
                "< :irc.example 004 me irc.example ircd-ratbox-3.0.10 modes channelmodes",
                "< :irc.example 005 me CASEMAPPING=rfc1459 PREFIX=(ov)@+ CHANMODES=eIbq,k,flj,CFLMPQScgimnprstz :supported",
                "< :irc.example 311 me Alice user cloak * :Alice Person",
                "< :irc.example 338 me Alice real.example 192.0.2.1 :actually using host",
                "< :irc.example 318 me Alice :End of WHOIS"
            },
            new[]
            {
                "< :irc.example 004 me irc.example solanum-1.0 modes channelmodes",
                "< :irc.example 005 me CASEMAPPING=rfc1459 PREFIX=(ov)@+ CHANMODES=beI,k,l,imnpst :supported",
                "< :irc.example 311 me Alice user cloak * :Alice Person",
                "< :irc.example 330 me Alice account :is logged in as",
                "< :irc.example 378 me Alice :is connecting from user@real.example 192.0.2.1",
                "< :irc.example 671 me Alice :is using a secure connection",
                "< :irc.example 318 me Alice :End of WHOIS"
            },
            new[]
            {
                "< :irc.example 004 me irc.example ircd-hybrid-8.2.47 modes channelmodes",
                "< :irc.example 005 me CASEMAPPING=rfc1459 PREFIX=(qaohv)~&@%+ CHANMODES=beI,k,l,imnpst :supported",
                "< :irc.example 311 me Alice user cloak * :Alice Person",
                "< :irc.example 307 me Alice :is a registered nick",
                "< :irc.example 320 me Alice :is identified for this nick",
                "< :irc.example 318 me Alice :End of WHOIS"
            },
            new[]
            {
                "< :irc.example 004 me irc.example bahamut-2.1.5 modes channelmodes",
                "< :irc.example 005 me CASEMAPPING=ascii PREFIX=(ohv)@%+ CHANMODES=beI,k,l,imnpst :supported",
                "< :irc.example 311 me Alice user cloak * :Alice Person",
                "< :irc.example 307 me Alice :is a registered nick",
                "< :irc.example 318 me Alice :End of WHOIS"
            },
            new[]
            {
                "< :irc.example 004 me irc.example ngIRCd-28 modes channelmodes",
                "< :irc.example 005 me CASEMAPPING=ascii PREFIX=(qaohv)~&@%+ CHANMODES=beI,k,l,imnpst :supported",
                "< :irc.example 311 me Alice user cloak * :Alice Person",
                "< :irc.example 312 me Alice irc.example :Example server",
                "< :irc.example 318 me Alice :End of WHOIS"
            },
            new[]
            {
                "< :irc.example 004 me irc.example InspIRCd-4.11.0 modes channelmodes",
                "< :irc.example 005 me CASEMAPPING=rfc1459 PREFIX=(qaohv)~&@%+ CHANMODES=beI,k,l,imnpst :supported",
                "< :irc.example 311 me Alice user cloak * :Alice Person",
                "< :irc.example 379 me Alice :is using modes +iwx",
                "< :irc.example 318 me Alice :End of WHOIS"
            },
            new[]
            {
                "< :irc.example 004 me irc.example UnrealIRCd-6.2.6 modes channelmodes",
                "< :irc.example 005 me CASEMAPPING=rfc1459 PREFIX=(qaohv)~&@%+ CHANMODES=beI,k,l,imnpst :supported",
                "< :irc.example 311 me Alice user cloak * :Alice Person",
                "< :irc.example 330 me Alice account :is logged in as",
                "< :irc.example 671 me Alice :is using a secure connection",
                "< :irc.example 318 me Alice :End of WHOIS"
            }
        };

        foreach (var transcript in transcripts)
        {
            var (_, processor) = CreateProcessor();
            processor.BeginWhoisRequest("Alice");
            var events = new IrcTranscriptHarness().Replay(transcript)
                .SelectMany(message => processor.Process(message))
                .ToArray();
            var completed = events.Single(item => item.Fields?.GetValueOrDefault("outputEnd") == "true");
            Assert.Equal("WHOIS:", completed.Presentation!.Title);
            Assert.False(events.Any(item => item.Text.StartsWith("[", StringComparison.Ordinal)));
        }
    }

    private static void ChannelMessageRouting()
    {
        var (state, processor) = CreateProcessor();
        var events = processor.Process(IrcMessageParser.Parse(":alice!u@h PRIVMSG #clirc :hello channel"));

        Assert.Equal(1, events.Count);
        Assert.Equal(SessionEventKind.Message, events[0].Kind);
        Assert.Equal("<alice> hello channel", events[0].Text);
        Assert.True(state.TryGetBuffer("#clirc", out var buffer));
        Assert.Equal(buffer!.Id, events[0].BufferId);
    }

    private static void ChannelHighlightRouting()
    {
        var (_, processor) = CreateProcessor();
        var highlighted = processor.Process(IrcMessageParser.Parse(":alice!u@h PRIVMSG #clirc :hello, me!"));
        var embedded = processor.Process(IrcMessageParser.Parse(":alice!u@h PRIVMSG #clirc :someone is here"));

        Assert.Equal(SessionEventKind.Message, highlighted[0].Kind);
        Assert.True(highlighted[0].IsHighlighted);
        Assert.Equal(SessionEventKind.Message, embedded[0].Kind);
        Assert.False(embedded[0].IsHighlighted);
    }

    private static void QueryMessageRouting()
    {
        var (state, processor) = CreateProcessor();
        var events = processor.Process(IrcMessageParser.Parse(":alice!u@h PRIVMSG me :hello privately"));

        Assert.True(state.TryGetBuffer("alice", out var buffer));
        Assert.Equal(BufferKind.Query, buffer!.Kind);
        Assert.Equal(buffer.Id, events[0].BufferId);
        Assert.Equal("true", events[0].Fields!["private"]!);
        Assert.Equal("u", events[0].Fields!["username"]!);
        Assert.Equal("h", events[0].Fields!["host"]!);
    }

    private static void CtcpActionRouting()
    {
        var (_, processor) = CreateProcessor();
        foreach (var (wireText, expectedText, expectedPayload, expectedHighlight) in new[]
        {
            ("\u0001ACTION waves\u0001", "* alice waves", "waves", false),
            ("\u0001ACTION\u0001", "* alice", "", false),
            ("\u0001ACTION", "* alice", "", false),
            ("\u0001ACTION waves", "* alice waves", "waves", false),
            ("\u0001ACTION greets ME!\u0001", "* alice greets ME!", "greets ME!", true),
            ("\u0001ACTION greets someone\u0001", "* alice greets someone", "greets someone", false)
        })
        {
            var action = processor.Process(IrcMessageParser.Parse(
                $":alice!u@h PRIVMSG #clirc :{wireText}")).Single();

            Assert.Equal(SessionEventKind.Action, action.Kind);
            Assert.Equal(expectedText, action.Text);
            Assert.Equal(expectedPayload, action.Fields!["message"]!);
            Assert.Equal(expectedHighlight, action.IsHighlighted);
        }

        var privateAction = processor.Process(IrcMessageParser.Parse(
            ":alice!u@h PRIVMSG me :\u0001ACTION greets me\u0001")).Single();
        var selfAction = processor.Process(IrcMessageParser.Parse(
            ":me!u@h PRIVMSG #clirc :\u0001ACTION greets me\u0001")).Single();

        Assert.Equal(SessionEventKind.Action, privateAction.Kind);
        Assert.Equal(SessionEventKind.Action, selfAction.Kind);
        Assert.False(privateAction.IsHighlighted);
        Assert.False(selfAction.IsHighlighted);
    }

    private static void CtcpRequestsDoNotCreateQueries()
    {
        var (state, processor) = CreateProcessor();
        var request = processor.Process(IrcMessageParser.Parse(":alice!u@h PRIVMSG me :\u0001VERSION\u0001"));
        var pingRequest = processor.Process(IrcMessageParser.Parse(":alice!u@h PRIVMSG me :\u0001PING 1784866498\u0001"));
        var sentAt = DateTimeOffset.UtcNow.AddMilliseconds(-1250).ToUnixTimeMilliseconds();
        var reply = processor.Process(IrcMessageParser.Parse($":alice!u@h NOTICE me :\u0001PING {sentAt}\u0001"));

        Assert.False(state.TryGetBuffer("alice", out _));
        Assert.Equal(state.StatusBuffer.Id, request[0].BufferId);
        Assert.Equal("ctcp", request[0].Fields!["outputFamily"]!);
        Assert.Equal("true", request[0].Fields!["routeConfigured"]!);
        Assert.Equal("CTCP from alice: PING", pingRequest[0].Text);
        Assert.Equal("PING 1784866498", pingRequest[0].Fields!["message"]!);
        Assert.True(reply[0].Text.StartsWith("CTCP PING reply from alice: 1.", StringComparison.Ordinal));
        Assert.True(reply[0].Text.EndsWith(" seconds", StringComparison.Ordinal));
    }

    private static void InviteCarriesProtectionEvidence()
    {
        var (state, processor) = CreateProcessor();
        var events = processor.Process(IrcMessageParser.Parse(":alice!u@h INVITE me :#clirc"));

        Assert.Equal(1, events.Count);
        Assert.Equal(state.StatusBuffer.Id, events[0].BufferId);
        Assert.Equal("invite", events[0].Fields!["event"]!);
        Assert.Equal("true", events[0].Fields!["private"]!);
        Assert.Equal("#clirc", events[0].Fields!["channel"]!);
        Assert.Equal("invite", events[0].Fields!["outputFamily"]!);
        Assert.Equal("true", events[0].Fields!["routeConfigured"]!);
    }

    private static void InviteConfirmationIsFormatted()
    {
        var (state, processor) = CreateProcessor();
        var events = processor.Process(IrcMessageParser.Parse(":irc.example 341 me alice #clircs"));

        Assert.Equal(1, events.Count);
        Assert.Equal(state.StatusBuffer.Id, events[0].BufferId);
        Assert.Equal(SessionEventKind.Notice, events[0].Kind);
        Assert.Equal("Invited alice to #clircs", events[0].Text);
        Assert.Equal("341", events[0].Fields!["numeric"]!);
        Assert.Equal("invite", events[0].Fields!["outputFamily"]!);
        Assert.Equal("true", events[0].Fields!["routeConfigured"]!);
        Assert.Equal("true", events[0].Fields!["outputEnd"]!);
    }

    private static void TerminalEscapesAreRemoved()
    {
        var (_, processor) = CreateProcessor();
        var events = processor.Process(IrcMessageParser.Parse(":alice!u@h PRIVMSG #clirc :hello \u001b[31mred"));

        Assert.False(events[0].Text.Contains('\u001b'));
        Assert.Equal("<alice> hello [31mred", events[0].Text);
    }

    private static void BidirectionalControlsAreRemoved()
    {
        var (_, processor) = CreateProcessor();
        var events = processor.Process(IrcMessageParser.Parse(
            ":alice!u@h PRIVMSG #clirc :invoice.txt\u202Egpj.exe\u2069"));

        Assert.Equal("<alice> invoice.txtgpj.exe", events[0].Text);
        Assert.False(events[0].Text.Contains('\u202e'));
        Assert.False(events[0].Text.Contains('\u2069'));
    }

    private static void IrcColorsAreParsed()
    {
        var (_, processor) = CreateProcessor();
        var events = processor.Process(IrcMessageParser.Parse(
            ":Chat!service@example NOTICE #clirc :now serving \u000304,06color \u000308,09induced \u000311,04headaches\u000f today"));

        Assert.Equal(1, events.Count);
        Assert.Equal("-Chat- now serving color induced headaches today", events[0].Text);
        Assert.Equal("now serving color induced headaches today", events[0].Fields!["message"]!);
        var formatted = events[0].FormattedContent!;
        var color = formatted.Runs.Single(run => run.Text.Contains("color", StringComparison.Ordinal));
        var induced = formatted.Runs.Single(run => run.Text.Contains("induced", StringComparison.Ordinal));
        var headaches = formatted.Runs.Single(run => run.Text.Contains("headaches", StringComparison.Ordinal));
        Assert.Equal(4, color.Style.Foreground!.Value);
        Assert.Equal(6, color.Style.Background!.Value);
        Assert.Equal(8, induced.Style.Foreground!.Value);
        Assert.Equal(9, induced.Style.Background!.Value);
        Assert.Equal(11, headaches.Style.Foreground!.Value);
        Assert.Equal(4, headaches.Style.Background!.Value);
    }

    private static void TopicColorsArePreserved()
    {
        var (state, processor) = CreateProcessor();
        state.GetOrCreateChannel("#clircs");
        state.GetOrCreateBuffer(BufferKind.Channel, "#clircs");
        var events = processor.Process(IrcMessageParser.Parse(
            ":server 332 me #clircs :\u000304Red\u0003 and plain"));

        Assert.Equal(1, events.Count);
        Assert.Equal("Topic: Red and plain", events[0].Text);
        Assert.Equal("Red and plain", events[0].FormattedContent!.PlainText);
        Assert.Equal(4, events[0].FormattedContent!.Runs[0].Style.Foreground!.Value);
        Assert.True(state.TryGetChannel("#clircs", out var channel));
        Assert.True(channel!.Topic!.Contains('\u0003'));
        var header = IrcTextFormatting.Parse($"[#clircs] {channel.Topic}");
        Assert.Equal("[#clircs] Red and plain", header.PlainText);
        Assert.True(header.Runs.Any(run => run.Style.Foreground == 4));
    }

    private static void StructuredOutputPreservesIrcColors()
    {
        var (_, processor) = CreateProcessor();
        processor.BeginWhoRequest(["He-Man"]);
        processor.Process(IrcMessageParser.Parse(
            ":server 352 me * user host server He-Man H :0 \u000307,12I Have The Power!\u000f"));
        var presentation = processor.Process(
            IrcMessageParser.Parse(":server 315 me He-Man :End of WHO"))[0].Presentation!;

        var table = presentation.Table!;
        Assert.Equal("I Have The Power!", table.Rows[0][4]);
        var formatted = table.FormattedRows![0][4]!;
        Assert.Equal("I Have The Power!", formatted.PlainText);
        Assert.Equal(7, formatted.Runs[0].Style.Foreground!.Value);
        Assert.Equal(12, formatted.Runs[0].Style.Background!.Value);
    }

    private static void SelfNickUpdatesIdentity()
    {
        var (state, processor) = CreateProcessor();
        var channel = state.GetOrCreateBuffer(BufferKind.Channel, "#clircs");
        var query = state.GetOrCreateBuffer(BufferKind.Query, "Alice");
        var results = state.GetOrCreateBuffer(BufferKind.Results, "=whois");
        state.GetOrCreateBuffer(BufferKind.Diagnostics, "=debug");
        state.GetOrCreateBuffer(BufferKind.DccChat, "=Alice_");
        var events = processor.Process(IrcMessageParser.Parse(":me!u@h NICK :newnick"));
        Assert.Equal("newnick", processor.CurrentNickname);
        Assert.Equal(4, events.Count);
        Assert.True(events.All(entry => entry.Text == "You are now known as newnick"));
        Assert.True(events.All(entry => entry.Fields!["self"] == "true"));
        Assert.True(events.Select(entry => entry.BufferId).ToHashSet().SetEquals(
            [state.StatusBuffer.Id, channel.Id, query.Id, results.Id]));
    }

    private static void NicknameFailuresAreFormatted()
    {
        var (_, processor) = CreateProcessor();
        var inUse = processor.Process(IrcMessageParser.Parse(":server 433 me Taken :Nickname is already in use"));
        var unavailable = processor.Process(IrcMessageParser.Parse(":server 437 me Reserved :Nick/channel is temporarily unavailable"));

        Assert.Equal("Nickname is already in use: Taken", inUse[0].Text);
        Assert.Equal("Nickname is temporarily unavailable: Reserved", unavailable[0].Text);
        Assert.False(inUse[0].Text.Contains("433", StringComparison.Ordinal));
        Assert.Equal("true", unavailable[0].Fields!["routeActive"]!);
    }

    private static void ChannelChatCarriesPrivilegePrefix()
    {
        var (_, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":server 005 me PREFIX=(ov)@+ :supported"));
        processor.Process(IrcMessageParser.Parse(":me!self@localhost JOIN #clirc"));
        processor.Process(IrcMessageParser.Parse(":server 353 me = #clirc :@Alice"));
        processor.Process(IrcMessageParser.Parse(":server 366 me #clirc :End of NAMES"));
        var events = processor.Process(IrcMessageParser.Parse(":Alice!u@h PRIVMSG #clirc :hello"));

        Assert.Equal("@", events[0].Fields!["nickPrefix"]!);
        Assert.Equal("<@Alice> hello", events[0].Text);
    }

    private static void ModeEventsRouteToChannel()
    {
        var (state, processor) = CreateProcessor();
        var events = processor.Process(IrcMessageParser.Parse(":ChanOp!u@h MODE #clirc +o Alice"));

        Assert.Equal(1, events.Count);
        Assert.Equal(SessionEventKind.Mode, events[0].Kind);
        Assert.Equal("ChanOp sets mode +o Alice", events[0].Text);
        Assert.True(state.TryGetBuffer("#clirc", out var buffer));
        Assert.Equal(buffer!.Id, events[0].BufferId);
    }

    private static void ModeNumericSynchronizesSilently()
    {
        var (state, processor) = CreateProcessor();
        var channel = state.GetOrCreateChannel("#clirc");
        state.GetOrCreateBuffer(BufferKind.Channel, "#clirc");

        var synchronized = processor.Process(IrcMessageParser.Parse(
            ":server 324 me #clirc +nt"));

        Assert.Equal(0, synchronized.Count);
        Assert.True(channel.Modes.ContainsKey('n'));
        Assert.True(channel.Modes.ContainsKey('t'));

        var empty = processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 324 me #clirc +"));

        Assert.Equal(0, empty.Count);
        Assert.Equal(0, channel.Modes.Count);

        Assert.True(processor.TryBeginModeRequest(
            "#OTHER",
            out var requestId));
        Assert.False(processor.TryBeginModeRequest("#other", out _));

        var queried = processor.Process(IrcMessageParser.Parse(
            ":server 324 me #other +kl secret 50"));

        var created = processor.Process(IrcMessageParser.Parse(
            ":server 329 me #other 1700000000"));

        Assert.Equal(1, queried.Count);
        Assert.Equal(
            "Channel modes for #other: +kl secret 50",
            queried[0].Text);
        Assert.Equal(SessionEventKind.ChannelInfo, queried[0].Kind);
        Assert.Equal(state.StatusBuffer.Id, queried[0].BufferId);
        Assert.Equal("324", queried[0].Fields!["numeric"]!);
        Assert.Equal("#other", queried[0].Fields!["channel"]!);
        Assert.Equal("+kl secret 50", queried[0].Fields!["modes"]!);
        Assert.Equal("mode", queried[0].Fields!["outputFamily"]!);
        Assert.Equal(
            requestId.ToString("D"),
            queried[0].Fields!["outputRequestId"]!);
        Assert.Equal("true", queried[0].Fields!["outputEnd"]!);

        Assert.Equal("true", queried[0].Fields!["outputFollowUp"]!);

        Assert.Equal(1, created.Count);
        Assert.True(created[0].Text.StartsWith(
            "Created: ",
            StringComparison.Ordinal));
        Assert.Equal(SessionEventKind.ChannelInfo, created[0].Kind);
        Assert.Equal(state.StatusBuffer.Id, created[0].BufferId);
        Assert.Equal("#other", created[0].Fields!["channel"]!);
        Assert.Equal("mode", created[0].Fields!["outputFamily"]!);
        Assert.Equal(
            requestId.ToString("D"),
            created[0].Fields!["outputRequestId"]!);
        Assert.Equal("true", created[0].Fields!["outputEnd"]!);

        Assert.False(state.TryGetChannel("#other", out _));
        Assert.False(state.TryGetBuffer("#other", out _));
        Assert.True(processor.TryBeginModeRequest("#other", out _));

        processor.Process(IrcMessageParser.Parse(
            ":me!self@localhost JOIN #clirc"));
        Assert.True(processor.TryBeginModeRequest("#clirc", out _));
        processor.Process(IrcMessageParser.Parse(
            ":server 324 me #clirc +nt"));
        processor.Process(IrcMessageParser.Parse(
            ":server NOTICE me :Intervening traffic"));
        var lateCreated = processor.Process(IrcMessageParser.Parse(
            ":server 329 me #clirc 1700000000"));
        Assert.Equal(1, lateCreated.Count);
        Assert.True(lateCreated[0].Fields!.GetValueOrDefault("outputRequestId") is null);
        Assert.False(lateCreated[0].Fields!.ContainsKey("onJoin"));

        Assert.True(processor.TryBeginModeRequest(
            "#clirc", out var manualModeId, awaitWrite: true));

        processor.RecordModeWrite("#clirc", Guid.NewGuid(), automatic: true);
        processor.RecordModeWrite("#clirc", manualModeId, automatic: false);

        var joinModes = processor.Process(IrcMessageParser.Parse(
            ":server 324 me #clirc +kl sample-key 50")).Single();
        Assert.Equal("Modes: +kl", joinModes.Text);
        Assert.Equal("modes", joinModes.Fields!["onJoin"]!);
        Assert.False(joinModes.Fields!.ContainsKey("outputRequestId"));
        Assert.Equal("sample-key", channel.Modes['k']!);

        var manualModes = processor.Process(IrcMessageParser.Parse(
            ":server 324 me #clirc +nt")).Single();
        Assert.Equal(manualModeId.ToString("D"), manualModes.Fields!["outputRequestId"]!);
        Assert.False(manualModes.Fields!.ContainsKey("onJoin"));

        var manualCreated = processor.Process(IrcMessageParser.Parse(
            ":server 329 me #clirc 1700000000")).Single();
        Assert.Equal(manualModeId.ToString("D"), manualCreated.Fields!["outputRequestId"]!);

        processor.Process(IrcMessageParser.Parse(
            ":server 005 me CHANTYPES=#&!+ :are supported"));

        foreach (var (numeric, target, reason) in new[]
        {
            ("403", "+missing", "No such channel"),
            ("477", "+room", "Channel doesn't support modes")
        })
        {
            Assert.True(processor.TryBeginModeRequest(target, out var modeRequestId));

            var error = processor.Process(IrcMessageParser.Parse(
                $":server {numeric} me {target} :{reason}")).Single();

            Assert.Equal(SessionEventKind.Error, error.Kind);
            var fields = error.Fields!;
            Assert.Equal("mode", fields["outputFamily"]!);
            Assert.Equal(modeRequestId.ToString("D"), fields["outputRequestId"]!);
            Assert.Equal("true", fields["outputEnd"]!);
            Assert.False(fields.ContainsKey("joinError"));
            Assert.True(processor.TryBeginModeRequest(target, out _));
        }
    }

    private static void UniqueChannelOperatorIsFormatted()
    {
        var (state, processor) = CreateProcessor();

        var events = processor.Process(IrcMessageParser.Parse(
            ":ircnet.example 325 me !ABCDEclircs Alice"));

        Assert.Equal(1, events.Count);
        Assert.Equal(
            "Unique channel operator: Alice",
            events[0].Text);
        Assert.Equal(SessionEventKind.ChannelInfo, events[0].Kind);
        Assert.Equal("325", events[0].Fields!["numeric"]!);
        Assert.Equal("!ABCDEclircs", events[0].Fields!["channel"]!);
        Assert.Equal("Alice", events[0].Fields!["nick"]!);
        Assert.Equal(
            state.GetOrCreateBuffer(BufferKind.Channel, "!ABCDEclircs").Id,
            events[0].BufferId);
    }

    private static void JoinFailuresAreFormatted()
    {
        var (_, processor) = CreateProcessor();
        var cases = new[]
        {
            ("471", "channel is full"),
            ("473", "channel is invite-only"),
            ("474", "you are banned from that channel"),
            ("475", "incorrect channel key"),
            ("476", "invalid channel name or mask")
        };

        foreach (var (numeric, reason) in cases)
        {
            var events = processor.Process(IrcMessageParser.Parse($":server {numeric} me #secret :server wording"));
            Assert.Equal(1, events.Count);
            Assert.Equal(SessionEventKind.Error, events[0].Kind);
            Assert.Equal($"Cannot join #secret: {reason}", events[0].Text);
            Assert.Equal("true", events[0].Fields!["joinError"]!);
            Assert.Equal("#secret", events[0].Fields!["channel"]!);
            Assert.False(events[0].Text.Contains(numeric, StringComparison.Ordinal));
        }
    }

    private static void IsonRepliesAreSilent()
    {
        var (_, processor) = CreateProcessor();
        var events = processor.Process(IrcMessageParser.Parse(":server 303 me :Alice Bob"));
        Assert.Equal(0, events.Count);
    }

    private static void MonitorRepliesAreSilent()
    {
        var (_, processor) = CreateProcessor();
        Assert.Equal(0, processor.Process(IrcMessageParser.Parse(":server 730 me :Alice!u@h,Bob!u@h")).Count);
        Assert.Equal(0, processor.Process(IrcMessageParser.Parse(":server 731 me :Carol!u@h")).Count);
        Assert.Equal(0, processor.Process(IrcMessageParser.Parse(":server 732 me :Alice,Bob")).Count);
        Assert.Equal(0, processor.Process(IrcMessageParser.Parse(":server 733 me :End of MONITOR list")).Count);
    }

    private static void CallerIdRepliesAreFormatted()
    {
        var (_, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":server 005 me CALLERID=g ACCEPT=20 :supported"));
        Assert.Equal(0, processor.Process(IrcMessageParser.Parse(":server 281 me :Alice Bob")).Count);
        var completed = processor.Process(IrcMessageParser.Parse(":server 282 me :End of ACCEPT list"));
        var full = processor.Process(IrcMessageParser.Parse(":server 456 me :Accept list is full"));
        var exists = processor.Process(IrcMessageParser.Parse(":server 457 me Alice :is already on your accept list"));
        var missing = processor.Process(IrcMessageParser.Parse(":server 458 me Bob :is not on your accept list"));

        Assert.Equal(1, completed.Count);
        Assert.Equal("ACCEPT", completed[0].Presentation!.Title);
        var table = completed[0].Presentation!.Table!;
        Assert.Equal("Entry", table.Columns.Single());
        Assert.True(table.Rows.Select(row => row.Single()).SequenceEqual(new[] { "Alice", "Bob" }));
        Assert.Equal("2 accept entries", completed[0].Presentation!.Summary!);

        var empty = processor.Process(
            IrcMessageParser.Parse(":server 282 me :End of ACCEPT list")).Single();
        Assert.Equal("The ACCEPT list is empty", empty.Text);
        Assert.True(empty.Presentation is null);
        Assert.Equal("The server ACCEPT list is full", full[0].Text);
        Assert.Equal("Alice is already on your ACCEPT list", exists[0].Text);
        Assert.Equal("Bob is not on your ACCEPT list", missing[0].Text);
        Assert.Equal("true", full[0].Fields!["routeActive"]!);
        Assert.Equal("true", exists[0].Fields!["routeActive"]!);
        Assert.Equal("true", missing[0].Fields!["routeActive"]!);
    }

    private static void AcceptCapsAndResets()
    {
        var (_, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":server 005 me ACCEPT=20 :supported"));
        var entries = string.Join(' ', Enumerable.Repeat("Alice", 11));
        var batch = IrcMessageParser.Parse($":server 281 me :{entries}");
        var end = IrcMessageParser.Parse(":server 282 me :End of ACCEPT list");

        for (var received = 0; received < 1_023; received += 11)
        {
            processor.Process(batch);
        }

        var overflow = IrcMessageParser.Parse(":server 281 me Bob Carol");
        Assert.Equal(0, processor.Process(overflow).Count);

        var partial = processor.Process(end).Single().Presentation!;
        Assert.True(partial.Table!.Rows.Select(row => row.Single())
            .SequenceEqual(new[] { "Alice", "Bob" }));
        Assert.Equal("Showing 2 entries (partial result)", partial.Summary!);

        processor.Process(IrcMessageParser.Parse(":server 281 me :Dave"));
        var next = processor.Process(end).Single().Presentation!;
        Assert.Equal("Dave", next.Table!.Rows.Single().Single());
        Assert.Equal("1 accept entry", next.Summary!);
    }

    private static void IncomingCallerIdBlockIsFormatted()
    {
        var (_, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":server 005 me CALLERID=R ACCEPT=20 :supported"));
        var events = processor.Process(IrcMessageParser.Parse(
            ":server 718 me Alice ~alice@example.test :is messaging you, and you have umode +R."));

        Assert.Equal(1, events.Count);
        Assert.Equal(SessionEventKind.CallerId, events[0].Kind);
        Assert.Equal("Alice [~alice@example.test] tried to message you while you have user mode +R", events[0].Text);
        Assert.Equal("callerid", events[0].Fields!["outputFamily"]!);
        Assert.Equal("true", events[0].Fields!["routeConfigured"]!);
        Assert.Equal("718", events[0].Fields!["numeric"]!);
    }

    private static void PermissionErrorsAreFormatted()
    {
        var (_, processor) = CreateProcessor();
        var channel = processor.Process(IrcMessageParser.Parse(":server 482 me #clircs :You're not channel operator"));
        var general = processor.Process(IrcMessageParser.Parse(":server 481 me :Permission Denied"));
        var alreadyJoined = processor.Process(IrcMessageParser.Parse(":server 443 me slak ##chat :is already on channel"));

        Assert.Equal("You are not a channel operator in #clircs", channel[0].Text);
        Assert.Equal("Permission denied", general[0].Text);
        Assert.Equal("slak is already on ##chat", alreadyJoined[0].Text);
        Assert.False(channel[0].Text.Contains("482", StringComparison.Ordinal));
        Assert.False(general[0].Text.Contains("481", StringComparison.Ordinal));
        Assert.False(alreadyJoined[0].Text.Contains("443", StringComparison.Ordinal));
    }

    private static void RestrictedMessageErrorPreservesServerText()
    {
        var (_, processor) = CreateProcessor();
        var events = processor.Process(IrcMessageParser.Parse(
            ":server 531 slakker slakker- :You cannot send messages to this user whilst they have the +c (deaf_commonchan) mode set."));

        Assert.Equal(1, events.Count);
        Assert.Equal(SessionEventKind.Error, events[0].Kind);
        Assert.Equal(
            "Message to slakker- failed: You cannot send messages to this user whilst they have the +c (deaf_commonchan) mode set.",
            events[0].Text);
        Assert.Equal("531", events[0].Fields!["numeric"]!);
        Assert.Equal("slakker-", events[0].Fields!["target"]!);
        Assert.Equal("true", events[0].Fields!["routeActive"]!);
    }

    private static void UnknownCommandIsFormatted()
    {
        var (_, processor) = CreateProcessor();
        var events = processor.Process(
            IrcMessageParser.Parse(":server 421 me WEEE :Unknown command"));

        Assert.Equal(1, events.Count);
        Assert.Equal(SessionEventKind.Error, events[0].Kind);
        Assert.Equal("Unknown command: WEEE", events[0].Text);
        Assert.Equal("421", events[0].Fields!["numeric"]!);
        Assert.Equal("true", events[0].Fields!["routeActive"]!);
        Assert.False(events[0].Text.Contains("[421]", StringComparison.Ordinal));
    }
    private static void MotdNumericsAreHidden()
    {
        var (state, processor) = CreateProcessor();
        var start = processor.Process(IrcMessageParser.Parse(":server 375 me :- server Message of the Day -"));
        var line = processor.Process(IrcMessageParser.Parse(":server 372 me :- Welcome to this server"));
        var end = processor.Process(IrcMessageParser.Parse(":server 376 me :End of MOTD"));

        Assert.Equal("- server Message of the Day -", start[0].Text);
        Assert.Equal("- Welcome to this server", line[0].Text);
        Assert.Equal("End of MOTD", end[0].Text);
        Assert.Equal(state.StatusBuffer.Id, line[0].BufferId);
        Assert.False(start[0].Text.Contains("375", StringComparison.Ordinal));
        Assert.False(line[0].Text.Contains("372", StringComparison.Ordinal));
        Assert.False(end[0].Text.Contains("376", StringComparison.Ordinal));
    }

    private static void TopicSetterRoutesToChannel()
    {
        var (state, processor) = CreateProcessor();

        Assert.True(processor.TryBeginTopicRequest("#CLIRC", out var requestId));
        Assert.False(processor.TryBeginTopicRequest("#clirc", out _));

        var topicEvents = processor.Process(IrcMessageParser.Parse(
            ":server 332 me #clirc :A test topic"));
        var setterEvents = processor.Process(IrcMessageParser.Parse(
            ":server 333 me #clirc Alice!user@host 1700000000"));

        Assert.Equal(1, topicEvents.Count);
        Assert.Equal(state.StatusBuffer.Id, topicEvents[0].BufferId);
        Assert.Equal("topic", topicEvents[0].Fields!["outputFamily"]!);
        Assert.Equal(
            requestId.ToString("D"),
            topicEvents[0].Fields!["outputRequestId"]!);
        Assert.Equal("true", topicEvents[0].Fields!["outputEnd"]!);
        Assert.Equal("true", topicEvents[0].Fields!["outputFollowUp"]!);

        Assert.Equal(1, setterEvents.Count);
        Assert.True(setterEvents[0].Text.StartsWith(
            "Set by: Alice on ",
            StringComparison.Ordinal));
        Assert.False(setterEvents[0].Text.Contains(
            "333",
            StringComparison.Ordinal));
        Assert.Equal(state.StatusBuffer.Id, setterEvents[0].BufferId);
        Assert.Equal("topic", setterEvents[0].Fields!["outputFamily"]!);
        Assert.Equal(
            requestId.ToString("D"),
            setterEvents[0].Fields!["outputRequestId"]!);
        Assert.Equal("true", setterEvents[0].Fields!["outputEnd"]!);

        Assert.False(state.TryGetChannel("#clirc", out _));
        Assert.False(state.TryGetBuffer("#clirc", out _));
        processor.Process(IrcMessageParser.Parse(
            ":me!self@localhost JOIN #clirc"));
        Assert.True(processor.TryBeginTopicRequest("#clirc", out _));

        processor.Process(IrcMessageParser.Parse(
            ":server 332 me #clirc :Another topic"));
        processor.Process(IrcMessageParser.Parse(
            ":server NOTICE me :An intervening message"));
        var lateSetterEvents = processor.Process(IrcMessageParser.Parse(
            ":server 333 me #clirc Bob!user@host 1700000001"));

        Assert.Equal(1, lateSetterEvents.Count);
        Assert.True(lateSetterEvents[0].Fields!["outputFamily"] is null);
        Assert.True(lateSetterEvents[0].Fields!["outputRequestId"] is null);
        Assert.False(lateSetterEvents[0].Fields!.ContainsKey("onJoin"));
    }

    private static void NoTopicClearsChannelState()
    {
        var (state, processor) = CreateProcessor();
        var channel = state.GetOrCreateChannel("#clirc");
        var channelBuffer = state.GetOrCreateBuffer(
            BufferKind.Channel,
            "#clirc");

        channel.Topic = "An old topic";
        channel.TopicSetBy = "Alice";
        channel.TopicSetAt = DateTimeOffset.FromUnixTimeSeconds(1700000000);

        Assert.True(processor.TryBeginTopicRequest("#clirc", out var requestId));

        var events = processor.Process(IrcMessageParser.Parse(
            ":server 331 me #clirc :No topic is set"));

        Assert.Equal(1, events.Count);
        Assert.Equal("No topic is set", events[0].Text);
        Assert.Equal("331", events[0].Fields!["numeric"]!);
        Assert.Equal("#clirc", events[0].Fields!["channel"]!);
        Assert.Equal("topic", events[0].Fields!["outputFamily"]!);
        Assert.Equal(
            requestId.ToString("D"),
            events[0].Fields!["outputRequestId"]!);
        Assert.Equal("true", events[0].Fields!["outputEnd"]!);
        Assert.Equal(channelBuffer.Id, events[0].BufferId);

        Assert.True(channel.Topic is null);
        Assert.True(channel.TopicSetBy is null);
        Assert.True(channel.TopicSetAt is null);
    }

    private static void AutomaticJoinInformationIsMarked()
    {
        var (_, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(
            ":me!self@localhost JOIN #clirc"));
        var topic = processor.Process(IrcMessageParser.Parse(
            ":server 332 me #clirc :Initial topic"))[0];
        processor.Process(IrcMessageParser.Parse(
            ":server NOTICE me :Intervening traffic"));
        var setter = processor.Process(IrcMessageParser.Parse(
            ":server 333 me #clirc Alice!user@host 1700000000"))[0];
        processor.Process(IrcMessageParser.Parse(
            ":server 353 me = #clirc :@me Alice"));
        var users = processor.Process(IrcMessageParser.Parse(
            ":server 366 me #clirc :End of NAMES"))[0];
        processor.Process(IrcMessageParser.Parse(
            ":server 324 me #clirc +nt"));
        var created = processor.Process(IrcMessageParser.Parse(
            ":server 329 me #clirc 1700000000"))[0];

        Assert.Equal("topic", topic.Fields!.GetValueOrDefault("onJoin")!);
        Assert.Equal("topic", setter.Fields!.GetValueOrDefault("onJoin")!);
        Assert.Equal("users", users.Fields!.GetValueOrDefault("onJoin")!);
        Assert.Equal("created", created.Fields!.GetValueOrDefault("onJoin")!);

        var changed = processor.Process(IrcMessageParser.Parse(
            ":Alice!user@host TOPIC #clirc :A later change"))[0];
        Assert.False(changed.Fields!.ContainsKey("onJoin"));
        var laterCreated = processor.Process(IrcMessageParser.Parse(
            ":server 329 me #clirc 1700000001"))[0];
        Assert.False(laterCreated.Fields!.ContainsKey("onJoin"));
    }

    private static void ChannelCreationRoutesToChannel()
    {
        var (state, processor) = CreateProcessor();
        var channel = state.GetOrCreateChannel("#clirc");
        var channelBuffer = state.GetOrCreateBuffer(
            BufferKind.Channel,
            "#clirc");

        var events = processor.Process(IrcMessageParser.Parse(
            ":server 329 me #clirc 1700000000"));

        Assert.True(channel.CreatedAt is not null);
        Assert.Equal(SessionEventKind.ChannelInfo, events[0].Kind);
        Assert.True(events[0].Text.StartsWith(
            "Created: ",
            StringComparison.Ordinal));
        Assert.False(events[0].Text.Contains(
            "329",
            StringComparison.Ordinal));
        Assert.Equal(channelBuffer.Id, events[0].BufferId);
    }

    private static void LinksProducesInformationBox()
    {
        var (_, processor) = CreateProcessor();
        Assert.Equal(0, processor.Process(IrcMessageParser.Parse(":server 364 me irc.example.test hub.example.test :1 Example server")).Count);
        Assert.Equal(0, processor.Process(IrcMessageParser.Parse(":server 364 me hub.example.test hub.example.test :0 Root server")).Count);
        var events = processor.Process(IrcMessageParser.Parse(":server 365 me * :End of LINKS"));

        Assert.Equal(1, events.Count);
        Assert.Equal("links", events[0].Fields!["outputFamily"]!);
        Assert.Equal("true", events[0].Fields!["outputEnd"]!);
        Assert.Equal("Server links", events[0].Presentation!.Title);
        Assert.Equal("hub.example.test (0)", events[0].Presentation!.Table!.Rows[0][0]);
        Assert.Equal("Root server", events[0].Presentation!.Table!.Rows[0][1]);
        Assert.Equal("  irc.example.test (1)", events[0].Presentation!.Table!.Rows[1][0]);
        Assert.Equal("Example server", events[0].Presentation!.Table!.Rows[1][1]);
        Assert.False(events[0].Text.Contains("365", StringComparison.Ordinal));
    }

    private static void StatsOperatorsProduceInformationBox()
    {
        var (_, processor) = CreateProcessor();

        Assert.Equal(0, processor.Process(IrcMessageParser.Parse(
            ":server 249 me p :[O] snugglo (snugglo@the.nemesis) Idle: 114089")).Count);
        Assert.Equal(0, processor.Process(IrcMessageParser.Parse(
            ":server 249 me p :[A] tau (tau@countercultured.net) Idle: 3955")).Count);
        Assert.Equal(0, processor.Process(IrcMessageParser.Parse(
            ":server 249 me p :2 OPER(s)")).Count);

        var events = processor.Process(IrcMessageParser.Parse(
            ":server 219 me p :End of /STATS report"));

        Assert.Equal(1, events.Count);
        Assert.Equal("stats", events[0].Fields!["outputFamily"]!);
        Assert.Equal("p", events[0].Fields!["statsSelector"]!);
        Assert.Equal("true", events[0].Fields!["outputEnd"]!);
        Assert.Equal("IRC operators", events[0].Presentation!.Title);
        Assert.True(events[0].Presentation!.Table!.Columns.SequenceEqual(
            new[] { "Nick", "Address", "Role", "Idle" }));
        Assert.True(events[0].Presentation!.Table!.Rows[0].SequenceEqual(
            new[] { "snugglo", "snugglo@the.nemesis", "Oper", "1d 7h 41m 29s" }));
        Assert.True(events[0].Presentation!.Table!.Rows[1].SequenceEqual(
            new[] { "tau", "tau@countercultured.net", "Admin", "1h 5m 55s" }));
        Assert.Equal("2 OPER(s)", events[0].Presentation!.Summary!);
        Assert.False(events[0].Text.Contains("219", StringComparison.Ordinal));
        Assert.False(events[0].Text.Contains("249", StringComparison.Ordinal));
    }

    private static void LinksAndStatsOperatorsCapAndReset()
    {
        var cases = new[]
        {
        (":server 364 me irc.example.test hub.example.test :1 Example server",
            ":server 364 me overflow.example.test hub.example.test :1 Extra server",
            ":server 365 me * :End of LINKS", "  irc.example.test (1)", "1 server(s)"),
        (":server 249 me p :[O] snugglo (snugglo@the.nemesis) Idle: 60",
            ":server 249 me p :Extra operator row",
            ":server 219 me p :End of /STATS report", "snugglo", "1 operator(s)")
    };

        foreach (var (rowText, extraText, endText, retainedName, nextSummary) in cases)
        {
            var (_, processor) = CreateProcessor();
            var row = IrcMessageParser.Parse(rowText);
            var end = IrcMessageParser.Parse(endText);
            for (var index = 0; index < 1_024; index++)
            {
                processor.Process(row);
            }

            Assert.Equal(0, processor.Process(IrcMessageParser.Parse(extraText)).Count);
            var partial = processor.Process(end).Single().Presentation!;
            Assert.Equal(1_024, partial.Table!.Rows.Count);
            Assert.Equal(retainedName, partial.Table.Rows[^1][0]);
            Assert.True(partial.Summary!.Contains("partial result", StringComparison.Ordinal));

            processor.Process(row);
            var next = processor.Process(end).Single().Presentation!;
            Assert.Equal(retainedName, next.Table!.Rows.Single()[0]);
            Assert.Equal(nextSummary, next.Summary!);
        }
    }

    private static void StatsUptimePreservesServerText()
    {
        var (_, processor) = CreateProcessor();

        var ratbox = processor.Process(IrcMessageParser.Parse(
            ":server 242 me :Server Up 238 days, 15:06:27"));

        Assert.Equal(1, ratbox.Count);
        Assert.Equal("Server Up 238 days, 15:06:27", ratbox[0].Text);
        Assert.Equal("stats", ratbox[0].Fields!["outputFamily"]!);
        Assert.Equal("u", ratbox[0].Fields!["statsSelector"]!);
        Assert.Equal("242", ratbox[0].Fields!["numeric"]!);
        Assert.False(ratbox[0].Text.Contains("242", StringComparison.Ordinal));

        var highestConnection = processor.Process(IrcMessageParser.Parse(
            ":server 250 me :Highest connection count: 946 (945 clients) (61781 connections received)"));

        Assert.Equal(1, highestConnection.Count);
        Assert.Equal(
            "Highest connection count: 946 (945 clients) (61781 connections received)",
            highestConnection[0].Text);

        var completed = processor.Process(IrcMessageParser.Parse(
            ":server 219 me u :End of /STATS report"));

        Assert.Equal(0, completed.Count);

        var inspircd = processor.Process(IrcMessageParser.Parse(
            ":server 242 me :Server up 10 days, 01:12:54"));

        Assert.Equal("Server up 10 days, 01:12:54", inspircd[0].Text);
    }

    private static void ResultRepliesAreTagged()
    {
        var (_, processor) = CreateProcessor();
        Assert.Equal(0, processor.Process(IrcMessageParser.Parse(":server 311 me Alice user host * :Alice \u001b[31mPerson")).Count);
        var whois = processor.Process(IrcMessageParser.Parse(":server 318 me Alice :End of WHOIS"));
        processor.BeginWhoRequest(["#clirc"]);
        processor.Process(IrcMessageParser.Parse(":server 352 me #clirc user1 host1 server Alice H@ :0 Alice Here"));
        processor.Process(IrcMessageParser.Parse(":server 352 me #clirc user2 host2 server Bob G*+ :1 Bob Away"));
        var whoEnd = processor.Process(IrcMessageParser.Parse(":server 315 me #clirc :End of WHO"));
        var ctcp = processor.Process(IrcMessageParser.Parse(":Alice!user@host NOTICE me :\u0001VERSION other-client\u0001"));

        Assert.Equal("whois", whois[0].Fields!["outputFamily"]!);
        Assert.Equal("318", whois[0].Fields!["numeric"]!);
        Assert.Equal("WHOIS:", whois[0].Presentation!.Title);
        Assert.Equal("Alice", whois[0].Presentation!.TitleHighlight!);
        Assert.Equal("Alice [31mPerson", whois[0].Presentation!.Fields!.Single(field => field.Label == "Name").Value);
        Assert.False(whois[0].Presentation!.Fields!.Any(field => field.Label == "Status"));
        Assert.Equal("who", whoEnd[0].Fields!["outputFamily"]!);
        Assert.Equal("true", whoEnd[0].Fields!["outputEnd"]!);
        Assert.Equal("here", whoEnd[0].Presentation!.Table!.Rows[0][1]);
        Assert.Equal("away (IRCop)", whoEnd[0].Presentation!.Table!.Rows[1][1]);
        Assert.Equal("ctcp", ctcp[0].Fields!["outputFamily"]!);
        Assert.Equal("CTCP VERSION reply from Alice: other-client", ctcp[0].Text);
    }

    private static void NicknameWhoUsesTable()
    {
        var (_, processor) = CreateProcessor();
        processor.BeginWhoRequest(["Alice"]);
        processor.Process(IrcMessageParser.Parse(":server 352 me * user host server Alice H* :0 Alice Person"));
        var events = processor.Process(IrcMessageParser.Parse(":server 315 me Alice :End of WHO"));

        Assert.Equal("WHO:", events[0].Presentation!.Title);
        Assert.Equal("Alice", events[0].Presentation!.TitleHighlight!);
        Assert.True(events[0].Presentation!.Table!.Columns.SequenceEqual(
            new[] { "Nick", "Status", "Address", "Server", "Name" }));
        Assert.Equal("Alice", events[0].Presentation!.Table!.Rows[0][0]);
        Assert.Equal("here (IRCop)", events[0].Presentation!.Table!.Rows[0][1]);
        Assert.Equal("user@host", events[0].Presentation!.Table!.Rows[0][2]);
        Assert.Equal("Alice Person", events[0].Presentation!.Table!.Rows[0][4]);
        Assert.True(events[0].Presentation!.Table!.KeepAllColumns);
        Assert.True(events[0].Presentation!.Summary is null);
    }

    private static void WhoFormattingFollowsInputKind()
    {
        var (_, processor) = CreateProcessor();
        processor.BeginWhoRequest(["Al*", "o"]);
        processor.Process(IrcMessageParser.Parse(":server 352 me * user host server Alice H* :0 Alice Person"));
        var wildcard = processor.Process(IrcMessageParser.Parse(":server 315 me Al* :End of WHO"))[0].Presentation!;

        Assert.Equal("Al* o", wildcard.TitleHighlight!);
        Assert.True(wildcard.Table is not null);
        Assert.True(wildcard.Summary!.StartsWith("1 user:", StringComparison.Ordinal));
        Assert.Equal("Server", wildcard.Table!.Columns[3]);

        processor.BeginWhoRequest(["Al*"]);
        processor.Process(IrcMessageParser.Parse(":server 352 me * user host * Alice H :0 Alice Person"));
        processor.Process(IrcMessageParser.Parse(":server 352 me #clirc user2 host2 server Alex H@ :0 Alex Person"));
        var mixed = processor.Process(IrcMessageParser.Parse(":server 315 me Al* :End of WHO"))[0].Presentation!;
        Assert.Equal("Channel", mixed.Table!.Columns[3]);
        Assert.Equal("Server", mixed.Table.Columns[4]);
        Assert.Equal(string.Empty, mixed.Table.Rows[0][3]);
        Assert.Equal("#clirc", mixed.Table.Rows[1][3]);

        processor.BeginWhoRequest(["#clirc"]);
        processor.Process(IrcMessageParser.Parse(":server 352 me #clirc user very.long.host.example irc.example Alice H@ :0 Alice Person"));
        var channel = processor.Process(IrcMessageParser.Parse(":server 315 me #clirc :End of WHO"))[0].Presentation!;
        Assert.True(channel.Table!.Columns.SequenceEqual(new[] { "Nick", "Status", "Address", "Server", "Name" }));
        Assert.Equal("user@very.long.host.example", channel.Table.Rows[0][2]);
        Assert.Equal("irc.example", channel.Table.Rows[0][3]);
        Assert.True(channel.Table.KeepAllColumns);
        Assert.Equal(PresentationTable.UnboundedWidth, channel.Table.MaximumWidths![2]);
        Assert.Equal(PresentationTable.UnboundedWidth, channel.Table.MaximumWidths![4]);

        processor.BeginWhoRequest(["Nobody"]);
        var empty = processor.Process(IrcMessageParser.Parse(":server 315 me Nobody :End of WHO"))[0].Presentation!;
        Assert.Equal("Nobody", empty.TitleHighlight!);
        Assert.Equal("No matching users.", empty.Summary!);
    }

    private static void IrcOpsFiltersDisplayOnly()
    {
        var (state, processor) = CreateProcessor();
        var channel = state.GetOrCreateChannel("#clirc");
        var regular = IrcMessageParser.Parse(
            ":server 352 me #clirc user host irc.example Alice H@ :0 Alice Person");
        var oper = IrcMessageParser.Parse(
            ":server 352 me #clirc oper staff.example irc.staff.example Oper G*+ :0 Oper Person");
        var end = IrcMessageParser.Parse(":server 315 me #clirc :End of WHO");

        processor.BeginWhoRequest(["#clirc"], operatorsOnly: true);
        processor.Process(regular);
        processor.Process(oper);
        var result = processor.Process(end).Single().Presentation!;

        Assert.Equal("IRC operators:", result.Title);
        Assert.True(result.Table!.Columns.SequenceEqual(
            new[] { "Nick", "Address", "Server" }));
        Assert.True(result.Table.Rows.Single().SequenceEqual(
            new[] { "Oper", "oper@staff.example", "irc.staff.example" }));
        Assert.Equal("1 IRC operator", result.Summary!);

        Assert.Equal(2, channel.Members.Count);
        Assert.True(channel.TryGetMember("Alice", out var alice));
        Assert.Equal("Alice!user@host", alice!.FullMask!);
        Assert.Equal("Alice Person", alice.RealName!);
        Assert.True(alice.PrefixModes.Contains('o'));

        processor.BeginWhoRequest(["#clirc"], operatorsOnly: true);
        processor.Process(regular);
        var empty = processor.Process(end).Single();

        Assert.True(empty.Presentation is null);
        Assert.Equal("No visible IRC operators in #clirc", empty.Text);

        processor.BeginWhoRequest(["#clirc"]);
        processor.Process(regular);
        processor.Process(oper);
        var ordinary = processor.Process(end).Single().Presentation!;

        Assert.Equal("WHO:", ordinary.Title);
        Assert.Equal(2, ordinary.Table!.Rows.Count);
        Assert.Equal("@Alice", ordinary.Table.Rows[0][0]);
    }

    private static void WhoCapsAndResets()
    {
        var (state, processor) = CreateProcessor();
        var channel = state.GetOrCreateChannel("#clirc");
        channel.GetOrAddMember("Bob");
        var row = IrcMessageParser.Parse(":server 352 me #clirc alice host server Alice H :0 Alice");
        var overflow = IrcMessageParser.Parse(":server 352 me #clirc bob example.test server Bob H@ :0 Bob Person");
        var end = IrcMessageParser.Parse(":server 315 me #clirc :End of WHO");

        processor.BeginWhoRequest(["#clirc"]);
        for (var index = 0; index < 4_096; index++)
        {
            processor.Process(row);
        }

        processor.Process(overflow);
        var partial = processor.Process(end).Single().Presentation!;
        Assert.Equal(4_096, partial.Table!.Rows.Count);
        Assert.Equal("Alice", partial.Table.Rows[^1][0]);
        Assert.True(partial.Summary!.Contains("partial result", StringComparison.Ordinal));
        Assert.True(channel.TryGetMember("Bob", out var bob));
        Assert.Equal("Bob!bob@example.test", bob!.FullMask!);
        Assert.Equal("Bob Person", bob.RealName!);
        Assert.True(bob.PrefixModes.Contains('o'));

        processor.BeginWhoRequest(["#clirc"]);
        processor.Process(overflow);
        var next = processor.Process(end).Single().Presentation!;
        Assert.Equal("@Bob", next.Table!.Rows.Single()[0]);
        Assert.Equal("1 user: 1 here, 0 away, 0 IRC operators", next.Summary!);
    }

    private static void WhoisFieldsAreConcise()
    {
        var (_, processor) = CreateProcessor();
        processor.BeginWhoisRequest("Alice");
        processor.Process(IrcMessageParser.Parse(":server 311 me Alice user cloak.example * :Alice Person"));
        processor.Process(IrcMessageParser.Parse(":server 312 me Alice irc.example :Example server"));
        processor.Process(IrcMessageParser.Parse(":server 319 me Alice :@#zeta +#alpha"));
        processor.Process(IrcMessageParser.Parse(":server 319 me Alice :#middle"));
        processor.Process(IrcMessageParser.Parse(":server 317 me Alice 90 1700000000 :seconds idle, signon time"));
        processor.Process(IrcMessageParser.Parse(":server 338 me Alice cloak.example :actually using host"));
        processor.Process(IrcMessageParser.Parse(":server 671 me Alice :is using a secure connection"));
        processor.Process(IrcMessageParser.Parse(":server 313 me Alice :is an IRC Operator"));
        processor.Process(IrcMessageParser.Parse(":server 313 me Alice :handles network abuse reports"));
        var ordinary = processor.Process(IrcMessageParser.Parse(":server 318 me Alice :End of WHOIS"))[0].Presentation!;

        Assert.False(ordinary.Fields!.Any(field => field.Label is "Nick" or "Secure" or "Real host"));
        Assert.Equal("1m 30s", ordinary.Fields!.Single(field => field.Label == "Idle").Value);
        Assert.True(ordinary.Fields!.Any(field => field.Label == "Sign-on"));
        Assert.Equal("@#zeta +#alpha #middle",
            ordinary.Fields!.Single(field => field.Label == "Channels").Value);
        Assert.True(ordinary.Fields!.Single(field => field.Label == "Server").Value.EndsWith("[TLS]", StringComparison.Ordinal));
        Assert.True(ordinary.Fields!.Where(field => field.Label == "Staff")
            .Select(field => field.Value)
            .SequenceEqual(new[] { "Alice is an IRC Operator", "Alice handles network abuse reports" }));

        processor.BeginWhoisRequest("Alice");
        processor.Process(IrcMessageParser.Parse(":server 311 me Alice user cloak.example * :Alice Person"));
        processor.Process(IrcMessageParser.Parse(":server 338 me Alice user@real.example 192.0.2.1 :Actual user@host, Actual IP"));
        processor.Process(IrcMessageParser.Parse(":server 671 me Alice :is using a secure connection"));
        var withoutTimes = processor.Process(IrcMessageParser.Parse(":server 318 me Alice :End of WHOIS"))[0].Presentation!;

        Assert.False(withoutTimes.Fields!.Any(field => field.Label is "Idle" or "Sign-on"));
        Assert.Equal("real.example [192.0.2.1]", withoutTimes.Fields!.Single(field => field.Label == "Real host").Value);
        Assert.Equal("yes", withoutTimes.Fields!.Single(field => field.Label == "Secure").Value);
        Assert.False(withoutTimes.Fields!.Any(field => field.Label == "Server"));
    }

    private static void OverlappingWhoisRequestsRetainIdentity()
    {
        var (_, processor) = CreateProcessor();
        var aliceRequest = processor.BeginWhoisRequest("Alice");
        var bobRequest = processor.BeginWhoisRequest("Bob");

        processor.Process(IrcMessageParser.Parse(":server 311 me Alice alice host.example * :Alice Person"));
        var alice = processor.Process(IrcMessageParser.Parse(":server 318 me Alice :End of WHOIS"));
        processor.Process(IrcMessageParser.Parse(":server 311 me Bob bob host.example * :Bob Person"));
        var bob = processor.Process(IrcMessageParser.Parse(":server 318 me Bob :End of WHOIS"));

        Assert.Equal(aliceRequest.ToString("D"), alice[0].Fields!["outputRequestId"]!);
        Assert.Equal(bobRequest.ToString("D"), bob[0].Fields!["outputRequestId"]!);
        Assert.Equal("Alice", alice[0].Presentation!.TitleHighlight!);
        Assert.Equal("Bob", bob[0].Presentation!.TitleHighlight!);
    }

    private static void UnknownWhoisNumericsAreLossless()
    {
        var (_, processor) = CreateProcessor();
        processor.BeginWhoisRequest("Alice");
        processor.Process(IrcMessageParser.Parse(":server 311 me Alice user host * :Alice Person"));
        processor.Process(IrcMessageParser.Parse(":server 799 me Alice account-name :has special status"));
        var completed = processor.Process(IrcMessageParser.Parse(":server 318 me Alice :End of WHOIS"));

        Assert.Equal(
            "account-name has special status",
            completed[0].Presentation!.Fields!.Single(field => field.Label == "Info (799)").Value);
    }

    private static void WhoisCapsAndResets()
    {
        var (_, processor) = CreateProcessor();
        for (var index = 0; index < 16; index++)
        {
            processor.Process(IrcMessageParser.Parse(
                $":server 312 me nick{index} pending.example :Pending server"));
        }

        var rawServer = IrcMessageParser.Parse(":server 312 me Alice raw.example :Raw server");
        var end = IrcMessageParser.Parse(":server 318 me Alice :End of WHOIS");
        processor.Process(rawServer);
        Assert.Equal(0, processor.Process(end).Count);

        var requestId = processor.BeginWhoisRequest("Alice");
        processor.Process(IrcMessageParser.Parse(":server 799 me Alice :Custom detail"));
        var info = IrcMessageParser.Parse(":server 320 me Alice :Recognized detail");
        for (var index = 0; index < 63; index++)
        {
            processor.Process(info);
        }

        processor.Process(info);
        Assert.Equal(0, processor.Process(
            IrcMessageParser.Parse(":server 799 me Alice :Dropped detail")).Count);
        processor.Process(IrcMessageParser.Parse(":server 312 me Alice tracked.example :Tracked server"));

        var completed = processor.Process(end).Single();
        Assert.Equal(requestId.ToString("D"), completed.Fields!["outputRequestId"]!);
        var partial = completed.Presentation!;
        var fields = partial.Fields!;
        Assert.Equal(63, fields.Count(field => field.Label == "Info"));
        Assert.Equal("Custom detail", fields.Single(field => field.Label == "Info (799)").Value);
        Assert.Equal("tracked.example [Tracked server]", fields.Single(field => field.Label == "Server").Value);
        Assert.True(partial.Summary!.Contains("partial result", StringComparison.Ordinal));

        var pending = processor.Process(IrcMessageParser.Parse(
            ":server 318 me nick0 :End of WHOIS")).Single().Presentation!;
        Assert.Equal("pending.example [Pending server]", pending.Fields!.Single().Value);

        processor.Process(rawServer);
        var next = processor.Process(end).Single().Presentation!;
        var server = next.Fields!.Single();
        Assert.Equal("Server", server.Label);
        Assert.Equal("raw.example [Raw server]", server.Value);
        Assert.True(next.Summary is null);
    }

    private static void KnownNumericPrecedesWhoisExtension()
    {
        var (_, processor) = CreateProcessor();
        processor.BeginWhoisRequest("Alice");

        var channelError = processor.Process(
            IrcMessageParser.Parse(":server 443 me Alice #channel :is already on channel"));
        processor.Process(IrcMessageParser.Parse(":server 311 me Alice user host * :Alice Person"));
        var completed = processor.Process(IrcMessageParser.Parse(":server 318 me Alice :End of WHOIS"));

        Assert.Equal("Alice is already on #channel", channelError.Single().Text);
        Assert.False(completed.Single().Presentation!.Fields!
            .Any(field => field.Label == "Info (443)"));
    }

    private static void QueryResponseStateResetsOnReconnect()
    {
        var (_, processor) = CreateProcessor();
        Assert.True(processor.TryBeginNamesRequest("#channel", out _));
        Assert.True(processor.TryBeginTopicRequest("#channel", out _));
        Assert.True(processor.TryBeginModeRequest("#channel", out _));
        processor.BeginWhoisRequest("Alice");
        processor.Process(IrcMessageParser.Parse(":server 311 me Alice old old.example * :Old Identity"));
        processor.Process(IrcMessageParser.Parse(":server 321 me Channel :Users Name"));
        processor.Process(IrcMessageParser.Parse(":server 322 me #old 10 :Old channel"));

        processor.ResetForReconnect("me");
        Assert.True(processor.TryBeginNamesRequest("#channel", out _));
        Assert.True(processor.TryBeginTopicRequest("#channel", out _));
        Assert.True(processor.TryBeginModeRequest("#channel", out _));
        processor.BeginWhoisRequest("Alice");
        processor.Process(IrcMessageParser.Parse(":server 311 me Alice new new.example * :New Identity"));
        var whois = processor.Process(IrcMessageParser.Parse(":server 318 me Alice :End of WHOIS")).Single();
        processor.Process(IrcMessageParser.Parse(":server 321 me Channel :Users Name"));
        processor.Process(IrcMessageParser.Parse(":server 322 me #new 20 :New channel"));
        var list = processor.Process(IrcMessageParser.Parse(":server 323 me :End of LIST")).Single();

        Assert.Equal("New Identity", whois.Presentation!.Fields!.Single(field => field.Label == "Name").Value);
        Assert.Equal(1, list.Presentation!.Table!.Rows.Count);
        Assert.Equal("#new", list.Presentation.Table.Rows[0][0]);
    }

    private static void SolanumWhoisActualHostIsNormalized()
    {
        var (_, processor) = CreateProcessor();
        processor.BeginWhoisRequest("slakker");
        processor.Process(IrcMessageParser.Parse(
            ":server 311 me slakker ~slakker user/slakker * :slakker"));
        processor.Process(IrcMessageParser.Parse(
            ":server 378 me slakker :is connecting from *@2603:8081:3000:48b3:3290:ea00:a628:d912 2603:8081:3000:48b3:3290:ea00:a628:d912"));
        var presentation = processor.Process(
            IrcMessageParser.Parse(":server 318 me slakker :End of WHOIS"))[0].Presentation!;

        Assert.Equal(
            "2603:8081:3000:48b3:3290:ea00:a628:d912",
            presentation.Fields!.Single(field => field.Label == "Real host").Value);
        Assert.False(presentation.Fields!.Any(field => field.Label == "Server info"));
    }

    private static void PlexusWhoisFieldsAreNormalized()
    {
        var (_, processor) = CreateProcessor();
        processor.BeginWhoisRequest("slakker");
        processor.Process(IrcMessageParser.Parse(
            ":server 311 me slakker ~slakker BC7D64BB:7B099910:94F236F:IP * :slakker"));
        processor.Process(IrcMessageParser.Parse(
            ":server 378 me slakker :is actually ~slakker@2603:8081:3000:48b3:fd59:d414:385c:3e70 [2603:8081:3000:48b3:fd59:d414:385c:3e70]"));
        processor.Process(IrcMessageParser.Parse(
            ":server 379 me slakker :is using modes +Sirx authflags: [none]"));
        var presentation = processor.Process(
            IrcMessageParser.Parse(":server 318 me slakker :End of WHOIS"))[0].Presentation!;

        Assert.Equal(
            "2603:8081:3000:48b3:fd59:d414:385c:3e70",
            presentation.Fields!.Single(field => field.Label == "Real host").Value);
        Assert.Equal("+Sirx", presentation.Fields!.Single(field => field.Label == "Modes").Value);
        Assert.False(presentation.Fields!.Any(field => field.Label is "Server info" or "Auth flags"));
    }

    private static void ForwardAndChannelUrlAreFormatted()
    {
        var (state, processor) = CreateProcessor();
        var forward = processor.Process(
            IrcMessageParser.Parse(":server 470 me #chat ##chat :Forwarding to another channel"));
        var url = processor.Process(
            IrcMessageParser.Parse(":server 328 me ##chat :https://pastebin.com/raw/example"));

        Assert.Equal("Forwarded from #chat to ##chat", forward[0].Text);
        Assert.Equal("true", forward[0].Fields!["joinForward"]!);
        Assert.Equal(state.GetOrCreateBuffer(BufferKind.Channel, "##chat").Id, forward[0].BufferId);
        Assert.Equal("URL: https://pastebin.com/raw/example", url[0].Text);
        Assert.False(forward[0].Text.Contains("470", StringComparison.Ordinal));
        Assert.False(url[0].Text.Contains("328", StringComparison.Ordinal));
    }

    private static void WhowasIsFormatted()
    {
        var (_, processor) = CreateProcessor();
        Assert.Equal(0, processor.Process(
            IrcMessageParser.Parse(":server 314 me crwx ~crwx user/crwx * :crwx")).Count);
        Assert.Equal(0, processor.Process(
            IrcMessageParser.Parse(":server 312 me crwx lithium.libera.chat :Wed Jul 29 19:39:56 2026")).Count);
        var completed = processor.Process(
            IrcMessageParser.Parse(":server 369 me crwx :End of WHOWAS"));

        Assert.Equal(1, completed.Count);
        Assert.Equal("whowas", completed[0].Fields!["outputFamily"]!);
        Assert.Equal("WHOWAS:", completed[0].Presentation!.Title);
        Assert.Equal("crwx", completed[0].Presentation!.TitleHighlight!);
        Assert.Equal("~crwx@user/crwx",
            completed[0].Presentation!.Fields!.Single(field => field.Label == "Address").Value);
        Assert.Equal("lithium.libera.chat",
            completed[0].Presentation!.Fields!.Single(field => field.Label == "Server").Value);
        Assert.False(completed[0].Text.Contains("369", StringComparison.Ordinal));

        processor.Process(IrcMessageParser.Parse(":server 314 me crwx ~crwx first.example * :First entry"));
        processor.Process(IrcMessageParser.Parse(":server 314 me crwx ~crwx second.example * :Second entry"));
        var table = processor.Process(IrcMessageParser.Parse(":server 369 me crwx :End of WHOWAS"))
            .Single().Presentation!.Table!;

        Assert.True(table.Columns.SequenceEqual(new[] { "Nick", "Address", "Name" }));
        Assert.Equal(2, table.Rows.Count);
    }

    private static void MissingWhowasIsFormatted()
    {
        var (state, processor) = CreateProcessor();
        var routing = new OutputRoutingCoordinator();

        foreach (var nickname in new[] { "me", "Nobody" })
        {
            var destination = BufferId.New();
            routing.SetFamily(state.Id, "whowas", destination);

            var missing = processor.Process(IrcMessageParser.Parse(
                $":server 406 me {nickname} :There was no such nickname"));
            Assert.Equal(0, missing.Count);

            var completed = processor.Process(IrcMessageParser.Parse(
                $":server 369 me {nickname} :End of WHOWAS"));
            Assert.Equal(1, completed.Count);

            var result = completed[0];
            Assert.Equal(SessionEventKind.Error, result.Kind);
            Assert.Equal($"No WHOWAS history found: {nickname}", result.Text);
            Assert.True(result.Presentation is null);
            Assert.Equal("whowas", result.Fields!["outputFamily"]!);
            Assert.Equal(nickname, result.Fields!["outputTarget"]!);

            Assert.True(routing.TryResolve(result, out var routed));
            Assert.Equal(destination, routed);
            Assert.False(routing.TryResolve(result, out _));
        }
    }

    private static void WhowasCapsAndResets()
    {
        var (_, processor) = CreateProcessor();
        var row = IrcMessageParser.Parse(":server 314 me crwx user host * :Retained");
        var end = IrcMessageParser.Parse(":server 369 me crwx :End of WHOWAS");
        var extraNick = IrcMessageParser.Parse(":server 314 me extra user host * :Extra nickname");
        var extraEnd = IrcMessageParser.Parse(":server 369 me extra :End of WHOWAS");

        processor.Process(row);
        for (var index = 1; index < 16; index++)
        {
            processor.Process(IrcMessageParser.Parse(
                $":server 314 me nick{index} user host * :Pending"));
        }

        processor.Process(extraNick);
        Assert.Equal(SessionEventKind.Error, processor.Process(extraEnd).Single().Kind);

        for (var index = 1; index < 1_024; index++)
        {
            processor.Process(row);
        }

        processor.Process(IrcMessageParser.Parse(":server 312 me crwx retained.example :Retained timestamp"));
        processor.Process(IrcMessageParser.Parse(":server 314 me crwx user host * :Dropped"));
        processor.Process(IrcMessageParser.Parse(":server 312 me crwx dropped.example :Dropped timestamp"));

        var partial = processor.Process(end).Single().Presentation!;
        var rows = partial.Table!.Rows;
        Assert.Equal(1_024, rows.Count);
        Assert.Equal("retained.example", rows[^1][3]);
        Assert.Equal("Retained timestamp", rows[^1][4]);
        Assert.True(partial.Summary!.Contains("partial result", StringComparison.Ordinal));

        processor.Process(extraNick);
        Assert.Equal(SessionEventKind.Server, processor.Process(extraEnd).Single().Kind);
        processor.Process(row);
        var next = processor.Process(end).Single().Presentation!;
        Assert.Equal("Retained", next.Fields!.Single(field => field.Label == "Name").Value);
        Assert.True(next.Summary is null);
    }

    private static void OrdinaryNoticesAreTagged()
    {
        var (_, processor) = CreateProcessor();
        string[] prefixes =
        [
            "NickServ!service@services.example.test",
            "NickServ@services.example.test",
            "NickServ!service",
            "NickServ",
            "Alice!user@host.example.test",
            "Alice"
        ];

        foreach (var prefix in prefixes)
        {
            var notices = processor.Process(
                IrcMessageParser.Parse(
                    $":{prefix} NOTICE me :*** Server maintenance"));

            Assert.Equal(1, notices.Count);
            var notice = notices[0];
            Assert.Equal(SessionEventKind.Notice, notice.Kind);
            Assert.Equal("notice", notice.Fields!["outputFamily"]!);
            Assert.Equal("true", notice.Fields["routeConfigured"]!);
            Assert.Equal("true", notice.Fields["private"]!);
            Assert.True(notice.Fields.GetValueOrDefault("serverNotice") is null);
        }
    }

    private static void ServerNoticesAreTagged()
    {
        (string? Prefix, string Target)[] cases =
        [
            (null, "AUTH"),
            ("irc.example.test", "AUTH"),
            ("other.example.test", "me"),
            ("lurker.bouncer", "me"),
            ("bnc.irccloud.com", "me")
        ];
        var occurredAt = new DateTimeOffset(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

        foreach (var item in cases)
        {
            var (state, processor) = CreateProcessor();
            var source = item.Prefix is null ? string.Empty : $":{item.Prefix} ";
            var notices = processor.Process(
                IrcMessageParser.Parse(
                    $"{source}NOTICE {item.Target} :\u0002Maintenance\u0002"),
                occurredAt);

            Assert.Equal(1, notices.Count);
            var notice = notices[0];
            Assert.Equal(state.StatusBuffer.Id, notice.BufferId);
            Assert.Equal(SessionEventKind.Notice, notice.Kind);
            Assert.Equal(occurredAt, notice.Timestamp);
            Assert.Equal($"-{item.Prefix ?? "server"}- Maintenance", notice.Text);
            Assert.Equal("Maintenance", notice.FormattedContent!.PlainText);
            Assert.Equal("Maintenance", notice.Fields!["message"]!);
            Assert.Equal("true", notice.Fields["serverNotice"]!);
            Assert.Equal("snotice", notice.Fields["outputFamily"]!);
            Assert.Equal("true", notice.Fields["routeConfigured"]!);
            Assert.True(notice.Fields.GetValueOrDefault("private") is null);
            Assert.True(notice.Fields.GetValueOrDefault("self") is null);
        }
    }

    private static void BareServerNoticeSourcesFollowMetadata()
    {
        var (state, processor) = CreateProcessor();
        var message = IrcMessageParser.Parse(":relay NOTICE me :Maintenance");

        var unknown = processor.Process(message).Single();
        Assert.Equal("notice", unknown.Fields!["outputFamily"]!);

        processor.Process(IrcMessageParser.Parse(":relay 001 me :Welcome"));
        var registered = processor.Process(
            IrcMessageParser.Parse(":RELAY NOTICE me :Maintenance")).Single();
        Assert.Equal("snotice", registered.Fields!["outputFamily"]!);

        var user = processor.Process(
            IrcMessageParser.Parse(
                ":relay!user@host.example.test NOTICE me :Maintenance")).Single();
        Assert.Equal("notice", user.Fields!["outputFamily"]!);

        processor.Process(
            IrcMessageParser.Parse(":relay 004 me relayalias ircd o o"));
        var advertised = processor.Process(
            IrcMessageParser.Parse(":relayalias NOTICE me :Maintenance")).Single();
        Assert.Equal("snotice", advertised.Fields!["outputFamily"]!);

        state.ResetForReconnect(clientTransportTls: false);
        processor.ResetForReconnect("me");
        var afterReset = processor.Process(
            IrcMessageParser.Parse(":relayalias NOTICE me :Maintenance")).Single();
        Assert.Equal("notice", afterReset.Fields!["outputFamily"]!);
    }

    private static void CtcpRepliesRemainSeparateFromServerNotices()
    {
        var (_, processor) = CreateProcessor();

        foreach (var prefix in new[] { "Alice", "Alice!user@host.example.test" })
        {
            var replies = processor.Process(
                IrcMessageParser.Parse(
                    $":{prefix} NOTICE me :\u0001VERSION test\u0001"));

            Assert.Equal(1, replies.Count);
            Assert.Equal("ctcp", replies[0].Fields!["outputFamily"]!);
            Assert.Equal("true", replies[0].Fields!["outputEnd"]!);
            Assert.True(replies[0].Fields!.GetValueOrDefault("serverNotice") is null);
        }

        var serverNotice = processor.Process(
            IrcMessageParser.Parse(
                ":irc.example.test NOTICE me :\u0001VERSION test\u0001")).Single();
        Assert.Equal("snotice", serverNotice.Fields!["outputFamily"]!);
        Assert.Equal("true", serverNotice.Fields["serverNotice"]!);
        Assert.True(serverNotice.Fields.GetValueOrDefault("outputEnd") is null);

        var selfEcho = processor.Process(
            IrcMessageParser.Parse(
                ":me!user@host.example.test NOTICE Alice :\u0001VERSION test\u0001"));
        Assert.Equal(0, selfEcho.Count);
    }

    private static void NoticeFamiliesRemainConnectionScoped()
    {
        var routing = new OutputRoutingCoordinator();
        Assert.Equal(OutputDestination.Active, routing.DestinationFor("notice"));
        Assert.Equal(OutputDestination.Status, routing.DestinationFor("snotice"));

        Assert.True(routing.TrySetDestination("notice", OutputDestination.Dedicated));
        Assert.True(routing.TrySetDestination("snotice", OutputDestination.Active));
        var snapshot = routing.DestinationSnapshot();
        Assert.Equal(OutputDestination.Dedicated, snapshot["notice"]);
        Assert.Equal(OutputDestination.Active, snapshot["snotice"]);

        var connections = new[] { CreateProcessor(), CreateProcessor() };
        foreach (var connection in connections)
        {
            routing.SetFamily(
                connection.State.Id,
                "notice",
                connection.State.GetOrCreateBuffer(BufferKind.Results, "=notice").Id);
            routing.SetFamily(
                connection.State.Id,
                "snotice",
                connection.State.GetOrCreateBuffer(BufferKind.Results, "=snotice").Id);
        }

        foreach (var connection in connections)
        {
            var userNotice = connection.Processor.Process(
                IrcMessageParser.Parse(
                    ":Alice!user@host.example.test NOTICE me :Hello")).Single();
            var serverNotice = connection.Processor.Process(
                IrcMessageParser.Parse(
                    ":irc.example.test NOTICE me :Maintenance")).Single();

            Assert.True(routing.TryResolve(userNotice, out var destination));
            Assert.Equal(
                connection.State.GetOrCreateBuffer(BufferKind.Results, "=notice").Id,
                destination);

            Assert.True(routing.TryResolve(serverNotice, out destination));
            Assert.Equal(
                connection.State.GetOrCreateBuffer(BufferKind.Results, "=snotice").Id,
                destination);

            Assert.True(routing.TryResolve(userNotice, out destination));
            Assert.Equal(
                connection.State.GetOrCreateBuffer(BufferKind.Results, "=notice").Id,
                destination);
        }
    }

    private static void WallopsIsFormattedAndTagged()
    {
        var (state, processor) = CreateProcessor();
        var wallops = processor.Process(
            IrcMessageParser.Parse(
                ":Oper!admin@staff.example WALLOPS :Scheduled maintenance"));

        Assert.Equal(1, wallops.Count);
        Assert.Equal(state.StatusBuffer.Id, wallops[0].BufferId);
        Assert.Equal(SessionEventKind.Notice, wallops[0].Kind);
        Assert.Equal("WALLOPS from Oper: Scheduled maintenance", wallops[0].Text);
        Assert.Equal("wallops", wallops[0].Fields!["event"]!);
        Assert.Equal("Oper", wallops[0].Fields!["nick"]!);
        Assert.Equal("admin", wallops[0].Fields!["username"]!);
        Assert.Equal("staff.example", wallops[0].Fields!["host"]!);
        Assert.Equal("Scheduled maintenance", wallops[0].Fields!["message"]!);
        Assert.Equal("wallops", wallops[0].Fields!["outputFamily"]!);
        Assert.Equal("true", wallops[0].Fields!["routeConfigured"]!);
    }

    private static void ChannelNoticesRemainInChannel()
    {
        var (state, processor) = CreateProcessor();
        string[] lines =
        [
            ":service!service@example NOTICE #clircs :Channel announcement",
            ":irc.example.test NOTICE #clircs :Channel announcement",
            "NOTICE #clircs :Channel announcement"
        ];

        foreach (var line in lines)
        {
            var notices = processor.Process(IrcMessageParser.Parse(line));

            Assert.Equal(1, notices.Count);
            Assert.Equal(
                state.GetOrCreateBuffer(BufferKind.Channel, "#clircs").Id,
                notices[0].BufferId);
            var fields = notices[0].Fields!;
            Assert.Equal("#clircs", fields["channel"]!);
            Assert.True(fields.GetValueOrDefault("private") is null);
            Assert.True(fields.GetValueOrDefault("outputFamily") is null);
            Assert.True(fields.GetValueOrDefault("routeConfigured") is null);
        }
    }

    private static void FailedWhoisHasNoTrailingBox()
    {
        var (_, processor) = CreateProcessor();
        processor.BeginWhoisRequest("Nobody");

        var failure = processor.Process(IrcMessageParser.Parse(":server 401 me Nobody :No such nick/channel"));
        var trailing = processor.Process(IrcMessageParser.Parse(":server 318 me Nobody :End of WHOIS"));

        Assert.Equal(1, failure.Count);
        Assert.Equal("No such nickname: Nobody", failure[0].Text);
        Assert.Equal("whois", failure[0].Fields!["outputFamily"]!);
        Assert.Equal("true", failure[0].Fields!["outputEnd"]!);
        Assert.Equal(0, trailing.Count);
    }

    private static void UserModesRemainSynchronized()
    {
        var (state, processor) = CreateProcessor();

        processor.BeginAutomaticUserModeQuery();
        var automatic = processor.Process(IrcMessageParser.Parse(":server 221 me +iw"));
        Assert.Equal(0, automatic.Count);
        Assert.Equal("+iw", state.UserModes);

        processor.Process(IrcMessageParser.Parse(":me MODE me -w+s"));
        Assert.Equal("+is", state.UserModes);

        var manual = processor.Process(IrcMessageParser.Parse(":server 221 me +i"));
        Assert.Equal(1, manual.Count);
        Assert.Equal("+i", state.UserModes);

        processor.Process(IrcMessageParser.Parse(":server MODE somebody +o"));
        Assert.Equal("+i", state.UserModes);
    }

    private static void CallerIdNumericsCombine()
    {
        var (_, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":server 005 me CALLERID=R ACCEPT=20 :supported"));
        var blocked = processor.Process(IrcMessageParser.Parse(
            ":server 716 me Alice :Alice is in +R mode (server-side ignore)."));
        var notified = processor.Process(IrcMessageParser.Parse(
            ":server 717 me Alice :Alice has been informed that you messaged them."));

        Assert.Equal(0, blocked.Count);
        Assert.Equal(1, notified.Count);
        Assert.Equal(SessionEventKind.CallerId, notified[0].Kind);
        Assert.Equal("Message to Alice was blocked by server-side ignore (+R); they were notified", notified[0].Text);
        Assert.Equal("callerid", notified[0].Fields!["outputFamily"]!);
        Assert.Equal("true", notified[0].Fields!["routeConfigured"]!);
    }

    private static void EchoedSelfMessagesUseOutboundSemantics()
    {
        var (state, processor) = CreateProcessor();

        var channelMessage = processor.Process(IrcMessageParser.Parse(
            ":me!u@h PRIVMSG #clirc :hello me"));

        Assert.Equal(1, channelMessage.Count);
        Assert.Equal(SessionEventKind.Message, channelMessage[0].Kind);
        Assert.Equal("true", channelMessage[0].Fields!["self"]!);
        Assert.True(state.TryGetBuffer("#clirc", out var channel));
        Assert.Equal(channel!.Id, channelMessage[0].BufferId);

        var privateMessage = processor.Process(IrcMessageParser.Parse(
            ":me!u@h PRIVMSG Alice :hello privately"));

        Assert.Equal(1, privateMessage.Count);
        Assert.True(state.TryGetBuffer("Alice", out var query));
        Assert.Equal(BufferKind.Query, query!.Kind);
        Assert.Equal(query.Id, privateMessage[0].BufferId);
        Assert.Equal("true", privateMessage[0].Fields!["self"]!);
        Assert.False(state.TryGetBuffer("me", out _));

        var action = processor.Process(IrcMessageParser.Parse(
            ":me!u@h PRIVMSG Alice :\u0001ACTION waves\u0001"));

        Assert.Equal(1, action.Count);
        Assert.Equal(SessionEventKind.Action, action[0].Kind);
        Assert.Equal(query.Id, action[0].BufferId);
        Assert.Equal("true", action[0].Fields!["self"]!);

        var notice = processor.Process(IrcMessageParser.Parse(
            ":me!u@h NOTICE #clirc :maintenance"));

        Assert.Equal(1, notice.Count);
        Assert.Equal(SessionEventKind.Notice, notice[0].Kind);
        Assert.Equal("->#clirc<- maintenance", notice[0].Text);
        Assert.Equal("true", notice[0].Fields!["self"]!);

        var ctcpRequest = processor.Process(IrcMessageParser.Parse(
            ":me!u@h PRIVMSG Bob :\u0001VERSION\u0001"));
        var ctcpReply = processor.Process(IrcMessageParser.Parse(
            ":me!u@h NOTICE Bob :\u0001VERSION clircs\u0001"));

        Assert.Equal(0, ctcpRequest.Count);
        Assert.Equal(0, ctcpReply.Count);
        Assert.False(state.TryGetBuffer("Bob", out _));
    }

    private static void ConnectionHealthUsesConservativeDeadlines()
    {
        var now = new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(
            IrcNetworkSession.ConnectionHealthAction.Wait,
            IrcNetworkSession.EvaluateConnectionHealth(
                now,
                now - TimeSpan.FromSeconds(89),
                pingSentAt: null));

        Assert.Equal(
            IrcNetworkSession.ConnectionHealthAction.SendPing,
            IrcNetworkSession.EvaluateConnectionHealth(
                now,
                now - TimeSpan.FromSeconds(90),
                pingSentAt: null));

        Assert.Equal(
            IrcNetworkSession.ConnectionHealthAction.Wait,
            IrcNetworkSession.EvaluateConnectionHealth(
                now,
                now - TimeSpan.FromHours(1),
                now - TimeSpan.FromSeconds(119)));

        Assert.Equal(
            IrcNetworkSession.ConnectionHealthAction.Abort,
            IrcNetworkSession.EvaluateConnectionHealth(
                now,
                lastReceivedAt: now,
                pingSentAt: now - TimeSpan.FromSeconds(120)));
    }

    private static void OutboundEchoTrackingIsNarrow()
    {
        var tracker = new OutboundEchoTracker();
        tracker.Track("PRIVMSG", "#[ops]", "hello");
        tracker.Track("PRIVMSG", "#[ops]", "hello");
        var selfEcho = IrcMessageParser.Parse(":me!u@h PRIVMSG #{OPS} :hello");

        Assert.True(tracker.TryConsume(selfEcho, "me", IrcCaseMapping.Rfc1459));
        Assert.True(tracker.TryConsume(selfEcho, "me", IrcCaseMapping.Rfc1459));
        Assert.False(tracker.TryConsume(selfEcho, "me", IrcCaseMapping.Rfc1459));

        tracker.Track("PRIVMSG", "#clirc", "another");
        Assert.False(tracker.TryConsume(
            IrcMessageParser.Parse(":somebody!u@h PRIVMSG #clirc :another"),
            "me",
            IrcCaseMapping.Rfc1459));
        Assert.False(tracker.TryConsume(
            IrcMessageParser.Parse(":me!u@h PRIVMSG #other :another"),
            "me",
            IrcCaseMapping.Rfc1459));
        Assert.True(tracker.TryConsume(
            IrcMessageParser.Parse(":me!u@h PRIVMSG #clirc :another"),
            "me",
            IrcCaseMapping.Rfc1459));
    }

    private static void OutboundEchoTrackingIsClearableAndBounded()
    {
        var tracker = new OutboundEchoTracker();
        tracker.Track("PRIVMSG", "#clirc", "clear me");
        tracker.Clear();

        Assert.False(tracker.TryConsume(
            IrcMessageParser.Parse(":me!u@h PRIVMSG #clirc :clear me"),
            "me",
            IrcCaseMapping.Rfc1459));

        tracker.Track("PRIVMSG", "#clirc", "oldest");
        for (var index = 0; index < 128; index++)
        {
            tracker.Track("PRIVMSG", "#clirc", $"new-{index}");
        }

        Assert.False(tracker.TryConsume(
            IrcMessageParser.Parse(":me!u@h PRIVMSG #clirc :oldest"),
            "me",
            IrcCaseMapping.Rfc1459));
        Assert.True(tracker.TryConsume(
            IrcMessageParser.Parse(":me!u@h PRIVMSG #clirc :new-127"),
            "me",
            IrcCaseMapping.Rfc1459));
    }

    private static void WhoisAwayFieldContainsMessage()
    {
        var (_, processor) = CreateProcessor();
        var away = IrcMessageParser.Parse(":server 301 me Alice :out to lunch");

        var first = processor.Process(away);
        Assert.Equal(1, first.Count);
        Assert.Equal("Alice is away: out to lunch", first[0].Text);
        Assert.Equal(0, processor.Process(away).Count);
        Assert.Equal(0, processor.Process(
            IrcMessageParser.Parse(":server 301 me ALICE :out to lunch")).Count);

        var changed = IrcMessageParser.Parse(":server 301 me Alice :out to dinner");
        Assert.Equal(1, processor.Process(changed).Count);
        Assert.Equal(0, processor.Process(changed).Count);

        var otherAway = IrcMessageParser.Parse(":server 301 me Bob :out to lunch");
        Assert.Equal(1, processor.Process(otherAway).Count);
        Assert.Equal(1, processor.Process(away).Count);
        Assert.Equal(0, processor.Process(away).Count);

        var (_, otherProcessor) = CreateProcessor();
        Assert.Equal(1, otherProcessor.Process(away).Count);

        processor.BeginWhoisRequest("Alice");
        processor.Process(IrcMessageParser.Parse(":server 311 me Alice user host * :Alice Person"));
        processor.Process(away);
        var whois = processor.Process(IrcMessageParser.Parse(":server 318 me Alice :End of WHOIS"));

        Assert.Equal("out to lunch",
            whois[0].Presentation!.Fields!.Single(field => field.Label == "Away").Value);
        Assert.False(whois[0].Presentation!.Fields!.Any(field => field.Label == "Status"));
        Assert.Equal(0, processor.Process(away).Count);

        processor.ResetPendingQueries();
        Assert.Equal(1, processor.Process(away).Count);
        Assert.Equal(0, processor.Process(away).Count);
    }

    private static async ValueTask OutboundNoticesDoNotCreateBuffers()
    {
        var options = new Clircs.Networking.IrcConnectionOptions(
            new Clircs.Networking.IrcEndpoint("example.test", 6667, useTls: false),
            new Clircs.Networking.IrcIdentity(["me"], "test", "Test User"));
        await using var session = new IrcNetworkSession("test", options, new Clircs.Transport.TcpIrcTransportFactory());

        Assert.Equal(session.State.StatusBuffer.Id, session.ResolveNoticeBuffer("SomeNick").Id);
        Assert.Equal(session.State.StatusBuffer.Id, session.ResolveNoticeBuffer("#not-joined").Id);
        Assert.Equal(1, session.State.Buffers.Count);

        var joined = session.State.GetOrCreateBuffer(BufferKind.Channel, "#joined");
        Assert.Equal(joined.Id, session.ResolveNoticeBuffer("#joined").Id);
        Assert.Equal(2, session.State.Buffers.Count);
    }

    private static async ValueTask RelayTextBudgetsUseVisibleIdentityAndFallbacks()
    {
        var options = new Clircs.Networking.IrcConnectionOptions(
            new Clircs.Networking.IrcEndpoint(
                "example.test",
                6667,
                useTls: false),
            new Clircs.Networking.IrcIdentity(
                ["nick"],
                "configured",
                "Test User"));

        await using var session = new IrcNetworkSession(
            "test",
            options,
            new Clircs.Transport.TcpIrcTransportFactory());

        Assert.Equal(
            412,
            session.MaximumRelayTextBytes(
                "PRIVMSG",
                "#chat"));

        session.Features.ApplyIsupport(
            IrcMessageParser.Parse(
                ":server 005 nick USERLEN=20 HOSTLEN=100 :supported"),
            session.State);

        Assert.Equal(
            366,
            session.MaximumRelayTextBytes(
                "PRIVMSG",
                "#chat"));

        session.State.SetVisibleUsername("u");
        session.State.SetVisibleHost("h");

        Assert.Equal(
            485,
            session.MaximumRelayTextBytes(
                "PRIVMSG",
                "#chat"));

        Assert.Equal(
            476,
            session.MaximumRelayTextBytes(
                "PRIVMSG",
                "#chat",
                contentFramingBytes: 9));
    }

    private static void TextSegmentationHonorsByteLimits()
    {
        const string text = "alpha beta café gamma";

        var segments = IrcTextSegmenter.Split(
            text,
            maximumBytes: 8);

        Assert.True(segments.Count > 1);
        Assert.Equal(text, string.Concat(segments));

        foreach (var segment in segments)
        {
            Assert.True(
                IrcTextEncoding.Encode(segment).Length <= 8);
        }

        var fitting = IrcTextSegmenter.Split(
            "café",
            maximumBytes: 5);

        Assert.Equal(1, fitting.Count);
        Assert.Equal("café", fitting[0]);
    }

    private static void TextSegmentationPreservesGraphemesAndWords()
    {
        var words = IrcTextSegmenter.Split(
            "alpha beta",
            maximumBytes: 6);

        Assert.Equal(2, words.Count);
        Assert.Equal("alpha ", words[0]);
        Assert.Equal("beta", words[1]);

        const string grapheme = "a\u0301";
        var graphemes = IrcTextSegmenter.Split(
            grapheme + grapheme,
            maximumBytes: 3);

        Assert.Equal(2, graphemes.Count);
        Assert.Equal(grapheme, graphemes[0]);
        Assert.Equal(grapheme, graphemes[1]);

        var unbrokenWord = IrcTextSegmenter.Split(
            "abcdefgh",
            maximumBytes: 3);

        Assert.Equal(3, unbrokenWord.Count);
        Assert.Equal("abc", unbrokenWord[0]);
        Assert.Equal("def", unbrokenWord[1]);
        Assert.Equal("gh", unbrokenWord[2]);
    }

    private static void TextSegmentationCarriesFormatting()
    {
        const string controls =
            "\u000308,02\u000304\u0002\u001d\u001f\u0016";
        const string plainText =
            "alpha beta gamma delta";

        var segments = IrcTextSegmenter.Split(
            controls + plainText,
            maximumBytes: 17);

        Assert.True(segments.Count > 1);

        foreach (var segment in segments)
        {
            Assert.True(
                IrcTextEncoding.Encode(segment).Length <= 17);
        }

        Assert.Equal(
            plainText,
            string.Concat(
                segments.Select(
                    IrcTextFormatting.ToPlainText)));

        var expectedStyle = new IrcTextStyle(
            Foreground: 4,
            Background: 2,
            Bold: true,
            Italic: true,
            Underline: true,
            Reverse: true);

        for (var index = 1; index < segments.Count; index++)
        {
            var formatted =
                IrcTextFormatting.Parse(segments[index]);

            Assert.True(formatted.Runs.Count > 0);
            Assert.Equal(
                expectedStyle,
                formatted.Runs[0].Style);
        }

        var monospace = IrcTextSegmenter.Split(
            "\u0011abcdef",
            maximumBytes: 4);

        Assert.Equal(2, monospace.Count);
        Assert.Equal("\u0011abc", monospace[0]);
        Assert.Equal("\u0011def", monospace[1]);

        var colorBeforeDigits = IrcTextSegmenter.Split(
            "\u000304abcdef 12345",
            maximumBytes: 10);

        Assert.Equal(2, colorBeforeDigits.Count);
        Assert.True(
            colorBeforeDigits[1].StartsWith(
                "\u000304\u0002\u0002",
                StringComparison.Ordinal));

        var digitContinuation =
            IrcTextFormatting.Parse(colorBeforeDigits[1]);

        Assert.Equal(
            "12345",
            digitContinuation.PlainText);
        Assert.Equal(
            4,
            digitContinuation.Runs[0].Style.Foreground!.Value);
    }

    private static void TextSegmentationRejectsImpossibleBudgets()
    {
        var noRoom = Assert.Throws<IrcProtocolException>(
            () => IrcTextSegmenter.Split(
                "hello",
                maximumBytes: 0));

        Assert.Equal(
            "The message cannot fit within the IRC line limit.",
            noRoom.Message);

        var oversizedGrapheme =
            Assert.Throws<IrcProtocolException>(
                () => IrcTextSegmenter.Split(
                    "a\u0301",
                    maximumBytes: 2));

        Assert.Equal(
            "One character cannot fit within the IRC line limit.",
            oversizedGrapheme.Message);
    }

    private static void NamesAndWhoBuildMemberState()
    {
        var (state, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":server 005 me PREFIX=(ov)@+ :supported"));
        processor.Process(IrcMessageParser.Parse(":me!self@localhost JOIN #clirc"));
        Assert.Equal("self", state.VisibleUsername!);
        Assert.Equal("localhost", state.VisibleHost!);
        processor.Process(IrcMessageParser.Parse(":server 353 me = #clirc :@me @+Alice Bob"));
        var namesEvents = processor.Process(IrcMessageParser.Parse(
            ":server 366 me #clirc :End of NAMES"));

        Assert.Equal(1, namesEvents.Count);
        Assert.Equal(
            "Users (#clirc): Total: 3, Ops: 2, Voice: 0, Normal: 1",
            namesEvents[0].Presentation!.Title);
        Assert.Equal(3, namesEvents[0].Presentation!.Grid!.Count);
        processor.Process(IrcMessageParser.Parse(":server 352 me #clirc alice example.test server Alice H+ :0 Alice"));
        processor.Process(IrcMessageParser.Parse(":server 315 me #clirc :End of WHO"));

        Assert.True(state.TryGetChannel("#clirc", out var channel));
        Assert.True(channel!.NamesSynchronized);
        Assert.True(channel.WhoSynchronized);
        Assert.Equal(3, channel.Members.Count);
        Assert.True(channel.TryGetMember("alice", out var alice));
        Assert.Equal("alice", alice!.Username!);
        Assert.Equal("example.test", alice.Host!);
        Assert.Equal("Alice", alice.RealName!);
        Assert.True(alice.PrefixModes.Contains('o'));
        Assert.True(alice.PrefixModes.Contains('v'));
        processor.Process(IrcMessageParser.Parse(":server MODE #clirc -o Alice"));
        Assert.False(alice.PrefixModes.Contains('o'));
        Assert.True(alice.PrefixModes.Contains('v'));
        Assert.True(channel.TryGetMember("ME", out var self));
        Assert.True(self!.PrefixModes.Contains('o'));
    }

    private static void NamesProducesInformationBox()
    {
        var (state, processor) = CreateProcessor();

        Assert.True(processor.TryBeginNamesRequest("#CLIRC", out var requestId));
        Assert.False(processor.TryBeginNamesRequest("#clirc", out _));

        processor.Process(IrcMessageParser.Parse(
            ":server 353 me = #clirc :@me +Alice Bob"));
        var events = processor.Process(IrcMessageParser.Parse(
            ":server 366 me #clirc :End of NAMES"));

        Assert.Equal(1, events.Count);
        Assert.Equal("NAMES: #clirc", events[0].Presentation!.Title);
        Assert.Equal("#clirc", events[0].Presentation!.TitleHighlight!);
        Assert.Equal(3, events[0].Presentation!.Grid!.Count);
        Assert.True(events[0].Presentation!.Grid!.Contains("@me"));
        Assert.True(events[0].Presentation!.Grid!.Contains("+Alice"));
        Assert.True(events[0].Presentation!.BracketGridCells);
        Assert.True(events[0].Presentation!.Table is null);
        Assert.True(events[0].Presentation!.Summary is null);
        Assert.Equal(state.StatusBuffer.Id, events[0].BufferId);
        Assert.Equal("names", events[0].Fields!["outputFamily"]!);
        Assert.Equal(
            requestId.ToString("D"),
            events[0].Fields!["outputRequestId"]!);
        Assert.Equal("true", events[0].Fields!["outputEnd"]!);

        Assert.False(state.TryGetChannel("#clirc", out _));
        Assert.False(state.TryGetBuffer("#clirc", out _));
        processor.Process(IrcMessageParser.Parse(
            ":me!self@localhost JOIN #clirc"));
        processor.Process(IrcMessageParser.Parse(
            ":server 353 me = #clirc :@me +Alice Bob"));
        processor.Process(IrcMessageParser.Parse(
            ":server 366 me #clirc :End of NAMES"));
        Assert.True(state.TryGetChannel("#clirc", out var channel));

        Assert.True(processor.TryBeginNamesRequest("#clirc", out requestId));
        processor.Process(IrcMessageParser.Parse(
            ":server 353 me = #clirc :me +ReportOnly"));

        Assert.True(channel!.NamesSynchronized);
        Assert.True(channel.TryGetMember("me", out var self));
        Assert.True(self!.PrefixModes.Contains('o'));
        Assert.False(channel.TryGetMember("ReportOnly", out _));

        events = processor.Process(IrcMessageParser.Parse(
            ":server 366 me #clirc :End of NAMES"));

        Assert.Equal(1, events.Count);
        Assert.Equal("NAMES: #clirc", events[0].Presentation!.Title);
        Assert.Equal(2, events[0].Presentation!.Grid!.Count);
        Assert.True(events[0].Presentation!.Grid!.Contains("+ReportOnly"));
        Assert.True(events[0].Presentation!.Summary is null);
        Assert.Equal(3, channel.Members.Count);
        Assert.False(channel.TryGetMember("ReportOnly", out _));
        Assert.True(state.TryGetBuffer("#clirc", out var channelBuffer));
        Assert.Equal(channelBuffer!.Id, events[0].BufferId);
        Assert.Equal(
            requestId.ToString("D"),
            events[0].Fields!["outputRequestId"]!);
        Assert.False(events[0].Fields!.ContainsKey("onJoin"));
    }

    private static void NamesDisplayCapPreservesMembers()
    {
        var (state, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":me!self@localhost JOIN #clirc"));

        var names = Enumerable.Range(0, 4_095).Select(index => $"nick{index:D4}");
        foreach (var batch in names.Chunk(40))
        {
            processor.Process(IrcMessageParser.Parse($":server 353 me = #clirc :{string.Join(' ', batch)}"));
        }

        processor.Process(IrcMessageParser.Parse(":server 353 me = #clirc :me zzlast"));
        var result = processor.Process(IrcMessageParser.Parse(
            ":server 366 me #clirc :End of NAMES")).Single().Presentation!;

        Assert.Equal(4_096, result.Grid!.Count);
        Assert.False(result.Grid!.Contains("zzlast"));
        Assert.Equal($"Showing {4_096:N0} of {4_097:N0} users (partial result)", result.Summary!);
        Assert.True(state.TryGetChannel("#clirc", out var channel));
        Assert.Equal(4_097, channel!.Members.Count);
        Assert.True(channel!.TryGetMember("zzlast", out _));
    }

    private static void MembershipEventsMaintainState()
    {
        var (state, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":me!self@localhost JOIN #clirc"));
        var joinEvents = processor.Process(IrcMessageParser.Parse(":Alice!user@host JOIN #clirc"));
        processor.Process(IrcMessageParser.Parse(":Bob!user@elsewhere JOIN #clirc"));
        Assert.True(state.TryGetChannel("#clirc", out var channel));
        Assert.Equal(3, channel!.Members.Count);
        Assert.Equal("Alice", joinEvents[0].Fields!["nick"]!);
        Assert.Equal("user", joinEvents[0].Fields!["username"]!);
        Assert.Equal("host", joinEvents[0].Fields!["host"]!);

        var nickEvents = processor.Process(IrcMessageParser.Parse(":Alice!user@host NICK Alicia"));
        Assert.True(channel.TryGetMember("Alicia", out _));
        Assert.False(channel.TryGetMember("Alice", out _));
        Assert.Equal(channel.Name, state.Buffers.Single(buffer => buffer.Id == nickEvents[0].BufferId).Name);

        processor.Process(IrcMessageParser.Parse(":Bob!user@elsewhere QUIT :gone"));
        Assert.False(channel.TryGetMember("Bob", out _));
        processor.Process(IrcMessageParser.Parse(":ChanOp!op@host KICK #clirc Alicia :bye"));
        Assert.False(channel.TryGetMember("Alicia", out _));
        var selfPart = processor.Process(IrcMessageParser.Parse(":me!self@localhost PART #clirc :leaving"));
        Assert.False(state.TryGetChannel("#clirc", out _));
        Assert.Equal("self", selfPart[0].Fields!["username"]!);
        Assert.Equal("localhost", selfPart[0].Fields!["host"]!);
        Assert.Equal("true", selfPart[0].Fields!["self"]!);
    }

    private static void ModesAndBansMaintainState()
    {
        var (state, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":server 005 me PREFIX=(ov)@+ CHANMODES=beI,k,l,imnpst :supported"));
        processor.Process(IrcMessageParser.Parse(":me!self@localhost JOIN #clirc"));
        processor.Process(IrcMessageParser.Parse(":Alice!user@host JOIN #clirc"));
        processor.Process(IrcMessageParser.Parse(":ChanOp!op@host MODE #clirc +ov me Alice"));
        processor.Process(IrcMessageParser.Parse(":ChanOp!op@host MODE #clirc +ntkl secret 50"));
        processor.Process(IrcMessageParser.Parse(":ChanOp!op@host MODE #clirc +b *!*@bad.host"));

        Assert.True(state.TryGetChannel("#clirc", out var channel));
        Assert.True(channel!.TryGetMember("me", out var self));
        Assert.True(self!.PrefixModes.Contains('o'));
        Assert.True(channel.TryGetMember("Alice", out var alice));
        Assert.True(alice!.PrefixModes.Contains('v'));
        Assert.True(channel.Modes.ContainsKey('n'));
        Assert.Equal("secret", channel.Modes['k']!);
        Assert.Equal("50", channel.Modes['l']!);
        Assert.True(channel.Bans.Contains("*!*@bad.host"));

        processor.Process(IrcMessageParser.Parse(":ChanOp!op@host MODE #clirc -vb Alice *!*@bad.host"));
        Assert.False(alice.PrefixModes.Contains('v'));
        Assert.False(channel.Bans.Contains("*!*@bad.host"));
        processor.Process(IrcMessageParser.Parse(":server 367 me #clirc *!*@listed.host ChanOp 1"));
        processor.Process(IrcMessageParser.Parse(":server 368 me #clirc :End of channel ban list"));
        Assert.True(channel.BanListSynchronized);
        Assert.True(channel.Bans.Contains("*!*@listed.host"));
    }

    private static void ChannelListsAreFormatted()
    {
        var (state, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(
            ":server 005 me PREFIX=(ov)@+ CHANMODES=beIq,k,l,imnpst :supported"));
        processor.Process(IrcMessageParser.Parse(":me!self@localhost JOIN #clirc"));

        var cases = new[]
        {
            (Entry: ":server 367 me #clirc *!*@banned.host ChanOp 1784330926",
                End: ":server 368 me #clirc :End of Channel Ban List", Mode: 'b', Title: "BANS:"),
            (Entry: ":server 348 me #clirc *!*@excepted.host ChanOp 1784330926",
                End: ":server 349 me #clirc :End of Channel Exception List", Mode: 'e', Title: "BAN EXCEPTIONS:"),
            (Entry: ":server 346 me #clirc *!*@invited.host ChanOp 1784330926",
                End: ":server 347 me #clirc :End of Channel Invite List", Mode: 'I', Title: "INVITE EXCEPTIONS:"),
            (Entry: ":server 728 me #clirc q *!*@quiet.host ChanOp 1784330926",
                End: ":server 729 me #clirc :End of Channel Quiet List", Mode: 'q', Title: "QUIETS:")
        };

        foreach (var item in cases)
        {
            Assert.Equal(0, processor.Process(IrcMessageParser.Parse(item.Entry)).Count);
            var completed = processor.Process(IrcMessageParser.Parse(item.End));
            Assert.Equal(1, completed.Count);
            Assert.Equal(item.Title, completed[0].Presentation!.Title);
            Assert.Equal("#clirc", completed[0].Presentation!.TitleHighlight!);
            Assert.Equal(1, completed[0].Presentation!.Table!.Rows.Count);
            Assert.Equal(item.Mode.ToString(), completed[0].Fields!["listMode"]!);
            Assert.Equal(1, state.GetOrCreateChannel("#clirc").ChannelList(item.Mode).Count);
            Assert.Equal("ChanOp", state.GetOrCreateChannel("#clirc").ChannelList(item.Mode).Single().SetBy!);
        }
    }

    private static void ChannelListDisplayCapPreservesMasks()
    {
        var (state, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":me!self@localhost JOIN #clirc"));

        for (var index = 0; index < 1_024; index++)
        {
            processor.Process(IrcMessageParser.Parse(
                $":server 367 me #clirc *!*@host{index:D4}.example ChanOp 1784330926"));
        }

        const string lastMask = "*!*@overflow.example";
        processor.Process(IrcMessageParser.Parse(
            $":server 367 me #clirc {lastMask} ChanOp 1784330926"));
        var result = processor.Process(IrcMessageParser.Parse(
            ":server 368 me #clirc :End of Channel Ban List")).Single().Presentation!;

        Assert.Equal(1_024, result.Table!.Rows.Count);
        Assert.False(result.Table!.Rows.Any(row => row[0] == lastMask));
        Assert.Equal($"Showing {1_024:N0} of {1_025:N0} bans (partial result)", result.Summary!);
        Assert.True(state.TryGetChannel("#clirc", out var channel));
        var bans = channel!.Bans;
        Assert.Equal(1_025, bans.Count);
        Assert.True(bans.Contains(lastMask));
    }

    private static void OutsideChannelListCapsAndResets()
    {
        var (state, processor) = CreateProcessor();
        for (var index = 0; index < 1_024; index++)
        {
            processor.Process(IrcMessageParser.Parse(
                $":server 367 me #outside *!*@host{index:D4}.example ChanOp 1784330926"));
        }

        const string overflowMask = "*!*@overflow.example";
        processor.Process(IrcMessageParser.Parse(
            $":server 367 me #outside {overflowMask} ChanOp 1784330926"));
        Assert.False(state.TryGetChannel("#outside", out _));

        var result = processor.Process(IrcMessageParser.Parse(
            ":server 368 me #outside :End of Channel Ban List")).Single();
        Assert.Equal(state.StatusBuffer.Id, result.BufferId);
        var presentation = result.Presentation!;
        var rows = presentation.Table!.Rows;
        Assert.Equal("BANS:", presentation.Title);
        Assert.Equal(1_024, rows.Count);
        Assert.False(rows.Any(row => row[0] == overflowMask));
        Assert.Equal($"Showing {1_024:N0} bans (partial result)", presentation.Summary!);
        Assert.False(state.TryGetChannel("#outside", out _));

        var empty = processor.Process(IrcMessageParser.Parse(
            ":server 368 me #outside :End of Channel Ban List")).Single();
        Assert.Equal("No bans set", empty.Text);
        Assert.True(empty.Presentation is null);
        Assert.False(state.TryGetChannel("#outside", out _));
    }

    private static void ChannelListRequestsAreCorrelated()
    {
        var (_, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":me!self@localhost JOIN #clirc"));

        Assert.True(processor.TryBeginChannelListRequest("#CLIRC", 'I', out var requestId));
        Assert.False(processor.TryBeginChannelListRequest("#clirc", 'I', out _));

        var completed = processor.Process(IrcMessageParser.Parse(
            ":server 347 me #clirc :End of Channel Invite List"));

        Assert.Equal(1, completed.Count);
        Assert.Equal("channel-list", completed[0].Fields!["outputFamily"]!);
        Assert.Equal(requestId.ToString("D"), completed[0].Fields!["outputRequestId"]!);

        Assert.True(processor.TryBeginChannelListRequest("#clirc", 'I', out var nextRequestId));
        processor.CancelChannelListRequest(nextRequestId);
        Assert.True(processor.TryBeginChannelListRequest("#clirc", 'I', out _));
    }

    private static void EmptyChannelListsAreConcise()
    {
        var (_, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":me!self@localhost JOIN #clirc"));

        var completed = processor.Process(IrcMessageParser.Parse(
            ":server 368 me #clirc :End of Channel Ban List"));

        Assert.Equal(1, completed.Count);
        Assert.Equal("No bans set", completed[0].Text);
        Assert.True(completed[0].Presentation is null);
        Assert.False(completed[0].Fields!.ContainsKey("outputFamily"));
        Assert.False(completed[0].Fields!.ContainsKey("outputRequestId"));
    }

    private static void SelfKickUsesPersonalWording()
    {
        var (state, processor) = CreateProcessor();
        processor.Process(IrcMessageParser.Parse(":me!self@localhost JOIN #clirc"));
        var events = processor.Process(IrcMessageParser.Parse(":ChanOp!op@host KICK #clirc me :take a break"));

        Assert.Equal("You were kicked by ChanOp (take a break)", events[0].Text);
        Assert.Equal("true", events[0].Fields!["self"]!);
        Assert.Equal("kick", events[0].Fields!["event"]!);
        Assert.False(state.TryGetChannel("#clirc", out _));
        Assert.True(state.TryGetBuffer("#clirc", out _));
    }

    private static (NetworkSessionState State, IrcSessionProcessor Processor) CreateProcessor()
    {
        var state = new NetworkSessionState(NetworkSessionId.New(), "test", IrcCaseMapping.Rfc1459);
        return (state, new IrcSessionProcessor(state, "me"));
    }
}
