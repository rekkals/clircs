# clircs Scripting Guide

clircs scripting is a deliberately small extension system built on the embedded Jint JavaScript interpreter. An addon can add commands, observe semantic IRC events, write local output to existing or script-created windows, keep private settings, use bounded timers, and contribute small items to the window header.

Scripts extend clircs's behavior. Event handlers observe its normal processing and can add output, but they cannot suppress, rewrite, or reroute the original event.

It is narrower than mIRC scripting, a browser, Node.js, or unrestricted .NET on purpose. Scripts use the `clircs` APIs described here. With the `read` permission, scripts can read text from files your Windows account can access. General filesystem writes, process launching, registry access, raw sockets, unrestricted CLR access, and general Internet access are outside the scripting API.

Read a script before loading it, inspect the permissions it requests, and approve them only when you trust what it does.

## Installing and Managing Scripts

A script is not its own packaged ecosystem. It's a single directory containing a manifest named `clircs-script.json` and a JavaScript entry file:

```text
my-script\
  clircs-script.json
  main.js
```

User-installed scripts go under `scripts` in the clircs data directory. The default location is:

```text
%APPDATA%\clircs\scripts\<script-id>\
```

Run `clircs --config` to find the current data directory. clircs also discovers scripts in a `scripts` directory next to `clircs.exe`. If an executable-adjacent script and a user-installed script have the same ID, the user-installed script takes precedence.

Use `/script list` to find installed scripts and `/script info <id>` to see a script's details, including its full lists of requested and granted permissions.

```text
/script list
/script info <id>
/script load <id>
/script unload <id>
/script reload <id>
/script errors
/script permissions
/script permissions <id>
/script permissions <id> <permission> on|off
```

Successful loads and explicit unloads are remembered immediately. clircs restores remembered scripts at startup, and failed or declined restores do not block the others.

Changing a permission saves the decision immediately and reloads the script if it is loaded. If approval for additional permissions is declined during that reload, the permission change remains saved and the script stays unloaded.

`/script errors` shows the full path and first problem found for each invalid manifest. It also shows up to 20 recent script failures from the current clircs process.

## Manifest

A manifest tells clircs which script it is looking at, which file to execute, and which capabilities the script expects to use.

A complete manifest looks like this:

```json
{
  "schemaVersion": 1,
  "id": "my-script",
  "name": "My Script",
  "version": "1.0.0",
  "entry": "main.js",
  "permissions": [
    "commands",
    "events",
    "timers",
    "output",
    "storage",
    "raw",
    "read",
    "localnetwork",
    "secrets",
    "ui"
  ]
}
```

The fields are:

| Field | Meaning |
| --- | --- |
| `schemaVersion` | Manifest format. The current and only supported value is `1`. |
| `id` | Stable script identity used by commands, permissions, storage, and errors. |
| `name` | Human-readable script name. |
| `version` | Script-supplied version text. |
| `entry` | JavaScript file executed when the script loads. |
| `permissions` | Capabilities requested from the host. |

Script IDs contain 1–64 lowercase letters, digits, dots, underscores, or hyphens and must begin with a letter or digit. The entry point must remain inside the script directory and cannot exceed 256 KiB.

clircs executes one classic JavaScript entry file. It does not expose Node.js, a browser DOM, `require()`, package installation, or JavaScript module loading.

## Permissions

The permissions below must be requested in the manifest and granted before their APIs can be used. Loading fails if the entry file immediately uses a capability whose permission has been revoked.

| Permission | API or capability |
| --- | --- |
| `commands` | Register clircs commands and aliases; with `output`, handle input in script-owned windows. |
| `events` | Observe semantic client and IRC events. |
| `timers` | Create and cancel bounded one-shot timers. |
| `output` | Print local output, look up or create windows, and write styled text to windows. |
| `storage` | Read and write private durable string settings. |
| `raw` | Allow `/raw` through `clircs.run()`. |
| `read` | Read text from any file your Windows account can read, using `clircs.read()` or `/read` through `clircs.run()`. |
| `localnetwork` | Open text WebSockets using URLs with `localhost` or a loopback IP address as the host. |
| `secrets` | Prompt for and store values protected for the current Windows user. |
| `ui` | Contribute constrained items to the window header. |

