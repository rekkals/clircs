# clircs Architecture

This is the map of the current clircs development tree: what owns what, how data moves, and where the important boundaries are.

clircs is a traditional IRC client for Windows built on C# and .NET 10. Its main architectural rule is this: protocol state must remain authoritative and independent from whatever happens to be visible in the terminal. A JOIN still updates the channel's nicklist when its announcement is hidden.

## Project Structure

There are five production projects and one test project. `Clircs.Console` produces the executable. Here's the map:

| Project | Owns | Must not own |
| --- | --- | --- |
| `Clircs.Core` | IRC framing/parsing, connection/session logic, state, commands, protection models, DCC models | Windows console drawing, concrete sockets, files, JavaScript |
| `Clircs.Transport` | Concrete TCP/TLS and DCC socket transports | IRC presentation, application routing, persistent policy |
| `Clircs.Infrastructure` | Durable files, network profiles, user directories, certificate pins, Windows-protected credentials | Live connections and terminal state |
| `Clircs.Scripting` | Sandboxed JavaScript lifecycle and capability enforcement | Unrestricted CLR, filesystem, process, or network access |
| `Clircs.Console` | Startup, composition, commands, live-session coordination, routing, logging, windows, input, rendering | Reimplementing the IRC parser or transport |
| `Clircs.Core.Tests` | Executable unit, transcript, integration, security, and regression suite | Production behavior |

The dependency direction is:

```mermaid
flowchart TD
    Console[Clircs.Console] --> Core[Clircs.Core]
    Console --> Transport[Clircs.Transport]
    Console --> Infrastructure[Clircs.Infrastructure]
    Console --> Scripting[Clircs.Scripting]
    Transport --> Core
    Infrastructure --> Core
    Scripting --> Core
    Scripting --> Infrastructure
    Tests[Clircs.Core.Tests] --> Console
    Tests --> Core
    Tests --> Transport
    Tests --> Infrastructure
    Tests --> Scripting
```

`Clircs.Console` is both the composition root and the terminal application. Somebody has to put the whole thing together, so it references every other production project. The lower projects do not get to reach back up and make the terminal application their dependency.

## One Incoming PRIVMSG, End to End

Following one incoming message is the most useful way to understand the whole thing without first reading every class in the repository:

```mermaid
flowchart LR
    Socket[TCP or TLS socket]
    Transport[TcpIrcTransport]
    Connection[IrcClientConnection]
    Framer[IrcLineFramer]
    Parser[IrcMessageParser]
    Session[IrcNetworkSession]
    Processor[IrcSessionProcessor]
    State[NetworkSessionState]
    Event[SessionEvent]
    Pump[InboundSessionEventPump]
    Application[ClientApplication event routing]
    History[Window history]
    Native[Presenter / logger]
    Scripts[Script callbacks]

    Socket --> Transport --> Connection --> Framer --> Parser --> Session --> Processor
    Processor --> State
    Processor --> Event --> Pump --> Application
    Application --> History
    Application --> Native
    Application --> Scripts
```

### 1. Socket and TLS

`TcpIrcTransportFactory` in `Clircs.Transport` resolves and opens the TCP connection. For TLS endpoints it wraps the network stream in `SslStream`, supplies an optional client certificate for SASL EXTERNAL, and delegates server-certificate decisions to `ITlsCertificatePolicy`.

The concrete transport implements `IIrcTransport`, the small socket boundary defined in `Clircs.Core`. Core networking therefore knows how to read, write, close, and describe a connection. It does not need to care how Windows opened it.

### 2. Bytes Become an IRC Message

`IrcClientConnection.ReceiveLoopAsync` reads chunks into a 16 KiB working buffer. `IrcLineFramer` turns arbitrary TCP chunks into complete IRC payloads and enforces the 8,701-byte inbound payload limit. `IrcTextEncoding` decodes a line, then `IrcMessageParser` creates an immutable `IrcMessage` containing tags, prefix, command, and parameters.

