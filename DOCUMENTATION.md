# Documentación de clircs

Hey! This is the (much) longer reference. If all you want to do is get shit running, start with the [README](README.md). Or hell, just launch the client and use `/help`. Also, `/help <command>`. It's pretty easy.

## Installation

clircs runs on 64-bit Windows 10 and 11. The v0.9.3 packaged release comes as a ZIP in two versions: one with .NET 10 included and one that uses the .NET 10 Runtime already installed on your computer. If you're building clircs from source, you'll need the SDK instead.

### Get the Precompiled Package

Choose whichever package makes sense for you:

- **Self-contained:** Big download, with .NET 10 included. Nothing else needs to be installed. If you don't know which package you need, it's this one.
- **Framework-dependent:** The smaller download. If it's not already installed, grab the [.NET 10 Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) for Windows x64 and install that first. You don't need the full Desktop Runtime or the SDK.

Extract all of the ZIP's contents wherever you want and run `clircs.exe`.

That's it.

There is no installer for v0.9.3. Extracting the ZIP **is** the installation.

Except for the part about Windows ShitScreen potentially whining about it being an unknown publisher. If it says that, click More Info, then Run Anyway. Also, it may refuse to run it at all. If it does, do not, under any circumstances, disable SmartScreen system-wide on your machine. Just build it from source ... and then hope Windows will let you run **that**.

### Build From Source

Get the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) first. You can't just install the Runtime.