On first load, clircs displays the script's identity and requested permissions, then asks for one approval in the input bar before executing any script code. Enter `y` or `yes` to approve. Any other response, an empty response, or Escape cancels loading.

Approval is saved across reloads and restarts. Additional requested permissions require another approval; a version change alone does not. Approving new permissions preserves earlier revocations. Declining approval during `/script reload` leaves the existing instance running. A script requesting no permissions loads without an approval prompt.

Use the permission commands to inspect grants or change individual permissions:

```text
/script permissions my-script
/script permissions my-script raw off
/script permissions my-script raw on
```

Normal allowlisted IRC automation commands through `clircs.run()` require no additional permission. The `raw` permission permits `/raw` and its `/quote` alias to send arbitrary IRC protocol commands over the existing network connection.

clircs rejects commands outside the script allowlist. This includes client commands for DCC, filesystem changes, configuration, stored credentials, connection management, and application administration. Allowed requests use the ordinary parser, validation, captured network and window context, and command execution lane. Outgoing IRC traffic uses the ordinary scheduler.

The allowlist includes services commands. These may open native masked password or code prompts as part of normal command handling. Those prompts are separate from the `secrets` API.

For `localnetwork`, clircs checks that the URL uses `ws://` or `wss://` and that its host is `localhost` or a loopback IP address. The client disables proxy use for these connections.

Use `clircs.permissions.has()` to check whether a permission is granted. The example below uses `output` to display the message.

```javascript
if (!clircs.permissions.has("localnetwork")) {
  clircs.print("Grant localnetwork permission first.");
}
```

## A Minimal Script

Here is a complete addon with one command:

Create `%APPDATA%\clircs\scripts\hello\clircs-script.json`:

```json
{
  "schemaVersion": 1,
  "id": "hello",
  "name": "Hello example",
  "version": "1.0.0",
  "entry": "main.js",
  "permissions": ["commands"]
}
```

Create `main.js` in the same directory:

```javascript
clircs.registerCommand(
  "hello",
  ["hi"],
  "Say hello from a script.",
  context => `Hello ${context.args.join(" ") || "there"}!`
);
```

Then load it, approve the requested permission, and use it:

```text
/script load hello
/hello world
```

Edit `main.js` and run `/script reload hello` to load the new source.

## JavaScript API

The global host object is named `clircs`. It is the script's entire doorway into the client.

### Printing Output

```javascript
clircs.print("hello");
```

Requires `output`. Text is prefixed with the script ID when displayed, terminal controls are sanitized, and one call cannot exceed 4,096 characters.

### Writing to Windows

All functions below, including `clircs.style()`, require `output`.

| Function | Behavior |
| --- | --- |
| `clircs.windows.active()` | Returns the currently visible window's ID, or `null` when unavailable. |
| `clircs.windows.list()` | Returns a fresh array of this script's windows as `{ bufferId, name, networkId }` objects. `name` is the logical name supplied to `open()`; `networkId` is `null` for connection-independent windows. |
| `clircs.windows.onInput(windowId, handler)` | Registers or replaces the input handler for a window owned by this script. Pass `null` to remove it. Requires both `commands` and `output`. |
| `clircs.windows.status(networkId = null)` | Returns that connection's status-window ID. Omitted or `null` selects the application's local status window. An unknown connection returns `null`. |
| `clircs.windows.find(name, networkId = null)` | Looks up a complete window name in the specified connection or local scope. Returns its ID or `null`. It does not perform substring or wildcard searches. |
| `clircs.windows.open(name, options = {})` | Creates or reuses a script-owned background window and returns its ID. The supported option is `networkId`; omitted or `null` creates a connection-independent window. |
| `clircs.windows.write(windowId, text, options = {})` | Appends local output to that specific window. Returns `true` when stored, or `false` when the destination is unavailable or the client is shutting down. |
| `clircs.windows.writeBox(windowId, title, fields)` | Appends a native info box to that window. Like `write()`, it returns `true` when stored or `false` when the destination is unavailable or the client is shutting down. |