`IrcClientConnection` owns connection-level protocol behavior:

- connection and registration states;
- `PASS`, `NICK`, and `USER` registration;
- IRCv3 `CAP` negotiation on every connection, automatically requesting `multi-prefix`, `echo-message`, `message-tags`, and `server-time`, plus configured SASL support when advertised;
- SASL PLAIN and EXTERNAL exchanges;
- immediate `PING`/`PONG` handling;
- nickname fallback during registration;
- decoded IRC line tracing for the debug window;
- the per-connection outbound scheduler.

It does **not** own channel membership, WHOIS aggregation, window selection, or terminal output.

### 3. The Network Session Applies IRC Meaning

`IrcNetworkSession` wraps one `IrcClientConnection`, one `NetworkSessionState`, and one `IrcSessionProcessor`. It is the public live-network boundary used by the application.

Incoming messages are processed serially in wire order. Before calling the processor, the session checks for duplicate self-echoes, handles CTCP replies, and selects the timestamp using a valid `time` tag when `server-time` is enabled. It raises the resulting events before follow-up work such as signaling registration completion or scheduling synchronization.

`IrcSessionProcessor.Process` applies the message to authoritative IRC state and emits zero or more `SessionEvent` records. Large numeric families are separated into focused collaborators:

- `IdentityQueryResponseProcessor` owns WHO, WHOIS, and WHOWAS correlation and aggregation;
- `NetworkQueryResponseProcessor` owns network-level result families such as LINKS, LIST, and some STATS replies;
- `ChannelListResponseProcessor` owns channel list modes such as `b`, `e`, `I`, and `q`;
- `ChannelQueryRequestTracker` correlates manual `NAMES`, `TOPIC`, and `MODE` requests and their follow-up numerics.

The main processor still owns ordinary IRC events such as PRIVMSG, NOTICE, JOIN, PART, QUIT, NICK, TOPIC, MODE, NAMES, MOTD, and `005` feature updates.

### 4. State Changes Before Display

`NetworkSessionState` is the authoritative state for one live network. It owns:

- the stable `NetworkSessionId`;
- network display and advertised identities;
- the current IRC case mapping;
- status, channel, query, result, debug, and DCC buffer identities;
- `ChannelState` instances;
- user modes, TLS/bouncer metadata, and other synchronized session facts.

Each `ChannelState` owns its topic, channel modes, synchronized list modes, and `ChannelMemberState` collection. Dictionaries use the server's negotiated IRC case mapping rather than ordinary .NET case-insensitive comparison. If `005 CASEMAPPING` changes, state is deliberately reindexed and rejects ambiguous merges.

The terminal is never the source of these facts. It gets to display them; it does not get to invent them.

### 5. Typed Events Cross Into the Application

`SessionEvent` is the principal border crossing between protocol/session code and the application. It carries:

- `NetworkSessionId` and `BufferId`;
- a semantic `SessionEventKind`;
- plain safe text and timestamp;
- semantic fields used for routing and automation;
- optional `PresentationBlock` data for tables, grids, and labeled information;
- optional parsed IRC formatting.

`SessionEventBuilder` sanitizes remote terminal controls while preserving supported IRC text formatting as data. Remote text is not written directly to the Windows console.

`IrcNetworkSession.EventRaised` sends the event to `ClientApplication.QueueInboundSessionEvent`. The bounded `InboundSessionEventPump` lets the socket return to reading without waiting for console drawing, preserves event order, and delivers events to the application in batches.

### 6. Application Routing and Side Effects

`ClientApplication.DispatchSessionEvent` is the application pipeline. In order, it can:

1. reject an event hidden by personal protection;
2. record away messages;
3. evaluate personal and channel protection;
4. process DCC negotiation events;
5. normalize highlights and join/cycle state;
6. resolve pending request and configured output routes;
7. store the event in the destination window history and record unread activity when applicable;
8. enqueue semantic logging;
9. draw it when its window is active and at the live bottom;
10. publish the semantic event to scripts;
11. update window lifecycle and chrome, and handle highlight echoes.

Hidden channel announcements can still reach scripts while skipping window history, unread activity, display, and normal logging.

Protection evaluates semantic evidence rather than rendered strings, and logging records the routed semantic event rather than scraping console cells.

The executable `SessionEventDispatchStages` list makes that ordering contract inspectable and testable. A small dispatch context carries the current event and facts derived by earlier stages through six named phases: admission and away state, protection and DCC, output routing, history storage, event delivery, and window completion. A stage can stop delivery explicitly when an event is ignored, suppressed by routing, or cannot be stored. The phase methods remain on `ClientApplication` because they coordinate application-owned services; there is deliberately no interface or class hierarchy for stages that have only one implementation. Building a miniature framework just to make six methods look more architectural would not make them better.

### 7. History and Presentation

`WindowStateRegistry` owns and internally synchronizes terminal-only state keyed by `BufferId`: current window number, unread categories, scroll offset, and `WindowEventHistory`. It also owns the currently active session and buffer selection. Callers receive immutable history and chrome snapshots; the live ring buffer never escapes its owner.

`WindowEventHistory` is ring storage. Appending new events and removing the oldest events from the front are constant-time operations. `ScrollbackRetention` keeps the newest 5,000 events per window and normally no more than 100,000 across the application, protecting at least 500 events per window during global trimming. Explicit emergency limits of 250,000 events per window and 500,000 across the application remain as final resource boundaries. Those emergency limits are deliberately large, but they are still limits; an IRC client does not get infinite memory just because scrollback is useful.

`ViewportHistory` selects only the event rows required for the current viewport. At the live bottom of a window it walks backward only far enough to fill the screen; explicit scrollback navigation may calculate the complete rendered row count so it can clamp offsets correctly.

`ConsolePresenter` is the only component that performs terminal drawing and input editing. It owns:

- full-screen console entry and restoration;
- input, cursor movement, completion, and per-window command history;
- IRC formatting mapped onto the Windows console palette;
- tables, grids, information boxes, wrapping, and hyperlinks;
- buffer headers, status bar, prompt, and redraw coordination;
- resize and scroll rendering;
- batching so a burst does not redraw terminal chrome for every event.

The presenter receives semantic events and immutable chrome models. It does not query the IRC socket or decide channel state.

## Outbound Commands

Interactive input travels in the opposite direction. Nothing teleports from the prompt to the socket:

```mermaid
flowchart LR
    Input[ConsolePresenter.ReadLine]
    Parse[CommandRegistry.Parse]
    Lane[CommandExecutionCoordinator]
    Registry[CommandRegistry dispatch]
    Handler[ClientApplication command handler]
    Chat[SubmitChatInputAsync]
    Session[IrcNetworkSession]
    Builder[IrcLineBuilder]
    Queue[IrcOutboundScheduler]
    Transport[IIrcTransport]

    Input --> Parse --> Lane
    Lane -->|Slash command| Registry --> Handler
    Lane -->|Plain chat| Chat
    Handler -->|IRC sends| Session
    Chat -->|IRC sends| Session
    Session --> Builder --> Queue --> Transport
```

`CommandRegistry.Parse` uses `CommandLineParser` to distinguish slash commands from chat text. Each command definition tells the parser whether to tokenize its arguments or preserve the argument text.

`ClientApplication` captures the originating `NetworkSessionId` and `BufferId`. `CommandExecutionCoordinator` serializes execution and makes that context available to handlers. Use the captured context when a command needs its originating network or window. A handler can also queue background work and return, as `/read` does for the originating window.

`ClientApplication.CommandCatalog.cs` registers canonical command names, aliases, help, and handlers. Handlers are grouped by domain:

| File | Main responsibility |
| --- | --- |
| `ClientApplication.Commands.Network.cs` | server, network profiles, connection control, windows, autojoin |
| `ClientApplication.Commands.Channel.cs` | joins, modes, topics, bans, channel operations |
| `ClientApplication.Commands.MessagingAndDcc.cs` | messages, notices, CTCP, DCC commands and presentation |
| `ClientApplication.Commands.UsersAndProtection.cs` | user directories, mass operations, channel/personal protection |
| `ClientApplication.Commands.QueriesAndSettings.cs` | WHO/WHOIS, LIST/LINKS/MOTD, settings, themes, scripts, debug |

Handlers validate application context, update request-routing state when needed, and call `IrcNetworkSession`. They never write directly to the socket.

`IrcLineBuilder` validates IRC structure, the 15-parameter limit, and the 510-byte outbound payload limit. `IrcOutboundScheduler` uses bounded priority queues and a single writer per connection. It paces ordinary traffic when `floodcontrol` is on. Critical traffic such as `PONG` and registration uses a separate bounded queue and bypasses pacing. User commands, automation, protection, and scripts share this outbound path for IRC sends.

## Live Sessions Versus Saved Networks

Three concepts that sound like they might be the same thing are deliberately different. Blurring them together used to be expensive:

- `NetworkProfile` is persistent configuration for a logical network, including its server endpoints and optional identity overrides.
- `IrcNetworkSession` is the IRC protocol/state object for one live or reconnectable connection.
- `LiveNetworkSession` is application runtime metadata around that session: saved-profile association, connection route, reconnect cancellation, notify state, join attempts, and owned background work.

`LiveNetworkSessionRegistry` is the sole collection owner for those application runtimes. This avoids the former failure mode of keeping related session facts in parallel dictionaries that could drift apart.

Saved-profile association is explicit. A manual connection remains profileless instead of acquiring profile-owned behavior because its endpoint or server-advertised network name happens to resemble a saved profile.

Stable typed IDs are used instead of display strings:

- `NetworkProfileId` identifies the saved profile independently of its display name;
- `NetworkSessionId` identifies a live session across reconnects and distinguishes simultaneous sessions, even on the same network;
- `BufferId` distinguishes windows even when two networks contain the same channel name;
- `UserRecordId` identifies a saved userlist entry.

Human-readable names are presentation and lookup data, not global identity.

## Reply Routing

Many IRC commands produce several numerics later. Meanwhile, the user is entirely capable of changing windows before those replies arrive.

Reply correlation is divided across the protocol and application ownership boundary. `ChannelQueryRequestTracker` lives with `IrcSessionProcessor` and correlates manual NAMES, TOPIC, and MODE requests—including their immediate follow-up numerics—with request IDs. `OutputRoutingCoordinator` stores the destination `BufferId` for each temporary route.

It uses two forms of temporary routing:

- family routes with one destination per session and reply family;
- request-ID routes for overlapping requests such as WHO, WHOIS, and channel queries.

Processors attach `outputFamily`, `outputRequestId`, `outputEnd`, and, when necessary, `outputFollowUp` semantics to events. The application resolves those fields to a `BufferId` and removes temporary routes when the response completes. A narrowly scoped follow-up route may survive long enough to capture the immediately following related numeric.

For tracked requests, the application selects the destination when the request is issued. Unsolicited events with configurable output use the setting in effect when they are routed. With `notice.output` set to `active`, a private notice goes to the foreground window if it belongs to the receiving session, or to that session’s status window otherwise.

## `ClientApplication` and Its Partial Files

`ClientApplication` wires together and coordinates the running IRC client. `Program.cs` handles process startup, acquires the data-directory lease, and applies a requested restore after `ClientApplication` is disposed. The partial files group application code by responsibility.