Go to the [0.9.3 release page](https://github.com/rekkals/clircs/releases/tag/v0.9.3) and download **Source code (zip)**. Extract that, get the folder with `clircs.sln` open in PowerShell and run:

```
dotnet build clircs.sln -c Release
dotnet run --project src/Clircs.Console/Clircs.Console.csproj -c Release --no-build
```

If you're passionate about using software that doesn't work quite right, you're welcome to clone whatever's sitting in the repo **right this second** and give that a whirl:

```
git clone https://github.com/rekkals/clircs.git
cd clircs
dotnet build clircs.sln -c Release
dotnet run --project src/Clircs.Console/Clircs.Console.csproj -c Release --no-build
```

## Data and Configuration

User data is stored under the clircs directory in the current Windows roaming application-data folder. Use `/config` to display the exact folder. Only one clircs instance can use a data directory at a time.

Use `/set` to inspect or change client settings. Use `/help set` to see a list of settings and `/help set <setting>` for an explanation of that setting. For settings with an optional value, use `/set <setting>` to see its current value.

Use `/network` to inspect live network sessions and saved profiles. Network-specific stuff like servers, autojoin channels, user modes, and SASL settings belong to profiles instead of individual server addresses.

Use `/backup create` to save user data, including logs. `/backup list` shows saved backups, and `/backup path` shows their location.

Use `/backup restore <file>` to restore a backup, supplying a filename from `/backup list` or a quoted full path. After confirmation, clircs replaces current user data with the backup and exits. Files added since the backup are removed, existing backups are kept, and nothing is merged. Restart clircs to complete the process.

## Connecting

```
/server <host> [port] [--tls] [--new] [--password]
```

The `--new` option creates another network session instead of replacing the current connection/window.

TLS certificates are validated normally. A self-signed or otherwise untrusted certificate is shown to the user and may be accepted once or pinned for later. They are not accepted all willy nilly.

Use `/tls` to check the current connection, `/tls list` to list saved certificate pins, or `/tls forget <host> <port>` to remove a pin.

Automatic reconnect (after unintentional disconnection) can be enabled via the `reconnect.network` setting, including after KILL by turning `reconnect.kill` on. Existing channel and query windows stay open unless you `/part`.

Use `/set reconnect.limit <number>` to set the (global) maximum number of reconnect attempts. Older per-profile `reconnect_max_attempts` values no longer apply.

### Command Line Startup

You can connect clircs to a server automatically at launch from PowerShell. For example:

```
.\clircs.exe --server irc.efnet.org 9999 --tls
```

Or to multiple pre-configured profiles (more on this below) with something like:

```
.\clircs.exe --profile EFnet FXNet Libera Rizon
```

### Network Profiles

Profiles store network-specific settings, including server endpoints, TLS, SASL, username overrides, user modes, and autojoin.

Use `/network list` to show connections and their numbers. Use `/network` (or `/net`) to show current connection status. You can also use:

```
/network status [name|number]
```

Names can match an advertised network name, a profile name, or a connection name. If a name matches multiple connections, use a connection number from `/network list`.

Network Status shows connection details first, followed by Network Profile when a profile is attached. A saved profile with no matching connection can also be inspected by name.

#### Adding and Configuring Profiles

Add a new network profile with:

```
/network add <name> <host> [port] [--tls]
```

You can add specific servers to network profiles using:

```
/network server add <profile> <host> [port] [--tls]
```

List saved profiles and their server numbers with `/network profiles`. Remove individual servers with:

```
/network server remove <profile> <number>
```

Then connect using:

```
/server <profile> [number]
```

#### Getnick

Automatically acquire a nickname when it becomes available:

```
/network getnick <profile> <nickname>
/network getnick <profile>
/network getnick <profile> off
```

The target is saved per profile. Don't specify a nickname to see what's set, or use `off` to disable it.

Once the target nickname has been successfully acquired, you can still `/nick` away and pause it, then resume it once you change back or reset it.

#### Channel Event Filters

Use `/network hide` and `/network show` to control whether specific events are displayed.

```
/network hide <profile> <channel> [<join|part|quit|nick> ...]
/network show <profile> <channel> [<join|part|quit|nick> ...]
```

For instance, in a channel with a lot of users and activity, you can `/network hide EFnet #omgtoomuchlol join part quit` to hide those three event types in `#omgtoomuchlol`. Use `/network show` to reverse the hiding of those events.

#### Server and Bouncer Passwords

Manage a profile's saved server password or complete bouncer login string with:

```
/network password <profile> set
/network password <profile>
/network password <profile> clear
```

`set` prompts securely without displaying the value. The saved password is used for every server endpoint in that profile and on reconnects. `clear` removes only this connection password; SASL credentials are separate.

`/server <profile> --password` prompts for a session-only override and keeps using it for that session's reconnects. It does not change the saved password.

Saved passwords are encrypted in `network-secrets.json` using Windows DPAPI and included in backups. Restoring under a different Windows account or installation may require entering them again.

#### SASL

Saved TLS profiles support `SASL PLAIN` account authentication:

```
/network sasl <profile> <account>
/network sasl <profile> <account> required
/network sasl <profile> <account> optional
/network sasl <profile>
/network sasl <profile> off
```

The command prompts you for the password and doesn't display it locally. `PLAIN` is allowed only over TLS.

Default is `required`. If SASL is unavailable or authentication fails, clircs disconnects instead of trying to continue unidentified in a loop. Using `optional` reports the failure and allows client registration to continue.

The account, mechanism, and what happens when it fails are readable in `networks.toml`. The password is stored separately in `network-secrets.json` using Windows DPAPI. Reconnects authenticate again using the saved profile credentials.

`SASL EXTERNAL` authenticates with a TLS client certificate instead of an account password:

```
/network sasl <profile> external C:\path\irc-client.pfx
/network sasl <profile> external "C:\path with spaces\irc-client.p12" optional
```

The file must be a PKCS#12 bundle (.pfx or .p12) containing both the certificate and its private key. clircs prompts for its password without echoing it. Submit a blank password if the bundle is unencrypted.

After validating the bundle, clircs gives you the SHA-256 fingerprint to use with the network's account services. The certificate password is stored with the same Windows protection as a `PLAIN` password.

The server must advertise `SASL EXTERNAL`, and the certificate fingerprint must already be associated with the IRC account according to that network's services instructions.

Use `/network sasl <profile>` to inspect and `/network sasl <profile> off` to remove the settings.

### Bouncers/Proxies/Relays

clircs officially supports the following bouncers:

+ Lurker
+ soju
+ shroudBNC
+ IRCCloud

clircs keeps the client-to-bouncer connection separate from the bouncer-to-IRC-server state when it can so that, ideally, ordinary IRC can still feel like ordinary IRC. Connecting to bouncers via TLS is supported.

You may need to temporarily `/set username` and issue a properly-formatted `--password` to comply with specific bouncers' authentication requirements (check the bouncer's docs). For example:

```
/set username SilentBob/EFnet
/server my.shell.provider 31337 --tls --password
```