Window IDs use the same format as `context.bufferId` and `event.bufferId`. Connection IDs come from `context.networkId` or `event.networkId`. Treat these IDs as opaque values.

`active()` reports the window visible when called. For delayed work, capture the intended ID beforehand or use the callback's context ID so switching windows cannot redirect the output.

Script window names contain 1–64 ASCII letters, digits, underscores, or hyphens. A script named `my-script` opening `report` creates `=my-script.report`. Names are scoped by script and connection, and reuse ignores case. Each script may have up to 64 open script-created windows across all scopes.

Opening a window does not select it. Users navigate and close script windows through the ordinary window commands.

```javascript
const report = clircs.windows.open("report");

clircs.windows.write(report, "Report initialized.", { role: "notice" });

clircs.windows.write(report, [
  "State: ",
  clircs.style("highlight", "ready"),
  "."
]);
```

Window writes produce local output. Sending IRC messages continues through `clircs.run()`. Output is stored without an automatic script-ID prefix, and clircs records the originating script internally.

#### Presentation

`text` may be a string or a flat array containing strings and styled text objects. `clircs.style(role, text)` returns a frozen styled piece. Objects may also be supplied directly as `{ text, role }` or `{ text, color }`.

The write options are:

| Option | Meaning |
| --- | --- |
| `role` | Base theme color for the output text. |
| `color` | Fixed console color instead of a theme role. |
| `timestamp` | Optional ISO 8601 timestamp containing UTC `Z` or an explicit offset. Defaults to the current time. |

A style can specify either `role` or `color`. Names are case-insensitive.

Theme roles are `normal`, `dim`, `accent`, `label`, `message`, `highlight`, `action`, `notice`, `join`, `part`, `nick`, `mode`, `warning`, `error`, and `kick`. Roles remain attached to stored text and follow the current theme when history is redrawn. They affect presentation without changing the output's local-event classification.

Fixed colors are `black`, `darkblue`, `darkgreen`, `darkcyan`, `darkred`, `darkmagenta`, `darkyellow`, `gray`, `darkgray`, `blue`, `green`, `cyan`, `red`, `magenta`, `yellow`, and `white`.

Unstyled pieces inherit the write's base style. Each piece has its own IRC formatting state. Embedded IRC colors override that piece's base color. Formatting resets return to its base style.

Output uses ordinary clircs wrapping, paging, resizing, Activity, and terminal-control filtering. One write may contain at most 4,096 characters across all pieces, including formatting codes, and at most 4,096 pieces. Writes to loggable windows use the destination window's logging settings.

To log a connection-scoped script window, switch to it and run `/logging on`. These windows require their own logging rule even when profile logging is enabled. Connection-independent script windows provide scrollback only.

#### Info Boxes

In a command handler, use `context.bufferId` to write the box to the window where the command was issued. Return `undefined` if the box is the entire reply.

```javascript
clircs.windows.writeBox(context.bufferId, "musikcube", [
  { label: "Connection", value: "Connected" },
  { label: "Playback", value: "Paused" }
]);
```

clircs renders fields in array order using the current theme, with native field alignment and wrapping. The title, labels, and values are strings. The title and labels must contain visible text, and values may be empty.

A box can contain up to 4,096 fields and 4,096 characters total across its title, labels, and values, including formatting codes.

#### Lifetime and Failures

Script windows and their history remain available after script unload, fault, and ordinary connection disconnection. Reloading the same script can reuse them. Permanently closing a network session removes its associated script windows. Window history is not persisted across application restarts.