| File | Responsibility |
| --- | --- |
| `ClientApplication.cs` | construction, settings load, main input loop, shutdown, local command-result storage |
| `ClientApplication.Startup.cs` | starts connections requested by `--server` or `--profile` |
| `ClientApplication.SessionLifecycle.cs` | connect, registration, reconnect, autojoin, notify/MONITOR, synchronization, live-session cleanup |
| `ClientApplication.EventRouting.cs` | inbound application pipeline, response routing, logging, window delivery |
| `ClientApplication.Windowing.cs` | active-window selection, viewport, header, prompt, status bar |
| `ClientApplication.ScriptWindows.cs` | script-window lookup, creation, output, and input |
| `ClientApplication.ProtectionRuntime.cs` | protection evidence, exemptions, actions, audit events |
| `ClientApplication.DccRuntime.cs` | DCC negotiation, SDCC peer verification, and shared DCC runtime helpers |
| `ClientApplication.CommandCatalog.cs` | command registration and help metadata |
| `ClientApplication.Commands.*.cs` | command handlers grouped by domain |
| `ClientApplication.Utilities.cs` | small application-level helpers shared across those parts |

These are one C# class, not separate services pretending to be independent. The partial files are organization, not architectural boundaries. Shared invariants therefore remain visible, while large domains with real resource ownership have dedicated coordinators.

When new code makes `ClientApplication` acquire another durable collection, socket lifecycle, timer family, or state machine, that is a signal to create or extend an owning component rather than add another parallel dictionary.

## Concurrency and Resource Ownership

`async` is not a resource-ownership strategy. clircs uses several explicit serialized lanes rather than allowing arbitrary tasks to mutate shared state:

| Lane/owner | Guarantee |
| --- | --- |
| `IrcClientConnection.ReceiveLoopAsync` | One ordered inbound protocol stream per connection |
| `IrcOutboundScheduler` | One writer per IRC connection, with pacing when `floodcontrol` is on |
| `InboundSessionEventPump` | Ordered, batched transfer from sessions to the application |
| `SerializedEventDispatcher` | Serializes concurrent callers and allows nested dispatch on the same thread |
| `CommandExecutionCoordinator` | One interactive/script command executes at a time with captured context |
| `SessionWorkTracker` | Background work is owned, cancellable, reportable, and awaited during shutdown |
| `DccCoordinator` | Request resources and tasks are associated with one DCC request ID |
| `ScriptInstance` callback queue | Each script receives serialized, bounded callbacks |
| `EventLogWriter` | One bounded asynchronous logging worker |

These are hard failure boundaries, not performance goals:

- 8,701-byte inbound IRC payloads;
- 512 bytes per outbound IRC line, including CRLF, and at most 15 parameters per line;
- 512 ordinary and 32 critical pending outbound IRC operations per connection;
- 100,000 pending inbound application events;
- 100,000 pending semantic log entries;
- 4,096-byte DCC CHAT lines;
- 8 pending incoming DCC offers per sender and 64 per connection;
- 250,000 history events per window and 500,000 application-wide;
- bounded automatic query creation, script callbacks, timers, registered commands, headers, and WebSockets.

At the large inbound/log/history emergency boundaries, clircs disconnects the producing network and reports the reason. Silently losing traffic while pretending that the connection remains trustworthy would be worse.

Mutable collections are synchronized by their domain owners. `WindowStateRegistry` owns terminal-window state, `ChannelSynchronizationCoordinator` owns automatic WHO and clone-scan correlation, and `SessionTransientState` owns timed bans, autojoin admission, and away acknowledgements. Existing owners such as `ChannelState`, `LiveNetworkSessionRegistry`, `OutputRoutingCoordinator`, `DccCoordinator`, and the persistent stores likewise protect their own data.

`ClientApplication` uses `_windowTransactionGate` to keep buffer and window state consistent across operations that need both. Some lookups, including script window lookup, take the same gate. Viewport redraw measures rows from a history snapshot.