Alternatively, you can set up a profile for your bouncer connection with `/network`, use `/network username <profile> <username>`, and save its password with `/network password <profile> set`.

## Windows and Input

Windows like `status`, `channel`, `query`, `result`, `DCC`, and `debug` use contiguous numbers grouped by connection. Connections stay in opening order, with each status window first and its other windows following in opening order. New windows are inserted at the end of their connection's group. Connection-independent script windows follow the connection groups.

Closing windows removes gaps in the numbering. Window numbers can change as windows open or close; renumbering preserves the selected window, history, scroll position, and unread activity. Reconnecting keeps the connection's group position, and replacing a connection with `/server` inherits that position.

Use `/window` (or `/win`) to list windows, `/win <number|name>` to switch directly, `/next` or `/wn` to move forward, and `/previous` or `/wp` to move backward. Unread activity is indicated in the status bar and in `/window`, and can be cleared wholesale with `/clear activity`.

`Page Up` (`Alt+U`) and `Page Down` (`Alt+D`) move through window scrollback. `Up Arrow` and `Down Arrow` go through command history for the current window. `Tab` completes nicknames and cycles through multiple matches.

Traditional IRC formatting controls are available. `Ctrl-B` toggles bold, `Ctrl-I` toggles italic, `Ctrl-U` toggles underline, `Ctrl-R` toggles reverse, and `Ctrl-O` resets formatting. `Ctrl-K` handles color formatting like mIRC: enter a foreground color number and optionally a comma followed by a background color number.

Use `/close` to close the active window. Closing a joined channel parts it. Closing a connected status window requires `/close --force` since that also closes the network connection and its associated windows.

The status bar has a lag meter that measures connection response time in seconds. Toggle it with `/set status.lagmeter on|off`. Turning it off also stops its extra probes.

Other optional status-bar details are controlled by `status.tls`, `status.bouncer`, `status.chanmodes`, `status.usermodes`, and `status.totals`, using `/set <setting> on|off`. See `/help set <setting>` for details.

## Everyday IRC

The usual commands: `/join /part /cycle /msg /query /notice /me /nick /away /back /who /whois /iwhois /whowas /list /links /invite /ignore /unignore /kick /ban /kb /op /voice /mode /topic /names`. Convenience aliases are part of the client.

`/msg` sends from the active window. It does not open a query by itself. If a query already exists, the outgoing line is recorded there. Incoming private messages open the query. `/query` explicitly opens one.

`/ignore` is available for any assholes you encounter, and `/unignore` for when you've made amends with those assholes after they've messaged you from a different nickname/host and apologized. Use `/ignore that_guy 30m` if you only want to ignore that_guy for the next half hour.

`/uptime` displays how long clircs has been running, and you can share it in a conversation with `/uptime say`.

`/read <file>` reads from and displays a UTF-8 text file in the current window. Relative paths start in the `text` folder in your clircs data directory. Add `--say` to send it to the current channel or query. Use `--lines 10` or `--lines 10-20` to select a line or inclusive range, and `--delay 250` to pace output by 250 milliseconds. Quote paths containing spaces.

`/stop` cancels the active read and clears queued reads and chat in the current window.

Service shortcuts are available as `/nickserv`, `/chanserv`, `/memoserv`, `/operserv`, `/hostserv`, `/botserv`, and `/limitserv`. They send the remaining command text to the named service without opening a query.

Recognized `/*serv` commands that require a password prompt do so without echoing it. Ordinary `/msg` remains an ordinary message and is not inspected for secrets, so be smart about using it when communicating with the *Servs.

Notify lists are network-specific and use `MONITOR` when available. Use `/notify add <nickname>`, `/notify remove <nickname>`, and `/notify list`. Servers without `MONITOR` get the old school `ISON` polling.

On servers with caller ID, use `/accept` to list allowed nicknames, `/accept <nick,...>` to add them, and `/unaccept <nick,...>` to remove them.

`WHO`, `WHOIS`, `WHOWAS`, `NAMES`, `CTCP`, `WALLOPS`, user notices, server notices, notify announcements, invites, links, channel lists, DNS, and caller-ID notifications have window routing settings. The destination values are `active`, `status`, and `window`. `active` uses that connection's active window; `window` uses a dedicated window for that output on each connection. You'll find all the `*.output` settings in `/set`.

### FiSH