After a user closes a script window, its old ID becomes invalid. A later `open()` can recreate it with a new ID. Writes never fall back to a different window.

Invalid arguments, unknown options, and invalid role, color, or timestamp values raise errors. Opening a window for a connection that no longer exists also raises an error.

Text written through `clircs.windows.write()` is not delivered to `clircs.on()` handlers.

### Window Input

Scripts with both `commands` and `output` can handle plain text submitted in their own windows:

```javascript
const windowId = clircs.windows.open("input");
clircs.windows.onInput(windowId, input => {
  clircs.windows.write(input.bufferId, "You entered: " + input.text);
});
```

The handler receives `{ text, networkId, bufferId }`. The IDs identify the submitted window and its connection; `networkId` is `null` for a connection-independent window. Switching windows cannot redirect the callback or commands it requests through `clircs.run()`. Raw IRC commands still require `raw`.

Text preserves spaces, quotes, and backslashes. Empty submissions are ignored. Whitespace-only submissions reach the handler. A leading `//` becomes a literal `/`. Slash commands continue through ordinary clircs command processing, including `/say`, which retains its channel/query behavior.

Submitted text is not automatically echoed. Use `clircs.windows.write()` when local output is wanted. Returning `null` or `undefined` succeeds silently; `false` reports failure; other values become successful command-result text.

Each window has one input handler, and only its owning script can register or clear it. Registering another handler replaces the previous one, and passing `null` clears it. A script may have at most 64 input handlers.

Closing a window removes its handler. Unloading, faulting, or reloading a script removes that instance's handlers while retaining its windows and history. Register handlers again when loading; `clircs.windows.list()` can rediscover retained windows. A window without an active handler reports an error when text is submitted.

Input callbacks use the same execution limits and failure policy as script command handlers.

### Registering Commands

```javascript
clircs.registerCommand("greet", ["gr"], "Greet somebody.", context => {
  const target = context.args[0] || "everybody";
  return `Hello, ${target}.`;
});
```

Requires `commands`. Arguments are:

1. canonical command name;
2. array of aliases;
3. help summary;
4. command handler;
5. optional help object;
6. optional options object.

The handler receives:

```javascript
{
  name,         // canonical command name
  args,         // array of parsed arguments
  rawArguments, // argument text before tokenization
  networkId,    // stable ID, or null when no network context exists
  bufferId      // stable ID, or null when no window context exists
}
```

Returning `null` or `undefined` succeeds silently. Returning `false` reports command failure. Any other returned value is converted to text and displayed as a successful command result.

Script commands participate in the ordinary command registry, appear in `/help`, and are removed when the script unloads or faults. A script may register at most 64 commands.

#### Argument Parsing

The sixth argument supports `argumentMode`, which defaults to `"tokenized"`. This uses ordinary clircs argument parsing. `rawArguments` contains the argument text with leading separator whitespace removed, retaining its original quotes and spacing within the text.

Use `"text"` when the command accepts a literal text body:

```javascript
clircs.registerCommand(
  "literal", [], "Display literal text.",
  context => context.rawArguments,
  null,
  { argumentMode: "text" }
);
```

Text mode consumes one whitespace separator after the command name and preserves everything afterward, including additional leading spaces, trailing spaces, quotes, and backslashes. `args` contains that entire body as one string, or is empty when no body remains. Aliases use the same argument mode.

The built-in `/raw` and `/quote` commands also use text mode.

#### Command Help

The optional fifth argument supplies usage text, additional fields, and topics for the regular `/help` command. It requires no permission beyond `commands`.