## DCC Subsystem

DCC begins as IRC CTCP negotiation and then becomes its own separate transport system after endpoints are agreed.

`DccOfferParser` and `DccResumeParser` convert untrusted CTCP payloads into typed offers and resume controls. `DccRequestRegistry` owns request IDs and legal state transitions. `ClientApplication.RouteDccProtocolEvent` correlates incoming negotiation with the correct IRC network and request.

`DccCoordinator` owns application-side runtime resources for each request:

- expiration timers;
- active or passive listeners;
- pending connectors;
- live CHAT sessions and their buffers;
- SEND source/receive state;
- active transfer progress;
- resume state;
- request-owned background tasks.

Concrete DCC sockets and TLS live in `Clircs.Transport`. File receive/send transports stream data rather than loading complete files into memory. `DccDownloadStore` owns safe download naming and collision avoidance. It keeps partial downloads and resume metadata in `.clircs-partials` under the download directory. Resume matches the offered filename, expected size, network and peer identity, and security mode. Authenticated SSEND uses the saved profile and user record IDs for that identity.

DCC requests retain their originating `NetworkSessionId`; nickname alone is never sufficient identity. An IRC disconnect invalidates pending and connecting DCC requests. Closing the session also closes established DCC chats and cancels its transfers.

File offers and outcomes use the output destination saved for the request. Incoming offer alerts stay on the originating network. Live progress appears only in `=dcc` with `dcc.output` set to `window`.

SCHAT and SSEND default to encryption with peer authentication disabled. With `auth.schat` or `auth.ssend` enabled for the corresponding operation, clircs presents its configured certificate and requires the peer’s certificate. The peer’s IRC hostmask must resolve to a unique best userlist match with global `+s` on the originating saved profile. A matching remembered SHA-256 fingerprint is accepted automatically. For a new or changed certificate, the user can accept once, remember it, or reject it. This trust policy applies only to DCC TLS.

## User Directories and Protection

`UserDirectoryStore` saves user records and bans by `NetworkProfileId`. `NetworkUserDirectory` finds the best hostmask match using IRC case mapping, and `UserRecord` combines global and channel flags. When clircs has op, it enforces saved bans in their configured channels and kicks matching members when a ban is added or when they join.

Manual connections intentionally do not borrow a user directory or protection scope by guessing which saved profile looks close enough. Profile-scoped user and protection management requires an actual saved-profile association. On a connection without a saved profile, `/ignore` entries last for that session.

`UserAndChannelPolicyCoordinator` owns the mutable runtime shared by user automation and protection:

- cached network user directories;
- protection counters;
- temporary personal ignores;
- action cooldowns and reservations;
- per-channel automation gates.

`ClientApplication.ProtectionRuntime.cs` translates `SessionEvent` semantics into evidence, applies scoped settings and userlist exemptions, and schedules actions through the ordinary session outbound scheduler. Protection does not parse rendered lines and does not get a direct socket bypass.

Before sending a queued action against a member, join policy and channel protection recheck the original member and address, the channel, clircs’s op status, and any userlist used for the decision. Protection actions also recheck their settings. A kickban checks again before the kick, so a ban can be sent and the kick skipped if conditions change.

## Persistence and Secrets

`Clircs.Infrastructure` owns persistent network profiles, network credentials, user directories, and certificate pins. Console-level stores own appearance, logging rules, protection settings, away messages, themes, and backups because those formats are application/UI policy.

Small state files use `DurableFileWriter`: write a unique temporary file, flush it, then atomically replace/move the destination while optionally retaining `.bak`. A process-wide reader/writer boundary lets `/backup` obtain a coherent snapshot rather than racing active commits.

Startup acquires an exclusive data-directory lease and recovers any interrupted restore before opening the application. A requested restore replaces the current user data after `ClientApplication` is disposed, while the same lease is still held.

