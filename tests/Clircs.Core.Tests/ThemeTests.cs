using Clircs.ConsoleClient;
using Clircs.Identity;
using Clircs.Networking;
using Clircs.Protocol;
using Clircs.Sessions;
using Clircs.State;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;

namespace Clircs.Core.Tests;

internal static class ThemeTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("default theme uses a subdued status bar", DefaultStatusBarIsSubdued);
        suite.Add("activity numbers remain visible against the status bar", ActivityNumbersRemainVisible);
        suite.Add("startup logo and default text colors do not drift", StartupAndTextColorsAreStable);
        suite.Add("white theme uses a black-on-white topic bar", WhiteThemeUsesBlackOnWhiteTopicBar);
        suite.Add("contextual settings help is available", ContextualHelpIsAvailable);
        suite.Add("output routing settings consistently display window terminology", OutputRoutingSettingsUseWindowTerminologyAsync);
        suite.Add("server notice settings default and persist independently", ServerNoticeSettingsPersistIndependentlyAsync);
        suite.Add("fullscreen input disables mouse-wheel arrow translation", FullScreenDisablesAlternateScroll);
        suite.Add("startup presentations are measurable history entries", StartupPresentationIsHistoryReady);
        suite.Add("user themes inherit a constrained built-in palette", ThemeInheritance);
        suite.Add("damaged themes are isolated without losing built-ins", DamagedThemeIsIsolated);
        suite.Add("theme parsing accepts comments and rejects ambiguous duplicates", ThemeParsingIsDeterministic);
        suite.Add("appearance settings persist theme routes and hostmask visibility", AppearancePersistence);
        suite.Add("negative saved reconnect limits are rejected", NegativeReconnectLimitIsRejected);
        suite.Add("lag meter defaults on for new and existing settings files", LagMeterDefaultsOn);
        suite.Add("date changes default on for new and existing settings files", DateChangeDefaultsOn);
        suite.Add("lag values retain three characters across thresholds and regional settings", LagValuesHaveFixedWidth);
        suite.Add("status warnings use theme severity colors with a visibility fallback", StatusWarningsRemainVisible);
        suite.Add("status warnings clip without coloring the truncation ellipsis", StatusWarningsClipToVisibleText);
        suite.Add("status activity retains whole entries and counts omitted windows", StatusActivityKeepsWholeEntries);
        suite.Add("status activity respects its half-row budget at narrow widths", StatusActivityStaysWithinBudget);
        suite.Add("bounded status activity preserves lag warning clipping", StatusActivityPreservesLagWarningClipping);
        suite.Add("assembled status rows preserve warning and activity colors", StatusBarRowPreservesColors);
        suite.Add("short status rows fill the usable width", ShortStatusBarRowFillsUsableWidth);
        suite.Add("topic rows pad and truncate to the usable width", TopicBarRowsFillUsableWidth);
        suite.Add("clipped topic links preserve formatting and their full target", TopicBarLinksPreserveFormatting);
        suite.Add("LINKS output defaults to the status window", LinksDefaultsToStatus);
        suite.Add("LIST output defaults to a dedicated result window", ListDefaultsToDedicated);
        suite.Add("DNS output defaults to active and formats addresses and nicknames", DnsDefaultsAndFormatting);
        suite.Add("CTCP output defaults to the active window", CtcpDefaultsToActive);
        suite.Add("invites default to active output and kicks default to red", InviteAndKickDefaults);
        suite.Add("quote provider copies and selects bundled quotes", QuoteProviderSelectsBundledQuotes);
        suite.Add("input history navigates without duplicates", InputHistoryNavigates);
        suite.Add("nickname prefill stays with its status window", NicknamePrefillStaysWithStatusWindow);
        suite.Add("nickname completion cycles matches and preserves its prefix", NicknameCompletionCycles);
        suite.Add("named banmask styles generate consistent masks", BanmaskStylesAreConsistent);
        suite.Add("viewport measurement counts rendered NAMES rows instead of nick cells", NamesGridMeasurementUsesColumns);
        suite.Add("viewport paging keeps histories isolated and honors row budgets", ViewportPagingHonorsRows);
        suite.Add("viewport paging can move through one very large result", ViewportPagingSlicesLargeResults);
        suite.Add("viewport paging slices large NAMES grids instead of repeating them", ViewportPagingSlicesNamesGrid);
        suite.Add("viewport paging slices large field boxes instead of repeating them", ViewportPagingSlicesFieldBoxes);
        suite.Add("field columns adapt to width without losing values", FieldColumnsAdaptToWidth);
        suite.Add("Unicode notice paging draws the selected wrapped row", UnicodeNoticePagingUsesWrappedRows);
        suite.Add("viewport paging preserves the exact original presentation rows", ViewportPagingPreservesExactPresentationRows);
        suite.Add("viewport paging retains mixed fields and tables", ViewportPagingRetainsMixedPresentations);
        suite.Add("transient viewport events replace one history entry and become permanent", TransientViewportEventsReplaceInPlace);
        suite.Add("unread activity distinguishes parts, quits, and kicks", UnreadActivityDistinguishesDepartures);
        suite.Add("clearing activity preserves window state", ClearActivityPreservesWindowState);
        suite.Add("window activation resets unread and scroll state through one owner", WindowActivationResetsTransientState);
        suite.Add("window removal clears terminal state and permits number reuse", WindowRemovalClearsTerminalState);
        suite.Add("viewport history snapshots are isolated from live event arrival", ViewportHistorySnapshotsAreIsolated);
        suite.Add("read output preserves spaces and blank rows through reflow", ReadOutputPreservesRows);
        suite.Add("terminal wrapping keeps ordinary words intact", TerminalWrappingKeepsWordsIntact);
        suite.Add("wrapped URL fragments retain one complete hyperlink target", WrappedUrlsRetainCompleteTarget);
        suite.Add("transcript continuation lines begin at the left edge", TranscriptContinuationsBeginAtLeftEdge);
        suite.Add("info field continuation lines retain their indentation", InfoFieldContinuationsRetainIndentation);
        suite.Add("window close behavior follows the active buffer kind", WindowCloseBehaviorFollowsBufferKind);
        suite.Add("window close selects the nearest lower numbered buffer", WindowCloseSelectsPreviousNumber);
        suite.Add("status windows use a distinct not-applicable target marker", StatusWindowsUseDistinctTargetMarker);
        suite.Add("theme list separates the current theme from available themes", ThemeOverviewIsConcise);
        suite.Add("long input stays on one row and scrolls horizontally", LongInputScrollsHorizontally);
        suite.Add("Unicode input layout clips and scrolls by terminal columns", UnicodeInputLayoutUsesTerminalColumns);
        suite.Add("input repaint shows the caret after positioning it", InputRowRepaintShowsCaretAfterPositioning);
        suite.Add("Unicode input keys preserve graphemes during insertion and deletion", UnicodeInputKeysPreserveGraphemes);
        suite.Add("input formatting shortcuts insert IRC control codes", InputFormattingShortcutsInsertControlCodes);
        suite.Add("WHO address columns expand when the viewport grows", WhoAddressesExpandWithViewport);
        suite.Add("status and input rows cannot overwrite the latest output", ChromeRowsReserveLatestOutput);
        suite.Add("returning to input reuses existing status rows", ExistingChromeRowsAreReused);
        suite.Add("full redraws cannot interleave live terminal output", FullRedrawsAreAtomic);
        suite.Add("topic headers reserve a content row before redraw", TopicHeadersReserveContentRows);
        suite.Add("preserved table columns stay visible without wrapping the viewport", PreservedTableColumnsDoNotWrap);
        suite.Add("status labels distinguish IRC and bouncer TLS", StatusLabelsDistinguishTlsHops);
        suite.Add("status bar visibility follows saved settings", StatusBarVisibilityFollowsSettingsAsync);
        suite.Add("status bar and prompt filter terminal controls", WindowLabelsFilterTerminalControlsAsync);
        suite.Add("channel status totals use compact labels", ChannelStatusTotalsUseCompactLabels);
        suite.Add("client uptime formats elapsed time across unit boundaries", UptimeFormattingHandlesUnitBoundaries);
        suite.Add("raw IRC debug lines expose direction and visible control delimiters", RawDebugLinesAreReadable);
        suite.Add("service commands redact credentials locally", ServiceCommandCredentialsAreRedacted);
        suite.Add("NickServ commands use secure secret prompts", NickServCommandsUseSecureSecretPrompts);
        suite.Add("other Services commands use secure password prompts", OtherServiceCommandsUseSecurePasswordPrompts);
        suite.Add("sensitive service commands are excluded from input history", SensitiveServiceCommandsAreExcludedFromHistory);
        suite.Add("buffer headers share space without losing auxiliary content", BufferHeadersCompose);
        suite.Add("plain local results use dim text without sentence punctuation", LocalResultsAreDim);
        suite.Add("traditional IRC colors map to the Windows console palette", IrcColorsUseConsolePalette);
        suite.Add("stored text roles follow the current theme", StoredTextRolesFollowCurrentTheme);
        suite.Add("fixed text colors remain independent of themes", FixedTextColorsRemainIndependent);
        suite.Add("IRC colors override text bases and resets restore them", IrcColorsOverrideTextBases);
        suite.Add("highlighted sender uses the VT theme color", HighlightedSenderUsesVtThemeColor);
        suite.Add("client-built information tables retain IRC styling", ClientTablesRetainIrcStyling);
    }

    private static void StatusLabelsDistinguishTlsHops()
    {
        Assert.Equal("(1) EFNet[TLS]", ClientApplication.FormatStatusNetworkField(1, "EFNet", upstreamTls: true));
        Assert.Equal("(1) EFNet", ClientApplication.FormatStatusNetworkField(1, "EFNet", upstreamTls: false));
        Assert.Equal("irc.deft.com", ClientApplication.FormatStatusServerField(
            "irc.deft.com", bouncerName: null, clientTransportTls: true));
        Assert.Equal("irc.deft.com [Lurker]", ClientApplication.FormatStatusServerField(
            "irc.deft.com", "Lurker", clientTransportTls: false));
        Assert.Equal("irc.deft.com [Lurker/TLS]", ClientApplication.FormatStatusServerField(
            "irc.deft.com", "Lurker", clientTransportTls: true));
        Assert.Equal("irc.deft.com", ClientApplication.FormatStatusServerField(
            "irc.deft.com", "ZNC", clientTransportTls: false));
        Assert.Equal("irc.deft.com", ClientApplication.FormatStatusServerField(
            "irc.deft.com", "ZNC", clientTransportTls: true));
        Assert.Equal("#clircs(+nt)", ClientApplication.FormatStatusChannelField("#clircs", "nt"));
        Assert.Equal("#clircs", ClientApplication.FormatStatusChannelField("#clircs", string.Empty));
    }

    private static async ValueTask StatusBarVisibilityFollowsSettingsAsync()
    {
        using var temporary = new TemporaryDirectory();
        var store = new AppearanceSettingsStore(Path.Combine(temporary.Path, "appearance.json"));
        var defaults = store.Load();
        await using var session = new IrcNetworkSession(
            "TestNet",
            new IrcConnectionOptions(
                new IrcEndpoint("irc.example", 6697, true),
                new IrcIdentity(["test"], "test", "Test User")),
            new Clircs.Transport.TcpIrcTransportFactory());
        session.State.SetServerName("irc.example");
        session.State.SetBouncer("Lurker");
        session.State.SetUpstreamTls(true);
        session.State.ApplyUserModes("+i");
        var buffer = session.State.GetOrCreateBuffer(BufferKind.Channel, "#test");
        var channel = session.State.GetOrCreateChannel("#test");
        channel.GetOrAddMember("test").AddPrefixMode('o');
        channel.SetMode('n', true, null);

        foreach (var settings in new[]
        {
            defaults,
            defaults with { StatusTls = false },
            defaults with { StatusBouncer = false },
            defaults with { StatusChannelModes = false },
            defaults with { StatusUserModes = false },
            defaults with { StatusTotals = false },
            defaults with { LagMeter = false },
            defaults with
            {
                StatusTls = false, StatusBouncer = false, StatusChannelModes = false,
                StatusUserModes = false, StatusTotals = false, LagMeter = false
            }
        })
        {
            store.Save(settings);
            await using var application = new ClientApplication(temporary.Path);
            var bar = application.BuildStatusBar(session, buffer);
            var expectedNetwork = "(1) TestNet" +
                (settings.StatusTls ? "[TLS]" : string.Empty) +
                (settings.LagMeter ? "[Lag:???]" : string.Empty);
            Assert.Equal(expectedNetwork, bar.Fields[0]);
            Assert.True(bar.Fields.Contains(settings.StatusChannelModes ? "#test(+n)" : "#test"));
            Assert.True(bar.Fields.Contains(settings.StatusUserModes ? "@test(+i)" : "@test"));
            Assert.Equal(settings.StatusTotals,
                bar.Fields.Any(field => field.StartsWith("tot:", StringComparison.Ordinal)));

            var status = application.BuildStatusBar(session, session.State.StatusBuffer);
            var annotation = settings.StatusBouncer
                ? $" [Lurker{(settings.StatusTls ? "/TLS" : string.Empty)}]"
                : string.Empty;
            Assert.Equal("irc.example" + annotation, status.Fields[1]);
            Assert.True(status.Fields.Contains(settings.StatusUserModes ? "test(+i)" : "test"));
            Assert.True(application.SettingHelp("lagmeter") is null);
            Assert.Equal(settings.LagMeter ? "on" : "off",
                application.SettingHelp("status.lagmeter")!.Fields!
                    .Single(field => field.Label == "Currently").Value);
        }
    }

    private static async ValueTask WindowLabelsFilterTerminalControlsAsync()
    {
        using var temporary = new TemporaryDirectory();
        await using var application = new ClientApplication(temporary.Path);
        await using var session = new IrcNetworkSession(
            "TestNet",
            new IrcConnectionOptions(
                new IrcEndpoint("irc.example", 6667, false),
                new IrcIdentity(["test"], "test", "Test User")),
            new Clircs.Transport.TcpIrcTransportFactory());

        session.Features.ObserveNetworkName("界\u001bNet");
        session.State.SetServerName("irc.\u202eexample");
        var buffer = session.State.GetOrCreateBuffer(BufferKind.Channel, "#界\t\u001btest");

        var status = application.BuildWindowChrome(session, session.State.StatusBuffer);
        var channel = application.BuildWindowChrome(session, buffer);

        Assert.Equal("(1) 界Net[Lag:???]", status.Status.Fields[0]);
        Assert.Equal("irc.example", status.Status.Fields[1]);
        Assert.True(channel.Status.Fields.Contains("#界 test"));
        Assert.Equal("[#界 test] ", channel.Prompt);
    }

    private static void ChannelStatusTotalsUseCompactLabels()
    {
        Assert.Equal("own", ClientApplication.PrefixCountLabel('q', '~'));
        Assert.Equal("adm", ClientApplication.PrefixCountLabel('a', '&'));
        Assert.Equal("ops", ClientApplication.PrefixCountLabel('o', '@'));
        Assert.Equal("hlf", ClientApplication.PrefixCountLabel('h', '%'));
        Assert.Equal("voc", ClientApplication.PrefixCountLabel('v', '+'));
        Assert.Equal("sys", ClientApplication.PrefixCountLabel('Y', '!'));
    }

    private static void UptimeFormattingHandlesUnitBoundaries()
    {
        Assert.Equal($"{ProductInfo.DisplayName} has been up for 0s",
            ClientApplication.FormatUptime(TimeSpan.Zero));
        Assert.Equal($"{ProductInfo.DisplayName} has been up for 0s",
            ClientApplication.FormatUptime(TimeSpan.FromMilliseconds(999)));
        Assert.Equal($"{ProductInfo.DisplayName} has been up for 59s",
            ClientApplication.FormatUptime(TimeSpan.FromMilliseconds(59_999)));
        Assert.Equal($"{ProductInfo.DisplayName} has been up for 1m 0s",
            ClientApplication.FormatUptime(TimeSpan.FromMinutes(1)));
        Assert.Equal($"{ProductInfo.DisplayName} has been up for 1h 0s",
            ClientApplication.FormatUptime(TimeSpan.FromHours(1)));
        Assert.Equal($"{ProductInfo.DisplayName} has been up for 23h 59m 59s",
            ClientApplication.FormatUptime(new TimeSpan(0, 23, 59, 59)));
        Assert.Equal($"{ProductInfo.DisplayName} has been up for 1d 0s",
            ClientApplication.FormatUptime(TimeSpan.FromDays(1)));
        Assert.Equal($"{ProductInfo.DisplayName} has been up for 2d 3h 4m 5s",
            ClientApplication.FormatUptime(new TimeSpan(2, 3, 4, 5)));
    }

    private static void RawDebugLinesAreReadable()
    {
        var received = ClientApplication.FormatWireDebugLine(new IrcWireLine(
            IrcWireDirection.Received,
            ":nick!user@host PRIVMSG me :\u0001VERSION\u0001",
            DateTimeOffset.UtcNow));
        var sent = ClientApplication.FormatWireDebugLine(new IrcWireLine(
            IrcWireDirection.Sent,
            "WHO #clircs\u202E",
            DateTimeOffset.UtcNow));

        Assert.Equal("<< :nick!user@host PRIVMSG me :\\x01VERSION\\x01", received);
        Assert.Equal(">> WHO #clircs\\u202E", sent);
    }

    private static void ServiceCommandCredentialsAreRedacted()
    {
        (string Service, string Text, string[] Arguments, string Expected)[] cases =
        [
            ("nickserv", "identify slakker hunter2",
                ["identify", "slakker", "hunter2"],
                "identify slakker <redacted>"),
            ("nickserv", "register hunter2 me@example.com",
                ["register", "hunter2", "me@example.com"],
                "register <redacted> <redacted>"),
            ("nickserv", "set password newsecret",
                ["set", "password", "newsecret"],
                "set password <redacted>"),
            ("nickserv", "confirm register 123456",
                ["confirm", "register", "123456"],
                "confirm register <redacted>"),
            ("nickserv", "verify register token",
                ["verify", "register", "token"],
                "verify register <redacted>"),
            ("nickserv", "recover slakker hunter2",
                ["recover", "slakker", "hunter2"],
                "recover slakker <redacted>"),
            ("nickserv", "login slakker hunter2",
                ["login", "slakker", "hunter2"],
                "login slakker <redacted>"),
            ("nickserv", "setpass slakker 123456 hunter2",
                ["setpass", "slakker", "123456", "hunter2"],
                "setpass slakker <redacted> <redacted>"),
            ("nickserv", "resetpass slakker 123456 hunter2",
                ["resetpass", "slakker", "123456", "hunter2"],
                "resetpass slakker <redacted> <redacted>"),
            ("nickserv", "confirm 123456",
                ["confirm", "123456"],
                "confirm <redacted>"),
            ("nickserv", "confirm register 123456",
                ["confirm", "register", "123456"],
                "confirm register <redacted>"),
            ("nickserv", "verify slakker 123456",
                ["verify", "slakker", "123456"],
                "verify slakker <redacted>"),
            ("nickserv", "verify register slakker 123456",
                ["verify", "register", "slakker", "123456"],
                "verify register slakker <redacted>"),
            ("nickserv", "unregister slakker 123456",
                ["unregister", "slakker", "123456"],
                "unregister slakker <redacted>"),
            ("nickserv", "erase slakker 123456",
                ["erase", "slakker", "123456"],
                "erase slakker <redacted>"),
            ("nickserv", "passwd oldsecret newsecret newsecret",
                ["passwd", "oldsecret", "newsecret", "newsecret"],
                "passwd <redacted> <redacted> <redacted>"),
            ("nickserv", "passwd slakker newsecret",
                ["passwd", "slakker", "newsecret"],
                "passwd slakker <redacted>"),
            ("nickserv", "saset slakker password newsecret",
                ["saset", "slakker", "password", "newsecret"],
                "saset slakker password <redacted>"),
            ("nickserv", "set email me@example.com hunter2",
                ["set", "email", "me@example.com", "hunter2"],
                "set email me@example.com <redacted>"),
            ("nickserv", "saregister slakker hunter2",
                ["saregister", "slakker", "hunter2"],
                "saregister slakker <redacted>"),
            ("chanserv", "identify #clircs hunter2",
                ["identify", "#clircs", "hunter2"],
                "identify #clircs <redacted>"),
            ("operserv", "login hunter2",
                ["login", "hunter2"],
                "login <redacted>"),
            ("operserv", "identify hunter2",
                ["identify", "hunter2"],
                "identify <redacted>")
        ];

        foreach (var test in cases)
        {
            var result = ServiceCommandPrivacy.Apply(
                test.Service,
                test.Text,
                test.Arguments);

            Assert.True(result.ContainsSensitiveData);
            Assert.Equal(test.Expected, result.DisplayText);
        }

        var help = ServiceCommandPrivacy.Apply(
            "nickserv",
            "help register",
            ["help", "register"]);

        Assert.False(help.ContainsSensitiveData);
        Assert.Equal("help register", help.DisplayText);

        var modernChanServRegistration = ServiceCommandPrivacy.Apply(
            "chanserv",
            "register #clircs channel description",
            ["register", "#clircs", "channel", "description"]);

        Assert.False(modernChanServRegistration.ContainsSensitiveData);
        Assert.Equal(
            "register #clircs channel description",
            modernChanServRegistration.DisplayText);

        var legacyChanServRegistration = ServiceCommandPrivacy.Apply(
            "chanserv",
            "register #clircs hunter2 channel description",
            ["register", "#clircs", "hunter2", "channel", "description"],
            additionalSensitiveIndexes: [2]);

        Assert.True(legacyChanServRegistration.ContainsSensitiveData);
        Assert.Equal(
            "register #clircs <redacted> channel description",
            legacyChanServRegistration.DisplayText);
    }

    private static void NickServCommandsUseSecureSecretPrompts()
    {
        (string[] Arguments, int[] Insertions, string? SyntaxError)[] cases =
        [
            (["identify"], [1], null),
            (["identify", "slakker"], [2], null),
            (["login", "slakker"], [2], null),
            (["register"], [1], null),
            (["register", "me@example.com"], [1], null),
            (["set", "password"], [2], null),
            (["setpass", "slakker"], [2, 3], null),
            (["resetpass", "slakker"], [2, 3], null),
            (["help", "identify"], [], null),
            (["confirm"], [1], null),
            (["confirm", "register"], [2], null),
            (["confirm", "email"], [2], null),
            (["confirm", "resetpass"], [2], null),
            (["verify", "slakker"], [2], null),
            (["verify", "register", "slakker"], [3], null),
            (["verify", "emailchg", "slakker"], [3], null),
            (["unregister", "slakker"], [], null),
            (["erase", "slakker"], [], null),
            (["passwd"], [1, 2, 3], null),
            (["password"], [1, 2, 3], null),
            (["passwd", "slakker"], [2], null),
            (["saset", "slakker", "password"], [3], null),
            (["set", "email", "me@example.com"], [], null),
            (["saregister", "slakker"], [], null),

            (["identify", "slakker", "hunter2"], [],
                "Usage: /nickserv identify [account]"),
            (["login"], [],
                "Usage: /nickserv login <account>"),
            (["login", "slakker", "hunter2"], [],
                "Usage: /nickserv login <account>"),
            (["register", "slakker", "me@example.com"], [],
                "Usage: /nickserv register [email]"),
            (["set", "password", "hunter2"], [],
                "Usage: /nickserv set password"),
            (["setpass", "slakker", "123456", "hunter2"], [],
                "Usage: /nickserv setpass <account>"),
            (["resetpass", "slakker", "123456", "hunter2"], [],
                "Usage: /nickserv resetpass <account>"),
            (["confirm", "123456"], [],
                "Usage: /nickserv confirm [register|email|resetpass]"),
            (["confirm", "register", "123456"], [],
                "Usage: /nickserv confirm [register|email|resetpass]"),
            (["verify"], [],
                "Usage: /nickserv verify <account> | /nickserv verify <register|emailchg> <account>"),
            (["verify", "slakker", "123456"], [],
                "Usage: /nickserv verify <account> | /nickserv verify <register|emailchg> <account>"),
            (["verify", "register", "slakker", "123456"], [],
                "Usage: /nickserv verify <account> | /nickserv verify <register|emailchg> <account>"),
            (["unregister", "slakker", "123456"], [],
                "Usage: /nickserv unregister <account> [--code]"),
            (["erase", "slakker", "123456"], [],
                "Usage: /nickserv erase <account> [--code]"),
            (["passwd", "oldsecret", "newsecret", "newsecret"], [],
                "Usage: /nickserv passwd [account]"),
            (["passwd", "slakker", "newsecret"], [],
                "Usage: /nickserv passwd [account]"),
            (["saset", "slakker", "password", "newsecret"], [],
                "Usage: /nickserv saset <account> password"),
            (["set", "email", "me@example.com", "hunter2"], [],
                "Usage: /nickserv set email <address> [--password]"),
            (["saregister", "slakker", "hunter2"], [],
                "Usage: /nickserv saregister <account> [--password]")
        ];

        foreach (var test in cases)
        {
            var plan = ServiceCommandPrivacy.CreateSecretPlan(
                "nickserv",
                test.Arguments);

            Assert.Equal(test.Insertions.Length, plan.Prompts.Count);
            for (var index = 0; index < test.Insertions.Length; index++)
            {
                Assert.Equal(test.Insertions[index], plan.Prompts[index].InsertAt);
            }

            if (test.SyntaxError is null)
            {
                Assert.True(plan.SyntaxError is null);
            }
            else
            {
                Assert.Equal(test.SyntaxError, plan.SyntaxError!);
            }
        }

        var identify = ServiceCommandPrivacy.CreateSecretPlan(
            "nickserv",
            ["identify"]);

        Assert.Equal("NickServ password: ", identify.Prompts[0].Prompt);
        Assert.Equal(
            "NickServ identification canceled",
            identify.Prompts[0].CancellationMessage);

        var reset = ServiceCommandPrivacy.CreateSecretPlan(
            "nickserv",
            ["resetpass", "slakker"]);

        Assert.Equal("NickServ reset code: ", reset.Prompts[0].Prompt);
        Assert.Equal("New NickServ password: ", reset.Prompts[1].Prompt);

        var passwordChange = ServiceCommandPrivacy.CreateSecretPlan(
            "nickserv",
            ["passwd"]);

        Assert.Equal("Current NickServ password: ", passwordChange.Prompts[0].Prompt);
        Assert.Equal("New NickServ password: ", passwordChange.Prompts[1].Prompt);
        Assert.Equal("Repeat new NickServ password: ", passwordChange.Prompts[2].Prompt);

        foreach (var command in new[]
        {
            "ghost",
            "recover",
            "regain",
            "release",
            "group"
        })
        {
            var withoutPassword = ServiceCommandPrivacy.CreateSecretPlan(
                "nickserv",
                [command, "slakker"]);

            Assert.Equal(0, withoutPassword.Prompts.Count);
            Assert.True(withoutPassword.SyntaxError is null);

            var withPassword = ServiceCommandPrivacy.CreateSecretPlan(
                "nickserv",
                [command, "slakker"],
                passwordRequests: 1);

            Assert.Equal(1, withPassword.Prompts.Count);
            Assert.Equal(2, withPassword.Prompts[0].InsertAt);
            Assert.Equal("NickServ password: ", withPassword.Prompts[0].Prompt);
            Assert.True(withPassword.SyntaxError is null);

            var inlinePassword = ServiceCommandPrivacy.CreateSecretPlan(
                "nickserv",
                [command, "slakker", "hunter2"]);

            Assert.Equal(
                $"Usage: /nickserv {command} <target> [--password]",
                inlinePassword.SyntaxError!);
        }

        var duplicatePasswordRequest = ServiceCommandPrivacy.CreateSecretPlan(
            "nickserv",
            ["ghost", "slakker"],
            passwordRequests: 2);

        Assert.Equal(
            "Usage: /nickserv <command> [arguments]",
            duplicatePasswordRequest.SyntaxError!);

        var unrelatedPasswordRequest = ServiceCommandPrivacy.CreateSecretPlan(
            "nickserv",
            ["help"],
            passwordRequests: 1);

        Assert.Equal(
            "Usage: /nickserv <command> [arguments]",
            unrelatedPasswordRequest.SyntaxError!);

        var confirmPasswordRequest = ServiceCommandPrivacy.CreateSecretPlan(
            "nickserv",
            ["confirm"],
            passwordRequests: 1);

        Assert.Equal(
            "Usage: /nickserv confirm [register|email|resetpass]",
            confirmPasswordRequest.SyntaxError!);

        var verifyPasswordRequest = ServiceCommandPrivacy.CreateSecretPlan(
            "nickserv",
            ["verify", "slakker"],
            passwordRequests: 1);

        Assert.Equal(
            "Usage: /nickserv verify <account> | " +
            "/nickserv verify <register|emailchg> <account>",
            verifyPasswordRequest.SyntaxError!);

        foreach (var command in new[] { "unregister", "erase" })
        {
            var withCode = ServiceCommandPrivacy.CreateSecretPlan(
                "nickserv",
                [command, "slakker"],
                codeRequests: 1);

            Assert.Equal(1, withCode.Prompts.Count);
            Assert.Equal(2, withCode.Prompts[0].InsertAt);
            Assert.Equal(
                "NickServ confirmation code: ",
                withCode.Prompts[0].Prompt);
            Assert.Equal(
                "NickServ account removal canceled",
                withCode.Prompts[0].CancellationMessage);
            Assert.True(withCode.SyntaxError is null);
        }

        var duplicateCodeRequest = ServiceCommandPrivacy.CreateSecretPlan(
            "nickserv",
            ["unregister", "slakker"],
            codeRequests: 2);

        Assert.Equal(
            "Usage: /nickserv <command> [arguments]",
            duplicateCodeRequest.SyntaxError!);

        var mixedSecretRequests = ServiceCommandPrivacy.CreateSecretPlan(
            "nickserv",
            ["unregister", "slakker"],
            passwordRequests: 1,
            codeRequests: 1);

        Assert.Equal(
            "Usage: /nickserv <command> [arguments]",
            mixedSecretRequests.SyntaxError!);

        var unrelatedCodeRequest = ServiceCommandPrivacy.CreateSecretPlan(
            "nickserv",
            ["help"],
            codeRequests: 1);

        Assert.Equal(
            "Usage: /nickserv <command> [arguments]",
            unrelatedCodeRequest.SyntaxError!);

        var confirmCodeRequest = ServiceCommandPrivacy.CreateSecretPlan(
            "nickserv",
            ["confirm"],
            codeRequests: 1);

        Assert.Equal(1, confirmCodeRequest.Prompts.Count);
        Assert.Equal(1, confirmCodeRequest.Prompts[0].InsertAt);
        Assert.True(confirmCodeRequest.SyntaxError is null);

        var verifyCodeRequest = ServiceCommandPrivacy.CreateSecretPlan(
            "nickserv",
            ["verify", "slakker"],
            codeRequests: 1);

        Assert.Equal(1, verifyCodeRequest.Prompts.Count);
        Assert.Equal(2, verifyCodeRequest.Prompts[0].InsertAt);
        Assert.True(verifyCodeRequest.SyntaxError is null);

        var setEmailWithPassword = ServiceCommandPrivacy.CreateSecretPlan(
            "nickserv",
            ["set", "email", "me@example.com"],
            passwordRequests: 1);

        Assert.Equal(1, setEmailWithPassword.Prompts.Count);
        Assert.Equal(3, setEmailWithPassword.Prompts[0].InsertAt);
        Assert.Equal(
            "NickServ password: ",
            setEmailWithPassword.Prompts[0].Prompt);
        Assert.Equal(
            "NickServ email change canceled",
            setEmailWithPassword.Prompts[0].CancellationMessage);

        var saRegisterWithPassword = ServiceCommandPrivacy.CreateSecretPlan(
            "nickserv",
            ["saregister", "slakker"],
            passwordRequests: 1);

        Assert.Equal(1, saRegisterWithPassword.Prompts.Count);
        Assert.Equal(2, saRegisterWithPassword.Prompts[0].InsertAt);
        Assert.Equal(
            "New NickServ password: ",
            saRegisterWithPassword.Prompts[0].Prompt);
        Assert.Equal(
            "NickServ registration canceled",
            saRegisterWithPassword.Prompts[0].CancellationMessage);

    }

    private static void OtherServiceCommandsUseSecurePasswordPrompts()
    {
        (string Service, string[] Arguments, int[] Insertions, string? SyntaxError)[] cases =
        [
            ("chanserv", ["identify", "#clircs"], [2], null),
            ("operserv", ["identify"], [1], null),
            ("operserv", ["login"], [1], null),
            ("chanserv", ["register", "#clircs", "channel", "description"], [], null),
            ("chanserv", ["help", "identify"], [], null),

            ("chanserv", ["identify", "#clircs", "hunter2"], [],
                "Usage: /chanserv identify <channel>"),
            ("operserv", ["identify", "hunter2"], [],
                "Usage: /operserv identify"),
            ("operserv", ["login", "hunter2"], [],
                "Usage: /operserv login"),
            ("chanserv", ["register"], [],
                "Usage: /chanserv register <channel> [description] [--password]")
        ];

        foreach (var test in cases)
        {
            var plan = ServiceCommandPrivacy.CreateSecretPlan(
                test.Service,
                test.Arguments);

            Assert.Equal(test.Insertions.Length, plan.Prompts.Count);
            for (var index = 0; index < test.Insertions.Length; index++)
            {
                Assert.Equal(test.Insertions[index], plan.Prompts[index].InsertAt);
            }

            if (test.SyntaxError is null)
            {
                Assert.True(plan.SyntaxError is null);
            }
            else
            {
                Assert.Equal(test.SyntaxError, plan.SyntaxError!);
            }
        }

        var chanServ = ServiceCommandPrivacy.CreateSecretPlan(
            "chanserv",
            ["identify", "#clircs"]);

        Assert.Equal("ChanServ password: ", chanServ.Prompts[0].Prompt);
        Assert.Equal(
            "ChanServ identification canceled",
            chanServ.Prompts[0].CancellationMessage);

        var chanServRegistration = ServiceCommandPrivacy.CreateSecretPlan(
            "chanserv",
            ["register", "#clircs", "channel", "description"],
            passwordRequests: 1);

        Assert.Equal(2, chanServRegistration.Prompts[0].InsertAt);
        Assert.Equal(
            "New ChanServ password: ",
            chanServRegistration.Prompts[0].Prompt);
        Assert.Equal(
            "ChanServ registration canceled",
            chanServRegistration.Prompts[0].CancellationMessage);

        var operServ = ServiceCommandPrivacy.CreateSecretPlan(
            "operserv",
            ["login"]);

        Assert.Equal("OperServ password: ", operServ.Prompts[0].Prompt);
        Assert.Equal(
            "OperServ authentication canceled",
            operServ.Prompts[0].CancellationMessage);

        (
            string Service,
            string[] Arguments,
            int PasswordRequests,
            int PromptCount,
            string? SyntaxError
        )[] passwordOptionCases =
        [
            ("chanserv", ["identify", "#clircs"], 1, 1, null),
            ("operserv", ["identify"], 1, 1, null),
            ("operserv", ["login"], 1, 1, null),
            ("chanserv", ["register", "#clircs", "channel", "description"], 1, 1, null),

            ("chanserv", ["help"], 1, 0,
                "Usage: /chanserv <command> [arguments]"),
            ("operserv", ["help"], 1, 0,
                "Usage: /operserv <command> [arguments]"),
            ("memoserv", ["help"], 1, 0,
                "Usage: /memoserv <command> [arguments]"),

            ("chanserv", ["identify", "#clircs"], 2, 0,
                "Usage: /chanserv <command> [arguments]"),
            ("operserv", ["login"], 2, 0,
                "Usage: /operserv <command> [arguments]")
        ];

        foreach (var test in passwordOptionCases)
        {
            var plan = ServiceCommandPrivacy.CreateSecretPlan(
                test.Service,
                test.Arguments,
                test.PasswordRequests);

            Assert.Equal(test.PromptCount, plan.Prompts.Count);

            if (test.SyntaxError is null)
            {
                Assert.True(plan.SyntaxError is null);
            }
            else
            {
                Assert.Equal(test.SyntaxError, plan.SyntaxError!);
            }
        }

        (string Service, string[] Arguments, string SyntaxError)[]
            unsupportedCodeCases =
        [
            ("chanserv", ["register", "#clircs"],
                "Usage: /chanserv <command> [arguments]"),
            ("operserv", ["login"],
                "Usage: /operserv <command> [arguments]"),
            ("memoserv", ["help"],
                "Usage: /memoserv <command> [arguments]")
        ];

        foreach (var test in unsupportedCodeCases)
        {
            var plan = ServiceCommandPrivacy.CreateSecretPlan(
                test.Service,
                test.Arguments,
                codeRequests: 1);

            Assert.Equal(0, plan.Prompts.Count);
            Assert.Equal(test.SyntaxError, plan.SyntaxError!);
        }
    }

    private static void SensitiveServiceCommandsAreExcludedFromHistory()
    {
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv identify slakker hunter2"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv register hunter2 me@example.com"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/chanserv identify #clircs hunter2"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/operserv identify hunter2"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/operserv login hunter2"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv login slakker hunter2"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv setpass slakker 123456 hunter2"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv resetpass slakker 123456 hunter2"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv confirm register 123456"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv verify register slakker 123456"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv unregister slakker 123456"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv erase slakker 123456"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv passwd oldsecret newsecret newsecret"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv saset slakker password newsecret"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv set email me@example.com hunter2"));
        Assert.False(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv saregister slakker hunter2"));

        Assert.True(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv identify"));
        Assert.True(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv help register"));
        Assert.True(ClientApplication.ShouldStoreInputInHistory(
            "/msg NickServ identify hunter2"));
        Assert.True(ClientApplication.ShouldStoreInputInHistory(
            "/quote PRIVMSG NickServ :identify hunter2"));
        Assert.True(ClientApplication.ShouldStoreInputInHistory(
            "/chanserv register #clircs channel description"));
        Assert.True(ClientApplication.ShouldStoreInputInHistory(
            "/chanserv register #clircs --password channel description"));
        Assert.True(ClientApplication.ShouldStoreInputInHistory(
            "ordinary chat"));
        Assert.True(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv \"unfinished"));
        Assert.True(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv set email me@example.com"));
        Assert.True(ClientApplication.ShouldStoreInputInHistory(
            "/nickserv saregister slakker"));
    }

    private static void DefaultStatusBarIsSubdued()
    {
        Assert.Equal(ConsoleColor.DarkCyan, TerminalTheme.BuiltIns["clircs"].StatusBackground);
        Assert.Equal(ConsoleColor.Black, TerminalTheme.BuiltIns["clircs"].StatusForeground);
        Assert.Equal(ConsoleColor.Cyan, TerminalTheme.BuiltIns["clircs"].Mode);
        Assert.Equal(ConsoleColor.Gray, TerminalTheme.BuiltIns["clircs"].Action);
        Assert.Equal(ConsoleColor.Green, TerminalTheme.BuiltIns["clircs"].Nick);
        Assert.Equal(ConsoleColor.Red, TerminalTheme.BuiltIns["clircs"].Kick);
    }

    private static void IrcColorsUseConsolePalette()
    {
        Assert.Equal(ConsoleColor.Red, ConsolePresenter.IrcColor(4, ConsoleColor.Gray));
        Assert.Equal(ConsoleColor.DarkMagenta, ConsolePresenter.IrcColor(6, ConsoleColor.Gray));
        Assert.Equal(ConsoleColor.Yellow, ConsolePresenter.IrcColor(8, ConsoleColor.Gray));
        Assert.Equal(ConsoleColor.Green, ConsolePresenter.IrcColor(9, ConsoleColor.Gray));
        Assert.Equal(ConsoleColor.Cyan, ConsolePresenter.IrcColor(11, ConsoleColor.Gray));
        Assert.Equal(ConsoleColor.Red, ConsolePresenter.IrcColor(52, ConsoleColor.Gray));
        Assert.Equal(ConsoleColor.Blue, ConsolePresenter.IrcColor(60, ConsoleColor.Gray));
        Assert.Equal(ConsoleColor.Black, ConsolePresenter.IrcColor(88, ConsoleColor.Gray));
        Assert.Equal(ConsoleColor.White, ConsolePresenter.IrcColor(98, ConsoleColor.Gray));
    }

    private static void StoredTextRolesFollowCurrentTheme()
    {
        var formatted = new IrcFormattedText(
            "warning notice highlight",
            [
                new IrcTextRun("warning ", new IrcTextStyle
                {
                    ForegroundRole = TextColorRole.Warning
                }),
                new IrcTextRun("notice ", new IrcTextStyle
                {
                    ForegroundRole = TextColorRole.Notice
                }),
                new IrcTextRun("highlight", new IrcTextStyle
                {
                    ForegroundRole = TextColorRole.Highlight
                })
            ]);

        var states = new WindowStateRegistry();
        var buffer = BufferId.New();
        states.AppendHistory(new SessionEvent(
            NetworkSessionId.New(),
            buffer,
            SessionEventKind.Status,
            formatted.PlainText,
            DateTimeOffset.Now,
            FormattedContent: formatted));

        var saved = states.HistorySnapshot(buffer).Single().FormattedContent!;
        Assert.True(saved.HasFormatting);
        Assert.Equal("warning notice highlight", saved.PlainText);

        var first = TerminalTheme.BuiltIns["clircs"] with
        {
            Warning = ConsoleColor.DarkRed,
            Notice = ConsoleColor.DarkCyan,
            Highlight = ConsoleColor.Magenta
        };
        var second = first with
        {
            Warning = ConsoleColor.Blue,
            Notice = ConsoleColor.Green,
            Highlight = ConsoleColor.White
        };

        (TerminalTheme Theme, ConsoleColor[] Expected)[] cases =
        [
            (first, [ConsoleColor.DarkRed, ConsoleColor.DarkCyan, ConsoleColor.Magenta]),
            (second, [ConsoleColor.Blue, ConsoleColor.Green, ConsoleColor.White])
        ];

        foreach (var item in cases)
        {
            for (var index = 0; index < saved.Runs.Count; index++)
            {
                Assert.Equal(
                    item.Expected[index],
                    ConsolePresenter.FormattedForeground(
                        item.Theme, saved.Runs[index].Style, ConsoleColor.Gray));
            }
        }
    }

    private static void FixedTextColorsRemainIndependent()
    {
        var style = new IrcTextStyle
        {
            BaseForeground = ConsoleColor.DarkMagenta
        };
        var formatted = new IrcFormattedText(
            "fixed color",
            [new IrcTextRun("fixed color", style)]);

        Assert.True(formatted.HasFormatting);

        foreach (var theme in TerminalTheme.BuiltIns.Values)
        {
            Assert.Equal(
                ConsoleColor.DarkMagenta,
                ConsolePresenter.FormattedForeground(theme, style, theme.Normal));

            Assert.Equal(
                theme.Dim,
                ConsolePresenter.FormattedForeground(
                    theme, new IrcTextStyle(), theme.Dim));
        }
    }

    private static void IrcColorsOverrideTextBases()
    {
        var theme = TerminalTheme.BuiltIns["clircs"] with
        {
            Notice = ConsoleColor.DarkCyan
        };
        var parsed = IrcTextFormatting.Parse(
            "base \u000304red\u000f reset \u000399default\u0003 end");

        Assert.Equal("base red reset default end", parsed.PlainText);
        Assert.Equal(5, parsed.Runs.Count);

        (IrcTextStyle Style, ConsoleColor Color)[] bases =
        [
            (new IrcTextStyle
            {
                ForegroundRole = TextColorRole.Notice
            }, ConsoleColor.DarkCyan),
            (new IrcTextStyle
            {
                BaseForeground = ConsoleColor.DarkMagenta
            }, ConsoleColor.DarkMagenta)
        ];

        foreach (var baseline in bases)
        {
            ConsoleColor[] expected =
            [
                baseline.Color,
                ConsoleColor.Red,
                baseline.Color,
                baseline.Color,
                baseline.Color
            ];

            for (var index = 0; index < parsed.Runs.Count; index++)
            {
                var style = parsed.Runs[index].Style with
                {
                    ForegroundRole = baseline.Style.ForegroundRole,
                    BaseForeground = baseline.Style.BaseForeground
                };

                Assert.Equal(
                    expected[index],
                    ConsolePresenter.FormattedForeground(
                        theme, style, ConsoleColor.Gray));
            }
        }
    }

    private static void HighlightedSenderUsesVtThemeColor()
    {
        var presenter = new ConsolePresenter();
        typeof(ConsolePresenter)
            .GetField("_virtualTerminalEnabled", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(presenter, true);

        var formatted = IrcTextFormatting.Parse("\u000304hello slakker");
        var message = new SessionEvent(
            NetworkSessionId.New(),
            BufferId.New(),
            SessionEventKind.Message,
            $"<Alice> {formatted.PlainText}",
            DateTimeOffset.UnixEpoch,
            new Dictionary<string, string?>
            {
                ["nick"] = "Alice",
                ["message"] = formatted.PlainText
            },
            FormattedContent: formatted)
        {
            IsHighlighted = true
        };

        var row = CaptureRows(() =>
            presenter.EventRows(message, "#test", 0, int.MaxValue, width: 80)).Single();

        const string expected =
            "\u001b[37m<\u001b[0m" +
            "\u001b[93mAlice\u001b[0m" +
            "\u001b[37m> \u001b[0m" +
            "\u001b[91;40mhello slakker\u001b[0m";

        Assert.True(row.EndsWith(expected, StringComparison.Ordinal));
    }

    private static void ClientTablesRetainIrcStyling()
    {
        var table = new PresentationTable(
            ["Nick", "Name"],
            [(IReadOnlyList<string>)["He-Man", "\u000307,12I Have The Power!\u000f"]]);

        Assert.Equal("I Have The Power!", table.Rows[0][1]);
        Assert.Equal(7, table.FormattedRows[0][1]!.Runs[0].Style.Foreground!.Value);
        Assert.Equal(12, table.FormattedRows[0][1]!.Runs[0].Style.Background!.Value);
    }

    private static void ActivityNumbersRemainVisible()
    {
        var theme = TerminalTheme.BuiltIns["clircs"];
        Assert.Equal(theme.StatusBackground, theme.EventColor(SessionEventKind.Part));
        Assert.False(ConsolePresenter.ReadableActivityColor(theme, SessionEventKind.Part) == theme.StatusBackground);
    }

    private static void LocalResultsAreDim()
    {
        Assert.Equal("altnick changed to slak", ClientApplication.FormatLocalCommandResult(
            "altnick changed to slak."));
        Assert.Equal("Please wait...", ClientApplication.FormatLocalCommandResult("Please wait..."));
        var localResult = new SessionEvent(
            NetworkSessionId.New(),
            BufferId.New(),
            SessionEventKind.Server,
            "changed",
            DateTimeOffset.Now,
            new Dictionary<string, string?> { ["clientResult"] = "true" });
        Assert.Equal(TerminalTheme.BuiltIns["clircs"].Dim,
            TerminalTheme.BuiltIns["clircs"].EventColor(localResult));

        var warning = localResult with
        {
            Text = "WARNING: Current data will be replaced.",
            Fields = new Dictionary<string, string?>
            {
                ["clientResult"] = "true",
                ["clientWarning"] = "true"
            }
        };

        var themes = TerminalTheme.BuiltIns.Values.Append(
            TerminalTheme.BuiltIns["clircs"] with
            {
                Warning = ConsoleColor.Magenta
            });

        foreach (var theme in themes)
        {
            Assert.Equal(theme.Dim, theme.EventColor(localResult));
            Assert.Equal(theme.Warning, theme.EventColor(warning));
        }
    }

    private static void BufferHeadersCompose()
    {
        var model = new BufferHeaderModel(
            "[#clircs] A reasonably long channel topic",
            [new BufferHeaderItem("Playing: TOOL - H. [6:07]", 100, 20)]);
        var wide = BufferHeaderComposer.Compose(model, 100)!.Text;
        Assert.True(wide.Contains("A reasonably long channel topic", StringComparison.Ordinal));
        Assert.True(wide.Contains("Playing: TOOL - H. [6:07]", StringComparison.Ordinal));

        var narrow = BufferHeaderComposer.Compose(model, 48)!.Text;
        Assert.True(narrow.Length <= 48);
        Assert.True(narrow.Contains("Playing:", StringComparison.Ordinal));

        var noTopic = BufferHeaderComposer.Compose(new BufferHeaderModel(
            null,
            [new BufferHeaderItem("CPU: 7% | Network: 2.1 MB/s", 10, 12)]), 80)?.Text;
        Assert.Equal("CPU: 7% | Network: 2.1 MB/s", noTopic!);
        var scriptOnly = new BufferHeaderModel(
            null,
            [new("x", 0, 8), new("界界界", 100, 8)]);
        var scriptHeader = BufferHeaderComposer.Compose(scriptOnly, 8)!;
        Assert.Equal("界界界", scriptHeader.Text);
        Assert.Equal(2, scriptHeader.PaddingColumns);
    }

    private static void StartupAndTextColorsAreStable()
    {
        Assert.True(ConsolePresenter.StartupLogoColors.SequenceEqual(new[]
        {
            (ConsoleColor.White, ConsoleColor.DarkCyan),
            (ConsoleColor.White, ConsoleColor.DarkRed),
            (ConsoleColor.White, ConsoleColor.DarkGreen),
            (ConsoleColor.Yellow, ConsoleColor.DarkBlue),
            (ConsoleColor.Magenta, ConsoleColor.DarkCyan),
            (ConsoleColor.White, ConsoleColor.DarkRed)
        }));
        Assert.Equal(ConsoleColor.Gray, TerminalTheme.BuiltIns["clircs"].Normal);
        Assert.Equal(ConsoleColor.Gray, TerminalTheme.BuiltIns["clircs"].Message);
        Assert.Equal(30, ConsolePresenter.AnsiForeground(ConsoleColor.Black));
        Assert.Equal(46, ConsolePresenter.AnsiBackground(ConsoleColor.DarkCyan));
        Assert.Equal(95, ConsolePresenter.AnsiForeground(ConsoleColor.Magenta));
    }
    private static void WhiteThemeUsesBlackOnWhiteTopicBar()
    {
        var white = TerminalTheme.BuiltIns["white"];

        Assert.Equal(ConsoleColor.Black, white.TopicForeground);
        Assert.Equal(ConsoleColor.White, white.TopicBackground);
    }

    private static async ValueTask OutputRoutingSettingsUseWindowTerminologyAsync()
    {
        using var temporary = new TemporaryDirectory();
        var store = new AppearanceSettingsStore(
            Path.Combine(temporary.Path, "appearance.json"));
        var defaults = store.Load();
        var previous = Environment.GetEnvironmentVariable("CLIRCS_DATA_DIR");
        Environment.SetEnvironmentVariable("CLIRCS_DATA_DIR", temporary.Path);
        try
        {
            foreach (var storedValue in new[] { "window", "dedicated" })
            {
                store.Save(defaults with
                {
                    OutputRoutes = OutputRoutingCoordinator.SettingOrder.ToDictionary(
                        family => family,
                        _ => storedValue,
                        StringComparer.OrdinalIgnoreCase)
                });

                await using var application = new ClientApplication();
                foreach (var family in OutputRoutingCoordinator.SettingOrder)
                {
                    var fields = application.SettingHelp($"{family}.output")!.Fields!;
                    Assert.Equal(
                        $"/set {family}.output [active|status|window]",
                        fields.Single(field => field.Label == "Usage").Value);
                    Assert.Equal(
                        "window",
                        fields.Single(field => field.Label == "Currently").Value);
                    Assert.False(fields.Any(field =>
                        field.Value.Contains("dedicated", StringComparison.OrdinalIgnoreCase)));
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLIRCS_DATA_DIR", previous);
        }
    }

    private static async ValueTask ServerNoticeSettingsPersistIndependentlyAsync()
    {
        using var temporary = new TemporaryDirectory();
        var store = new AppearanceSettingsStore(
            Path.Combine(temporary.Path, "appearance.json"));
        var defaults = store.Load();
        Assert.Equal("active", defaults.OutputRoutes["notice"]);
        Assert.Equal("status", defaults.OutputRoutes["snotice"]);

        var previous = Environment.GetEnvironmentVariable("CLIRCS_DATA_DIR");
        Environment.SetEnvironmentVariable("CLIRCS_DATA_DIR", temporary.Path);
        try
        {
            store.Save(defaults with
            {
                OutputRoutes = new Dictionary<string, string>
                {
                    ["notice"] = "window"
                }
            });

            await using (var application = new ClientApplication())
            {
                Assert.Equal(
                    "window",
                    application.SettingHelp("notice.output")!.Fields!
                        .Single(field => field.Label == "Currently").Value);
                Assert.Equal(
                    "status",
                    application.SettingHelp("snotice.output")!.Fields!
                        .Single(field => field.Label == "Currently").Value);
            }

            (string Notice, string ServerNotice)[] cases =
            [
                ("window", "active"),
                ("active", "status"),
                ("status", "window")
            ];
            foreach (var item in cases)
            {
                store.Save(defaults with
                {
                    OutputRoutes = new Dictionary<string, string>
                    {
                        ["notice"] = item.Notice,
                        ["snotice"] = item.ServerNotice
                    }
                });

                var loaded = store.Load();
                Assert.True(store.LoadError is null);
                Assert.Equal(item.Notice, loaded.OutputRoutes["notice"]);
                Assert.Equal(item.ServerNotice, loaded.OutputRoutes["snotice"]);

                await using var application = new ClientApplication();
                Assert.Equal(
                    item.Notice,
                    application.SettingHelp("notice.output")!.Fields!
                        .Single(field => field.Label == "Currently").Value);
                Assert.Equal(
                    item.ServerNotice,
                    application.SettingHelp("snotice.output")!.Fields!
                        .Single(field => field.Label == "Currently").Value);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLIRCS_DATA_DIR", previous);
        }
    }

    private static void ContextualHelpIsAvailable()
    {
        using var temporary = new TemporaryDirectory();
        var previous = Environment.GetEnvironmentVariable("CLIRCS_DATA_DIR");
        Environment.SetEnvironmentVariable("CLIRCS_DATA_DIR", temporary.Path);
        try
        {
            var application = new ClientApplication();
            var kickRejoin = application.SettingHelp("kickrejoin")!;
            Assert.Equal("HELP:", kickRejoin.Title);
            Assert.Equal("/set kickrejoin", kickRejoin.TitleHighlight!);
            Assert.True(kickRejoin.Fields!.Any(field => field.Label == "Description" && field.Value.Contains("rejoins", StringComparison.Ordinal)));
            Assert.True(kickRejoin.Fields!.Any(field => field.Label == "Currently" && field.Value == "off"));
            Assert.Equal("/set list.output", application.SettingHelp("list.output")!.TitleHighlight!);
            Assert.True(application.SettingHelp("list.output")!.Fields!
                .Any(field => field.Label == "Currently" && field.Value == "window"));
            Assert.Equal("/set showhosts", application.SettingHelp("showhosts")!.TitleHighlight!);
            Assert.True(application.SettingHelp("hostmasks") is null);
            Assert.True(application.SettingHelp("hostmasks.part") is null);
            Assert.True(application.SettingHelp("hostmasks.quit") is null);
            Assert.True(application.SettingHelp("hostmasks.join") is null);

            Assert.True(application.SettingHelp("lol.output") is null);
            Assert.True(application.SettingHelp(".output") is null);
            Assert.True(application.SettingHelp("hostmaskslol") is null);
            Assert.True(application.SettingHelp("hostmasks.lol") is null);
            Assert.True(application.SettingHelp("reconnect.network")!.Fields!
                .Any(field => field.Label == "Currently" && field.Value == "on"));
            Assert.True(application.SettingHelp("reconnect.kill")!.Fields!
                .Any(field => field.Label == "Currently" && field.Value == "off"));
            application.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLIRCS_DATA_DIR", previous);
        }

    }

    private static void FullScreenDisablesAlternateScroll()
    {
        Assert.True(ConsolePresenter.FullScreenEnterSequence.Contains("\u001b[?1007l", StringComparison.Ordinal));
        Assert.True(ConsolePresenter.FullScreenExitSequence.Contains("\u001b[?1007h", StringComparison.Ordinal));
    }

    private static void StartupPresentationIsHistoryReady()
    {
        var startup = new SessionEvent(
            NetworkSessionId.New(),
            BufferId.New(),
            SessionEventKind.Status,
            ProductInfo.DisplayName,
            DateTimeOffset.Now,
            new Dictionary<string, string?> { ["event"] = "startup" });
        var presenter = new ConsolePresenter();
        Assert.True(ConsolePresenter.IsStartupEvent(startup));
        Assert.Equal(13, presenter.MeasureEventRows(startup, "status", 120));
        Assert.Equal(ProductInfo.Description, ProductInfo.StartupQuote);
    }

    private static void ThemeInheritance()
    {
        using var temporary = new TemporaryDirectory();
        File.WriteAllText(Path.Combine(temporary.Path, "custom.toml"), """
            name = "custom"
            base = "green"

            [palette]
            accent = "Cyan"
            kick = "DarkRed"
            nick = "DarkGreen"
            status_background = "DarkGreen"
            topic_foreground = "White"
            topic_background = "DarkBlue"

            [markers]
            join = "+++"

            [layout]
            show_buffer_name = true
            show_nick_prefix = false
            grid_open = "< "
            grid_close = " >"
            """);

        var manager = new ThemeManager(temporary.Path);
        Assert.True(manager.TryGet("custom", out var theme));
        Assert.Equal(ConsoleColor.Cyan, theme!.Accent);
        Assert.Equal(ConsoleColor.DarkGreen, theme.Nick);
        Assert.Equal(ConsoleColor.DarkRed, theme.Kick);
        Assert.Equal(ConsoleColor.Gray, theme.Normal);
        Assert.Equal(ConsoleColor.White, theme.TopicForeground);
        Assert.Equal(ConsoleColor.DarkBlue, theme.TopicBackground);
        Assert.Equal("+++", theme.JoinMarker);
        Assert.True(theme.ShowBufferName);
        Assert.False(theme.ShowNickPrefix);
        Assert.Equal("< ", theme.GridOpen);
        Assert.Equal(" >", theme.GridClose);
    }

    private static void DamagedThemeIsIsolated()
    {
        using var temporary = new TemporaryDirectory();
        File.WriteAllText(Path.Combine(temporary.Path, "broken.toml"), "this is not valid");
        var manager = new ThemeManager(temporary.Path);

        Assert.True(manager.TryGet("clircs", out _));
        Assert.False(manager.TryGet("midnight", out _));
        Assert.Equal(1, manager.Errors.Count);
    }

    private static void ThemeParsingIsDeterministic()
    {
        using var temporary = new TemporaryDirectory();
        File.WriteAllText(Path.Combine(temporary.Path, "a.toml"), """
            name = "duplicate" # a valid inline comment
            base = "clircs"
            [markers]
            join = "#>" # the hash inside the quotes is data
            """);
        File.WriteAllText(Path.Combine(temporary.Path, "b.toml"), """
            name = "duplicate"
            base = "white"
            """);
        File.WriteAllText(Path.Combine(temporary.Path, "repeated.toml"), """
            name = "repeated"
            name = "again"
            """);

        var manager = new ThemeManager(temporary.Path);
        Assert.True(manager.TryGet("duplicate", out var duplicate));
        Assert.Equal("#>", duplicate!.JoinMarker);
        Assert.True(manager.Errors.Any(error => error.StartsWith("b.toml:", StringComparison.Ordinal)));
        Assert.True(manager.Errors.Any(error => error.StartsWith("repeated.toml:", StringComparison.Ordinal)));
    }

    private static void AppearancePersistence()
    {
        using var temporary = new TemporaryDirectory();
        var path = Path.Combine(temporary.Path, "appearance.json");
        var store = new AppearanceSettingsStore(path);
        var defaults = store.Load();
        Assert.False(defaults.XdccAuto);
        Assert.True(defaults.ShowHosts);

        File.WriteAllText(path,
            """{"SchemaVersion":1,"JoinHostmasks":"userhost","PartHostmasks":"host","QuitHostmasks":"off"}""");
        Assert.False(store.Load().ShowHosts);
        store.Save(new AppearanceSettings(
            "green", false,
            new Dictionary<string, string> { ["whois"] = "dedicated" },
            AutoRejoinOnKick: true,
            DefaultKickMessage: "lewser",
            AnnounceUserInfoOnJoin: true,
            HighlightNickname: false,
            DefaultBanmask: "userhost",
            Nickname: "rekkals",
            AlternateNickname: "rekkals_",
            Username: "example",
            RealName: "Example User",
            CloneDetection: false,
            NetworkReconnect: false,
            KillReconnect: false,
            DccAddress: "203.0.113.42",
            DccPorts: "50000-50009",
            DccDownloads: Path.Combine(temporary.Path, "downloads"),
            AwayMessage: "out getting lunch",
            UserModes: string.Empty,
            LagMeter: false,
            DateChange: false,
            StatusTls: false,
            StatusBouncer: true,
            StatusChannelModes: false,
            StatusUserModes: true,
            StatusTotals: false,
            XdccAuto: true,
            ReconnectLimit: int.MaxValue));

        var loaded = store.Load();
        Assert.Equal("green", loaded.Theme);
        Assert.False(loaded.ShowHosts);
        Assert.Equal("dedicated", loaded.OutputRoutes["whois"]);
        Assert.True(loaded.AutoRejoinOnKick);
        Assert.Equal("lewser", loaded.DefaultKickMessage!);
        Assert.True(loaded.AnnounceUserInfoOnJoin);
        Assert.False(loaded.HighlightNickname);
        Assert.False(loaded.LagMeter);
        Assert.False(loaded.DateChange);
        Assert.False(loaded.StatusTls);
        Assert.True(loaded.StatusBouncer);
        Assert.False(loaded.StatusChannelModes);
        Assert.True(loaded.StatusUserModes);
        Assert.False(loaded.StatusTotals);
        Assert.True(loaded.XdccAuto);
        Assert.Equal("userhost", loaded.DefaultBanmask);
        Assert.Equal("rekkals", loaded.Nickname!);
        Assert.Equal("rekkals_", loaded.AlternateNickname!);
        Assert.Equal("example", loaded.Username!);
        Assert.Equal("Example User", loaded.RealName!);
        Assert.False(loaded.CloneDetection);
        Assert.False(loaded.NetworkReconnect);
        Assert.False(loaded.KillReconnect);
        Assert.Equal(int.MaxValue, loaded.ReconnectLimit);
        Assert.Equal("203.0.113.42", loaded.DccAddress);
        Assert.Equal("50000-50009", loaded.DccPorts);
        Assert.Equal(Path.Combine(temporary.Path, "downloads"), loaded.DccDownloads!);
        Assert.Equal("out getting lunch", loaded.AwayMessage);
        Assert.Equal(string.Empty, loaded.UserModes);
    }

    private static void NegativeReconnectLimitIsRejected()
    {
        using var temporary = new TemporaryDirectory();
        var path = Path.Combine(temporary.Path, "appearance.json");
        File.WriteAllText(path, """{"SchemaVersion":1,"ReconnectLimit":-1}""");
        var store = new AppearanceSettingsStore(path);

        Assert.Equal(100, store.Load().ReconnectLimit);
        Assert.True(store.LoadError is not null);
    }

    private static void LagMeterDefaultsOn()
    {
        using var temporary = new TemporaryDirectory();
        var path = Path.Combine(temporary.Path, "appearance.json");
        var store = new AppearanceSettingsStore(path);

        var defaults = store.Load();

        File.WriteAllText(path, """
            {
                "SchemaVersion": 1,
                "Theme": "green"
            }
            """);

        var loaded = store.Load();
        Assert.True(store.LoadError is null);
        Assert.Equal("green", loaded.Theme);
        foreach (var settings in new[] { defaults, loaded })
        {
            Assert.True(settings.LagMeter);
            Assert.True(settings.StatusTls);
            Assert.True(settings.StatusBouncer);
            Assert.True(settings.StatusChannelModes);
            Assert.True(settings.StatusUserModes);
            Assert.True(settings.StatusTotals);
            Assert.Equal(100, settings.ReconnectLimit);
        }
    }

    private static void DateChangeDefaultsOn()
    {
        using var temporary = new TemporaryDirectory();
        var path = Path.Combine(temporary.Path, "appearance.json");
        var store = new AppearanceSettingsStore(path);

        Assert.True(store.Load().DateChange);

        File.WriteAllText(path, """
            {
                "SchemaVersion": 1,
                "Theme": "green"
            }
            """);

        var loaded = store.Load();
        Assert.True(store.LoadError is null);
        Assert.Equal("green", loaded.Theme);
        Assert.True(loaded.DateChange);
    }

    private static void LagValuesHaveFixedWidth()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fr-FR");

            (string Text, LagMeterSeverity Severity, ConnectionLagSnapshot Lag)[] cases =
            [
                ("???", LagMeterSeverity.Normal, default),
                ("???", LagMeterSeverity.Normal, new(null, TimeSpan.FromMilliseconds(999))),
                ("???", LagMeterSeverity.Warning, new(null, TimeSpan.FromSeconds(1))),
                ("???", LagMeterSeverity.Warning, new(null, TimeSpan.FromSeconds(9.9))),
                ("10+", LagMeterSeverity.Severe, new(null, TimeSpan.FromSeconds(10))),
                ("<.1", LagMeterSeverity.Normal, new(TimeSpan.Zero, null)),
                ("<.1", LagMeterSeverity.Normal, new(TimeSpan.FromMilliseconds(37.98), null)),
                ("<.1", LagMeterSeverity.Normal, new(TimeSpan.FromMilliseconds(99.999), null)),
                ("0.1", LagMeterSeverity.Normal, new(TimeSpan.FromMilliseconds(100), null)),
                ("0.2", LagMeterSeverity.Normal, new(TimeSpan.FromMilliseconds(160), null)),
                ("0.3", LagMeterSeverity.Normal, new(TimeSpan.FromMilliseconds(250), null)),
                ("0.9", LagMeterSeverity.Normal, new(TimeSpan.FromMilliseconds(949), null)),
                ("1.0", LagMeterSeverity.Normal, new(TimeSpan.FromMilliseconds(999), null)),
                ("1.0", LagMeterSeverity.Warning, new(TimeSpan.FromSeconds(1), null)),
                ("9.9", LagMeterSeverity.Warning, new(TimeSpan.FromMilliseconds(9999), null)),
                ("10+", LagMeterSeverity.Severe, new(TimeSpan.FromSeconds(10), null)),
                ("10+", LagMeterSeverity.Severe, new(TimeSpan.FromMinutes(1), null)),
                ("1.0", LagMeterSeverity.Normal,
                    new(TimeSpan.FromSeconds(0.1), TimeSpan.FromMilliseconds(999))),
                ("1.0", LagMeterSeverity.Warning,
                    new(TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(1))),
                ("10+", LagMeterSeverity.Severe,
                    new(TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(10))),
                ("2.0", LagMeterSeverity.Warning,
                    new(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1))),
                ("10+", LagMeterSeverity.Severe,
                    new(TimeSpan.FromSeconds(11), TimeSpan.FromSeconds(1)))
            ];

            foreach (var item in cases)
            {
                var formatted = LagMeterFormatter.Format(item.Lag);
                Assert.Equal(item.Text, formatted.Text);
                Assert.Equal(item.Severity, formatted.Severity);
                Assert.Equal(3, formatted.Text.Length);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    private static void StatusWarningsRemainVisible()
    {
        var theme = TerminalTheme.BuiltIns["clircs"];
        var warning = new StatusWarning(0, 3);
        var severe = warning with { Severity = LagMeterSeverity.Severe };

        Assert.Equal(
            theme.Warning,
            ConsolePresenter.ReadableStatusWarningColor(theme, warning));
        Assert.Equal(
            theme.Error,
            ConsolePresenter.ReadableStatusWarningColor(theme, severe));

        var custom = theme with
        {
            Warning = ConsoleColor.Green,
            Error = ConsoleColor.Magenta
        };

        Assert.Equal(
            custom.Warning,
            ConsolePresenter.ReadableStatusWarningColor(custom, warning));
        Assert.Equal(
            custom.Error,
            ConsolePresenter.ReadableStatusWarningColor(custom, severe));

        var collision = theme with
        {
            Warning = theme.StatusBackground,
            Error = theme.StatusBackground
        };

        Assert.Equal(
            collision.StatusForeground,
            ConsolePresenter.ReadableStatusWarningColor(collision, warning));
        Assert.Equal(
            collision.StatusForeground,
            ConsolePresenter.ReadableStatusWarningColor(collision, severe));
    }

    private static void StatusWarningsClipToVisibleText()
    {
        const string context = "(1) EFNet[TLS][Lag:10+] | status";
        var start = context.IndexOf("10+", StringComparison.Ordinal);
        var warning = new StatusWarning(start, 3, LagMeterSeverity.Severe);

        Assert.True(Clip(null, 80) is null);
        Assert.True(Clip(warning, 0) is null);
        Assert.True(Clip(warning, 1) is null);
        Assert.True(Clip(warning, start + 1) is null);

        Assert.Equal(new StatusWarning(start, 1, LagMeterSeverity.Severe), Clip(warning, start + 2)!);
        Assert.Equal(new StatusWarning(start, 2, LagMeterSeverity.Severe), Clip(warning, start + 3)!);
        Assert.Equal(warning, Clip(warning, start + 4)!);
        Assert.Equal(warning, Clip(warning, context.Length)!);

        static StatusWarning? Clip(StatusWarning? candidate, int width)
        {
            var (visibleLength, _, _) = ConsolePresenter.FitStatusContext(context, width);
            return ConsolePresenter.ClipStatusWarning(candidate, visibleLength);
        }
    }

    private static void StatusActivityKeepsWholeEntries()
    {
        (int Width, int[] Numbers, int Visible, int Hidden, int Used)[] cases =
        [
            (80, [], 0, 0, 0),
            (23, [2, 4, 5], 3, 0, 11),
            (22, [2, 4, 5], 1, 2, 10),
            (35, [9, 10, 123, 1234], 3, 1, 17),
            (80, Enumerable.Range(1, 30).ToArray(), 13, 17, 39),
            (21, Enumerable.Range(1, 10).ToArray(), 1, 9, 10),
            (21, Enumerable.Range(1, 11).ToArray(), 0, 11, 9),
            (33, [int.MaxValue], 1, 0, 16),
            (32, [int.MaxValue], 0, 1, 8),
            (17, [2, 4, 5], 0, 3, 8),
            (16, [2, 4, 5], 0, 3, 0)
        ];

        foreach (var item in cases)
        {
            var activity = item.Numbers
                .Select(number => new StatusActivity(number, SessionEventKind.Message))
                .ToArray();

            Assert.Equal(
                (item.Visible, item.Hidden, item.Used),
                ConsolePresenter.CalculateStatusActivityLayout(activity, item.Width));
        }
    }

    private static void StatusActivityStaysWithinBudget()
    {
        var activity = Enumerable.Range(0, 1000)
            .Select(index => new StatusActivity(
                int.MaxValue - 999 + index,
                SessionEventKind.Message))
            .ToArray();

        for (var width = 0; width <= 200; width++)
        {
            var layout = ConsolePresenter.CalculateStatusActivityLayout(activity, width);
            var usableWidth = Math.Max(0, width - 1);

            Assert.True(layout.VisibleCount >= 0 && layout.VisibleCount <= activity.Length);
            Assert.Equal(activity.Length - layout.VisibleCount, layout.HiddenCount);
            Assert.True(
                layout.Width >= 0 && layout.Width <= usableWidth / 2,
                $"Activity exceeded its budget at terminal width {width}.");

            var entries = activity
                .Take(layout.VisibleCount)
                .Select(item => item.Number.ToString())
                .ToList();

            if (layout.HiddenCount > 0)
            {
                entries.Add($"+{layout.HiddenCount}");
            }

            var text = layout.Width == 0
                ? string.Empty
                : $" Act: {string.Join(',', entries)}";

            Assert.Equal(text.Length, layout.Width);
        }
    }

    private static void StatusActivityPreservesLagWarningClipping()
    {
        const string context = "(1) EFNet[TLS][Lag:10+] | status";
        var warning = new StatusWarning(
            context.IndexOf("10+", StringComparison.Ordinal),
            3);
        var activity = Enumerable.Range(1, 30)
            .Select(number => new StatusActivity(number, SessionEventKind.Message))
            .ToArray();

        (int Width, int WarningLength)[] cases =
        [
            (0, 0),
            (40, 0),
            (41, 1),
            (42, 2),
            (45, 3),
            (80, 3)
        ];

        foreach (var item in cases)
        {
            var layout = ConsolePresenter.CalculateStatusActivityLayout(activity, item.Width);
            var maximumContext = Math.Max(0, item.Width - 1) - layout.Width;
            var (visibleLength, _, _) = ConsolePresenter.FitStatusContext(context, maximumContext);
            var clipped = ConsolePresenter.ClipStatusWarning(warning, visibleLength);

            Assert.Equal(item.WarningLength, clipped?.Length ?? 0);
            if (clipped is not null)
            {
                Assert.Equal(warning.Start, clipped.Start);
            }
        }
    }

    private static void StatusBarRowPreservesColors()
    {
        var theme = TerminalTheme.BuiltIns["clircs"] with
        {
            StatusForeground = ConsoleColor.Black,
            StatusBackground = ConsoleColor.DarkCyan,
            Message = ConsoleColor.Gray,
            Warning = ConsoleColor.Yellow,
            Highlight = ConsoleColor.Green
        };
        const string context = "EFNet[Lag:1.2]";
        var status = new StatusBarModel(
            [context],
            [
                new(2, SessionEventKind.Message),
                new(3, SessionEventKind.Message, IsHighlighted: true)
            ],
            new StatusWarning(context.IndexOf("1.2", StringComparison.Ordinal), 3));

        const string activity = " Act: \u001b[37;46m2\u001b[30;46m,\u001b[92;46m3\u001b[0m";
        var row = ConsolePresenter.FormatStatusBarRow(status, theme, 60);
        var expected =
            "\u001b[30;46mEFNet[Lag:\u001b[93;46m1.2" +
            "\u001b[30;46m]" + new string(' ', 36) + activity;
        Assert.Equal(expected, row);

        const string unicodeContext = "界[Lag:10+]界界";
        var unicodeStatus = status with
        {
            Fields = [unicodeContext],
            Warning = new StatusWarning(unicodeContext.IndexOf("10+", StringComparison.Ordinal), 3)
        };

        Assert.Equal(
            "\u001b[30;46m界[Lag:\u001b[93;46m1\u001b[30;46m…" + activity,
            ConsolePresenter.FormatStatusBarRow(unicodeStatus, theme, 19));
        Assert.Equal(
            "\u001b[30;46m界[Lag:\u001b[93;46m10+\u001b[30;46m]… " + activity,
            ConsolePresenter.FormatStatusBarRow(unicodeStatus, theme, 23));
    }

    private static void ShortStatusBarRowFillsUsableWidth()
    {
        var theme = TerminalTheme.BuiltIns["clircs"] with
        {
            StatusForeground = ConsoleColor.Black,
            StatusBackground = ConsoleColor.DarkCyan
        };
        var status = new StatusBarModel(["offline"], []);
        var row = ConsolePresenter.FormatStatusBarRow(status, theme, 60);

        Assert.Equal(
            "\u001b[30;46m" + "offline".PadRight(59) + "\u001b[0m",
            row);

        var classicStatus = new StatusBarModel(["e\u0301👩‍💻界"], []);
        Assert.Equal(
            "\u001b[30;46me\u0301👩‍💻…\u001b[0m",
            ConsolePresenter.FormatStatusBarRow(
                classicStatus, theme, 9, TerminalWidthMode.ClassicConsole));
    }

    private static void TopicBarRowsFillUsableWidth()
    {
        var theme = TerminalTheme.BuiltIns["clircs"] with
        {
            TopicForeground = ConsoleColor.Black,
            TopicBackground = ConsoleColor.DarkCyan
        };

        Assert.Equal(
            "\u001b[30;46mHi" + new string(' ', 7) + "\u001b[0m",
            ConsolePresenter.FormatTopicBarRow(
                BufferHeaderComposer.Compose(new BufferHeaderModel("Hi", []), 9)!, theme));
        Assert.Equal(
            "\u001b[30;46mABCDEF...\u001b[0m",
            ConsolePresenter.FormatTopicBarRow(
                BufferHeaderComposer.Compose(new BufferHeaderModel("ABCDEFGHIJK", []), 9)!, theme));
    }

    private static void TopicBarLinksPreserveFormatting()
    {
        var theme = TerminalTheme.BuiltIns["clircs"] with
        {
            TopicForeground = ConsoleColor.Black,
            TopicBackground = ConsoleColor.DarkCyan
        };
        const string url = "https://example.test/path";
        var formatted = IrcTextFormatting.Parse("\u000304\u001f" + url);
        var header = BufferHeaderComposer.Compose(
            new BufferHeaderModel(formatted.PlainText, [], formatted), 15)!;
        var row = ConsolePresenter.FormatTopicBarRow(header, theme);
        var expected =
            "\u001b[91;46m\u001b[4m" +
            "\u001b]8;;" + url + "\u001b\\https://exam\u001b]8;;\u001b\\" +
            "\u001b[0m\u001b[30;46m...\u001b[0m";

        Assert.Equal(expected, row);
        var unicode = IrcTextFormatting.Parse("\u000304\u001f  界e\u0301 👩‍💻 " + url);
        var unicodeModel = new BufferHeaderModel(unicode.PlainText, [], unicode);
        var linked = BufferHeaderComposer.Compose(unicodeModel, 20)!;
        Assert.Equal(
            "\u001b[91;46m\u001b[4m界e\u0301 👩‍💻 " +
            "\u001b]8;;" + url + "\u001b\\https://ex\u001b]8;;\u001b\\" +
            "\u001b[0m\u001b[30;46m...\u001b[0m",
            ConsolePresenter.FormatTopicBarRow(linked, theme));

        var narrow = BufferHeaderComposer.Compose(unicodeModel, 8)!;
        Assert.Equal(
            "\u001b[91;46m\u001b[4m界e\u0301 \u001b[0m\u001b[30;46m... \u001b[0m",
            ConsolePresenter.FormatTopicBarRow(narrow, theme));

        var classic = BufferHeaderComposer.Compose(
            unicodeModel, 32, widthMode: TerminalWidthMode.ClassicConsole)!;
        Assert.Equal(
            "\u001b[91;46m\u001b[4m界e\u0301 👩‍💻 " +
            "\u001b]8;;" + url + "\u001b\\https://example.te\u001b]8;;\u001b\\" +
            "\u001b[0m\u001b[30;46m...\u001b[0m",
            ConsolePresenter.FormatTopicBarRow(classic, theme));
    }

    private static void LinksDefaultsToStatus()
    {
        using var temporary = new TemporaryDirectory();
        var store = new AppearanceSettingsStore(Path.Combine(temporary.Path, "missing.json"));
        Assert.Equal("status", store.Load().OutputRoutes["links"]);
    }

    private static void ListDefaultsToDedicated()
    {
        using var temporary = new TemporaryDirectory();
        var store = new AppearanceSettingsStore(Path.Combine(temporary.Path, "missing.json"));
        Assert.Equal("window", store.Load().OutputRoutes["list"]);
    }

    private static void DnsDefaultsAndFormatting()
    {
        using var temporary = new TemporaryDirectory();
        var store = new AppearanceSettingsStore(Path.Combine(temporary.Path, "missing.json"));
        Assert.Equal("active", store.Load().OutputRoutes["dns"]);

        var forward = ClientApplication.DnsResultText(
            "irc.example.test",
            new IPHostEntry
            {
                HostName = "irc.example.test",
                AddressList = [IPAddress.Parse("192.0.2.10"), IPAddress.Parse("2001:db8::10")],
                Aliases = []
            });
        Assert.Equal("DNS: Resolved irc.example.test to 192.0.2.10, 2001:db8::10", forward);

        var reverse = ClientApplication.DnsResultText(
            "192.0.2.10",
            new IPHostEntry
            {
                HostName = "irc.example.test",
                AddressList = [IPAddress.Parse("192.0.2.10")],
                Aliases = []
            });
        Assert.Equal("DNS: Resolved 192.0.2.10 to irc.example.test", reverse);

        var state = new NetworkSessionState(NetworkSessionId.New(), "Example", IrcCaseMapping.Rfc1459);
        state.GetOrCreateChannel("#clircs").GetOrAddMember("rekkals", "user", "chat.example.test");
        Assert.Equal("chat.example.test", ClientApplication.ResolveDnsLookupTarget(state, "rekkals"));
        Assert.Equal("localhost", ClientApplication.ResolveDnsLookupTarget(state, "localhost"));
    }

    private static void CtcpDefaultsToActive()
    {
        using var temporary = new TemporaryDirectory();
        var store = new AppearanceSettingsStore(Path.Combine(temporary.Path, "missing.json"));
        Assert.Equal("active", store.Load().OutputRoutes["ctcp"]);
        Assert.Equal("active", store.Load().OutputRoutes["notice"]);
        Assert.Equal("active", store.Load().OutputRoutes["callerid"]);
        Assert.True(store.Load().HighlightNickname);
        Assert.Equal("host", store.Load().DefaultBanmask);
        Assert.True(store.Load().CloneDetection);
        Assert.True(store.Load().NetworkReconnect);
        Assert.False(store.Load().KillReconnect);
        Assert.Equal("+i", store.Load().UserModes);
    }

    private static void InviteAndKickDefaults()
    {
        using var temporary = new TemporaryDirectory();
        var store = new AppearanceSettingsStore(Path.Combine(temporary.Path, "missing.json"));
        Assert.Equal("active", store.Load().OutputRoutes["invite"]);
        var kick = new SessionEvent(
            NetworkSessionId.New(),
            BufferId.New(),
            SessionEventKind.Part,
            "Alice was kicked",
            DateTimeOffset.Now,
            new Dictionary<string, string?> { ["event"] = "kick" });
        Assert.Equal(ConsoleColor.Red, TerminalTheme.BuiltIns["clircs"].EventColor(kick));
        Assert.Equal(ConsoleColor.DarkCyan, TerminalTheme.BuiltIns["clircs"].EventColor(SessionEventKind.Part));
    }

    private static void QuoteProviderSelectsBundledQuotes()
    {
        using var temporary = new TemporaryDirectory();
        var bundled = Path.Combine(temporary.Path, "bundled.txt");
        var data = Path.Combine(temporary.Path, "data");
        File.WriteAllText(bundled, "first\nsecond\n");
        var provider = new QuoteProvider(data, bundled);
        var selected = provider.Next();
        Assert.True(selected is "first" or "second");
        Assert.True(File.Exists(provider.Path));
    }

    private static void InputHistoryNavigates()
    {
        var history = new InputHistory();
        history.Commit("/server example.test");
        history.Commit("/server example.test");
        history.Commit("hello");
        history.Commit("   ");
        history.Begin();

        Assert.Equal("hello", history.Previous("unfinished")!);
        Assert.Equal("/server example.test", history.Previous("ignored")!);
        Assert.Equal("/server example.test", history.Previous("ignored")!);
        Assert.Equal("hello", history.Next()!);
        Assert.Equal("unfinished", history.Next()!);
        Assert.True(history.Next() is null);

        var presenter = new ConsolePresenter();
        var first = BufferId.New();
        var second = BufferId.New();
        presenter.HistoryFor(first).Commit("first-window");
        presenter.HistoryFor(second).Commit("second-window");
        Assert.Equal("first-window", presenter.HistoryFor(first).Previous(string.Empty)!);
        Assert.Equal("second-window", presenter.HistoryFor(second).Previous(string.Empty)!);
        presenter.ForgetInputHistory(first);
        Assert.True(presenter.HistoryFor(first).Previous(string.Empty) is null);
    }

    private static void NicknamePrefillStaysWithStatusWindow()
    {
        var presenter = new ConsolePresenter();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var presenterType = typeof(ConsolePresenter);
        presenterType.GetField("_readingInput", flags)!.SetValue(presenter, true);
        var input = (StringBuilder)presenterType.GetField("_input", flags)!.GetValue(presenter)!;
        var otherWindow = new WindowChromeModel(
            new BufferHeaderModel(null, []), new StatusBarModel(["registering"], []), "[status] ");
        var waitingWindow = otherWindow with { InputPrefill = "/nick " };

        presenter.SetChrome(otherWindow);
        input.Append("draft");
        presenter.SetChrome(waitingWindow);
        Assert.Equal("draft", input.ToString());

        input.Clear();
        presenter.SetChrome(otherWindow);
        presenter.SetChrome(waitingWindow);
        Assert.Equal("/nick ", input.ToString());

        presenter.SetChrome(otherWindow);
        Assert.Equal(string.Empty, input.ToString());
        presenter.SetChrome(waitingWindow);
        Assert.Equal("/nick ", input.ToString());
    }

    private static void NicknameCompletionCycles()
    {
        var completion = new NicknameCompletion();
        var input = new System.Text.StringBuilder("sla");
        static IReadOnlyList<string> Matches(string prefix) => prefix == "sla" ? ["slakker", "slappy"] : [];

        var cursor = completion.Complete(input, input.Length, Matches);
        Assert.Equal("slakker: ", input.ToString());
        Assert.Equal(input.Length, cursor!.Value);
        cursor = completion.Complete(input, cursor.Value, Matches);
        Assert.Equal("slappy: ", input.ToString());
        cursor = completion.Complete(input, cursor!.Value, Matches);
        Assert.Equal("slakker: ", input.ToString());

        completion.Reset();
        input = new System.Text.StringBuilder("hello sla");
        cursor = completion.Complete(input, input.Length, Matches);
        Assert.Equal("hello slakker", input.ToString());
        Assert.Equal(input.Length, cursor!.Value);
    }

    private static void NamesGridMeasurementUsesColumns()
    {
        var presenter = new ConsolePresenter();
        var presentation = new PresentationBlock(
            "Users (#channel): 12, Ops: 9, Voice: 0, Normal: 3",
            Grid:
            [
                "@AndroSyn", "@bartman", "@BeAsTaH", "blk", "@Kan", "@Mongoose",
                "@scrim", "@shitsack", "slakker", "@viper", "@wicked", "rekkals"
            ],
            BracketGridCells: true,
            TitleHighlight: "#channel");
        var sessionEvent = new SessionEvent(
            NetworkSessionId.New(), BufferId.New(), SessionEventKind.ChannelInfo, string.Empty,
            DateTimeOffset.Now, Presentation: presentation);

        Assert.Equal(4, presenter.MeasureEventRows(sessionEvent, "#channel", width: 110));
    }

    private static void ViewportPagingHonorsRows()
    {
        var history = new[] { "status-a", "status-b", "box", "latest" };
        var rows = new Dictionary<string, int>
        {
            ["status-a"] = 1,
            ["status-b"] = 1,
            ["box"] = 3,
            ["latest"] = 1
        };

        var latest = ViewportHistory.SelectRows(history, offsetRows: 0, rowBudget: 4, item => rows[item]);
        Assert.Equal("box,latest", string.Join(',', latest.Select(slice => slice.Item)));
        var previous = ViewportHistory.SelectRows(history, offsetRows: 4, rowBudget: 4, item => rows[item]);
        Assert.Equal("status-a,status-b,box", string.Join(',', previous.Select(slice => slice.Item)));
        Assert.Equal(2, previous[^1].TakeRows);

        var crossing = ViewportHistory.SelectRows(
            new[] { "large", "latest" }, offsetRows: 0, rowBudget: 5,
            item => item == "large" ? 10 : 2);
        Assert.Equal("large,latest", string.Join(',', crossing.Select(slice => slice.Item)));
    }

    private static void UnreadActivityDistinguishesDepartures()
    {
        var states = new WindowStateRegistry();
        var session = NetworkSessionId.New();
        var buffer = BufferId.New();
        var now = DateTimeOffset.Now;

        SessionEvent[] events =
        [
            new(session, buffer, SessionEventKind.Part, "Alice left", now),
            new(
                session,
                buffer,
                SessionEventKind.Part,
                "Bob quit",
                now,
                new Dictionary<string, string?> { ["event"] = "quit" }),
            new(
                session,
                buffer,
                SessionEventKind.Part,
                "Carol was kicked",
                now,
                new Dictionary<string, string?> { ["event"] = "kick" })
        ];

        foreach (var sessionEvent in events)
        {
            states.StoreEvent(
                sessionEvent,
                incomingRows: 1,
                measureRows: _ => 1,
                isReplay: false,
                trackUnread: true);
        }

        var activity = states.UnreadActivities(buffer);

        Assert.True(activity.Any(item => item.Subtype == SessionEventSubtype.None));
        Assert.True(activity.Any(item => item.Subtype == SessionEventSubtype.Quit));
        Assert.True(activity.Any(item => item.Subtype == SessionEventSubtype.Kick));
        Assert.Equal("part", ClientApplication.ActivityName(
            new WindowStateRegistry.WindowActivityKind(
                SessionEventKind.Part,
                SessionEventSubtype.None)));
        Assert.Equal("quit", ClientApplication.ActivityName(
            new WindowStateRegistry.WindowActivityKind(
                SessionEventKind.Part,
                SessionEventSubtype.Quit)));
        Assert.Equal("kick", ClientApplication.ActivityName(
            new WindowStateRegistry.WindowActivityKind(
                SessionEventKind.Part,
                SessionEventSubtype.Kick)));

        Assert.Equal(SessionEventKind.Part, states.UnreadKinds(buffer).Single());
        Assert.True(activity.SequenceEqual(states.ChromeState(null).Activity.Single().Kinds));
    }

    private static void ClearActivityPreservesWindowState()
    {
        var states = new WindowStateRegistry();
        var session = NetworkSessionId.New();
        var first = BufferId.New();
        var second = BufferId.New();
        var firstNumber = states.AssignNumber(first);
        var secondNumber = states.AssignNumber(second);

        states.AppendHistory(new SessionEvent(
            session, first, SessionEventKind.Message, "first", DateTimeOffset.Now));
        states.AppendHistory(new SessionEvent(
            session, second, SessionEventKind.Message, "second", DateTimeOffset.Now));
        states.Activate(session, first);
        states.MarkUnread(first, SessionEventKind.Message);
        states.MarkUnread(second, SessionEventKind.Message, isHighlighted: true);
        states.SetScrollOffset(first, 24);
        states.SetScrollOffset(second, 48);

        states.ClearActivity();

        Assert.False(states.IsUnread(first));
        Assert.False(states.IsUnread(second));
        Assert.False(states.HistoryIsEmpty(first));
        Assert.False(states.HistoryIsEmpty(second));
        Assert.Equal(24, states.ScrollOffset(first));
        Assert.Equal(48, states.ScrollOffset(second));
        Assert.Equal(firstNumber, states.AssignNumber(first));
        Assert.Equal(secondNumber, states.AssignNumber(second));
        Assert.True(states.ActiveLocation() == (session, first));
    }

    private static void WindowActivationResetsTransientState()
    {
        var states = new WindowStateRegistry();
        var session = NetworkSessionId.New();
        var buffer = BufferId.New();
        var number = states.AssignNumber(buffer);
        var message = new SessionEvent(
            session, buffer, SessionEventKind.Message, "hello", DateTimeOffset.Now)
        {
            IsHighlighted = true
        };
        states.StoreEvent(
            message,
            incomingRows: 1,
            measureRows: _ => 1,
            isReplay: false,
            trackUnread: true);

        var activity = states.UnreadActivities(buffer).Single();
        Assert.Equal(SessionEventKind.Message, activity.Kind);
        Assert.True(activity.IsHighlighted);
        Assert.Equal("highlight", ClientApplication.ActivityName(activity));
        Assert.Equal(message, states.HistorySnapshot(buffer).Single());
        states.SetScrollOffset(buffer, 48);

        states.Activate(session, buffer);

        Assert.Equal(number, states.AssignNumber(buffer));
        Assert.False(states.IsUnread(buffer));
        Assert.Equal(0, states.ScrollOffset(buffer));
        Assert.True(states.IsActive(session, buffer));
    }

    private static void WindowRemovalClearsTerminalState()
    {
        var states = new WindowStateRegistry();
        var first = BufferId.New();
        var second = BufferId.New();
        var session = NetworkSessionId.New();
        var firstNumber = states.AssignNumber(first);
        states.AppendHistory(new SessionEvent(
            session, first, SessionEventKind.Message, "hello", DateTimeOffset.Now));
        states.MarkUnread(first, SessionEventKind.Message);
        states.SetScrollOffset(first, 24);
        states.Activate(session, first);

        states.Remove(first);

        Assert.True(states.HistoryIsEmpty(first));
        Assert.False(states.IsUnread(first));
        Assert.Equal(0, states.ScrollOffset(first));
        Assert.False(states.HasNumber(first));
        Assert.True(states.ActiveLocation() == (null, null));
        Assert.Equal(firstNumber, states.AssignNumber(second));
    }

    private static void ViewportHistorySnapshotsAreIsolated()
    {
        var states = new WindowStateRegistry();
        var session = NetworkSessionId.New();
        var buffer = BufferId.New();
        states.AppendHistory(new SessionEvent(
            session, buffer, SessionEventKind.Message, "first", DateTimeOffset.Now));

        var snapshot = states.HistorySnapshot(buffer);
        states.AppendHistory(new SessionEvent(
            session, buffer, SessionEventKind.Message, "second", DateTimeOffset.Now));

        Assert.Equal(1, snapshot.Length);
        Assert.Equal("first", snapshot[0].Text);
        Assert.Equal(2, states.HistorySnapshot(buffer).Length);
    }

    private static void TransientViewportEventsReplaceInPlace()
    {
        var sessionId = NetworkSessionId.New();
        var bufferId = BufferId.New();
        var history = new List<SessionEvent>
        {
            new(sessionId, bufferId, SessionEventKind.Status, "Sending file", DateTimeOffset.Now)
        };
        var firstProgress = new SessionEvent(
            sessionId, bufferId, SessionEventKind.Status, "10%", DateTimeOffset.Now,
            new Dictionary<string, string?>
            {
                ["history.transientKey"] = "dcc.transfer.7",
                ["history.replaceKey"] = "dcc.transfer.7"
            });
        var secondProgress = firstProgress with { Text = "50%" };
        var completed = new SessionEvent(
            sessionId, bufferId, SessionEventKind.Status, "Sent file", DateTimeOffset.Now,
            new Dictionary<string, string?>
            {
                ["history.replaceKey"] = "dcc.transfer.7",
                ["history.finalKey"] = "dcc.transfer.7"
            });

        var first = ViewportHistory.StoreEvent(history, firstProgress);
        Assert.True(first.Stored);
        Assert.False(first.Replaced);
        Assert.Equal(2, history.Count);
        var second = ViewportHistory.StoreEvent(history, secondProgress);
        Assert.True(second.Stored);
        Assert.True(second.Replaced);
        Assert.Equal("10%", second.Previous!.Text);
        Assert.Equal(2, history.Count);
        Assert.Equal("50%", history[^1].Text);
        var final = ViewportHistory.StoreEvent(history, completed);
        Assert.True(final.Stored);
        Assert.True(final.Replaced);
        Assert.Equal("50%", final.Previous!.Text);
        Assert.Equal(2, history.Count);
        Assert.Equal("Sent file", history[^1].Text);
        Assert.True(history[^1].Fields?.ContainsKey("history.transientKey") != true);
        var lateProgress = ViewportHistory.StoreEvent(history, secondProgress with { Text = "75%" });
        Assert.False(lateProgress.Stored);
        Assert.Equal(2, history.Count);
        Assert.Equal("Sent file", history[^1].Text);
    }

    private static void ViewportPagingSlicesLargeResults()
    {
        var history = new[] { "before", "who", "after" };
        var rows = new Dictionary<string, int>
        {
            ["before"] = 2,
            ["who"] = 794,
            ["after"] = 3
        };

        var bottom = ViewportHistory.SelectRows(history, offsetRows: 0, rowBudget: 25, item => rows[item]);
        Assert.Equal("who,after", string.Join(',', bottom.Select(slice => slice.Item)));
        Assert.True(bottom[0].SkipRows > 700);

        var previous = ViewportHistory.SelectRows(history, offsetRows: 25, rowBudget: 25, item => rows[item]);
        Assert.Equal("who", string.Join(',', previous.Select(slice => slice.Item)));
        Assert.True(previous[0].SkipRows < bottom[0].SkipRows);
        Assert.Equal(25, previous[0].TakeRows);
    }

    private static void FieldColumnsAdaptToWidth()
    {
        var longValue = string.Concat(Enumerable.Range(0, 20).Select(index => $"{index:000}"));
        var fields = Enumerable.Range(0, 7)
            .Select(index => new PresentationField(
                $"setting{index}", index == 0 ? longValue : $"value{index}"))
            .ToArray();
        var block = new PresentationBlock("Settings", fields, AutoFieldColumns: true);

        Assert.True(ConsolePresenter.CalculateFieldLayout(
            block with { AutoFieldColumns = false }, 120) is null);
        Assert.True(ConsolePresenter.CalculateFieldLayout(block, 60) is null);

        foreach (var (width, columnCount, rowCount) in new[]
        {
            (80, 2, 6), (120, 3, 5), (80, 2, 6)
        })
        {
            var layout = ConsolePresenter.CalculateFieldLayout(block, width)
                ?? throw new InvalidOperationException("Expected multiple field columns.");
            Assert.Equal(columnCount, layout.Columns.Count);
            Assert.Equal(rowCount, layout.RowCount);

            var lines = layout.Columns.SelectMany(column => column).ToArray();
            Assert.True(lines.Where(line => line.ShowLabel)
                .Select(line => line.Field.Label)
                .SequenceEqual(fields.Select(field => field.Label)));
            Assert.True(lines.All(line =>
                layout.LabelWidth + 2 + line.Text.Length <= layout.ColumnWidth));
            Assert.True(lines.All(line =>
                line.Text == line.Field.Value.Substring(line.TextOffset, line.Text.Length)));
            Assert.Equal(longValue, string.Concat(
                lines.Where(line => line.Field == fields[0]).Select(line => line.Text)));
        }
    }

    private static void UnicodeNoticePagingUsesWrappedRows()
    {
        const string bufferName = "#界";
        const int width = 28;
        var presenter = new ConsolePresenter();
        presenter.SetTheme(TerminalTheme.BuiltIns["clircs"] with { ShowBufferName = true });
        var formatted = IrcTextFormatting.Parse("ab\u0002👩‍💻界e\u0301");
        var notice = new SessionEvent(
            NetworkSessionId.New(),
            BufferId.New(),
            SessionEventKind.Notice,
            $"-nick- {formatted.PlainText}",
            DateTimeOffset.UnixEpoch,
            new Dictionary<string, string?>
            {
                ["nick"] = "nick",
                ["message"] = formatted.PlainText
            },
            FormattedContent: formatted);

        var full = CaptureRows(() => presenter.EventRows(notice, bufferName, 0, int.MaxValue, width));
        Assert.Equal(2, full.Length);
        Assert.True(full[0].EndsWith("[#界] -nick- ab", StringComparison.Ordinal));
        Assert.Equal("👩‍💻界e\u0301", full[1]);
        Assert.Equal(full.Length, presenter.MeasureEventRows(notice, bufferName, width));

        var page = ViewportHistory.SelectRows(
            new[] { notice }, 0, 1,
            item => presenter.MeasureEventRows(item, bufferName, width)).Single();
        Assert.Equal(1, page.SkipRows);

        var drawn = CaptureRows(() => presenter.EventRows(
            page.Item, bufferName, page.SkipRows, page.TakeRows, width));
        Assert.Equal(full[1], drawn.Single());

        const int classicWidth = 32;
        Assert.Equal(1, presenter.MeasureEventRows(notice, bufferName, classicWidth));

        typeof(ConsolePresenter)
            .GetProperty("WidthMode", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(presenter, TerminalWidthMode.ClassicConsole);

        var classicRows = CaptureRows(() => presenter.EventRows(
            notice, bufferName, 0, int.MaxValue, classicWidth));
        Assert.Equal(2, classicRows.Length);
        Assert.True(classicRows[0].EndsWith("[#界] -nick- ab👩‍💻", StringComparison.Ordinal));
        Assert.Equal("界e\u0301", classicRows[1]);
        Assert.Equal(2, presenter.MeasureEventRows(notice, bufferName, classicWidth));

        var classicPage = CaptureRows(() => presenter.EventRows(
            notice, bufferName, 1, 1, classicWidth));
        Assert.Equal(classicRows[1], classicPage.Single());
    }

    private static void ViewportPagingPreservesExactPresentationRows()
    {
        var presenter = new ConsolePresenter();
        var table = new PresentationTable(
            ["Name", "Value"],
            Enumerable.Range(0, 24)
                .Select(index => (IReadOnlyList<string>)new[]
                {
                    $"row{index:00}", $"value{index:00}"
                }).ToArray());

        PresentationBlock[] blocks =
        [
            new("Client Settings",
                Fields: Enumerable.Range(0, 35)
                    .Select(index => new PresentationField(
                        index == 34 ? "callerid.output" : $"setting{index:00}",
                        index == 10 ? new string('x', 180) : $"value{index:00}"))
                    .ToArray()),
            new("Users",
                Grid: Enumerable.Range(0, 160)
                    .Select(index => $"nick{index:000}").ToArray(),
                BracketGridCells: true),
            new("Results", Table: table),
            new("Mixed",
                Fields:
                [
                    new PresentationField("State", "enabled"),
                    new PresentationField("Action", "ignore")
                ],
                Table: table,
                Summary: "End of results."),
            new("Network Status",
                Fields:
                [
                    new PresentationField("Network", "EFnet"),
                    new PresentationField("Nickname", "slakker"),
                    PresentationField.Section("Network Profile", blankLineBefore: true),
                    new PresentationField("Name", "EFnet"),
                    new PresentationField("Autojoin", "#one, #two")
                ],
                AutoFieldColumns: true),
            new("Unicode",
                Fields: [new("界界", "e\u0301"), new("A", "ok")],
                Table: new PresentationTable(
                    ["名", "Value"],
                    [["界", "\u0002👩‍💻界e\u0301"]],
                    MaximumWidths: [4, 4]),
                Grid: ["界界👩‍💻"],
                BracketGridCells: true,
                GridColumns: 1,
                GridColumnWidth: 8,
                Summary: new string('x', 15) + new string('界', 15))
        ];

        blocks = [.. blocks, blocks[0] with { AutoFieldColumns = true }];

        foreach (var block in blocks)
        {
            var sessionEvent = new SessionEvent(
                NetworkSessionId.New(),
                BufferId.New(),
                SessionEventKind.Server,
                block.Title,
                DateTimeOffset.Now,
                Presentation: block);
            var width = block.Title == "Unicode" ? 30 : presenter.OutputWidth;
            var originalRows = CaptureRows(() => presenter.EventRows(
                sessionEvent, "status", 0, int.MaxValue, width));

            if (block.Title == "Network Status")
            {
                Assert.True(originalRows.Any(row =>
                    row.Contains("Network   EFnet", StringComparison.Ordinal)));
                var heading = Array.FindIndex(originalRows, row =>
                    row.EndsWith("Network Profile", StringComparison.Ordinal));
                Assert.True(heading >= 2);
                Assert.True(originalRows[heading - 1].TrimEnd().EndsWith(
                    TerminalTheme.BuiltIns["clircs"].InfoSide.TrimEnd(),
                    StringComparison.Ordinal));
                Assert.True(originalRows[heading - 2].Contains("slakker", StringComparison.Ordinal));
            }

            if (block.AutoFieldColumns)
            {
                Assert.Equal(originalRows.Length, presenter.MeasureEventRows(sessionEvent, "status", width));
                if (block.Title == "Unicode")
                {
                    Assert.True(originalRows.Any(row => row.EndsWith("A     ok", StringComparison.Ordinal)));
                    Assert.True(originalRows.Any(row => row.EndsWith("[ 界…  ]", StringComparison.Ordinal)));
                    Assert.True(originalRows.Any(row => row.EndsWith("界  👩‍💻…   ", StringComparison.Ordinal)));
                    Assert.Equal(new string('界', 14), originalRows[^3]);
                    Assert.Equal("界", originalRows[^2]);
                    var classicPresenter = new ConsolePresenter();
                    typeof(ConsolePresenter)
                        .GetProperty("WidthMode", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .SetValue(classicPresenter, TerminalWidthMode.ClassicConsole);

                    var classicRows = CaptureRows(() => classicPresenter.EventRows(
                        sessionEvent, "status", 0, int.MaxValue, width));
                    Assert.True(classicRows.Any(row =>
                        row.EndsWith("界  …     ", StringComparison.Ordinal)));
                    Assert.Equal(
                        classicRows.Length,
                        classicPresenter.MeasureEventRows(sessionEvent, "status", width));
                }
            }

            (int Skip, int Take)[] slices =
            [
                (Math.Max(0, originalRows.Length - 20), 20),
                (0, 1),
                (originalRows.Length / 2, 7),
                (originalRows.Length - 1, 1),
                (originalRows.Length, 3)
            ];

            foreach (var slice in slices)
            {
                var actual = CaptureRows(() => presenter.EventRows(
                    sessionEvent, "status", slice.Skip, slice.Take, width));
                var expected = originalRows.Skip(slice.Skip).Take(slice.Take);

                Assert.True(actual.SequenceEqual(expected),
                    $"Incorrect rows for '{block.Title}', skip {slice.Skip}, take {slice.Take}.");
            }
        }
    }

    private static string[] CaptureRows(Action render)
    {
        var previous = Console.Out;
        using var writer = new StringWriter();
        try
        {
            Console.SetOut(writer);
            render();
        }
        finally
        {
            Console.SetOut(previous);
        }

        var text = writer.ToString();
        return text.Length == 0
            ? []
            : text.Split(Environment.NewLine)[..^1];
    }

    private static void ViewportPagingSlicesNamesGrid()
    {
        var presenter = new ConsolePresenter();
        var grid = Enumerable.Range(0, 800).Select(index => $"nick{index:0000}").ToArray();
        var sessionEvent = new SessionEvent(
            NetworkSessionId.New(),
            BufferId.New(),
            SessionEventKind.Server,
            "NAMES #large",
            DateTimeOffset.Now,
            Presentation: new PresentationBlock(
                "Users (#large): 800",
                Grid: grid,
                BracketGridCells: true,
                TitleHighlight: "#large"));
        var original = Console.Out;
        try
        {
            var firstWriter = new StringWriter();
            Console.SetOut(firstWriter);
            presenter.EventRows(sessionEvent, "#large", skipRows: 20, takeRows: 25);
            var first = firstWriter.ToString();

            var secondWriter = new StringWriter();
            Console.SetOut(secondWriter);
            presenter.EventRows(sessionEvent, "#large", skipRows: 40, takeRows: 25);
            var second = secondWriter.ToString();

            Assert.False(first == second);
            Assert.True(first.Contains("nick0152", StringComparison.Ordinal));
            Assert.False(second.Contains("nick0152", StringComparison.Ordinal));
            Assert.True(second.Contains("nick0312", StringComparison.Ordinal));
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    private static void ViewportPagingSlicesFieldBoxes()
    {
        var presenter = new ConsolePresenter();
        var fields = Enumerable.Range(0, 80)
            .Select(index => new PresentationField($"setting{index:00}", $"value {index:00} with enough words to wrap cleanly"))
            .ToArray();
        var sessionEvent = new SessionEvent(
            NetworkSessionId.New(), BufferId.New(), SessionEventKind.Server, "settings", DateTimeOffset.Now,
            Presentation: new PresentationBlock("Client Settings", Fields: fields));
        var original = Console.Out;
        try
        {
            var firstWriter = new StringWriter();
            Console.SetOut(firstWriter);
            presenter.EventRows(sessionEvent, "#large", skipRows: 20, takeRows: 20);
            var first = firstWriter.ToString();

            var secondWriter = new StringWriter();
            Console.SetOut(secondWriter);
            presenter.EventRows(sessionEvent, "#large", skipRows: 40, takeRows: 20);
            var second = secondWriter.ToString();

            Assert.False(first == second);
            Assert.True(first.Contains("setting", StringComparison.Ordinal));
            Assert.True(second.Contains("setting", StringComparison.Ordinal));
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    private static void ViewportPagingRetainsMixedPresentations()
    {
        var presenter = new ConsolePresenter();
        var sessionEvent = new SessionEvent(
            NetworkSessionId.New(), BufferId.New(), SessionEventKind.Server, "protection", DateTimeOffset.Now,
            Presentation: new PresentationBlock(
                "Personal protection: EFNet",
                [
                    new PresentationField("Protection", "off"),
                    new PresentationField("Action", "ignore"),
                    new PresentationField("Ignore time", "45s"),
                    new PresentationField("Exempt friends", "yes")
                ],
                new PresentationTable(
                    ["Rule", "State", "Events", "Within"],
                    [
                        ["message", "on", "6", "5s"],
                        ["notice", "on", "6", "5s"],
                        ["ctcp", "on", "4", "10s"],
                        ["invite", "on", "4", "30s"]
                    ])));
        var original = Console.Out;
        try
        {
            var fieldWriter = new StringWriter();
            Console.SetOut(fieldWriter);
            presenter.EventRows(sessionEvent, "#clircs", skipRows: 0, takeRows: 5);
            var fields = fieldWriter.ToString();
            Assert.True(fields.Contains("Protection", StringComparison.Ordinal));
            Assert.True(fields.Contains("Ignore time", StringComparison.Ordinal));

            var tableWriter = new StringWriter();
            Console.SetOut(tableWriter);
            presenter.EventRows(sessionEvent, "#clircs", skipRows: 3, takeRows: 7);
            var table = tableWriter.ToString();
            Assert.True(table.Contains("Rule", StringComparison.Ordinal));
            Assert.True(table.Contains("message", StringComparison.Ordinal));
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    private static void ReadOutputPreservesRows()
    {
        const string text = "  界 ab   cd.  ";
        var presenter = new ConsolePresenter();
        var sessionEvent = new SessionEvent(
            NetworkSessionId.New(),
            BufferId.New(),
            SessionEventKind.Status,
            text,
            DateTimeOffset.UnixEpoch,
            new Dictionary<string, string?> { ["event"] = "read.output" },
            FormattedContent: IrcTextFormatting.Parse(text));

        var narrow = CaptureRows(() => presenter.EventRows(sessionEvent, "#test", 0, int.MaxValue, 9));
        Assert.True(narrow.SequenceEqual(["  界 ab ", "  cd.  "]));
        Assert.Equal(narrow.Length, presenter.MeasureEventRows(sessionEvent, "#test", 9));

        var wide = CaptureRows(() => presenter.EventRows(sessionEvent, "#test", 0, int.MaxValue, 20));
        Assert.True(wide.SequenceEqual([text]));

        var blank = sessionEvent with
        {
            Text = string.Empty,
            FormattedContent = IrcTextFormatting.Parse(string.Empty)
        };
        var blankRows = CaptureRows(() => presenter.EventRows(blank, "#test", 0, int.MaxValue, 9));
        Assert.True(blankRows.SequenceEqual([string.Empty]));
    }

    private static void TerminalWrappingKeepsWordsIntact()
    {
        var wrapped = TerminalWordWrapper.Wrap(string.Empty, "the word already moves together", 18);
        Assert.Equal(2, wrapped.Count);
        Assert.Equal("the word already", wrapped[0].Text);
        Assert.Equal("moves together", wrapped[1].Text);
        Assert.Equal(wrapped[0].Leading.Length, wrapped[1].Leading.Length);

        var longWord = TerminalWordWrapper.Wrap(string.Empty, "abcdefghijkl", 7);
        Assert.True(longWord.Count > 1);
        Assert.Equal("abcdefghijkl", string.Concat(longWord.Select(line => line.Text)));

        const string emoji = "\U0001F469\u200D\U0001F4BB";
        var unicode = TerminalWordWrapper.Wrap("界", "a" + emoji + "  界e\u0301\r\n\r\n界", width: 5);

        Assert.Equal(5, unicode.Count);
        Assert.Equal(new WrappedTerminalLine("界", "a", 0), unicode[0]);
        Assert.Equal(new WrappedTerminalLine("", emoji, 1), unicode[1]);
        Assert.Equal(new WrappedTerminalLine("", "界e\u0301", 8), unicode[2]);
        Assert.Equal(new WrappedTerminalLine("", "", 13), unicode[3]);
        Assert.Equal(new WrappedTerminalLine("", "界", 15), unicode[4]);
    }

    private static void WrappedUrlsRetainCompleteTarget()
    {
        const string text = "See https://example.test/a/very/long/address?one=two&three=four now";
        var links = TerminalHyperlinkDetector.Find(text);
        Assert.Equal(1, links.Count);
        Assert.Equal("https://example.test/a/very/long/address?one=two&three=four", links[0].Target);

        var wrapped = TerminalWordWrapper.Wrap("[12:34] ", text, 30);
        Assert.True(wrapped.Count > 2);
        Assert.True(wrapped[0].Text.StartsWith("See https://", StringComparison.Ordinal));
        Assert.True(links[0].Length > wrapped[1].Text.Length);
    }

    private static void TranscriptContinuationsBeginAtLeftEdge()
    {
        var wrapped = TerminalWordWrapper.Wrap("[12:34] <nickname> ", "one two three four five six", 30);
        Assert.True(wrapped.Count > 1);
        Assert.Equal("[12:34] <nickname> ", wrapped[0].Leading);
        Assert.Equal(string.Empty, wrapped[1].Leading);
    }

    private static void InfoFieldContinuationsRetainIndentation()
    {
        var wrapped = TerminalWordWrapper.Wrap("| Host  ", "|       ", "abcdefghijklmnopqrstuvwxyz", 19);
        Assert.Equal(3, wrapped.Count);
        Assert.Equal("| Host  ", wrapped[0].Leading);
        Assert.Equal("abcdefghij", wrapped[0].Text);
        Assert.Equal("|       ", wrapped[1].Leading);
        Assert.Equal("klmnopqrst", wrapped[1].Text);
        Assert.Equal("|       ", wrapped[2].Leading);
        Assert.Equal("uvwxyz", wrapped[2].Text);
    }

    private static void WindowCloseBehaviorFollowsBufferKind()
    {
        Assert.Equal(ClientApplication.BufferCloseAction.Refuse,
            ClientApplication.CloseActionFor(BufferKind.Status, joinedChannel: false));
        Assert.Equal(ClientApplication.BufferCloseAction.PartThenClose,
            ClientApplication.CloseActionFor(BufferKind.Channel, joinedChannel: true));
        Assert.Equal(ClientApplication.BufferCloseAction.CloseImmediately,
            ClientApplication.CloseActionFor(BufferKind.Channel, joinedChannel: false));
        Assert.Equal(ClientApplication.BufferCloseAction.CloseImmediately,
            ClientApplication.CloseActionFor(BufferKind.Query, joinedChannel: false));
        Assert.Equal(ClientApplication.BufferCloseAction.CloseImmediately,
            ClientApplication.CloseActionFor(BufferKind.Results, joinedChannel: false));
        Assert.Equal(ClientApplication.BufferCloseAction.CloseImmediately,
            ClientApplication.CloseActionFor(BufferKind.Diagnostics, joinedChannel: false));
    }

    private static void WindowCloseSelectsPreviousNumber()
    {
        Assert.Equal(4, ClientApplication.PreviousBufferNumber(6, [1, 2, 3, 4, 7, 9])!.Value);
        Assert.Equal(1, ClientApplication.PreviousBufferNumber(2, [1, 3, 4])!.Value);
        Assert.True(ClientApplication.PreviousBufferNumber(1, [2, 3]) is null);
    }

    private static void StatusWindowsUseDistinctTargetMarker()
    {
        var network = NetworkSessionId.New();
        Assert.Equal("(status)", ClientApplication.WindowTarget(
            new BufferState(BufferId.New(), network, BufferKind.Status, "irc.example.test")));
        Assert.Equal("#clircs", ClientApplication.WindowTarget(
            new BufferState(BufferId.New(), network, BufferKind.Channel, "#clircs")));
    }

    private static void ThemeOverviewIsConcise()
    {
        var overview = ClientApplication.ThemeOverview(
            "clircs",
            ["white", "clircs", "green", "amber"]);

        Assert.Equal("Theme", overview.Title);
        var fields = overview.Fields!;
        Assert.Equal("clircs", fields.Single(field => field.Label == "Current").Value);
        Assert.Equal(
            "amber, green, white",
            fields.Single(field => field.Label == "Available").Value);
        Assert.Equal("Use: /theme load <name> | /theme reload", overview.Summary!);
        Assert.False(fields.Any(field => field.Label.Contains("color", StringComparison.OrdinalIgnoreCase)));
    }

    private static void LongInputScrollsHorizontally()
    {
        var input = "abcdefghijklmnopqrstuvwxyz";
        var layout = InputLineLayouter.Calculate("[#clircs] ", input, input.Length, 20, 0);
        Assert.Equal("[#clircs] ", layout.Prompt);
        Assert.True(layout.ViewStart > 0);
        Assert.True(layout.Text.Length <= 9);
        Assert.Equal(19, layout.CursorColumn);

        var movedLeft = InputLineLayouter.Calculate("[#clircs] ", input, 3, 20, layout.ViewStart);
        Assert.Equal(3, movedLeft.ViewStart);
        Assert.Equal(10, movedLeft.CursorColumn);
        Assert.False(movedLeft.Text.Contains('\n'));
    }

    private static void UnicodeInputLayoutUsesTerminalColumns()
    {
        const string prompt = "界>";
        const string accented = "e\u0301";
        const string emoji = "\U0001F469\u200D\U0001F4BB";
        const string input = accented + emoji + "界";

        // The accent fits, and the emoji needs both columns.
        var clipped = InputLineLayouter.Calculate(prompt, input, cursor: 1, width: 6, previousViewStart: 0);
        Assert.Equal(accented, clipped.Text);
        Assert.Equal(4, clipped.CursorColumn);
        Assert.Equal(1, clipped.PaddingColumns);

        // The scroll target crosses the emoji, so the viewport starts after it.
        var scrolled = InputLineLayouter.Calculate(
            prompt, input, input.Length, width: 7, previousViewStart: clipped.ViewStart);
        Assert.Equal(accented.Length + emoji.Length, scrolled.ViewStart);
        Assert.Equal("界", scrolled.Text);
        Assert.Equal(5, scrolled.CursorColumn);
        Assert.Equal(1, scrolled.PaddingColumns);

        var classicFit = InputLineLayouter.Calculate(
            prompt, input, accented.Length + emoji.Length, width: 11,
            previousViewStart: 0, widthMode: TerminalWidthMode.ClassicConsole);
        Assert.Equal(new InputLineLayout(prompt, accented + emoji, 0, 10, 0), classicFit);

        var classicScrolled = InputLineLayouter.Calculate(
            prompt, input, input.Length, width: 11,
            previousViewStart: classicFit.ViewStart, widthMode: TerminalWidthMode.ClassicConsole);
        Assert.Equal(
            new InputLineLayout(prompt, emoji + "界", accented.Length, 10, 0), classicScrolled);
    }

    private static void InputRowRepaintShowsCaretAfterPositioning()
    {
        var layout = new InputLineLayout(
            "[status] ", "界e\u0301", ViewStart: 0, CursorColumn: 11, PaddingColumns: 5);

        const string expected =
            "\u001b[?25l\u001b[24;1H" +
            "\u001b[90m[status] \u001b[0m界e\u0301\u001b[K" +
            "\u001b[12G\u001b[?25h";

        Assert.Equal(expected, ConsolePresenter.FormatInputRowRepaint(
            layout, ConsoleColor.DarkGray, viewportRow: 24));
    }

    private static void UnicodeInputKeysPreserveGraphemes()
    {
        const string accented = "e\u0301";
        const string suffix = "\U0001F469";
        const string pasted = "\U0001F468\u200D\U0001F467";
        var presenter = new ConsolePresenter();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var presenterType = typeof(ConsolePresenter);
        var applyKey = presenterType.GetMethod("ApplyKeyUnsafe", flags)!
            .CreateDelegate<Action<ConsoleKeyInfo>>(presenter);
        var input = (StringBuilder)presenterType.GetField("_input", flags)!.GetValue(presenter)!;

        void Press(ConsoleKey key, char character = '\0') =>
            applyKey(new ConsoleKeyInfo(character, key, shift: false, alt: false, control: false));

        void TypeText(string text)
        {
            foreach (var codeUnit in text)
            {
                Press(ConsoleKey.NoName, codeUnit);
            }
        }

        TypeText(accented + suffix);
        Press(ConsoleKey.LeftArrow);
        TypeText(pasted);
        Assert.Equal(accented + pasted + suffix, input.ToString());

        Press(ConsoleKey.LeftArrow);
        Press(ConsoleKey.Delete);
        Assert.Equal(accented + suffix, input.ToString());

        Press(ConsoleKey.Backspace);
        Assert.Equal(suffix, input.ToString());

        Press(ConsoleKey.RightArrow);
        TypeText("!");
        Assert.Equal(suffix + "!", input.ToString());
    }

    private static void InputFormattingShortcutsInsertControlCodes()
    {
        var expected = new[]
        {
            (ConsoleKey.B, InputFormattingControls.Bold),
            (ConsoleKey.K, InputFormattingControls.Color),
            (ConsoleKey.O, InputFormattingControls.Reset),
            (ConsoleKey.R, InputFormattingControls.Reverse),
            (ConsoleKey.I, InputFormattingControls.Italic),
            (ConsoleKey.U, InputFormattingControls.Underline)
        };
        foreach (var (key, control) in expected)
        {
            Assert.True(InputFormattingControls.TryTranslate(
                new ConsoleKeyInfo(control, key, shift: false, alt: false, control: true),
                out var actual));
            Assert.Equal(control, actual);
        }

        var wireText = $"{InputFormattingControls.Bold}bold{InputFormattingControls.Reset} " +
            $"{InputFormattingControls.Color}04red{InputFormattingControls.Color}";
        var displayText = InputFormattingControls.ToDisplayText(wireText);
        Assert.Equal(wireText.Length, displayText.Length);
        Assert.False(displayText.Any(char.IsControl));
        Assert.Equal("bold red", IrcTextFormatting.ToPlainText(wireText));
    }

    private static void WhoAddressesExpandWithViewport()
    {
        var address = "user@" + new string('a', 58) + ".example.test";
        var name = "https://irc.example.test/members/" + new string('n', 48);
        var table = new PresentationTable(
            ["Nick", "Status", "Address", "Server", "Name"],
            [["slakker", "here", address, "irc.example.test", name]],
            KeepAllColumns: true,
            MaximumWidths: [24, 12, PresentationTable.UnboundedWidth, 28, PresentationTable.UnboundedWidth]);

        var narrow = ConsolePresenter.CalculateTableLayout(table, 80);
        var wide = ConsolePresenter.CalculateTableLayout(table, 260);
        Assert.True(narrow.Widths[2] < address.Length);
        Assert.True(narrow.Widths[4] < name.Length);
        Assert.Equal(address.Length, wide.Widths[2]);
        Assert.Equal(name.Length, wide.Widths[4]);
        Assert.True(wide.Widths[2] > narrow.Widths[2]);
        Assert.True(wide.Widths[4] > narrow.Widths[4]);
    }

    private static void ChromeRowsReserveLatestOutput()
    {
        var statusTop = ConsolePresenter.ChromeStatusRow(windowTop: 0, windowHeight: 30, bufferHeight: 30);
        Assert.Equal(28, statusTop);
        Assert.Equal(0, ConsolePresenter.ChromeReservationScrolls(cursorTop: 28, statusTop));
        Assert.Equal(1, ConsolePresenter.ChromeReservationScrolls(cursorTop: 29, statusTop));

        var offsetStatusTop = ConsolePresenter.ChromeStatusRow(windowTop: 100, windowHeight: 30, bufferHeight: 130);
        Assert.Equal(128, offsetStatusTop);
        Assert.Equal(1, ConsolePresenter.ChromeReservationScrolls(cursorTop: 129, offsetStatusTop));
    }

    private static void ExistingChromeRowsAreReused()
    {
        Assert.True(ConsolePresenter.ShouldReserveChromeRows(chromeVisible: false));
        Assert.False(ConsolePresenter.ShouldReserveChromeRows(chromeVisible: true));
    }

    private static void FullRedrawsAreAtomic()
    {
        var presenter = new ConsolePresenter();
        var chrome = new WindowChromeModel(
            new BufferHeaderModel(null, []),
            new StatusBarModel(["(1) EFNet", "status"], []),
            "[status] ");
        using var redrawStarted = new ManualResetEventSlim();
        using var releaseRedraw = new ManualResetEventSlim();
        var original = Console.Out;
        try
        {
            var writer = new StringWriter();
            Console.SetOut(writer);
            Exception? redrawFailure = null;
            var redraw = new Thread(() =>
            {
                try
                {
                    presenter.Redraw(chrome, 2, () =>
                    {
                        presenter.LocalResult("history one");
                        redrawStarted.Set();
                        releaseRedraw.Wait(TimeSpan.FromSeconds(5));
                        presenter.LocalResult("history two");
                    });
                }
                catch (Exception exception)
                {
                    redrawFailure = exception;
                    redrawStarted.Set();
                }
            });
            redraw.Start();

            Assert.True(redrawStarted.Wait(TimeSpan.FromSeconds(5)));
            if (redrawFailure is not null) throw redrawFailure;
            var liveOutput = new Thread(() => presenter.LocalResult("live event"));
            liveOutput.Start();
            Assert.False(liveOutput.Join(TimeSpan.FromMilliseconds(100)));
            releaseRedraw.Set();
            Assert.True(redraw.Join(TimeSpan.FromSeconds(5)));
            Assert.True(liveOutput.Join(TimeSpan.FromSeconds(5)));

            var output = writer.ToString();
            Assert.True(output.IndexOf("history one", StringComparison.Ordinal) <
                output.IndexOf("history two", StringComparison.Ordinal));
            Assert.True(output.IndexOf("history two", StringComparison.Ordinal) <
                output.IndexOf("live event", StringComparison.Ordinal));
        }
        finally
        {
            releaseRedraw.Set();
            Console.SetOut(original);
        }
    }

    private static void TopicHeadersReserveContentRows()
    {
        Assert.Equal(28, ConsolePresenter.ContentRowsForHeight(windowHeight: 30, hasHeader: false));
        Assert.Equal(27, ConsolePresenter.ContentRowsForHeight(windowHeight: 30, hasHeader: true));
        Assert.Equal(1, ConsolePresenter.ContentRowsForHeight(windowHeight: 2, hasHeader: true));
    }

    private static void PreservedTableColumnsDoNotWrap()
    {
        var presenter = new ConsolePresenter();
        var longAddress = new string('a', 180) + "@example.test";
        var sessionEvent = new SessionEvent(
            NetworkSessionId.New(), BufferId.New(), SessionEventKind.Server, string.Empty,
            DateTimeOffset.Now,
            Presentation: new PresentationBlock(
                "CLONES:",
                Table: new PresentationTable(
                    ["Nick", "Address", "Name"],
                    [["slakker", longAddress, "Slakker"]],
                    new HashSet<int> { 1 })));
        var original = Console.Out;
        try
        {
            var writer = new StringWriter();
            Console.SetOut(writer);
            presenter.Event(sessionEvent, "#clircs");
            var rendered = writer.ToString();
            Assert.False(rendered.Contains(longAddress, StringComparison.Ordinal));
            Assert.Equal(presenter.MeasureEventRows(sessionEvent, "#clircs"),
                rendered.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Length);
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    private static void BanmaskStylesAreConsistent()
    {
        var member = new ChannelMemberState("Alice", "~alice", "dialup.example.test");
        (string Name, string Mask)[] styles =
        [
            ("nick", "Alice!*@*"),
            ("host", "*!*@dialup.example.test"),
            ("userhost", "*!~alice@dialup.example.test"),
            ("full", "Alice!~alice@dialup.example.test"),
            ("wildcard", "*!*alice@*.example.test")
        ];
        foreach (var (name, mask) in styles)
        {
            Assert.True(BanmaskFormatter.TryParse(name, out var style));
            Assert.Equal(name, BanmaskFormatter.Name(style));
            Assert.Equal(mask, BanmaskFormatter.Create(member, style));
        }

        Assert.Equal("Alice!*@*", BanmaskFormatter.Create(new ChannelMemberState("Alice"), BanmaskStyle.Nick));
        var address = new ChannelMemberState("Alice", "alice", "192.0.2.7");
        Assert.Equal("*!*alice@192.0.2.7", BanmaskFormatter.Create(address, BanmaskStyle.WildcardHost));
        var ipv6 = new ChannelMemberState("Alice", "alice", "2001:db8::7");
        Assert.Equal("*!*alice@2001:db8::7", BanmaskFormatter.Create(ipv6, BanmaskStyle.WildcardHost));
        var shortHost = new ChannelMemberState("Alice", "alice", "example.test");
        Assert.Equal("*!*alice@example.test", BanmaskFormatter.Create(shortHost, BanmaskStyle.WildcardHost));

        foreach (var retired in new[] { "nick-userhost", "wildcard-host", "domain", "3" })
        {
            Assert.False(BanmaskFormatter.TryParse(retired, out _));
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"clirc-theme-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