```javascript
clircs.registerCommand("greet", ["gr"], "Greet somebody.", context => {
  const target = context.args[0] || "everybody";
  return `Hello, ${target}.`;
}, {
  usage: "/greet [nick]",
  fields: [
    { label: "Default", value: "Greet everybody when no nickname is supplied." }
  ],
  topics: {
    examples: {
      usage: "",
      description: "Examples of using the greeting command.",
      fields: [
        { label: "Named greeting", value: "/greet Alice" },
        { label: "Default greeting", value: "/greet" },
        { label: "Alias", value: "/gr Alice" }
      ]
    }
  }
});
```

Users can read this help with:

```text
/help greet
/help greet examples
/help gr examples
```

The command summary supplies the root Description field. clircs adds the script ID. Aliases resolve to the same help, and topic lookup ignores case.

The help object supports:

| Property | Meaning |
| --- | --- |
| `usage` | Usage text. Omitted or `null` uses `/<command> [arguments]`; an empty string hides the Usage field. |
| `fields` | Optional array of `{ label, value }` text fields, displayed in the supplied order. |
| `topics` | Optional object mapping topic names to help objects. Each topic requires a nonempty `description` and may provide its own `usage`, `fields`, and `indexLabel`. |

A topic's omitted or `null` usage defaults to `/<command> <topic> [arguments]`. An empty string hides usage for a help-only topic, as in `examples` above.

Set a nonblank `indexLabel` of at most 64 characters to include a topic in the parent command index. clircs shows each indexed topic's label and usage in declaration order and adds the standard help footer. Topics without an index label appear alphabetically under `Topics`.

For a script command named `/music`, this topic adds a `Status` row.

```javascript
const topics = {
  status: {
    indexLabel: "Status",
    usage: "/music status",
    description: "Show connection status and the current track."
  }
};
```

Topics describe the command, but do not add subcommands or validate arguments. The command handler remains responsible for interpreting its arguments.

Help is captured when the command registers. Changing the original JavaScript object afterward does not change the registered help. Reading `/help` does not execute the script's handler. Reloading replaces the help with the new registration; unloading or faulting removes it with the command.

Help limits are:

- 65,536 characters for the complete JSON-serialized help object;
- 64 topics, with names containing 1–64 characters and no whitespace or control characters;
- topic names must be unique when compared without case;
- 32 custom fields on the root help and on each topic;
- 64 characters per field label;
- 4,096 characters per command summary, usage string, topic description, or field value.

Invalid help rejects the command registration. If that error escapes the entry file during loading, the load fails and its earlier registrations are removed.

### Observing Events

```javascript
clircs.on("message", event => {
  clircs.print(`${event.networkId}: ${event.text}`);
});
```

Subscribing to events requires `events`. The example above also uses `output` for `clircs.print()`. Use `"*"` to subscribe to all delivered semantic event kinds. Raw traffic from `/debug` stays in the debug window. Current event names are:

```text
status server message notice action join part nick topic
channelinfo channelsync callerid mode protection error diagnostic
```

Each event contains:

```javascript
{
  kind,              // lowercase semantic event name
  highlighted,       // boolean highlight status
  text,              // safe plain-text representation
  networkId,         // stable network-session ID
  bufferId,          // stable ID of the callback's window
  timestamp,         // ISO 8601 timestamp
  fields,            // event-specific semantic object, or null
  affectedChannels   // array of { channel, bufferId }, or null
}
```

Messages and actions retain their normal event kind when highlighted. `highlighted` is false when `/set highlight` is off or the event is replayed. Foreground highlight copies are not delivered to scripts.

When present, `fields` is an object whose names depend on the event. IRC events commonly provide values such as `nick`, `username`, `host`, `channel`, `actor`, `reason`, `modes`, or request-routing identifiers. Field values are strings or `null`. Check that `fields` and the particular field exist before using them. For chat events, `fields.message` contains the message body when present. A `message` event can also be a local echo. `fields.replay === "true"` marks playback that clircs recognizes.

Scripts with `events` receive decrypted FiSH chat in the usual `message` and `action` events, with the readable body in `fields.message`. Scripts receive that text even when window logging is off.