Saved server passwords, SASL secrets, script secrets, and the local SDCC certificate bundle use Windows DPAPI scoped to the current Windows user. Restoring under a different Windows account or installation may require re-entering credentials or re-importing the SDCC certificate.

IRC server TLS validation is strict by default. `TlsCertificatePromptPolicy` can offer a one-time exception or pin an exact certificate to a host and port. A certificate outside its validity period can only be accepted once.

The debug window shows decoded IRC lines with control characters escaped. Those lines can contain passwords or reversible SASL PLAIN payloads. An existing profile-wide logging rule can record them when the debug window is open.

## Scripting Boundary

`ScriptManager` discovers manifests, owns load/unload/reload, persists desired load state and grants, and publishes semantic `SessionEvent` objects to loaded scripts. Each `ScriptInstance` owns a Jint engine and a serialized bounded callback queue.

Scripts may register commands, observe scoped events, store private data, use Windows-protected secrets, create bounded timers, contribute constrained header items, and request allowlisted IRC operations. The `raw` permission allows `/raw` through `clircs.run()`. CLR access, process launch, registry access, and raw sockets are outside the script API. With `localnetwork`, the WebSocket API accepts URLs for `localhost` or a loopback IP address.

The `read` permission lets a script read text from any file the Windows account can read. `clircs.read(path)` reads UTF-8 synchronously, resolves relative paths from the manifest folder, and throws on failure or files over 1 MiB. The same permission allows `/read` through `clircs.run()`, including `--say`. Scripts can't call `/stop`.

Script commands return through the same command execution lane. Script IRC actions return through `IrcNetworkSession` and the same outbound scheduler as built-in behavior.

## Event Data and Presentation

Ordinary events have semantic kinds and fields. Structured output uses `PresentationBlock`, `PresentationField`, and `PresentationTable`. Those structures preserve complete underlying values and optional IRC formatting; `ConsolePresenter` decides how much fits the current width.

This distinction matters for resize behavior, clickable URLs, logging, and themes. Terminal width is temporary; throwing away the underlying value is not. Do not pre-truncate domain values merely to make one terminal width look tidy. Preserve the complete value and express layout constraints in presentation metadata.

`SessionEvent.Fields` remains a flexible integration seam used by protocol processors, routing, protection, DCC, logging, and scripts. When adding a field:

1. give it a stable domain name;
2. sanitize any remote value before it crosses into application code;
3. review every consumer and add a focused test when existing coverage and live checks would miss a specific failure;
4. prefer a typed property or typed interpretation when several components depend on the same invariant.

`SessionEventPresentation` is an example of consolidating commonly consumed field semantics instead of repeatedly decoding strings throughout the renderer.

## Tests

The test project is an executable that registers named synchronous and asynchronous cases with `TestSuite`. The runner reports passes, skips, and failures, with a stack trace for each failure.

The suite covers several levels:

- parser, framing, encoding, and case-mapping units;
- transcript-driven session/state behavior;
- real loopback TCP registration and multi-session isolation;
- SASL and TLS policy;
- DCC negotiation, active and passive transfers, resume, and SDCC certificate authentication;
- command parsing and orchestration;
- output routing and presentation semantics;
- terminal measurement, scrolling, resize, wrapping, control sanitization, and hyperlink behavior;
- persistence damage/failure behavior and Windows-protected secrets;
- scripting permissions and resource limits;
- protection, flood resilience, and emergency boundaries.

Run the normal verification from the repository root:

```powershell
dotnet build clircs.sln -c Release
dotnet run --project tests/Clircs.Core.Tests/Clircs.Core.Tests.csproj -c Release
```

Some TLS tests skip when Schannel cannot access the per-user test key store. Run the suite from a normal Windows user session to exercise those cases.

## Where to Make Common Changes