FiSH encrypts channel and private messages, including `/me`, with a shared key. Connect using a saved network profile, then use `/fish set` in the channel or query. You can also name the target explicitly.

```
/fish set [target] [--cbc|--ecb]
/fish status [target]
/fish clear [target]
```

Enter the shared key at the masked prompt. Keys must be 4–56 UTF-8 bytes. New keys default to CBC. Use `--ecb` if the other client or channel uses ECB. Replacing a key keeps its outgoing mode unless you specify one. Incoming messages can use either mode.

`(FiSH)` in the status bar shows that the channel has a saved key. Plaintext messages in that channel use `!nick!`.

Keys are stored by network profile and target in `fish-keys.json` using Windows DPAPI. Backups include this file. Restoring under a different Windows account or installation may require entering the keys again. `/network remove` clears that profile's FiSH keys.

Window logs and `awaylog` save readable text when enabled. `/debug` shows the original IRC traffic, including the encrypted message on the wire.

## Channel Management and Protection

Use the `onjoin.users`, `onjoin.topic`, `onjoin.created`, `onjoin.modes`, and `onjoin.sync` settings to choose what appears when you join a channel. Disabled items are also omitted from logs.

The userlist stores network user records, masks, flags, comments, and channel policy. Use `/help adduser`, `/help users`, `/help uwhois`, `/help cprot`, and `/help pprot` for all the syntax and settings.

Channel protection watches channel events and can monitor, kick, or kickban. Personal protection watches events directed at you and temporarily ignores offenders when enforcement is enabled.

Protection settings may inherit from global to network to channel scope. `/cprot` and `/pprot` display how it works.

Clone detection is separate from flood protection. It is informational only, reports users sharing an address, and is enabled by default. Use `/clones` to see the clones and their addresses.

## Logging and Debugging

Use `/logging` or `/log` to check logging settings for the active window. Logging may be enabled network-wide and overridden for an individual `status`, `channel`, `query`, `DCC CHAT`, or `debug` window. Logs are stored as daily UTF-8 text files under the clircs user-data directory.

`/debug` opens a window for monitoring raw incoming and outgoing IRC traffic for the active network. Be careful using it if you're authenticating or whatever, since anything sent to and from the server will be clearly visible in this window.

That includes `PASS`, service identification, oper credentials, the reversible Base64 `AUTHENTICATE` payload used by `SASL PLAIN`, and anything else actually sent on the wire. `debug` windows can also be logged, so either close the `debug` window before entering sensitive information (smart), or inspect copied debug output before sharing it if you do it anyway (less smart).

## Scripting

Scripts are optional JavaScript addons that can be loaded into clircs through Jint. Use `/script` to `list`, `load`, `reload`, and `unload` them.

Loaded script state is remembered across restarts. Script data belongs to that script, script secrets use Windows-protected storage, and runtime limits stop a runaway script from blocking the client indefinitely.

Script manifests declare the capabilities they request. On first load, clircs prompts once to approve the requested permissions before running the script. Approval is remembered, and newly requested permissions require another approval. Scripts receive only the APIs clircs deliberately exposes. They cannot launch programs, access the Windows registry, load unrestricted CLR or .NET APIs, open raw sockets, or make unrestricted external network connections. `clircs.run()` allows ordinary IRC automation commands without an additional permission. The `raw` permission allows `/raw` to send arbitrary IRC protocol commands over an existing connection. The `read` permission lets scripts read text from files your Windows account can read and run `/read` through `clircs.run()`. clircs commands for DCC, filesystem changes, configuration changes, credential management, connection management, and application administration remain unavailable to scripts.

Scripts can append local output to existing windows or create their own background windows, with scrollback and theme-aware text styles. Script-owned windows can accept typed text through script handlers; slash commands continue to run normally. Script event handlers observe clircs's normal processing and can add output without suppressing or replacing the original event.

See [SCRIPTING.md](SCRIPTING.md) for all the (un)sexy details.

## DCC

You might think nobody uses DCC anymore, like I did. Then you remember eggdrops are still controlled via `DCC CHAT`, and then you learn they do that with TLS now, and next thing you know your client has to do all the DCC things.

I guess people still use XDCC, too.

### Ordinary DCC

clircs handles `CHAT` and `SEND` requests, uses dedicated windows, supports active and passive connections, `RESUME`, collision-safe renaming, traditional IPv4 offers, and literal IPv6 offers.