When a user quits IRC and clircs removes them from one or more tracked channels, scripts receive one `part` event with `fields.event === "quit"`. A quit with no tracked channel membership produces no callback. A nickname change is delivered once as a `nick` event. For both event types, `bufferId` points to the connection's status window and `affectedChannels` lists the affected channel windows, including those where announcements were hidden. A nickname change with no affected channels has an empty array. Ordinary joins and parts use the affected channel's window as their callback context.

Use a channel's `bufferId` from `affectedChannels` with `clircs.windows.write()` to write there. `clircs.run()` uses the callback's context, so name the channel explicitly when a quit or nick handler runs a command that accepts a channel target.

Server notices use the `notice` event kind with `fields.serverNotice` set to `"true"`. For notices outside channels, `fields.outputFamily` is `"snotice"` for server notices and `"notice"` for ordinary user notices. Channel notices retain their channel routing.

Events are delivered after clircs has applied protocol state, routing, and history storage, and handled the event's normal display. Scripts observe semantic events rather than parsing themed terminal output, so changing a theme does not quietly break an addon. Stable IDs distinguish identical channel names on simultaneous connections. Handlers can add notifications or other output while the original event follows clircs's normal behavior.

One script may register at most 256 event handlers.

### Reading Files

`clircs.read(path)` requires `read`. It reads a whole UTF-8 text file synchronously, preserves whitespace and IRC formatting, and throws on failure or if the file exceeds 1 MiB. Relative paths start in the script's manifest folder. `clircs.dataDir` is the read-only path printed by `clircs --config`. The example below assumes `appearance.json` exists there.

```javascript
const settings = JSON.parse(clircs.read(`${clircs.dataDir}/appearance.json`));
```

With `read`, `clircs.run("/read rules.txt")` queues playback in the callback's window. Add `--say` to send the file to a connected channel or query. `/read` resolves relative paths from the `text` folder in the clircs data directory and supports `--lines` for selection and `--delay` for pacing. Only the user can run `/stop`.

### Requesting clircs Commands

```javascript
clircs.run("/notice Nick hello");
clircs.run("/quote VERSION"); // Requires raw.
```

`clircs.run()` queues a slash command and returns `undefined`. Command results and failures appear in the client. The request uses the callback's captured network and window IDs. clircs rejects requests when both IDs are absent, as they are during script initialization and WebSocket callbacks. Individual commands can require a particular destination. Normal allowlisted commands need no additional permission. `/raw` requires `raw`, and `/read` requires `read`.

Despite the name, `clircs.run()` runs a clircs command. It is not a Windows shell command and cannot launch an executable.

### Timers

```javascript
const timerId = clircs.setTimeout(() => clircs.print("done"), 1000);
```

```javascript
clircs.clearTimeout(timerId);
```

Timers require `timers`. The example above also uses `output` for `clircs.print()`. Timers are one-shot and accept delays from 10 milliseconds through 24 hours. A script may have at most 256 active timers. All of its timers are canceled when it unloads or faults.

Timers retain the network and window context in which they were created, including nested timers. If a required destination closes, the command fails visibly.

### Private Storage

```javascript
const value = clircs.storage.get("key", "fallback");
clircs.storage.set("key", "value");
clircs.storage.remove("key");
```

Requires `storage`. Keys and values are strings. The storage API uses a separate JSON file for each script under `script-data` in the clircs data directory.

Keys cannot exceed 128 characters, an individual value cannot exceed 65,536 characters, and one script's complete storage file cannot exceed 1 MiB. Ordinary script storage is plaintext. Use the secrets API for credentials.

### Windows-Protected Secrets

```javascript
if (!clircs.secrets.get("password")) {
  clircs.secrets.prompt("password", "Service password");
}

const password = clircs.secrets.get("password");
clircs.secrets.set("token", "value supplied some other way");
clircs.secrets.remove("password");
```