| Change | Start here | Usually also inspect |
| --- | --- | --- |
| Add or format an IRC numeric | matching response processor or `IrcSessionProcessor` | `SessionEventBuilder`, routing tests, presentation tests |
| Add a slash command | `ClientApplication.CommandCatalog.cs` and the appropriate `Commands.*.cs` | `CommandRegistry`, help tests |
| Change channel/user state | `NetworkSessionState`, `ChannelState`, `ChannelMemberState` | session processor and transcript tests |
| Change status bar/header/prompt | `ClientApplication.Windowing.cs` | `ConsolePresenter`, `TerminalTheme`, theme tests |
| Change event appearance | `ConsolePresenter` and `SessionEventPresentation` | presentation/theme tests |
| Add saved network behavior | `NetworkProfile` and `NetworkProfileStore` | credentials, serialization, session lifecycle |
| Change IRC server certificate validation | `TcpIrcTransportFactory` and `TlsCertificatePromptPolicy` | `TrustedCertificateStore`, TLS tests |
| Change DCC negotiation | DCC parsers/models and `ClientApplication.DccRuntime.cs` | `DccCoordinator`, transport and DCC tests |
| Change SDCC peer authentication | `ClientApplication.DccRuntime.cs` | `TlsDccTransportConnection`, `SdccLocalCertificateStore`, DCC tests |
| Change protection/userlist behavior | `UserAndChannelPolicyCoordinator` and protection runtime | stores, role/mask matching, protection tests |
| Add script API surface | scripting contracts and `ScriptInstance` | permissions, limits, script tests |
| Change history/scrolling | `WindowStateRegistry`, `WindowEventHistory`, `ViewportHistory` | presenter measurement and flood tests |

## Architectural Rules for Contributors

1. **Use IDs to identify profiles, sessions, buffers, DCC requests, and user records.** Keep the originating session and buffer IDs with delayed work. Use the server’s IRC case mapping when comparing IRC names.
2. **Do not write IRC bytes directly from commands, scripts, DCC negotiation, or protection.** Use the owning session and scheduler.
3. **Do not derive protocol state from terminal output.** Update core state first, then emit semantic events.
4. **Do not send remote control characters directly to the console.** Preserve supported IRC formatting as parsed data and sanitize terminal controls.
5. **Do not create unowned background tasks.** Attach them to `SessionWorkTracker`, `DccCoordinator`, a script instance, or another explicit lifecycle owner.
6. **Bound queues and collections fed by remote input.** Define what happens at capacity and test that behavior.
7. **Do not keep related mutable session facts in parallel dictionaries.** Put them in the object that owns that lifecycle.
8. **Do not pre-truncate semantic values for the current terminal width.** Let presentation choose visible width and recover the full value after resize.
9. **Do not silently swallow invalid persistent state.** Preserve damaged files, report the failure, and avoid replacing them with defaults without evidence.
10. **Do not grant scripts a shortcut around application authorization or validation.** Script operations pass through the same domain boundaries as built-in commands.

## A Practical Reading Order

Start here to trace an incoming IRC line and an outgoing command through the client.

1. `Program.cs`
2. `ClientApplication.cs` constructor, `RunAsync`, and `ExecuteInputAsync`
3. `ClientApplication.SessionLifecycle.cs` session creation
4. `IrcClientConnection.cs` receive and send paths
5. `IrcNetworkSession.cs` message handling
6. `IrcSessionProcessor.cs` plus the response-family processors
7. `NetworkSessionState.cs` and `ChannelState.cs`
8. `SessionEvent.cs` and `PresentationBlock.cs`
9. `ClientApplication.EventRouting.cs`
10. `WindowStateRegistry.cs`, `ViewportHistory.cs`, and `ClientApplication.Windowing.cs`
11. `ConsolePresenter.cs`
12. One domain of interest: commands, DCC, protection/userlists, persistence, or scripting

At that point, an incoming IRC line and an outgoing user command should both be traceable without treating `ClientApplication` or `ConsolePresenter` as PFM.