Incoming requests receive an ID and require an explicit `/dcc accept <id>` or `/dcc reject <id>`.

To offer a regular file transfer:

```
/dcc send <nick> <file>
/dcc send <nick> <file> --passive
```

To start a chat:

```
/dcc chat <nick>
/dcc chat <nick> --passive
```

### Secure DCC

Secure `DCC CHAT` uses the established `SCHAT` extension and TLS 1.2 or TLS 1.3:

```
/dcc schat <nick>
/dcc schat <nick> --passive
```

Secure `DCC SEND` uses `SSEND` and the same TLS versions:

```
/dcc ssend <nick> <file>
/dcc ssend <nick> <file> --passive
```

Incoming `SCHAT` and `SSEND` requests use the ordinary `/dcc accept`, `/dcc reject`, and `/dcc cancel` commands, and `SSEND` can use `/dcc resume`.

#### Certificate Authentication

Use `/dcc cert set <file.pfx>` to import a certificate and private key you generated outside clircs. `/dcc cert` shows its UID, expiry, and SHA-1 fingerprint. `/dcc cert clear` removes the local certificate.

Use `/set auth.schat on` for secure chat or `/set auth.ssend on` for secure file transfers. When enabled, clircs presents your certificate and requires a valid peer certificate. The peer must match one userlist entry on the saved network profile. Use `/chattr <handle> +s` to enable SDCC authentication for that entry. The global flag is also available as `+sdcc`.

A matching saved SHA-256 fingerprint is accepted automatically. For a new or changed certificate, verify the fingerprint before accepting it once or remembering it. Use `/uwhois <handle>` to see a remembered certificate and `/dcc cert forget <handle>` to remove it.

### XDCC Downloads

XDCC pack requests use the normal incoming DCC transfer system:

```
/xdcc list <bot>
/xdcc get <bot> <pack>
/xdcc sget <bot> <pack>
/xdcc pending
/xdcc cancel <bot>
```

The first asks the bot for its `LIST`, the second requests an ordinary `SEND`, and the third asks for `SSEND` without falling back to plaintext. Pack numbers may be written as `42` or `#42`.

`xdcc.auto` defaults to `off`, requiring normal `/dcc accept <id>` or `/dcc reject <id>` handling. Enable it with `/set xdcc.auto on` before requesting packs to automatically accept one matching transfer per request. Matching uses the bot, connection, and SEND/SSEND type. Downloads start without switching your current window.

Secure XDCC downloads still follow `auth.ssend`, including the trust prompt for a new or changed certificate.

`/xdcc pending` lists waiting autoaccept requests on the active connection. `/xdcc cancel <bot>` clears that bot's waiting authorizations on that connection and sends `XDCC REMOVE` to leave its queue. Active downloads continue; use `/dcc cancel <id>` to cancel those.

Waiting authorizations have no additional timeout. They are cleared when consumed, canceled, autoaccept is disabled, or the IRC connection closes. Enabling autoaccept does not authorize earlier requests or existing offers.

DCC offers do not contain XDCC pack numbers, so clircs cannot independently verify the requested pack number from an offer.

Scripts cannot invoke `/xdcc` or `/dcc`. Requests sent through ordinary messages or raw IRC commands do not create autoaccept authorizations.

Normal download validation, progress, resume, cancellation, and collision-safe filename behavior applies.

### DCC Settings and Passive Connections

Use `/set` to configure the advertised DCC address, listening ports, and download directory. The relevant settings include `dcc.address`, `dcc.ports`, and `dcc.downloads`.

Passive DCC is supported.

Use `/help dcc` for commands and `/help dcc <command>` for details.

## Themes

Use `/theme` to show the active theme and `/theme list` to list available themes. Use `/theme load <name>` to select a theme or `/theme reload` to, obviously, reload the current theme.

Theme files control colors and presentation choices including window-name and nick-prefix display.

## Current Limitations

Many.

Most notably, clircs deliberately rejects IRCv3 message tags that were not properly negotiated by the server.

Additionally, some server output may display ... weirdly. I've tested on a number of IRCds, and everything appears to format pretty well, but different networks use numerics differently and support different user modes and all sorts of stuff. There could be work left to do here, is what I'm saying.