Requires `secrets`. `prompt()` uses masked terminal input and returns `true` when a value was entered or `false` when the prompt was canceled. Time spent waiting for the user is not charged against the script's execution timeout.

Secret keys contain 1–128 characters, and values cannot exceed 16,384 characters. Values are encrypted with Windows DPAPI for the current Windows user and stored under `script-secrets` in the clircs data directory. Backups contain the encrypted files, but another Windows account cannot decrypt them. Enter the secrets again after restoring under another account.

### Local WebSockets

```javascript
const socketId = clircs.local.websocket.connect(
  "ws://127.0.0.1:7905",
  event => {
    if (event.type === "open") {
      clircs.local.websocket.send(socketId, "hello");
    } else if (event.type === "message") {
      clircs.print(event.data);
    } else if (event.type === "error") {
      clircs.print(event.message);
    } else if (event.type === "close") {
      clircs.print(event.message || "WebSocket closed.");
    }
  }
);
```

Call `close()` later, for example from a disconnect command:

```javascript
clircs.local.websocket.close(socketId);
```

WebSockets require `localnetwork`. The example also uses `output` to print messages. `connect()` returns a socket ID while the connection opens asynchronously. Wait for the `open` callback before sending. Callback event types are `open`, `message`, `error`, and `close`.

Messages are text-only and limited to 1 MiB of UTF-8. Connection attempts time out after five seconds. A script may open up to 16 WebSockets, and clircs closes them when it unloads or faults. Failures from asynchronous sends are recorded in `/script errors`.

### Window-Header Items

```javascript
clircs.ui.setHeader("example", "CPU: 7%", {
  scope: "all",
  priority: 10,
  minimumWidth: 12
});

clircs.ui.clearHeader("example");
```

Requires `ui`. Header IDs contain 1–64 letters, digits, dots, underscores, or hyphens. A script may contribute at most 32 items.

With `scope: "all"`, the item is available in every window. Supply `bufferId` to target a specific window. Without either option, the item uses the current callback's buffer. If there is no callback buffer, the item is global. `priority` is clamped from -1000 through 1000 and `minimumWidth` from 8 through 200.

clircs fits the channel topic and script items into the available width. It may shorten text or omit lower-priority items. A script’s items disappear when it unloads or faults.

## Execution Limits and Failure Isolation

Each script has its own Jint engine. Commands, window input handlers, and callbacks execute one at a time within that script. Jint is configured with these per-execution limits:

- 25,000 JavaScript statements;
- 250 milliseconds of execution time;
- 250 milliseconds per regular expression match;
- recursion depth 64;
- 16 MiB of tracked memory;
- JavaScript arrays no larger than 100,000 elements.

Events and WebSocket callbacks share a queue with a 512-item limit. Queue overflow faults the script. clircs also faults a script immediately for recognized execution-limit failures, or after three consecutive ordinary handler exceptions.

Faulting a script unregisters its commands, cancels its timers, removes its header items, and closes its local WebSockets. Its script windows and their history remain available. Normal IRC processing continues. Inspect failures with:

```text
/script errors
/script list
```

## Example in the Source Tree

[script-demo](examples/script-demo/README.md) demonstrates a registered command, semantic JOIN events, a bounded timer, and private storage. Its README covers setup and commands.

The release ZIPs include this guide.

## Author Checklist

Before distributing a script:

1. Request only the permissions it actually uses.
2. Keep credentials in `clircs.secrets`, never ordinary storage or source code.
3. Check optional permissions with `clircs.permissions.has()` and report a useful instruction.
4. Use stable `networkId` and `bufferId` values instead of assuming names are globally unique.
5. Treat event fields as optional and event-specific.
6. Keep callbacks short; use a timer or local service rather than blocking the client.
7. Handle WebSocket `error` and `close` events.
8. Test load, reload, unload, startup restoration, permission revocation, and service failure.
9. Check `/script errors` for new entries during normal use.
