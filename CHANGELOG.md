# Change Log
All notable changes to this project will be documented in this file.

## [Unreleased]

### Added

- **`MCCPProtocol.WithMCCP2StartPause`.** Holds a server's output back for a moment after the MCCP2
  start marker, for clients such as SimpleMU 4.4 that show compressed text as garbage when the first
  compressed bytes arrive with the marker or straight after it. Asked per stream start, so a server
  can pause only for the clients that need it. Off by default.

- **`MCCPProtocol.WithCompressCommand`.** A server consumes the MCCP snippet's `compress off`,
  `compress on` and bare `compress` (toggle) lines once the client has agreed to MCCP2. Off ends the
  stream; on starts a new one. SimpleMU 4.4 sends `compress off` and then `compress on` when it fails to
  inflate, so it can now recover instead of showing the rest of the session as garbage. Off by default;
  `WithCompressCommand(Func<bool>)` is asked each time the command arrives, so a game can take it only
  before login.

- **`mudstd.frame`, revised in December 2026.** `FrameQuery` (`mudstd.frame.query`, no body) and
  `FrameSized.PixelRatio`. `GmcpClientSession.FrameSupport`: when set, the session sends it after
  `Core.Supports.Set` and answers each query with it. `GmcpServerSession` keeps the client's
  `mudstd.frame.support` as `FrameSupport`, raises `OnFrameSupportAsync`, and asks again with
  `QueryFramesAsync`. `FrameDetails.Label` stays readable but has moved to `FrameOpen.Label` in the
  proposal.

- **Options telnetlib3 handles that this library refused.** Each is a plugin with a page under
  [docs/protocols](docs/protocols/index.md):
  - `TransmitBinaryProtocol` (RFC 856, option 0): both directions, agreed by default.
  - `StatusProtocol` (RFC 859, option 5): answers `SEND` with the options negotiated so far, and
    `RequestStatusAsync` asks the peer.
  - `TimingMarkProtocol` (RFC 860, option 6): answers every `DO TM`, and `SendTimingMarkAsync` reports
    the round trip of its own.
  - `LogoutProtocol` (RFC 727, option 18): a server's callback decides a client's `DO LOGOUT`.
  - `SendLocationProtocol` (RFC 779, option 23).
  - `ComPortProtocol` (RFC 2217, option 44): client commands and server answers.
  - `ZMPProtocol` (option 93), with the core `zmp.` package answered.
  - `AardwolfProtocol` (option 102) and `ATCPProtocol` (option 200).

  Each option's subnegotiation grammar is a module of the core machine (`StatusModule`,
  `SendLocationModule`, `ComPortModule`, `ZmpModule`, `AardwolfModule`, `AtcpModule`), and RFC 1143's Q
  method is `OptionNegotiationMachine`, one per direction of an option.
- **LINEMODE SLC and FORWARDMASK.** `LineModeProtocol` keeps an SLC table (`SlcTable`, `WithSlc`,
  `OnSlcChanged`), sends it as a client after agreeing to LINEMODE, and answers the peer's triplets as
  RFC 1184 section 5 lays out; `LineModeModule` reads the triplets. A server sets a forward mask with `RequestForwardMaskAsync`; a client
  agrees and exposes it through `ForwardMask` and `IsForwardCharacter`.
- **`WebSocketSubprotocolRegistry<TState>`**: the subprotocol registry for handlers that need something from the
  request, such as the client's address or whether it came over TLS. Each factory takes a `TState` and
  `RunAsync(socket, state)` passes it, so the registry is built once instead of per request, and the library still
  never sees the HTTP request. `AddTelnet`, `AddTelnetSession`, `AddTelnetBase64`, `AddTelnetSessionBase64` and
  `ClientWebSocketOptions.AddSubprotocols` take it too. The plain registry is now this one with no state.
- `AddTelnetSessionBase64`: registers `telnetb64.mudstandards.org` to run an `ITelnetSession`.

- `DeclineHandshakeWhen` on the Pueblo plugin (server): a check on each `PUEBLOCLIENT` line. When it returns true the
  line is consumed and the client is sent no start sequence, so a client that also negotiated MXP (MUSHclient does
  both by default) is not moved into `xch_mode=purehtml`, where it starts a line only at `<BR>`.
- `TelnetWebSocketClient.ConnectAsync(uri, invoker, configure, bridges)`: connects through the caller's
  `HttpMessageInvoker`, the redial with no subprotocol included. A `SocketsHttpHandler` whose `ConnectCallback` dials
  addresses already vetted gets the retry and the bridged names without the library resolving the name again.
- `SendLinesAsync`: several lines in one write, each escaped and ended with CR LF as `SendAsync` would, flushed once.
  A room description sent a line at a time is that many transport writes and, under MCCP, that many deflate flushes.
- `WithCompressionLevel` on the MCCP plugin: the zlib level for what this side sends (default `Optimal`, as before).
  `Fastest` costs about a third of the CPU per flushed line for output about 11% larger.
- **WebSocket clients on subprotocols that carry no telnet.** `TelnetTransport.WebSocketClient` runs a client
  interpreter, every plugin unchanged, over any subprotocol with a `WebSocketClientBridge`: the bridge turns frames
  into a telnet stream and decides what each write becomes, and drops every telnet command it does not carry (a server
  with no telnet layer reads them as text in front of the login). `WebSocketClientBridges.Default` holds
  `gmcp.mudstandards.org` (`GmcpClientBridge`: GMCP in TEXT frames, opened as if the server sent `WILL GMCP`) and
  `terminal.mudstandards.org`; `OptionTextFrameBridge` carries any other option the way GMCP is carried, and a subclass
  of `WebSocketClientBridge` anything else. `StartAsync(socket)` uses the defaults for a client, and
  `TelnetWebSocketClient.ConnectAsync` offers them after the telnet names (or a set you pass). This is how a client
  reaches Evennia, which offers no telnet subprotocol; checked against an Evennia 6.1 game.
- **`StartAsync` and `TelnetConnection`.** `StartAsync` takes the transports `BuildAndStartAsync` takes and returns
  a connection handle: `Interpreter`, `Completion`, `Closed`, `CloseAsync` (ends the connection from this side,
  whatever the transport) and `ClosedByServer`. It owns the interpreter and deconstructs as the old
  `(interpreter, readTask)` pair. See [Connections and sessions](docs/guides/sessions.md).
- **Read and write hooks on the builder:** `OnReceived` (each chunk received), `OnInputProcessed` (after each chunk
  has been handled) and `WrapOutput` (a decorator on every write). The input hooks run in every read loop the
  library starts, `BuildAndStartAsync` and the WebSocket handlers included.
- **`OnStarting` on the builder:** called with the new `TelnetConnection` before its read loop starts, so callbacks
  that look for the connection or its interpreter in a field never run before the field is set. `StartAsync` used to
  leave that race to the caller. Runs in every `StartAsync`, `TelnetConnection.RunAsync` and WebSocket sessions.
- `ITelnetTransport` and `TelnetTransport` (`Pipe`, `Stream`, `Tcp`, `WebSocket`): every built-in read loop now
  runs through one, and a transport the library does not know is one interface away. `Pipe` and `Stream` take a
  `close` lambda, so a Kestrel connection can be aborted.
- **`ITelnetSession`:** one object per connection that configures the builder and then runs beside the read loop.
  `TelnetConnection.RunAsync(session, transport)` runs it on any transport, and
  `WebSocketSubprotocolRegistry.AddTelnetSession` (or `TelnetWebSocketHandler.ForSession`) on a WebSocket
  endpoint, so the same code serves TCP and WebSocket players. `TelnetSession.Create` makes one from two lambdas.
- **WebSocket clients.** `TelnetWebSocketClient.ConnectAsync(uri)` connects a `ClientWebSocket` offering
  `telnet.mudstandards.org` and `telnet`, ready for `StartAsync`. `registry.ConnectAsync(uri)` offers a registry's
  names, and `registry.RunAsync` then runs whichever one the server picked.
- `TerminalWebSocketHandler.TextReceived` (and so `GmcpWebSocketHandler`'s): each BINARY message whole, before line
  splitting, so a client sees a prompt that has no line ending.
- `MudWebSocketConnection.CloseTimeout` (5 seconds by default): a close this side sent that the peer never answers
  aborts the socket after it, instead of waiting forever. `Timeout.InfiniteTimeSpan` turns it off.
- The TestServer runs one `ITelnetSession` over TCP and every telnet WebSocket subprotocol. The TestClient connects
  over a WebSocket when given a `ws://` or `wss://` address.
- **`WithNegotiationStormGuard(threshold, window)`**: past `threshold` `WILL`/`WONT`/`DO`/`DONT` from the peer in
  one window (100 in a second by default), the answers they would produce are not sent until the window ends.
  Off by default. `TelnetInterpreter.SuppressedNegotiationAnswers` counts what was held back.
- **Are You There.** `IAC AYT` now has its own transition in the core machine. `AnswerAreYouThere(reply)` answers
  it with a line (`[Yes]` by default) and `OnAreYouThere(telnet => …)` with a callback. Off by default: as before,
  an AYT is read and nothing is sent.
- **MCCP limits.** `MCCPProtocol.WithMaxInflatedBytes(bytes)` caps what a peer may inflate over the connection,
  across every stream it starts. `WithExpansionRatioFloor(bytes)` sets how much may inflate before
  `WithMaxExpansionRatio` is judged (still 1 MiB by default).
- **TLS and plain telnet on one port.** `TelnetTransport.DetectTlsAsync(client, new TelnetTlsDetection(certificate))`
  peeks at a newly accepted client's first byte and starts TLS when it is a ClientHello (`0x16`); a client that sends
  something else, or nothing within `Timeout` (250 ms by default), is plain telnet and keeps its first byte.
  Opt-in.

### Changed

- Dependencies move to the 11.0.1 runtime packages on `net10.0`, `net11.0` and `netstandard2.0`, and to 10.0.16 on
  `net8.0`, which the 11.0 packages do not support.
- A LINEMODE client now follows its `WILL LINEMODE` with its SLC table, as RFC 1184 has it. Options 5,
  23, 44, 93, 102 and 200 are framed by the machine, so their subnegotiations reach a registered plugin;
  unregistered, they are still refused.
- **MCCP input is about 10x faster again.** The inflater took one compressed byte per call to keep its output bounded.
  It now takes a whole chunk and hands back at most 2 KiB at a time, which bounds memory the same way. It is
  SharpZipLib's `Inflater` on every target now, as it already was on netstandard2.0, because `ZLibStream` keeps the
  bytes it reads past the end of a stream. 4 MiB of MCCP2 input: 853 ms to about 90 ms. The end of a stream is now
  noticed on the trailer's last byte instead of on the next byte after it.
- `SendAsync`, `SendPromptAsync` and `SendGMCPCommand` build each frame in one buffer, escaping straight into it:
  one allocation per call instead of two (lines) or five (`SendGMCPCommand(string, string)`). Stream transports
  write through the `ReadOnlyMemory` overload on .NET 8 and later.
- **Input is about 35x faster.** The interpreter queued every received byte as its own channel item, which cost a
  lock on each side and often an async suspension per byte. It now queues each read in chunks of up to 4 KiB.
  4 MiB of text went from 1.8 s to 47 ms (net11.0), and 4 MiB of GMCP from 1.5 s to 77 ms. MCCP input went from
  3.0 s to 0.85 s and allocates 8.5 MB instead of 60 MB. Backpressure still caps unprocessed input at about 16 KiB
  per connection. The text path also copies each run of text into the line buffer in one step, and GMCP, MSDP,
  MSSP and CHARSET TTABLE payloads are appended a run at a time. The idle check before every byte now runs only
  when Packet Patch is registered.
- StateAlchemist 1.5.1 (was 1.5.0). On net11.0 its generated pooled async methods no longer run as runtime async,
  so a suspending firing of the telnet machine stops allocating again.

### Fixed

- `TelnetConnection.RunAsync`, and a session run by the WebSocket registry, threw a failure closing or disposing
  the connection in place of the session's own exception, and failed a session that had returned. Those failures
  are now logged to the interpreter's logger, and the task carries only the session's outcome.

- **TTYPE cycle has a bound** (server). A client that never repeated a name kept the server sending `SEND` and the
  list growing for as long as it liked. `TerminalTypeProtocol.MaxTerminalTypes` (default 16, set with
  `WithMaxTerminalTypes`) ends the cycle; the next new name is not registered. An empty `IS` report is no longer stored as a terminal type and ends the cycle too.
- **MSDP empty values.** `MSDP_VAL` directly before the next `MSDP_VAR`, another `MSDP_VAL`, a close or the end of
  the message now decodes as `""`. Before, the next variable was read into the empty one (`{"A":{"B":"x"}}`), a
  trailing empty value came out as `{}`, and an empty array element took the array's close, so the variable after
  the array threw.
- `TelnetConnection.ClosedByServer` is false for a `CloseAsync` that comes after the start token was cancelled (or
  the connection disposed) but before the read loop has finished. That close ended nothing, yet it was reported as
  this side's, so a server cleaning up after a client that left mid-login treated the client's leaving as its own
  close.

- A WebSocket client on `gmcp` or `terminal` ends a line at the end of each BINARY message when the message has no
  line ending of its own and more text follows (`WebSocketClientBridge.MessageEndsLine`, on by default). Evennia sends
  each message without one, so two of them ran together on one line.

- `WaitForProcessingAsync` no longer polls with `Task.Delay(1)`; the processing loop signals it when an item has been
  handled. A pending wait cost a timer tick, about 4 ms on Linux and 15.6 ms on Windows, and `OnInputProcessed`
  pays that wait after every read, so a server writing a few bytes at a time was slowed to one read per tick. It is
  now about 5 µs, and a wait with nothing pending returns at once.
- `TelnetWebSocketClient.ConnectAsync(uri)` dials again offering no subprotocol when the server answers the
  `telnet.mudstandards.org`/`telnet` offer with an HTTP error. websockify (400) and an Apache proxy in front of a game
  (502) refuse names they do not know, and accept the same handshake with none; MUME's and The Last Outpost's
  WebSocket endpoints are both like that. A connect that fails with no HTTP answer is not retried.
- `ReadFromPipeAsync` (and every pipe read loop) returns when the reader's `CancelPendingRead` is called. It
  ignored the cancel and went on reading.
- The TestClient connected to port 4201; the TestServer listens on 4202.
- A session run by the registry (`AddTelnetSession`) saw `Completion` complete normally when the socket failed;
  it now faults, as it does for a connection that reads its own socket.
- `MudWebSocketConnection.RunAsync` completes normally when cancelled while a handler is opening or handling a
  frame, instead of throwing `OperationCanceledException`.
- `WebSocketSubprotocolRegistry.Add` refuses any name that is not an HTTP token (separators such as `/` or `;`,
  control and non-ASCII characters), which a client could not have offered.
- After this side sends a close (a 1003 for a TEXT frame on telnet, say), `MudWebSocketConnection.RunAsync` keeps
  receiving until the peer answers but hands no more frames to the handler. Input from a client that was refused
  reached the interpreter.
- Cutting a long close reason down to 123 bytes no longer re-encodes the string once per character removed.

## [4.12.0]

### Added

- **WebSocket transport, following the [mudstandards.org WebSocket proposal](https://mudstandards.org/websocket/).**
  `BuildAndStartAsync(WebSocket)` runs the interpreter over `telnet.mudstandards.org` (and its alias `telnet`), or
  `telnetb64.mudstandards.org`, server or client side, on every target framework. Each write goes out as one BINARY
  message; received frames are fed as they arrive, so a telnet command split across frames parses. A socket with no
  subprotocol is taken as telnet; any other subprotocol throws `ArgumentException`. See
  [WebSockets](docs/guides/websocket.md).
- `WebSocketSubprotocolRegistry` serves several subprotocols on one endpoint: it picks one from the client's offer in
  the server's order of preference and runs the handler registered for it. `AddTelnet` and `AddTelnetBase64`
  register the telnet ones.
- A plugin form for subprotocols: subclass `WebSocketMessageHandler` (whole messages, a size limit, close codes
  handled) or implement `IWebSocketSubprotocolHandler` (raw frames). Sends through `MudWebSocketConnection` are
  serialized, close frames included.
- `GmcpWebSocketHandler` (`gmcp.mudstandards.org`) and `TerminalWebSocketHandler` (`terminal.mudstandards.org`), with
  no telnet layer. GMCP TEXT frames are `Package.Name {json}`, as Evennia and Telix send them;
  `GmcpWebSocketHandler.Send` is a `GmcpSend`, so `GmcpServerSession` works on it unchanged.
- `MSSPConfig.WebSocket` and `MSSPConfig.WebSocketSubprotocols`, the `WEBSOCKET` and `WEBSOCKET_SUBPROTOCOLS` variables
  the proposal suggests.
- The TestServer serves every built-in subprotocol at `ws://localhost:4203/ws`.

## [4.11.0]

### Fixed

- `EchoProtocol` follows RFC 1143 when echo is turned off and asked for again. A client now answers a server's
  `WONT ECHO` with `DONT ECHO` when the server was echoing (it sent nothing), and no longer answers a repeated
  `WILL ECHO` while echo is already on (it sent `DO ECHO` every time, which two implementations can loop on).
  A server answers a client's `DONT ECHO` with `WONT ECHO` when it was echoing, and accepts a later `DO ECHO`
  with `WILL ECHO`.

- **`EchoProtocol.EnableEchoAsync` and `DisableEchoAsync` tell the peer.** They changed the echo state and sent
  nothing, so a server turning echo off around a password prompt left the client believing the server still
  echoed: its local echo stayed off and nothing typed was shown. A server now sends `WILL ECHO`/`WONT ECHO`,
  a client `DO ECHO`/`DONT ECHO`, only when the state changes. The peer's answer is not answered again, and a
  `DO` answering a server's `WONT` does not turn echo back on (RFC 1143).

## [4.10.0]

### Changed

- Built with the .NET 11 GA SDK (11.0.100); the net11.0 builds are compiled against the release runtime.
- The net11.0 builds use runtime async: async methods are marked `MethodImplOptions.Async` and the
  runtime runs them, with no compiler-generated state machine. netstandard2.0, net8.0 and net10.0
  are unchanged. `/p:UseRuntimeAsync=false` turns it off.
- StateAlchemist 1.5.0 (was 1.3.0), which is built with runtime async on net11.0 as well.

## [4.9.0]

### Added

- Opt-in client cell-size replies on `TerminalQueryProtocol.WithCellSizeProvider`. The terminal
  supplies measured physical pixels; the plugin answers `CSI 16 t` immediately, including across
  network reads, without ECHO or a line terminator. `ReportCellSizeAsync` sends changed measurements
  only after the peer has asked. Unknown/invalid measurements send nothing. Parsing, encoding checks,
  ordered refreshes and shutdown are handled by the plugin; no generic public byte API is added.

## [4.8.0]

### Added

- An opt-in `WaitForInitialNegotiationAsync` overload keeps the startup window open after application
  input (`endOnApplicationInput: false`), for clients with automatic login. The original overload
  and its behavior remain unchanged; hosts still own command buffering.

## [4.7.0]

### Added

- Opt-in `TerminalQueryProtocol.ProbeOnStart` sends terminal queries through initial negotiation hooks.
- `TelnetInterpreter.WaitForInitialNegotiationAsync` provides a bounded pre-welcome window that ends
  on application input, disposal, or timeout without blocking protocol reply processing.

- **MCMP version 2.** `MediaPlay` has `Direction` and `Pan`, and the optional `Stream` and `Close`.
  `MediaUpdate` (`Client.Media.Update`) moves a playing sound or changes its volume, and
  `MediaListener` (`Client.Media.Listener`) sets the way the player faces. `MediaDirection` holds a
  direction given as a word or as degrees, and resolves either to an angle.
- **`SupportedVersion(package)` on `GmcpServerSession`**, the version the client listed for a
  package or the module it belongs to. `SupportedVersion(GmcpPackages.ClientMediaUpdate) >= 2`
  asks for MCMP version 2.

### Fixed

- **An empty `Client.Media.Pause` pauses all media.** `MediaPause.TryParse` refused an empty body;
  MCMP version 2 defines it as "pause everything". The doc for `MediaPause.Priority` said it pauses
  media of that priority or lower; it pauses media of lower priority only, unlike `MediaStop`.

## [4.6.1]

### Fixed

- **The outbound section of the line-endings guide described `SendAsync` wrongly.** It said the
  library adds no line terminator. `SendAsync` escapes IAC and always appends `CR LF`, including
  after bytes that already end in one. The guide and the XML docs for `SendAsync`,
  `SendPromptAsync` and `WriteToNetworkAsync` now say what each one appends, and the keep-alive
  guide's custom-payload example no longer sends two blank lines. Behaviour is unchanged.

- **A client consumes the Pueblo hello whatever version it names.** Only PennMUSH's
  `This world is Pueblo 1.10 Enhanced.` was recognised. TinyMUX and RhostMUSH send
  `This world is Pueblo 1.0 Enhanced.`, which reached the application as text and never raised
  `OnPuebloOffered`. The version is now any run of digits and dots; the rest of the line must match.

### Added

- **`DecodeEntities()` on `MXPProtocol`, for a client.** Once MXP mode has started, `&quot;`,
  `&amp;`, `&lt;`, `&gt;` and numeric `&#NN;` / `&#xNN;` entities in incoming lines are decoded
  before the line reaches the application. A server with MXP on escapes these characters as MXP
  requires (CoffeeMud does), and a client that renders no MXP showed them verbatim. Off by default.
  Other named entities, and anything before MXP mode starts, are left as they arrived.

## [4.6.0]

### Fixed

- **A client takes MXP mode as started when a server that agreed option 91 writes a line-mode
  sequence** (`ESC[` one or two digits `z`), even if it never sends `IAC SB MXP IAC SE`. CoffeeMud
  is one such server. It goes straight to `ESC[6z<SUPPORT IMAGE IMAGE.URL>` and holds its connect
  screen for three seconds waiting for the answer. Until now that query reached the application as
  text and `OnMxpSupportRequested` never ran, so a client could not answer it. A line-mode sequence
  starts nothing on a server, and nothing without the option agreed.

## [4.5.3]

### Added

- **MSP (MUD Sound Protocol, option 90).** `MSPProtocol` negotiates the option: a server offers
  `WILL MSP` and turns it on at the client's `DO`; a client answers a server's `WILL` with `DO`.
  `OnMSPEnabled` and `OnMSPDisabled` say when the option starts and stops, and `IsMSPActive` says
  whether it is in force. The `!!SOUND(…)` and `!!MUSIC(…)` lines themselves are in-band text and are
  the host's to parse, as MXP's tags are. Register the plugin only where sound can be played; without
  it the offer is refused as before.

## [4.5.2]

### Fixed

- **A server whose `WILL CHARSET` is refused asks once more with `DO CHARSET`.** RFC 2066 lets
  either side ask. Axmud refuses the server's `WILL` and only takes `DO`; when it answers `WILL`, the
  server sends its `REQUEST`, so the two agree on UTF-8 instead of falling back to the client's
  default. A client that refuses both, or that accepted and later withdraws, is not asked again.

- **Terminal query replies are processed as soon as a complete answer arrives**, without requiring
  CR/LF. Replies split across reads or telnet negotiation are retained, removed before byte and line
  callbacks, and reported once per answer. Incomplete and unrelated input is preserved; pending
  escape sequences have a bounded buffer. Line-mode client buffering still applies.

- **DA1 sixel detection interprets the device family first.** VT100 option numbers and the VT132
  family identifier no longer imply sixel. Families 62–65 advertise it with trailing feature 4;
  unsupported families remain unknown, with their raw attributes preserved.

- **Server TTYPE selection follows the reported mode.** A repeated name no longer wraps to the
  first entry, and MTTS bitvectors and expanded capability names never become the selected terminal.
  Plugin and interpreter selections remain consistent through enumeration and resets.

- **TTYPE repeat detection ignores terminal-name casing**, as RFC 1091 requires. A peer that
  reports `VT100` followed by `vt100` now completes the cycle without adding a duplicate or
  sending another `SEND`; the first reported spelling is preserved.

## [4.5.1]

### Fixed

- **CHARSET ACCEPTED is checked against the outstanding request before changing the decoder.**
  Aliases resolve by code page. Rejected, withdrawn, consumed, empty and failed offers cannot be
  replayed; repeated requests snapshot the current allowed set instead of a cached first request.

- **GMCP always uses UTF-8**, including receive decoding and string send overloads, independently
  of the ordinary terminal text charset.

## [4.5.0]

### Changed

- **NEW-ENVIRON now negotiates in the direction RFC 1572 and MNES give.** A server sends
  `DO NEW-ENVIRON` and answers the client's `WILL` with `SEND`; it used to send `WILL` and wait for
  `DO`, which Mudlet and TinTin++ tolerate but MNES does not describe. A server now refuses a client's
  `DO NEW-ENVIRON` with `WONT`. A client answers `DO` with `WILL`, acknowledges a later `DONT` with
  `WONT` as RFC 1143 asks, and still accepts an older TNC server that announces `WILL`, so mixed
  versions keep working. `EnvironProtocol` (RFC 1408) is unchanged.

### Fixed

- **MCCP streams end with `Z_FINISH`.** When this side stops compressing on purpose (a server on
  `DONT MCCP2`, a client sending `WONT MCCP3`, or `UnannounceSupportAsync`), the final deflate block and
  the Adler-32 trailer are written before the plain-telnet bytes that follow. The stream used to end
  without its final block and checksum, which the peer cannot tell apart from a cut-off.

- **`DONT TTYPE` resets a client's terminal-type cycle**, as MTTS asks, so the next `SEND` gets the
  first name again.

- **MSDP over GMCP requests were answered over native MSDP.** `MSDPServerHandler` wrote `IAC SB MSDP`
  even to a client that had refused MSDP and asked over GMCP, so the answer never arrived. It now
  answers `IAC SB GMCP 'MSDP {...}'` when GMCP is the only one of the two agreed, as the specification's
  example does. Reported variables follow the same rule.

- **`SendGMCPCommand` with no data wrote a trailing space** (`Core.Ping `). "When sending a command
  without a data section the space should be omitted."

### Added

- **`MsdpNames`**, in TelnetNegotiationCore.Gmcp: the MSDP commands, lists, reportable and configurable
  variables and the `MSDP` GMCP package name, spelled as the specification spells them. `CLIENT_ID`, which
  KaVir's snippet sends instead of `CLIENT_NAME`, is there too and marked nonstandard.

- **`TelnetNegotiationCore.Gmcp`, a new package for the GMCP `Core` package.** `GmcpServerSession` reads
  `Core.Hello`, keeps the `Core.Supports.Set`/`Add`/`Remove` module list (`Supports("Char.Vitals")` is true
  when `Char` was listed), answers `Core.Ping`, reports `Core.KeepAlive` and sends `Core.Goodbye`.
  `GmcpClientSession` sends `Core.Hello` and `Core.Supports`, and times `Core.Ping`. It does not depend on
  TelnetNegotiationCore: a session sends through a delegate, which `SendGMCPCommand` fits.

- **`UseGmcpClientSession` and `UseGmcpServerSession`** wire a Core session to `GMCPProtocol` in one
  call: `.AddPlugin<GMCPProtocol>().UseGmcpClientSession(out var gmcp, new("Char", 1))`. The client
  session sends `Core.Hello` with the name and version from `WithClientIdentity` once GMCP is agreed,
  then `Core.Supports.Set` with the modules given. No identity, no `Core.Hello`. `OnGMCPMessage` and
  `OnGMCPNegotiated` still run alongside the session. TelnetNegotiationCore now references
  TelnetNegotiationCore.Gmcp.

- **`GMCPProtocol.OnGMCPNegotiated`**, called when the peer agrees to, refuses or withdraws GMCP. It runs
  after this side's own `DO`/`WILL`, so a client's `Core.Hello` sent from it follows the agreement.

- **`MSDPClientHandler` is implemented.** It threw `NotImplementedException`. It now sends `LIST`, `SEND`,
  `REPORT`, `UNREPORT`, `RESET` and configurable variables, and keeps the latest value of every variable
  the server sends in `Variables`.

- **Standard GMCP packages in `TelnetNegotiationCore.Gmcp`.** Typed messages for what Mudlet handles
  without a script: `Client.Media.*`, `Client.GUI`, `Client.Map`, `Char.Login.*` and `External.Discord.*`.
  Also `Char.Vitals`, `Room.Info` (the IRE shape Mudlet's mapper reads) and `Comm.Channel.Text`, and
  `GmcpPackages` constants for the other common package names. Sessions send them with
  `SendAsync(IGmcpMessage)`; `GmcpClientSession.SendAsync` sends any package.

- **The GMCP packages Mudlet handles beyond the specifications.** `MediaPause` (`Client.Media.Pause`),
  `ClientGui.BaseUi` and the plain `Client.GUI` form, `Char.Login` version 2 (`LoginUrl`, `LoginToken`,
  `LoginReconnect`, `LoginAuthCode`, and the version 2 fields of `LoginDefault` and
  `LoginCredentials`), and `IRE.Composer.Edit`/`SetBuffer` (`ComposerEdit`, `ComposerSetBuffer`).

- **Typed `Char.Items`, `Char.Skills`, `Char.Afflictions` and `Char.Defences` messages** in the Iron
  Realms shapes, and the MUD Standards `mudstd.*` proposals: resources and attributes, channels, rooms,
  frames and tile maps. `mudstd.*` lists written in braces, as the pages write them, are read too.

- **Reported MSDP variables can be sent once per tick.** `MSDPServerModel.MarkChanged` records a
  change and `FlushChangesAsync` sends every marked variable in one message, leaving out any whose
  value matches the one last sent. `NotifyChangeAsync` still sends at once.

- **`GmcpBatch`** does the same for GMCP: `Set` keeps each package's latest data and `FlushAsync`
  sends what changed since the last send.

- **`TelnetInterpreter.SendMSDPVariablesAsync`** sends MSDP variables over native MSDP, or over GMCP as
  MSDP over GMCP when the peer agreed only to GMCP.

- **`TelnetInterpreter.UnannounceSupportAsync` and `AnnounceSupportAsync`, for copyovers.** The first
  ends compression and withdraws every `WILL` and `DO` this side offered at connection start; the second
  makes the offers again. `InitialOffers` lists them. This is the procedure GMCP, MSDP, MCCP3, MTTS and
  MNES describe for a copyover, and what MTH calls `unannounce_support` / `announce_support`.

- **`MttsCapabilities.Ssl` (2048).** The application sets it when the connection runs over TLS.

## [4.4.0]

### Added

- **`TerminalQueryProtocol`: ask the terminal behind a connection what it can draw.** `ProbeAsync`
  writes the Kitty graphics query (`a=q`), `CSI 16 t` (cell size in pixels), XTVERSION and, always last,
  primary device attributes. A terminal answers in its own input, which over telnet is the user's next
  line; the answers are taken out of that line wherever they sit in it, and a line that held nothing
  else is consumed. `OnTerminalReport` and `Report` give what was said: `KittyGraphics` (decided when
  the device attributes arrive, since terminals answer in order), `Sixel` (attribute 4), `Version`,
  `CellWidth` and `CellHeight`. Nothing is asked unless the application calls `ProbeAsync`: a MUD client
  that is not a terminal emulator may print the questions, and a telnet client in line mode echoes the
  answers before the user presses Enter.

## [4.3.0]

### Fixed

- **`PuebloProtocol` parity and lifecycle**, from a post-merge review of 4.2.0:
  - The `md5` ceiling was 32; PennMUSH's `PUEBLO_CHECKSUM_LEN` is 40 (`hdrs/mushtype.h`), so a
    33-to-40-character checksum was dropped and `AnnounceAsync` refused one PennMUSH accepts.
  - The `md5=` marker is now found the way PennMUSH's `string_match` finds it, at the start of a word,
    so `xmd5="…"` is no longer read as a checksum.
  - A repeated `PUEBLOCLIENT` refreshes what the client said, as PennMUSH re-parses every such line
    before deciding what to answer; a client correcting its checksum on a resend was ignored.
  - `OnPuebloOffered` fires once per connection. PennMUSH can queue its hello more than once, and each
    one fired the callback again.
  - A line that merely begins with the hello is ordinary text; only the whole line is the offer.
  - A disposed plugin takes no further part: it neither answers nor consumes a handshake. It had kept
    its input-line observer and cleared its state, so a `PUEBLOCLIENT` after disposal ran the whole
    exchange again on a connection already in Pueblo mode.

### Added

- **MXP's capability exchange, both halves, in `MXPProtocol`.** A server asks with
  `RequestSupportAsync(...)` and `RequestVersionAsync()`, or with `QuerySupportOnStart(...)` as soon as
  MXP mode begins; the client's `<SUPPORTS +image -frame>` and `<VERSION MXP=0.4 CLIENT=zmud …>` replies
  arrive as ordinary lines and are consumed rather than handed to the application as input. `Support`
  accumulates what the peer answered (`Supports`, `Refuses`, later replies revising earlier ones) and
  `PeerVersion` holds what it called itself; `OnMxpSupports` and `OnMxpVersion` report each reply.
  - A client is told what was asked (`OnMxpSupportRequested`, `OnMxpVersionRequested`) and answers with
    `SendSupportsAsync` / `SendVersionAsync` when its host decides to. Nothing is sent for it: what a
    client admits to is not this library's call.
  - Queries and replies go out on a secure line, which is the only mode a tag is read in, and sending
    one before MXP mode has started throws instead of putting a tag on the wire as text.
  - **A question can be waited on.** `RequestSupportAsync(timeout, …)` asks and waits for the answer to
    that question; `WaitForSupportAsync(timeout)` waits on one already asked, including
    `QuerySupportOnStart`'s. Both return what the peer has said so far when the deadline passes, since a
    client is under no obligation to reply and a timeout is not a failure — and `SupportAnswered` tells
    total silence from a reply that did not mention an entry, so a caller that must treat silence as a
    refusal can. `TimeSpan.Zero` polls, `Timeout.InfiniteTimeSpan` waits as long as the connection does,
    and a wait is released rather than left running when the connection stops negotiating or the plugin
    is disposed. A second question asked while the first is still unanswered keeps the first waiter, so
    the next reply answers every question outstanding.

## [4.2.0]

### Added

- **The Pueblo handshake, as the new `PuebloProtocol` plugin.** Pueblo has no telnet option; a server
  announces itself with `This world is Pueblo 1.10 Enhanced.`, a client answers with a
  `PUEBLOCLIENT` line, and the server switches it to HTML mode with
  `</xch_mudtext><img xch_mode=purehtml><xch_page clear=text>`. Framed as PennMUSH frames it
  (`hdrs/conf.h`, `src/bsd.c`).
  - **The start sequence is sent for you.** It is what moves the client out of text mode, and a
    server that recognises `PUEBLOCLIENT` but never answers it leaves the client showing tags as
    text. A repeated `PUEBLOCLIENT` is answered again without the clear-screen.
  - **The handshake line is consumed** wherever it arrives in the session, through the same
    assembled-line path as `MSSPPlaintextProtocol`, so it never reaches `OnSubmit` as a command.
    Matched as PennMUSH matches it: the exact, case-sensitive `PUEBLOCLIENT ` with its trailing space.
  - `OnPuebloEnabled(PuebloClient)` fires once, carrying the announced version and the `md5="…"`
    checksum. `IsPuebloActive` and `Client` expose the same facts.
  - **The client half is there too, and is never automatic.** A client consumes the server's hello and
    its start sequence and reports the offer through `OnPuebloOffered`, but sends nothing until the
    consumer calls `AnnounceAsync(version, checksum)` — `PUEBLOCLIENT` is real text at a login prompt,
    where a server without Pueblo reads it as a character name, so when to send it is a decision about
    the connection. `OnPuebloEnabled` then fires when the server answers, and `ServerOffered` says
    whether the offer arrived.
  - **Adding the plugin is the opt-in**, since on a server the hello is unsolicited text on every
    connection.

## [4.1.1]

### Fixed

- **Disposal is single-flight and finishes what it starts.** Disposing an interpreter, or its plugin
  manager, more than once or from several threads at once runs the cleanup once. A plugin or transform
  that throws while being disposed no longer stops the rest from being disposed: the first failure is
  rethrown, and several are reported together in an `AggregateException`.
- **A failed build or start no longer leaks.** When building or starting an interpreter fails partway,
  the plugins already registered, the logger scope, a transform that was refused, and the stream
  adapters are cleaned up before the exception reaches the caller.
- `BuildAndStartAsync(Stream)` leaves the stream open, since the caller owns it, and completes the
  reader it created when the read loop ends.
- MCCP cleans up every compression transform even when one fails, and Packet Patch creates its timer
  when it is initialized rather than when it is constructed, so a plugin that is never used holds none.

### Changed

- **Registering a second plugin for the same protocol throws `InvalidOperationException`.** It used to
  log a warning and replace the first, which then belonged to nobody and was never disposed.
- `ITelnetProtocolPlugin` extends `IAsyncDisposable`, which states the `DisposeAsync` it already
  required.

## [4.1.0]

### Added

- **`OnTerminalTypes(types => …)` reports TTYPE answers as they arrive.** It is set on
  `AddPlugin<TerminalTypeProtocol>()`'s chain, or straight after `AddDefaultMUDProtocols()`. The
  callback gets the same read-only list as `TerminalTypes`, after each new answer and once more when the
  repeated last answer ends the cycle and expands `MTTS <bitvector>`. The next `SEND` goes out before the
  callback is awaited, so a slow callback does not hold up the negotiation.

## [4.0.0]

### Changed

- The StateAlchemist-generated parser is now the only interpreter path. It consumes bounded 4 KiB channel
  batches, returns at MCCP activation boundaries before compressed suffix bytes are decoded, and retains
  byte-at-a-time inflater input. Parsing uses immutable configuration with strict-purity enforcement; transition
  failures carry phase and state details; `Connected` owns NAWS dimensions; and checked-in Mermaid and Graphviz
  diagrams are verified against the generated definition.

- **A peer may no longer authenticate or encrypt with a mechanism it was never offered.** When
  `WithAuthenticationTypes` or `WithEncryptionTypes` is configured, the plugin remembers what it put
  in its `SEND` / `SUPPORT`, and an `IS` naming anything else is logged at `Warning` and dropped
  before `OnAuthenticationResponse` / `OnEncryptionRequest` runs. Those callbacks are where a
  consumer validates credentials and initialises decryption, so doing the check there means it
  cannot be forgotten. Nothing is sent in reply: RFC 2941 and RFC 2946 leave everything after the
  type to the mechanism, so there is no rejection this library could write that a peer would read.
  - **This is a behaviour change.** A consumer whose callback deliberately accepted more than it
    advertised now sees less; widen the offered list, which is what the peer is told either way.
  - The advertisement is whatever this side last actually sent, so calling the public
    `SendAuthenticationRequestAsync` / `SendEncryptionSupportAsync` arms the check just as a provider
    does, and a later offer replaces an earlier one rather than being measured against it.
  - Configure no provider and make no such call, and nothing changes: with no advertisement to
    honour there is nothing to enforce, and the callback keeps receiving whatever arrives. A
    provider that *returns* an empty list is a different thing — an advertisement saying you accept
    nothing — and is enforced as one.
  - An offer whose write threw is not recorded, and does not displace the one that did reach the
    peer.

- **Every option's inbound un-escaping is now covered by one sweep.** RFC 855's rule is stated once
  for all options, but the receive side implements it separately in each option's state module, and
  only four were covered: GMCP, MSDP, CHARSET's translation table, and ENVIRON/NEW-ENVIRON. Nothing
  covered MSSP, NAWS, LINEMODE, TTYPE, TSPEED, XDISPLOC, CHARSET's other payloads, AUTH, ENCRYPT, or
  any of the marker-only states — which is where all four defects above were hiding.
  - Each case asserts both halves: the literal 255 reached the payload, *and* the byte after it was
    still read as structure. Either alone passes a mutant that gets the other wrong.
  - Assertions are made on undecoded payload bytes. `RecordingTelnetContext`'s public event lists
    decode with `Encoding.ASCII`, which renders 0xFF as `?` — so an assertion made there cannot tell
    a literal that survived un-escaping from one that was dropped. The recorder always kept the bytes
    undecoded for this reason; it just did not expose them, and now does.
  - The existing `ENVIRON`/`NEW-ENVIRON` escape test asserted only that a marker after a doubled
    `IAC` survived, which a mutant dropping the literal passed. It now asserts the payload too.

- **EOR tracked one negotiated state for two directions RFC 885 negotiates independently.** The RFC
  is explicit — "the use of EORs must be negotiated independently for each direction" — and the two
  verbs establish different facts: a peer's `WILL` says the peer will send markers, a peer's `DO`
  asks *this* end to send them. One flag held both, and the library's two readers disagreed about
  which it meant, so each single-verb case was wrong in one of the two places.
  - **A server's ordinary handshake was one of the wrong cases.** A server offers `WILL EOR`, the
    client answers `DO`, and the server then treated any inbound `IAC EOR` as a prompt although the
    client never said it would send one — against RFC 885's "when the END-OF-RECORD option is not in
    effect, the IAC EOR command should be treated as a NOP if received". The mirror case, a client
    receiving only `WILL`, had the client marking its own prompts with a marker the peer never
    agreed to receive.
  - **A refusal in one direction no longer withdraws the other.** `DO` then `WONT` used to stop this
    end marking prompts the peer had explicitly asked for; `WILL` then `DONT` used to turn an
    inbound marker back into a NOP while the peer's `WILL` still stood, dropping real prompts.
  - New `PeerMarksRecords` (the peer's direction, set by its `WILL`) and `MarksOutboundRecords`
    (this end's own, set by the peer's `DO`), following the naming and documentation of
    `SuppressGoAheadProtocol`'s `IsGoAheadSuppressed` / `SuppressesOutboundGoAhead`, which splits the
    same way per RFC 858 §5. `PromptTerminator` reads the outbound one; the inbound bare-`IAC EOR`
    handler reads the peer's.
  - **`IsEOREnabled` keeps its meaning — "EOR is on in some direction" — but is not bit-for-bit what
    the old flag returned.** For a single verb it matches: `DO` or `WILL` gives true, `DONT` or
    `WONT` gives false. It diverges on a mixed sequence, and does so deliberately. `DO` then `WONT`
    returned false before, because the second verb overwrote the first on a shared flag; it now
    returns true, because this end genuinely is still marking its prompts at the peer's request.
    That is the defect being fixed, visible through the aggregate: the old value was wrong, not
    merely different. Prefer one of the two new properties wherever the direction matters.
  - `IsNegotiated` reports the aggregate rather than whichever direction resolved last. It is
    transition-only, so handing it one direction's own outcome let the second to resolve stomp the
    first; `MCCPProtocol` already does this for the same reason.
  - Enabling the plugin no longer fabricates an agreement. `OnProtocolEnabledAsync` used to write
    "EOR is on", so disabling and re-enabling the plugin through the manager turned the marker on
    with no peer having agreed to anything. `SuppressGoAheadProtocol`'s equivalents write nothing.

- **`SuppressGoAheadProtocol.ShouldUseEORFallback()` was wrong on both of its terms.** It asks
  whether an outbound prompt must fall back to `IAC EOR` because this end promised not to send
  `IAC GA` — a question that is this end's own direction twice over. It read `IsGoAheadSuppressed`,
  the *peer's* Go-Ahead direction, which says nothing about whether this end may still send one; and
  it read `EORProtocol.IsEnabled`, which is plugin lifetime rather than negotiated state, so it
  answered "use EOR" on any connection that merely had the plugin registered. It is public, and had
  no test coverage at all, which is how both errors survived. Now reads the two outbound directions,
  and is pinned against what a prompt actually sends across all sixteen negotiation combinations.

- **LINEMODE sent its `MODE` byte without escaping a literal 255, so the subnegotiation never
  terminated.** RFC 1184 builds its subnegotiations out of ordinary bytes and adds no exemption from
  RFC 854's rule that a 255 in data is doubled. Sent raw, the peer reads that byte as the `IAC`
  beginning the end of the subnegotiation and then reads the real `IAC SE` as two more bytes of
  payload — so the frame never closes. This library's own parser reports nothing at all for such a
  frame, the same one-directional asymmetry as the CHARSET `TTABLE-IS` defect below.
  - **Reachable from a peer.** The mode bits RFC 1184 defines are `EDIT` (1), `TRAPSIG` (2),
    `MODE_ACK` (4), `SOFT_TAB` (8) and `LIT_ECHO` (16); bits 32, 64 and 128 are undefined, and a
    peer's undefined bits are passed through rather than masked. A peer proposing `0xFB` — every bit
    except the acknowledgment — is acknowledged with `0xFB | MODE_ACK`, which is `0xFF`.
  - Also reachable without a peer: `SetModeAsync` is public and takes any byte.
  - All three places that send a `MODE` frame now share one builder, so the escaping cannot be
    present in one and missing in the next.

- **RFC 854's escaping now has exactly one implementation.** The rule that a literal 255 on the wire
  is doubled had been written out four separate times — in `Helpers.SubnegotiationEscaping`, in
  `MSSPProtocol`, in `NewEnvironProtocol`, and again as the interpreter's span-based text path — and
  LINEMODE, which needed it and had none of the four to hand, simply did without. The four are now
  one helper with the shapes each caller needs: a single byte, a byte sequence, a string with its
  encoding, and an array-returning form that keeps the early exit and pooled buffer the output path
  wants.
  - `NewEnvironProtocol` keeps its own RFC 1572 escaping, which is a different rule about four
    different marker bytes, and delegates only the 255 underneath. None of RFC 1572's markers is
    255, so the two never overlap.
  - No behaviour change for anything that was already escaping; the helper's two shapes are pinned
    to each other across generated payloads rather than each to a hand-written expectation.
  - **Every subnegotiation this library sends now escapes its parameters, unconditionally.** TTYPE's
    `IS`, TSPEED's `IS`, XDISPLOC's `IS` and CHARSET's `ACCEPTED` and `REQUEST` previously did not,
    on the grounds that all five encode with `Encoding.ASCII`, which cannot emit 255. True, but not
    the obligation. RFC 855 — the option specifications standard, which governs every option rather
    than particular ones — states it generally: "if parameters in an option 'subnegotiation' include
    a byte with a value of 255, it is necessary to double this byte in accordance the general TELNET
    rules." RFC 1073 calls it "as required by the Telnet protocol, any occurrence of 255 in the
    subnegotiation", and RFC 2066 addresses the exact reasoning above in a note to implementers:
    "since TELNET works in octets, it is possible for octets of value 255 to appear
    'spontaneously' when using multi-octet or non-8-bit characters. All octets of value 255 (other
    than IAC) MUST be quoted to conform with TELNET requirements."
    - RFC 1091, RFC 1079 and RFC 1096 say nothing about escaping, which is why those three sites
      had none: their own RFCs are silent because RFC 855 already covers them, and an implementer
      reading only the option's own document finds no instruction.
    - **No change on the wire.** Those five payloads are still ASCII-encoded, which remains correct
      (RFC 1091's terminal type names, RFC 1079's speeds, RFC 1096's display locations and IANA
      charset names are all ASCII), so the escaping finds nothing to do and the bytes are identical.
      What changed is that the obligation is discharged by the code that builds the frame, and
      tested, instead of resting on a property of whichever encoder a line above it picked.
    - The six sites sharing the `IAC SB <option> <command> <payload> IAC SE` shape — those five plus
      LINEMODE's `MODE` — now build it through one helper, so a new option of that shape gets the
      escaping by construction rather than by remembering. Writing it turned up a double-escaping
      bug in its own single-byte overload, caught by the test pinning that overload against the
      general one.

- **CHARSET's `TTABLE-IS` did not escape `IAC` in the translation table it sent.** RFC 2066: "All
  octets of value 255 (other than IAC) MUST be quoted to conform with TELNET requirements." A
  translation table maps between character sets, so an entry for any 8-bit charset's `0xFF` — ISO
  8859-1 `ÿ`, for one — puts that byte in the payload, and `SendTTableAsync` copied it in raw.
  - Worse than a desync: the receive side already collapses `IAC IAC` back to one literal byte, so an
    unescaped `0xFF` was read as the start of an escape and the table came back with bytes missing.
    Sending `[0, 255, 65, 255, 255, 66]` read back as `[0, 65, 255, 66]` — this library mis-parsed its
    own output, the same one-directional asymmetry that was fixed for ENCRYPT and AUTHENTICATION.
  - CHARSET's other payloads could never reach it: `ACCEPTED` and `REQUEST` build their charset lists
    with `Encoding.ASCII`, which maps anything outside 0x00–0x7F to `?`.

- **EOR, GMCP, MSDP and MSSP now answer a wrong-direction negotiation instead of ignoring it.** All
  four were written on the assumption that each role only ever sees one direction of its option, so
  a client receiving an unsolicited `DO` fell into a handler meant for a server and answered nothing
  at all. RFC 1143 does not allow that: "a TELNET implementation MUST refuse (DONT/WONT) a request
  to enable an option for which it does not comply with the appropriate protocol specification."
  A peer that asked and got silence waits, and some wait forever.
  - **EOR, GMCP and MSDP now answer `WILL`**, because this library genuinely complies in either
    role. RFC 885 negotiates EOR "independently for each direction" and asks the receiver of a `DO`
    to emit the marker, which `PromptTerminator` does on negotiated state alone; GMCP's and MSDP's
    specifications both say that once enabled "both the client and the server can send"
    subnegotiations, and `SendGMCPCommand` / `SendMSDPCommand` contain no mode references at all.
    Refusing something the library can do would be the wrong reading of "does not comply".
  - **MSSP now answers `WONT`.** It reports a server's own status, and its specification defines no
    client-side report — every variable in it flows server to client — so a client has nothing it
    could comply with. It previously answered a `DO` by serving a report, which is wrong twice over:
    a subnegotiation is not an answer to a `DO` under RFC 854, and with no report configured what
    went out was an empty `IAC SB MSSP IAC SE`.
  - **A server's behaviour is unchanged, deliberately.** All four announce `WILL <option>` on
    initialisation, as their specifications ask, so the `DO` that follows is the peer *agreeing* —
    and RFC 1143 has an agreement noted rather than answered, since answering it invites a
    negotiation loop. A server receiving `DO MSSP` still responds with its report, which is what the
    MSSP specification asks for by name. Both are now pinned by tests, so a later change to the
    client side cannot quietly turn a server into a loop.
  - The RFC 854 pairing that decides *which* verb answers which — `DO` is answered `WILL`/`WONT`,
    `WILL` is answered `DO`/`DONT`, and a `DONT` or `WONT` is answered not at all — now lives in one
    internal helper that the interpreter's unclaimed-option refusal and every protocol share, rather
    than being written out by hand in each. It is asymmetric, and two of the implementation notes
    found while checking it had it backwards.

- **A client no longer silently accepts `DO ECHO`, and a server no longer accepts `WILL ECHO`.**
  `EchoProtocol.OnPeerNegotiatedAsync` routed every verb to a handler written for one role —
  `OnDoEchoAsync`'s own log line reads "Client requests server to echo", true only when this side is
  the server — with no check on which role this side has. So a client asked to echo answered nothing
  and set `_willEcho` anyway, believing it had agreed to something it never acknowledged; and a
  server offered an echo answered `DO ECHO`, turning echoing on at both ends. RFC 857 has a party
  receiving `DO ECHO` answer with `WILL ECHO` or `WONT ECHO`; silence is not one of the options. Both
  wrong-direction offers are now refused, `WONT ECHO` and `DONT ECHO`.
  - Not because clients may not echo: RFC 857 permits either side to, "neither, either, or both
    directions may be operating simultaneously in echo mode". The client refuses because it does not
    implement echoing and the RFC's default is `WONT ECHO`. The server refuses because it announced
    `WILL ECHO` on initialisation and is therefore already echoing — and RFC 857 warns that with both
    ends echoing, characters are "echoed back and forth indefinitely", requiring "care ... that if
    one site is echoing, echoing is not permitted to be turned on at the other".
  - Refused inside the protocol rather than by the interpreter's unsupported-option refusal, which
    cannot reach it: that runs only when no plugin claims the option. v3.0.0 got the refusal for free
    because it configured `State.DoECHO` in its server branch only, so the other direction had no
    handler at all; collapsing that branching into one switch during the StateAlchemist migration
    took the fall-through with it.
  - Found by differential testing against the released 3.0.0 engine
    ([#112](https://github.com/HarryCordewener/TelnetNegotiationCore/issues/112)), which is the only
    thing that could have: the property suite asserts the engine never throws, never wedges and
    parses consistently, and a silent non-answer is none of those.

- **NEW-ENVIRON and ENVIRON now decode RFC 1572's and RFC 1408's `ESC` on the receive path.** Both
  RFCs escape the four type bytes inside a name or a value — a literal `VAR` is sent as `ESC VAR`,
  and an `ESC` itself as `ESC ESC` — and `NewEnvironProtocol.AppendEscaped` has always honoured that
  when sending. Neither state machine module decoded it when receiving: the escape leaked through as
  a literal `0x02` and the byte it was escaping was read as a real marker, splitting the value in
  two. The library mis-parsed its own output, which is the same one-directional asymmetry fixed for
  ENCRYPT and AUTHENTICATION above. An `ESC` before a byte that did not need escaping, and a trailing
  `ESC` before `IAC SE`, are consumed as libtelnet consumes them.
  - MNES forbids these bytes inside names and values, so MUD traffic never triggered it. A general
    telnet peer is under no such restriction, and NEW-ENVIRON values arrive pre-authentication.
- **The interpreter no longer discards carriage returns on its own account.** `WriteToBufferAndAdvance`
  dropped `CR` independently of the state machine, so the two layers decided the same policy and the
  lower one won silently. The machine is now the only place that decides. No change under the default
  mode, where the machine never writes one.
- **TERMINAL-TYPE now enforces RFC 1091's 40-character limit when sending.** "The maximum length of
  a terminal type name is 40 characters", and nothing checked. `WithTerminalTypes`,
  `ClientIdentity.Name` and `ClientIdentity.TerminalType` now throw `ArgumentException` naming the
  offending value and its length. Refused rather than truncated because nothing legitimate comes
  close — the longest values the MTTS cycle sends are terminal types like `XTERM-256COLOR`, at 14
  characters — so a limit no real client approaches cannot wrongly refuse one, and silently
  shortening what an application asked to send would be worse than telling it. Receiving stays
  liberal: the limit constrains senders. `ClientIdentity.Version` is unconstrained, since it goes to
  MNES as `CLIENT_VERSION` rather than into a TTYPE response.

- **A CHARSET `REQUEST` offering a translation table was rejected outright.** RFC 2066 allows a
  `REQUEST` to be prefixed `{ "[TTABLE ]" <Version> }` to say the sender will accept a mapping
  between any charset it listed and any the receiver wants. That prefix sits *before* the separator
  octet, and it was never taken off — so the `[` was read as the separator, the whole charset list
  collapsed into one unrecognised name, and a peer was refused even when it offered charsets this
  library supports. Both spellings of the literal are now accepted, because the RFC's format line
  writes `"[TTABLE ]"` while its prose writes `[TTABLE]`, and being strict about which would refuse
  real peers over an ambiguity in the specification. A zero `<Version>`, which RFC 2066 forbids, is
  logged at `Warning` and the table offer ignored, rather than the charset list being thrown away
  with it. The irony this fixes is that `TTABLE-IS` was already implemented: the library could parse
  the table it was refusing to let anyone offer.

- **ENCRYPT and AUTHENTICATION did not escape `IAC` in a subnegotiation payload, in either
  direction.** A credential byte or an encryption key id of 0xFF went out unescaped, where any
  receiver reads it as the `IAC` that ends the subnegotiation and the rest of the stream desyncs; a
  peer that escaped one correctly had its message truncated at that byte instead. Both now double it
  on the way out and collapse it on the way in, as NAWS and MSSP already did. A callback is handed
  the payload, one byte per byte the peer meant.
- **A peer's ENCRYPT `START` and `END` are gated by role and by phase.** RFC 2946 gives them to the
  side that said `WILL`, which here is always a client — so a server receives them and a client
  ignores them with a `Warning`, rather than reporting to its consumer that a stream nobody is
  encrypting has started. One arriving before the option is negotiated is ignored too.

### Fixed

- **TERMINAL-SPEED reported a request that had no adjacent `IAC SE`.** `TerminalSpeedModule`'s
  malformed-byte handler for the `SEND` state had an empty body, alone among the three options with
  such a state — `TerminalTypeModule` and `XDisplayModule` both clear the escape flag there and both
  carry a comment explaining that they must. So a stray byte between a genuine `IAC` and an unrelated
  later `SE` still satisfied the terminator guard, and `IAC SB TSPEED SEND IAC 0x01 SE` reported a
  terminal-speed request. This is the same stale-flag class as the NEW-ENVIRON defect fixed earlier,
  and `MalformedSubnegotiationRecoveryTests` covers that class for every other such state — it missed
  only this one.

- **Nine states accepted `IAC IAC SE` as the end of a subnegotiation.** RFC 855 makes `IAC IAC` one
  data byte 255, so the `SE` after it is data and the frame is not over. Those nine latched their
  escape flag to true rather than toggling it, so a doubled `IAC` terminated the subnegotiation one
  byte early. The twelve states that buffer a payload already toggled, and were correct.
  - Observable in MXP: `IAC SB MXP IAC IAC SE 'A' IAC SE` ended early and the `'A'` leaked into the
    ordinary text stream as data.
  - Observable in MCCP2 and MCCP3 as the harm those modules' own comments warn about — inflation
    starting at the wrong stream position.
  - Also corrected in FLOWCONTROL, CHARSET's ending marker, ENCRYPT's `END`, and the `SEND` states of
    TERMINAL-TYPE, TERMINAL-SPEED and X-DISPLAY-LOCATION.

- **FLOWCONTROL discarded an escaped command byte and ended the subnegotiation early.** It was the
  one payload-carrying option implementing no un-doubling at all: its capture took a single byte
  rather than a run, and its `IAC` handler latched, so a doubled `IAC` never reached the command
  byte. RFC 1372 defines only commands 0 through 3, so a 255 is not a command this library acts on —
  but dropping it silently and ending the frame a byte early are separate wrongs from it being
  meaningless.

- **CHARSET's request text and TERMINAL-SPEED's speed text accumulated without a ceiling.** Five
  sibling states carry an 8192-byte cap with a comment saying it "exists only to bound a peer that
  never sends IAC SE"; these two buffered into an unbounded `List<byte>`, so a peer that opened the
  subnegotiation and kept sending grew it until the process ran out of memory. Both are now bounded
  the same way, and an overflowed report is dropped rather than delivered truncated — a cut-short
  charset list names a different set of charsets than the peer offered, and a cut-short
  `transmit,receive` parses as a different speed.

### Added

- **`MsdpWireEscapingTests`**, covering what MSDP puts on the wire. `SendMSDPPayloadAsync` and
  `SendMSDPCommand` escape correctly and always have, but nothing asserted it — the behaviour was
  documented in a comment and nothing held it in place, while GMCP, MSSP, NAWS, ENCRYPT and
  AUTHENTICATION all had tests for theirs. Covers the framing, a literal `0xFF` in a payload and in a
  command argument, a payload with no `0xFF` going out verbatim, and the round trip back through the
  machine.

- **`CarriageReturnMode`, and a choice about what a carriage return means.** A `NUL` after a carriage
  return used to reach the consumer as a literal `0x00` inside the line, which matches no RFC and no
  other implementation — every one checked consumes it. That part was simply a defect. What `CR NUL`
  *means*, though, two standards read two ways, and both are right about their own case: RFC 1123
  §3.3.1 requires that "CR LF and CR NUL MUST have the same effect on an ASCII server host when
  received as input", while RFC 854 and libtelnet's `TELNET_FLAG_NVT_EOL` make it a literal carriage
  return. So it is now a setting:
  - `.DropCarriageReturns()` — discard it, and consume a `NUL` that follows. **The default**, and
    what this library has always done apart from the leaked `NUL`. A consumer that sets nothing keeps
    what it had.
  - `.TreatCarriageReturnNullAsLineEnd()` — `CR NUL` ends the line, per RFC 1123. What a server
    accepting arbitrary telnet clients wants, since some send `CR NUL` for the end-of-line key.
  - `.PreserveCarriageReturns()` — deliver a literal `CR`, per RFC 854. What a client wants when the
    peer's carriage returns carry meaning, such as a MUD overprinting an ASCII spinner.
  - `.WithCarriageReturnMode(CarriageReturnMode)` takes the enum directly. `CR LF` ends a line in
    every mode, and so does a bare `LF`. See
    [Line endings and carriage returns](docs/guides/line-endings.md).
  - Receive only. This library adds no outbound line terminator and still does not; what you write is
    what goes out.

- **A property-based regression suite for the negotiation engine.** Seven invariants asserted over
  generated input rather than over hand-picked examples, because the 899 example-based tests were
  written alongside the StateAlchemist migration and so show that the new engine matches the new
  tests rather than that it matches the released one. Streams are built from weighted telnet tokens
  — well-formed frames, mutations of them, bare verbs, adversarial bytes — with each option's
  payload grammar taken from its RFC rather than from this library's implementation of it. A
  counterexample is shrunk to a minimal byte array and printed as a C# literal to be committed as
  an ordinary named test.
  - The properties: a chunked stream parses identically to a whole one; `FireAsync` never throws;
    any garbage plus a resynchronisation recovers; escaping round-trips for any payload; IAC-free
    text arrives intact; `SubnegotiationBuffer` stays inside its cap; and an MCCP stream is either
    delivered or stopped, never an OOM and never a throw onto the read loop.
  - Each one is verified by mutation — the invariant is broken on purpose and the property has to
    fail — because a property that cannot fail reads as evidence while providing none.
- **`EnvironEscapeDivergenceTests`**, recording that NEW-ENVIRON and ENVIRON do not *un*escape on
  the receive path. RFC 1572 and RFC 1408 both require the type bytes to be escaped inside a name or
  a value — `ESC VAR` for a literal `VAR`, and so on — and `NewEnvironProtocol` honours that when it
  sends, but neither module has any transition for `ESC` when receiving, so the escape leaks through
  as a literal `0x02` and the byte it was escaping is read as a real marker, splitting the value.
  The library would mis-parse its own output: the same one-directional asymmetry that was fixed for
  ENCRYPT and AUTHENTICATION above. Recorded rather than fixed because it needs guards on the marker
  transitions and a decision about how those interact with the generated machine's run batching,
  which deserves its own change. An escape-heavy payload does at least not wedge the connection, and
  that is asserted too. MNES forbids these bytes inside names and values, which is why the gap went
  unnoticed.
- **`CarriageReturnPolicyTests`**, pinning what the core machine does with `CR`, `LF` and `CR NUL`.
  Note that RFC 854 defines `CR NUL` as a bare carriage return in the data, and this library
  delivers the `NUL` to the consumer as a literal `0x00` inside the line. That predates the
  migration and changing it would change what every existing consumer receives, so it is recorded
  rather than altered.

- **`EncryptionTests`**, the first tests `EncryptionProtocol` itself has had: negotiation both ways,
  the `SUPPORT` and `IS` bodies, the NULL rejection, `START` and `END`, and every send method's
  frame. `AuthenticationTests` gains the escaping pair.
- **MCCP now bounds how far a peer's stream may expand** — 200:1 cumulatively once it has produced
  more than a mebibyte, `.WithMaxExpansionRatio(n)` to change it. The existing limits bound the
  memory a peer can make this side hold, not the work of getting there: one compressed byte can
  inflate to 1,032, and measured in Release, 4 KiB of deflate holding 4 MiB of zeros costs about
  430 ms of a core against about 1 ms for 4 KiB of plain telnet. Past the ceiling the stream is
  treated as a corrupt one — `Error` log, inflater stopped, nothing further delivered — so nothing
  is thrown onto the read loop. The default is an order of magnitude above anything a real MCCP
  stream reaches.
- **Fluent builder configuration for ENCRYPT and CHARSET's encoding callback.**
  `WithEncryptionTypes`, `OnEncryptionSupport`, `OnEncryptionRequest`, `OnEncryptionStart` and
  `OnEncryptionEnd` had no `PluginConfigurationContext<EncryptionProtocol>` extension, and neither
  did `CharsetProtocol.OnCharsetChange`, so the chain the documentation showed did not compile —
  those settings could only be applied through `GetPlugin<T>()` after `BuildAsync()`, by which point
  the plugin's initial negotiation has already gone out. Every other plugin's settings were
  reachable from the chain; these now are too.

## [3.0.0]

### Breaking
- **OneOf is no longer a dependency, and `ParameterizedTriggers` is internal.** `OneOf<byte, Trigger>`
  was the parameter the interpreter's state machine passes with a trigger; nothing else in the library
  used OneOf. `ParameterizedTriggers` was the one public type that exposed it, and it only ever served
  the interpreter, whose own `ParameterizedTrigger` was already internal.
  - Code that used OneOf through this package, without referencing it, needs its own
    `PackageReference` to `OneOf` now: no dependency group lists it.
  - Code that used `ParameterizedTriggers` has nothing public to move to. Compiled against 2.x, it
    fails to load the type.

### Changed
- **The trigger parameter is a C# 15 union, `ByteOrTrigger`, on every target.** It holds the byte a
  data trigger was read from, or, for the safe interpreter's recovery fire, `Trigger.Error`. Handlers
  take the byte with `is byte`.
  - It is a hand-written `[Union]` struct with the non-boxing `HasValue`/`TryGetValue` members, so
    constructing and matching one allocates nothing. The `union ByteOrTrigger(byte, Trigger);`
    shorthand stores its value as an `object?`, which boxes every byte read: 24 bytes each on x64.
  - .NET 11 supplies `UnionAttribute` and `IUnion`. On `netstandard2.0`, `net8.0` and `net10.0` the
    library defines internal copies, which the language allows. Every target is compiled with the
    .NET 11 SDK, so each one uses the same union.
  - Plain text skips the parameter entirely. The shortcut that bypasses the state machine now hands the
    line buffer the byte it read, where before it wrapped it in a `OneOf` first.
  - The transition trace log prints the parameter as its value: `--[Error(Error)]-->` where it used to
    print `--[Error(Trigger: Error)]-->`, and `65` where it used to print `System.Byte: 65`.
- **`global.json` rolls forward only within .NET 11** (`latestFeature`, was `latestMajor`). A machine
  with a later major SDK installed builds with the newest 11.0 SDK instead of that later SDK. CI always
  uses the pinned 11.0 SDK, and a later major's new analyzer warnings, which this build treats as
  errors, could otherwise fail local builds that pass in CI.

## [2.18.0]

### Added
- **A `net11.0` build, compiled against .NET 11 RC1.** The package now ships `lib/net11.0` beside
  `netstandard2.0`, `net8.0` and `net10.0`, and it passes the same Native AOT and trimming analysis
  as the other .NET targets. .NET 11 moved `Microsoft.Extensions.DependencyInjection.Abstractions`,
  `Microsoft.Extensions.Logging.Abstractions` and `System.IO.Pipelines` into the shared framework,
  so the `net11.0` dependency group names only `OneOf` and `stateless`: a .NET 11 consumer takes
  those three from the runtime instead of pulling 10.0 packages.
  - The unit tests run on `net11.0` too, and CI tests all three runtimes.

### Changed
- **Building from source needs the .NET 11 SDK, RC1 or later.** `global.json` pins
  `11.0.100-rc.1.26425.128` and rolls forward to any newer SDK, and CI installs the SDK it names.
  Consumers are unaffected: the `net8.0` and `net10.0` assemblies are built the same way as before.

## [2.17.0]

### Fixed
- **A server that starts MCCP with v1's marker was read as garbage.** MCCP v1 (option 85, COMPRESS)
  announces its stream with `IAC SB COMPRESS WILL SE` -- a subnegotiation with no `IAC` before its
  `SE`. Option 85 had no trigger, so the marker fell to the unsupported-subnegotiation skipper, which
  reads on for an `IAC SE`: through the zlib stream behind the marker until the compressed bytes
  happened to spell one, after which the rest of the connection reached the host as text. Found on
  Children of the Night (a GodWars derivative), which offers both versions, is told `DONT COMPRESS`
  and `DO COMPRESS2`, and starts compressing behind the **v1** marker anyway; every line after its
  connect screen arrived as binary noise, telnet negotiation inside the stream included.
  - A client now honours the v1 marker as the start of the server-to-client stream. What follows it is
    zlib whatever was agreed, so declining to inflate it could never make it plain text. v1 is still
    never *negotiated* -- an offer is refused, and MCCP2 is what gets accepted.
  - `OnCompressionEnabled` reports such a stream as version **1**, which is what the wire said.
    `IsMCCP2Enabled` is true for it: v1 and v2 are the same server-to-client stream announced two ways,
    and share one flag, so either marker arriving while that stream runs is a repeat and is ignored
    rather than allowed to replace the inflater.
  - A server consumes the marker without inflating anything: v1 only ever compressed server output.
    It is not left to the unsupported-subnegotiation skipper, whose exit is `IAC SE`, because the
    marker's bare `SE` would not end the skip and the client's plain text would be read as payload.
  - `Trigger.MCCP1 = 85` is new. `State.NegotiatingMCCP1` and `State.CompletingMCCP1` are appended
    to the end of the `State` enum, like 2.16.0's MXP states, so no released member is renumbered. A
    new test pins the last member of each release, so a future insertion fails the build.
- **An offer of an option with no trigger was refused as option 0.** Such a byte reaches the state
  machine as `Trigger.ReadNextCharacter`, whose value is 256, and the safety net wrote the *trigger*
  back as the option byte -- `(byte)256`, so `IAC WILL 200` was answered `IAC DONT 0`. The peer was
  refused BINARY, which it never offered, and never heard an answer about the option it did. The
  refusal now names the byte that arrived.

### Changed
- **Ordinary text that happens to be an option number no longer fires the state machine.** The 2.14
  shortcut wrote only *unnamed* bytes straight to the line buffer; but a space is TSPEED (32), `[` is
  MXP (91), and `E F V W ! " # $ % & ' *` and CR are all named too, so every space of prose and every
  colour escape still paid for a full transition (~3.3 KB). In `ReadingCharacters` every trigger but
  `IAC` and `NEWLINE` is the same plain re-entry, so the shortcut now takes them all. A line made only
  of such bytes went from ~2,900 bytes allocated per byte read to under the 700 ceiling the existing
  allocation test holds ordinary text to. Adding `MCCP1` would otherwise have added `U` to that list.

## [2.16.0]

### Fixed
- **MXP negotiated but never actually started.** `MXPProtocol` treated `IAC DO MXP` as the end of the
  handshake, when it is the middle of it. Both the [MXP specification](https://www.zuggsoft.com/zmud/mxp.htm)
  and [Gammon's server guide](https://www.gammon.com.au/mushclient/addingservermxp.htm) have the server
  answer `DO` with `IAC SB MXP IAC SE` -- the marker that tells the client "MXP output starts here" --
  and MUSHclient, among others, stays in plain telnet until it arrives. It was never sent: the plugin
  set `_mxpEnabled = true`, fired `OnMXPEnabled`, and stopped, so a host that dutifully switched to
  MXP rendering on that callback then wrote tags and entities to a client that was still showing them
  to the player verbatim -- `&quot;` and `&lt;` printed as text, `ESC[1z` line modes discarded as an
  unrecognised escape. MXP was the only protocol plugin here that never sent a subnegotiation.
  - The server now sends `IAC SB MXP IAC SE` on `DO`, **before** invoking `OnMXPEnabled`, so a host
    that swaps renderers in that callback cannot get a tag onto the wire ahead of the marker.
  - The client now recognises the marker. It previously had no `SubNegotiation` transition for option
    91 at all, so a correct server's marker fell through to the safety net and was skipped as an
    unsupported subnegotiation -- this library could not talk to a conforming MUD either. Unlike
    MCCP's identically shaped marker it does not reframe the stream, and a test covers ordinary text
    continuing to arrive after it.
  - A repeated `DO` (or a repeated marker) no longer re-sends the marker or re-runs `OnMXPEnabled`.
    The marker means "output starts here"; restating it mid-session, in a stream whose tags are
    already flowing, is not something to obey. This matches the transition-only `OnNegotiatedAsync`
    contract from 2.9.0.
  - A start marker with no `WILL`/`DO` exchange behind it is refused. The marker says when a
    negotiated option *begins*; it cannot stand in for negotiating it, and obeying a cold one would
    run the host's activation callback for an option the peer never asked for.
  - `OnProtocolEnabledAsync` no longer sets `_mxpEnabled = true`. That hook means "the plugin is
    attached and processing", which is what `IsEnabled` reports; letting it set `IsMXPActive`
    recreated exactly the `IsEnabled`/`IsNegotiated` conflation 2.9.0 was added to end.

### Changed
- **`OnMXPEnabled` now fires when MXP output actually begins, not when the option is negotiated.**
  On the server that is immediately after the start marker is sent, so in practice unchanged. On the
  client it has moved: the callback used to fire on the server's `WILL`, which says only that the
  server *can* speak MXP. A client that starts parsing tags there is parsing a stream that is not yet
  MXP. `IsMXPActive` keeps its old meaning -- the option is negotiated -- and a new
  `IsMxpModeStarted` reports whether the start marker has been sent (server) or seen (client).
- `State.NegotiatingMXP` and `State.CompletingMXP` are appended to the end of the `State` enum
  rather than filed under its MXP region. The enum is public with implicit values, and C# inlines an
  enum constant into the assembly that names it — so a plugin compiled against an earlier package
  carries the numbers, not the names. Inserting into a region renumbers every member after it, and
  that plugin would then configure a state other than the one it was written against. A comment on
  the enum now says so; anything new goes at the end.
- Line modes (`ESC[0z` open, `ESC[1z` secure, `ESC[6z` lock secure, ...) are still deliberately not
  sent from this library. They are in-band output, not negotiation, and which of its lines a game is
  willing to let carry live tags is that game's policy.

## [2.15.0]

### Added
- **MSDP carries a type of your own, in both directions, without reflecting over it.**
  `MSDPLibrary.ReportVariables(value, encoding, MyContext.Default.MyType)` writes one out and
  `MSDPLibrary.Scan(bytes, encoding, MyContext.Default.MyType)` reads one back, through the contract
  the `System.Text.Json` source generator writes at compile time. `MSDPServerModel.SerializerOptions`
  is the same thing for a variable's value, so `Sendable_Variables` can hand back a `Room` rather
  than a hand-built JSON string. There are `JsonNode` overloads for callers already holding one, and
  `MSDPLibrary.ScanToJson` for callers who want the JSON.
- **The library is checked for trimming and Native AOT.** `IsAotCompatible` is on for the `net8.0`
  and `net10.0` builds, and warnings are errors, so a reflection-based call cannot get back in. What
  it took to get there: MSDP's receive path wrote its JSON with `JsonSerializer.Serialize(object)`
  and its send path read values with `JsonSerializer.SerializeToNode(object)` — both resolve types at
  runtime. The JSON is now written straight from what was scanned with a `Utf8JsonWriter`, and a
  value's shape is decided by what it *is* (named members, enumerable, or text) rather than by
  reading its type. Verified beyond the analysers: a console app that round-trips a type through MSDP
  publishes with `PublishAot` and runs as a 2.5 MB native binary.

### Changed
- **The F# assembly is gone: MSDP's translation between bytes and JSON is C# now, inside the main
  assembly.** `TelnetNegotiationCore.Functional.dll` was a second DLL in the package for one ~100-line
  module, and — because F# code cannot run without it — it made `FSharp.Core` a hard dependency of
  every consumer of this library, F# or not: an 11 MB restore (a 2.3 MB assembly plus thirteen
  localised resource assemblies) to parse `MSDP_VAR`/`MSDP_VAL` byte pairs. It is now
  `TelnetNegotiationCore/Functional/MSDPLibrary.cs`, the package ships one assembly per target
  framework, and the `FSharp.Core` dependency is removed.
  - **`MSDPLibrary.MSDPScan` and `MSDPLibrary.Report` keep their namespace, their names and their
    signatures**, so calling code compiles unchanged. It is a binary break, not a source one: the type
    now lives in `TelnetNegotiationCore.dll`.
  - A scan returns `SortedDictionary<string, object>` / `List<object>` / `string` where it used to
    return an F# `Map`, list and string. Keys stay ordinal-sorted, which is what F#'s `Map` gave, so
    the JSON a caller serializes from a scan is byte-for-byte what it was.
  - The F# module's own `Trigger` enum and its `MSDP_VAR`, `MSDP_VAL`, `MSDP_TABLE_OPEN`,
    `MSDP_TABLE_CLOSE`, `MSDP_ARRAY_OPEN` and `MSDP_ARRAY_CLOSE` values are removed; they duplicated
    `TelnetNegotiationCore.Models.Trigger`, which has had all six since before the F# project existed.
  - Behaviour was checked by running both implementations side by side over 200,000 random byte
    sequences and 100,000 random JSON documents: identical output, and identical exception types where
    they throw, apart from the two fixes below.
  - The scan is also no longer quadratic. The F# walked the payload with `Seq.skip`/`Seq.takeWhile`,
    building a fresh chain of enumerators for every byte it consumed; the C# indexes the buffer.

- **`MSDPServerModel`'s shape changed with the MSDP fixes below.** `Sendable_Variables` and
  `Reportable_Variables` are `Dictionary<string, Func<object?>>` rather than `Func<HashSet<string>>`;
  `Reported_Variables` is an `IReadOnlyCollection<string>` of what is being reported rather than a
  dictionary of callbacks; `NotifyChangeAsync(variable)` no longer takes the new value; and
  `SetCallbackAsync` is new. `MSDPServerHandler` takes an optional `ILogger`, which is what says why
  a request naming something the server does not offer went unanswered.
- **The package no longer depends on `Microsoft.CSharp` for `netstandard2.0`.** It was there for
  `dynamic`, which is gone with the change below.
- **`MSSPConfig.Extended` is `Dictionary<string, object>` rather than `Dictionary<string, dynamic>`.**
  The same type at runtime, and the code around it only ever type-switched on the values — but
  `dynamic` drags in the C# runtime binder, which needs runtime code generation and was the other
  thing standing between this library and Native AOT.

### Fixed
- **A literal `IAC` inside an MSDP or GMCP payload was dropped on the way in.** `IAC IAC` in a
  subnegotiation is one 0xFF data byte (RFC 854), and both protocols' send paths double it — but
  neither captured the byte when un-escaping it, because the capture is registered for every trigger
  *except* `IAC`. So a value carrying one arrived a byte short, and the two directions disagreed
  about a message the library itself had written. (MSSP had this fixed in 2.9.0; these are its twins,
  one of them in the same file.)
- **A variable declared inside an MSDP array threw `InvalidCastException`.** An array holds values,
  so `MSDP_ARRAY_OPEN MSDP_VAR "X" …` is malformed — but the payload comes from an untrusted peer and
  the documented contract for malformed input is `InvalidDataException`, which is what a direct
  caller of `MSDPScan` now gets. (The protocol path caught it either way.)
- **A value carrying an MSDP marker is refused instead of forging one.** "Variables and values cannot
  contain the NUL, MSDP_VAL, MSDP_VAR, MSDP_TABLE_OPEN, MSDP_TABLE_CLOSE, MSDP_ARRAY_OPEN,
  MSDP_ARRAY_CLOSE or IAC byte" — bytes 0 to 6 were written through verbatim, so a value containing
  byte 3 opened a table in the middle of the message and the peer read a different structure than the
  one sent. Writing one now throws `InvalidDataException` naming the value. `IAC` remains allowed
  because the send path doubles it, as RFC 854 requires.
- **`MSDPServerHandler` did not implement MSDP.** Every response in the specification is a
  subnegotiation whose payload is one or more variable/value pairs —
  `IAC SB MSDP MSDP_VAR "HINT" MSDP_VAL "THE GAME" IAC SE` — and not one of the handler's four
  answering paths produced that. It is now checked against the specification's own examples.
  - **Nothing it sent was framed.** The MSDP payload went to `WriteToNetworkAsync` bare, so control
    bytes 1–6 and the variable names around them arrived as ordinary output, in the middle of the
    game's text, with no `IAC SB MSDP` … `IAC SE` around them and no `IAC` escaping. Sending now goes
    through `TelnetInterpreter.SendMSDPPayloadAsync`, which frames and escapes it — the same path
    `SendMSDPCommand` uses, which is now written in terms of it.
  - **`SEND` could not answer with a value.** It built `$"{{{var}:{val}}}"`, which is not valid JSON
    (the name and value are unquoted), so it threw before sending anything; and `val` came from
    `HashSet<string>.TryGetValue`, which hands back the name you looked up — so the value, had it
    parsed, would have been the variable's own name. `Sendable_Variables` and `Reportable_Variables`
    are now `Dictionary<string, Func<object?>>`: a name mapped to a function reading its current
    value. The list a client is offered and the value it is then sent come from one place and cannot
    disagree, and a value may be a string, a number, a collection (an MSDP array) or an object (an
    MSDP table). A variable the server does not offer is left unanswered rather than answered with an
    invented value.
  - **`LIST` answered with an unnamed array.** `MSDP_ARRAY_OPEN MSDP_VAL "LIST" …` with no
    `MSDP_VAR "COMMANDS" MSDP_VAL` in front of it leaves the client holding values it cannot
    attribute to anything. The list is now named, as in the specification's handshake. `LISTS` — "an
    array of lists supported by the server", promised in the handler's own documentation — is
    answerable at last.
  - **`REPORT` never reported.** `MSDPServerModel.Reported_Variables` was an expression-bodied
    property returning a *new* empty dictionary on every access, so registering a variable wrote into
    a throwaway, `NotifyChangeAsync` never found anything, and `LIST REPORTED_VARIABLES` was always
    empty. It has a backing store now (a `ConcurrentDictionary`, since the registrations are written
    from the read loop and read from game code), `REPORT` sends the variable immediately and again on
    every change, and `UNREPORT` stops it. `NotifyChangeAsync(variable)` no longer takes the new value
    — it re-reads it, so what a client is told and what a `SEND` would answer cannot differ.
  - **`RESET` did nothing at all.** It looked the group up in `Reportable_Variables`, discarded the
    result and returned, never calling the model's reset callback. It now hands each named group to
    the consumer, and clears the reporting registrations for `REPORTED_VARIABLES`, whose initial
    state is that nothing is being reported.
  - **Every list was empty whatever the consumer configured.** `Lists` captured the `Commands`,
    `Configurable_Variables` and other delegates while the constructor was running — before the
    object initialiser that sets them had run — so it answered from the defaults for the life of the
    connection. The groups are resolved when the client asks.
  - **A configurable variable set by the client went nowhere.** A client answering
    `MSDP_VAR "UTF_8" MSDP_VAL "0"` was dropped on the floor, though the server had advertised
    `CONFIGURABLE_VARIABLES`. `MSDPServerModel.SetCallbackAsync` receives it — the callback the
    constructor's documentation has described since it was written, while the parameter beside it
    was wired to RESET. A variable that was never advertised as configurable is still ignored.
  - **Only the first command in a message was answered**, though a subnegotiation may carry several
    variables, as the specification's configurable-variable example does. All of them are answered
    now, and several variables asked for in one `SEND` come back in one subnegotiation, in the order
    asked.
- **MSDP is now verified against its specification, in both directions.** Every byte sequence the
  document shows is decoded into what it means and written back out from that meaning, the two
  spellings of a list of values are checked to agree, and the handshake runs end to end between a
  real client and a real server wired to each other — including a reported variable changing and
  reaching the client again.
- **A variable carrying several values without an array around them scanned as garbage.** The
  specification's own `SEND` example is `MSDP_VAR "SEND" MSDP_VAL "AREA_NAME" MSDP_VAL "ROOM_NAME"`;
  the scanner read the second `MSDP_VAL` as the start of a new message, discarded the variable and
  everything accumulated before it, and returned the bare string `"ROOM_NAME"` — which then threw in
  the handler. Repeated values now scan as that variable's list of values. Checked against the F#
  implementation over 100,000 random well-formed payloads: this is the only case where they differ.
- **A JSON null no longer throws on its way to the wire.** `MSDPLibrary.Report` had a branch for
  `JsonValueKind.Null` that could never be reached — a null property value or array element parses to
  a *null* `JsonNode`, not to a node of kind `Null` — so `{"HP":null}` came out as a
  `NullReferenceException` from inside `MSDPServerHandler`'s send path rather than as MSDP's
  conventional `-1`. It is `-1` now, as the unreachable branch always intended.
- **A deeply nested MSDP payload can no longer take the process down.** Nesting decides how deep the
  scanner recurses and the payload comes from an untrusted peer, so a megabyte of nested
  `MSDP_VAR`/`MSDP_VAL` pairs overflowed the stack — which no `catch` can save you from. Anything
  nested past `MSDPLibrary.MaxDepth` (64; real MSDP data nests two or three levels) is now rejected
  with an `InvalidDataException`, which the MSDP receive path already catches, logs and drops the
  message for.
- **`System.Text.Json` is now declared as a `netstandard2.0` dependency of the package.** The library
  has always used it there, but it reached the package only transitively through the F# project, whose
  `PrivateAssets="all"` reference kept it out of the nuspec — the same shape as the missing
  `FSharp.Core` fixed in 2.5.1, and the same symptom for a `netstandard2.0` consumer that does not
  already reference it themselves: an assembly load failure on the first MSDP or GMCP message rather
  than a missing package at restore.

## [2.13.0]

### Added
- **MCP, the MUD Client Protocol (2.1), as two plugins.** `MudClientProtocol` is the session layer and its
  package negotiation: the `#$#` framing, the `#$"` quoting rule, the version handshake, the
  authentication key, and the `mcp-negotiate` exchange that settles which packages the two sides
  share. `mcp-negotiate` is a package in the specification's terms, but it is the one package every
  MCP 2.1 implementation is REQUIRED to speak, so it is not a choice a consumer makes and is not a
  plugin they have to register. Packages that *are* a choice get their own plugin depending on this
  one. Configure it all from one builder chain with `.OnMcpMessage(...)`,
  `.SupportsMcpPackage(...)` and `.OnMcpNegotiationComplete(...)`.
  - Nothing MCP reaches `OnSubmit`: handshake, messages, continuation lines and terminators are
    taken out of the stream, and a line the peer quoted as `#$"…` is delivered unquoted.
  - Multiline messages (`_data-tag`, `#$#* <tag> <key>: …`, `#$#: <tag>`) are carried in both
    directions: they arrive whole and once, on the terminator, and `SendMultilineAsync` writes one —
    the direction `dns-org-mud-moo-simpleedit` needs, a server handing a client a buffer to edit. The
    tag is generated per message and the whole message goes out under one lock, because the peer
    reassembles by tag and a foreign line landing inside it would be read as belonging to whatever
    tag it names. Continuation text runs verbatim to the end of the line, so a string containing line
    breaks becomes several continuation lines rather than one that ends early. Because the peer decides whether a terminator ever arrives, at most 8 may be
    open at a time and at most 4096 continuation lines may accumulate in any one of them.
  - A line beginning `#$#` that fails to parse, carries an unknown message name, or carries the wrong
    authentication key is dropped rather than shown — in a session or outside one, as the
    specification requires of an unrecognised or mangled request. The rule is line-initial, so `#$#`
    inside ASCII art is untouched.
  - `MudClientProtocol.SendOutputAsync` is a server's half of the framing rule: while a session is
    up it quotes a line of real output that begins `#$#`, and one that begins `#$"` (which would
    otherwise lose that prefix to the peer's unquoting). `#$#` mid-line is left alone, and outside a
    session nothing is quoted. `QuoteOutput` exposes the same transformation on its own. It is a
    separate call rather than a hook on the interpreter's send path because quoting is a line-level
    decision and that path is a byte stream.
  - `MudClientProtocol.AnswersOffers` (fluent: `.WithoutAnsweringMcpOffers()`) takes MCP out of the
    stream without ever speaking it — the offer is consumed, nothing is sent back, no session is
    opened. For a consumer that reads connect screens from strangers and has no use for a session:
    of the 57 lines beginning `#$#` across MUIndex's stored connect screens, 54 are exactly this
    offer, in both the quoted and the unquoted spelling. Both are read.
  - `MudClientProtocol.OnOffered` (fluent: `.OnMcpOffered(...)`) reports a server's offer with the
    range the server named, for every well-formed offer, whether or not this side answers it. For a
    client that declines it is the only evidence there will be — `IsNegotiated` stays false because
    no session was opened — so recording that a peer speaks MCP does not require opening a session.
  - A mangled message is ignored rather than half-obeyed, per the specification's own list of what
    counts as mangled: one carrying the same keyword twice (forbidden to send, and a receiver has no
    defined way to resolve it, so taking either value is a guess), and a multiline message whose
    continuation names a key the opening message never declared (delivering what survived would hand
    a consumer a message missing content the peer believes it sent).
  - MCP's `<alpha>` includes the underscore (`<alpha> ::= 'a' | … | 'Z' | '_'`), so message names,
    keywords, package names and authentication keys may all hold one. This is also the only way
    `_data-tag` can be a keyword at all, since a keyword is an `<ident>` and an `<ident>` begins with
    an `<alpha>`. Validators that excluded it turned valid client handshakes away.
  - A multiline message whose `_data-tag` is not an unquoted token is refused. Such a tag can never be
    named on a continuation line, so the message can be neither continued nor terminated and would
    hold one of the eight open slots for the life of the connection — an authenticated peer's cheapest
    way to switch multiline off.
  - Refused rather than mishandled, all three found in review: an authentication key that is not a
    single unquoted token (it is written back unquoted, so a key with a space in it would give a
    session that reports as established and messages that are all malformed); a value carrying a line
    ending passed to `SendAsync` (it would end the message early and put the rest on the wire as a
    line of its own — `SendMultilineAsync` is the mechanism for that); and a negative `McpVersion`
    component (the grammar has no sign, so it could not be read back by any peer).
  - `mcp-negotiate` is terminal after the peer's `mcp-negotiate-end`: a later `mcp-negotiate-can` no
    longer changes `Agreed` after `OnNegotiationComplete` has been handed its snapshot, and a
    repeated end no longer invokes the callback twice.
  - `MudClientProtocol.NegotiatedVersion` (what the session settled on, `min(server-max, client-max)`)
    and `OfferedVersions` (the range the peer named, recorded whether or not it was answered).
  - `MudClientProtocol.PeerPackages`: everything the peer advertised, including packages this side
    does not speak. `Agreed` is an intersection and throws away the larger half, but "what does this
    peer support" is a different question from "what can the two of us do together".
  - **`McpCordProtocol`, the `mcp-cord` package** — named, typed channels multiplexed over the one
    session, which the specification calls strongly encouraged. A cord is not a negotiation: the
    negotiating happened a layer down, and opening one is use of a capability already agreed. It is
    the extension point that lets a consumer define its own channel without a plugin in this library.
    Identifiers follow the specification's role-prefix scheme (`I` for the endpoint that initiated
    MCP, `R` for the responder), messages may be single-line or multiline, an unsupported cord type
    or a message for an unknown cord is dropped, a duplicate close is ignored, and sending on a
    closed cord throws rather than being swallowed, and a `configure` callback that throws leaves no
    reserved identifier behind. At most 64 peer-opened cords at once. Disabling the plugin closes the
    cords it held rather than only forgetting them — a cord handed to a consumer outlives the table,
    and one still reporting itself open would still write to a session that is untouched — and its
    handlers, which stay registered on the session layer, decline while it is disabled. Opening one
    requires the peer to have agreed the package — it is optional, and opening against a peer that
    never advertised it would send a message that peer is obliged to drop.
  - New public models: `McpMessage`, `McpVersion` and `McpCord`.

### Fixed
- **`TelnetInterpreter.WaitForProcessingAsync` returned while the last byte was still being
  handled.** It watched `_byteChannel.Reader.Count`, which goes to zero when a byte is *dequeued*,
  not when the state machine and the consumer's callbacks have finished with it — and the byte still
  in flight is the one that completes a subnegotiation or submits a line. A fixed 100ms delay
  afterwards covered the gap on an idle machine and stopped covering it on a loaded one, which is a
  CI flake rather than a barrier: `CharsetTests.ServerEvaluationCheck` failed on GitHub Actions
  against a server that had answered correctly, and passed on re-run with nothing changed. The wait
  is now on a pair of counters — items accepted onto the channel, items the processing loop has
  finished handling — so it covers the handling and not just the queue. Counted per channel item,
  which is the unit that gets queued, so a caller waiting on compressed input waits for the decoded
  bytes too; and counted in a `finally`, so a callback that throws cannot strand every later barrier
  on a target it can never reach. `additionalDelayMs` stays, and stays at 100ms by default, but it
  now covers only work a consumer starts that is not itself the handling of an input byte — a timer
  a plugin arms, say. Nothing inside byte handling needs it. The unit suite runs about 9 seconds
  faster for it.

### Changed
- **Two framing rules now follow the specification rather than a stricter reading of it**, both found
  by re-reading MCP 2.1 against the implementation.
  - A line beginning `#$"` is unquoted **unconditionally**, not only once a session is negotiated.
    The specification states the translation without any condition, and a server has already begun
    speaking MCP by the time it makes its offer — so a client that waited showed the prefix to the
    reader.
  - A line beginning `#$#` that fails to parse, carries an unknown message name, or carries the wrong
    key is **dropped rather than displayed**, outside a session as well as inside one. The
    specification says to silently drop it or notify unobtrusively; putting it in the output is
    neither. The rule stays line-initial, so `#$#` inside ASCII art is untouched.
- **The internal assembled-line observer hook can now rewrite a line, not only consume it.**
  `TelnetInterpreter.RegisterInputLineObserver` takes a
  `Func<byte[], Encoding, ValueTask<byte[]?>>`: an observer returns the line to carry on with — the
  same bytes or different ones — or `null` to consume it. MCP's quoting rule needs the middle case,
  which the previous `ValueTask<bool>` could only express by consuming the line and re-injecting it,
  reordering it against anything already queued behind it. The hook is `internal`, so no public API
  changed; `MSSPPlaintextProtocol` is the only other caller and is unaffected in behaviour.

## [2.12.0]

### Fixed
- **A prompt's text was left in the line buffer and prepended to the next line submitted.**
  `EORProtocol` and `SuppressGoAheadProtocol` invoked the consumer's prompt callback without
  draining the accumulated partial line, so the next `CRLF` submitted it as the head of a line it
  was never part of. `TelnetInterpreter.TakePartialLineAsPrompt` (public, alongside `HasPartialLine`
  and `HasSeenMarkedPrompt`) now takes the partial line at the boundary and clears it before either
  marker invokes its callback. The text is not lost: it lands on `TelnetInterpreter.LastPromptBytes`.
  Reached through `IProtocolContext.Interpreter`, so no external `IProtocolContext` implementation
  needs to change.
- **A client refused a server's offer to stop sending Go-Ahead, which RFC 1123 §3.2.2 forbids.** A
  client now accepts `WILL SUPPRESS-GO-AHEAD` unconditionally. Losing GA to a server's veto no
  longer loses the prompt: `PacketPatchProtocol` is the fallback. Server mode had the same gap for
  the same RFC, which names Server Telnet explicitly: a peer's `WILL SUPPRESS-GO-AHEAD` now gets a
  `DO` in server mode too, instead of falling through to a default `DONT`.
- **A client answered an inbound `DO SUPPRESS-GO-AHEAD` with `WONT`, refusing the same option in the
  other direction.** The client branch now handles `DO`/`DONT` itself, tracking its own outbound
  suppression separately from the peer's (RFC 858 §5), and honours RFC 854 §3(b): a change of mode
  is always answered, a request to enter the mode already in force is not.
- **A client that had agreed to suppress its own Go-Ahead sent `IAC GA` at the end of its prompts
  anyway.** `PromptTerminator` read the field that tracks the peer's direction, not this end's own.
  A new `SuppressGoAheadProtocol.SuppressesOutboundGoAhead` reads this end's own direction.
- **A burst of ordinary output arriving while a silence-inferred prompt was still held could report
  a phantom prompt mid-burst and truncate the line it interrupted.** `PacketPatchProtocol`'s
  hold-time arm/disarm was idle-driven: an arm placed before a sustained burst survived the whole
  burst, because the channel never emptied out while more was still arriving, so a stale timer fire
  could enqueue its report behind a backlog and drain whatever partial line was standing once it was
  finally read. Arm and disarm are now byte-driven -- every byte disarms, and only a genuinely idle
  byte may re-arm, fresh from the buffer's state at that instant.

### Added
- **`PacketPatchProtocol`, for the servers that mark a prompt with nothing at all.** RFC 854 gives a
  server `IAC GA` and RFC 885 gives it `IAC EOR`; many MUD servers offer neither and end a prompt
  with a bare unterminated fragment. The plugin holds it and calls it a prompt after `HoldTime` of
  silence — 500 ms by default, settable 0–10 s, rejected rather than clamped outside that range.
  Registering the plugin is its whole opt-in; it never arms in server mode. `AddDefaultMUDProtocols`
  adds it only when given an `onPrompt` callback (a consumer who never asked for prompts should not
  lose a held fragment to a guess), and gains an appended, defaulted `packetPatchHoldTime` parameter.
  The first genuine `IAC GA` or `IAC EOR` on a connection retires it permanently, and disabling it at
  runtime through `ProtocolPluginManager.DisablePluginAsync<PacketPatchProtocol>()` disarms it
  rather than leaving an already-armed timer free to fire once more.

## [2.11.0]

### Fixed
- **`IAC GA` now raises the prompt callback.** RFC 854 makes Go-Ahead the server-to-user prompt
  boundary, and a default NVT — one that negotiates neither EOR nor SUPPRESS-GO-AHEAD — ends every
  prompt with it. It was accepted and discarded, so a client that holds an unterminated line until a
  boundary arrives was never told one had arrived. Client mode only: RFC 854 gives GA no meaning in
  the other direction, and that is also the only direction whose suppression this library records.
- **`IAC GA` is a NOP once SUPPRESS-GO-AHEAD is in effect**, per RFC 858. EOR is not consulted —
  RFC 885 is a different marker and says nothing about Go-Ahead.
- **`IAC EOR` is a NOP while the END-OF-RECORD option is not in effect**, per RFC 885. The prompt was
  gated on `IsEnabled`, which is plugin lifetime and true from initialisation, so an unnegotiated
  `IAC EOR` raised a prompt on any connection that merely registered the plugin. It is gated on
  `IsEOREnabled` — the negotiated state — now.

## [2.10.0]

### Added
- **An MSSP report now carries the bytes each value was decoded from, not only the text.**
  `MSSPVariableCollection.Raw(variable)` returns every value of a variable exactly as it arrived, at
  the same indices as the strings, and `RawDefault(variable)` returns the bytes of the default value
  — the one `Default` returns. A peer's declared encoding is not a measurement of the bytes it sends:
  `mud.pkuxkx.net` negotiates CHARSET down to UTF-8 and then sends GBK anyway, because on that game
  the encoding is chosen from a menu on the login screen, which is a later point in the session than
  the negotiation; `bl.mud.at` answers `;UTF-8` and sends ISO-8859-1 umlauts in `DESCRIPTION-DE`.
  Both sides negotiated correctly and the server simply sent something else. Decoding those bytes
  with the negotiated encoding substitutes `U+FFFD` for each one it cannot read, and that
  substitution is not reversible — the original byte is gone before any consumer sees the report —
  so a crawler that wants to make its own decision about a suspect field had no way to make it. The
  strings are unchanged and no callback moved, so this is additive: existing consumers see exactly
  what they saw before, and one that cares reads the bytes beside them.
  - Both transports carry them, so a report is not worth less for having arrived as
    `MSSP-REPLY-START` lines than as a subnegotiation. The plaintext transport finds its tab in the
    bytes rather than reusing the decoded string's tab index, because those two agree only while
    every character before the tab is a single byte.
  - The bytes are copied as each field closes rather than being windows onto the parse buffer, which
    keeps growing and is cleared between reports; a view would be reading someone else's field by
    the time a consumer looked.
  - `Add(variable, value)` still exists and is what a program building a report for itself uses. It
    records an empty entry, so an entry is empty either for a value that never came off a wire or
    for one the peer really did send as zero bytes, which the specification allows.

## [2.9.1]

### Fixed
- **A bare `IAC GA` had no permitted transition from `StartNegotiation` at all**, so a server sending
  one — the original 1983 prompt marker (RFC 854), which predates `EOR` and `SUPPRESS-GO-AHEAD` and
  which several real servers still send regardless of what either side negotiated — always reached
  `OnUnhandledTriggerAsync`: a `Critical` log and a recovery through `Trigger.Error` on every single
  occurrence. Harmless on its own; not harmless when a server pairs a trailing `GA` with another `IAC`
  sequence right behind it. `achaea.com` does exactly that at the moment it starts MCCP2 — the prompt's
  `GA` arrives immediately before `IAC SB COMPRESS2 IAC SE` — and the recovery could cost that marker
  the same way losing any other subnegotiation start would. `StartNegotiation` now permits `GA`
  directly, the same way it already permits `NOP`: consumed and dropped, nothing more, since reacting
  to it as a prompt boundary would be wrong for a connection that also negotiated `EOR` or
  `SUPPRESS-GO-AHEAD` and is sending `GA` for nothing.
- **`Willing`, `Refusing`, `Do` and `Dont` had no permitted transition for `IAC` either**, and each of
  those states expects exactly one more byte: the option number the `WILL`/`WONT`/`DO`/`DONT` was
  about. Measured against `achaea.com` once `EOR`, `GMCP` and `MSSP` were also negotiated: the server
  sent `IAC WONT` with no option byte at all — the very next byte was another `IAC` — immediately
  before the same `IAC SB COMPRESS2 IAC SE` marker. Whatever the server's own reason for the bare
  `WONT`, the unhandled `IAC` there recovered into `Accepting`, which had no idea a subnegotiation was
  about to start; the marker right behind it was read as four bytes of plain text, and the zlib stream
  that followed was never inflated — read as telnet, forever, for the rest of the connection. All four
  states now treat a fresh `IAC` as abandoning the incomplete negotiation and restart parsing from
  there, the same way `IAC IAC` is already handled as an escaped literal from `StartNegotiation`
  rather than through the same generic recovery.
  - Both were found and fixed together because the first one alone was not enough to make MCCP2 work
    against the real server that motivated it: fixing only `GA` still left the second, independent gap
    reachable by the same connection. `GoAheadDuringNegotiationTests` asserts on the absence of a
    `Critical` log entry rather than on any one interleaving's downstream behaviour recovering by
    luck, which is what the first, narrower version of this fix looked like passing under.

## [2.9.0]

### Added
- **`IsEnabled` never meant "the peer agreed to this" — it meant "this plugin is attached", and
  nothing distinguished the two.** `TelnetProtocolPluginBase.InitializeAsync` set `_isEnabled = true`
  the moment a plugin was constructed and registered, which happens before any `WILL`/`DO` byte has
  crossed the wire in either direction. Every downstream check that read `IsEnabled` to mean "is this
  option live" — this library's own `TelnetEORInterpreter`/`TelnetMSSPInterpreter`, and any consumer
  gating behaviour on a plugin's state — was reading a signal that had been true since before
  negotiation started, and stayed true regardless of whether the peer ever answered, refused, or
  later withdrew the option. The only path that could set it correctly, `OnEnabledAsync`, is reachable
  only through `ProtocolPluginManager.EnablePluginAsync<T>()`, which nothing in this codebase calls —
  so in practice `IsEnabled` was a constant, not a signal. A consumer that needed to know "did the peer
  really negotiate MSDP before I send it a request" had no way to ask this library that question, and
  had to work around it by sending unconditionally and absorbing whatever a server that never
  negotiated the option sent back.
  - **`IsEnabled` is unchanged and keeps its existing meaning**: whether the plugin is attached to the
    interpreter and processing. That is a real and useful question — every internal guard that already
    read it to mean "has this plugin been initialized" is still correct — and changing its meaning
    under a name every consumer already reads would have been a silent semantic break, not a fix.
  - **A new, orthogonal `IsNegotiated` property answers the question `IsEnabled` could not**: false
    until the peer has genuinely agreed to the option over the wire, true once a `WILL`/`DO` (or
    `DO`/`WILL`) exchange actually completes in the peer's favour, and false again if the peer refuses
    outright or later withdraws an option it had previously accepted. A matching
    `OnNegotiatedAsync(bool isNegotiated)` — and its overridable `OnNegotiationChangedAsync(bool)` hook,
    named to sit alongside the existing `OnEnabledAsync`/`OnDisabledAsync`/`OnProtocolEnabledAsync`/
    `OnProtocolDisabledAsync` pattern — fires exactly at the point each protocol's own state machine
    resolves that question, giving a consumer a real hook to gate behaviour on instead of the
    always-true `IsEnabled`.
  - **Wired from the real state machine transition, not a second manual switch.** Each protocol already
    implements `ConfigureStateMachine`, the designed extension point for a plugin's own negotiation
    handlers; every protocol under `Protocols/` that negotiates an option over `WILL`/`WONT`/`DO`/`DONT`
    now calls `OnNegotiatedAsync(true)` from the handler entered on genuine acceptance and
    `OnNegotiatedAsync(false)` from the one entered on refusal or withdrawal, for both server mode and
    client mode — the two see opposite halves of the same exchange (a server offering `WILL` and
    reading the peer's `DO`/`DONT`; a client reading an offered `WILL`/`WONT` and answering `DO`), so
    each is wired to the trigger that is a genuine response from the peer, not to this side's own
    outbound announcement. `MSSPPlaintextProtocol` is the one exception worth calling out: it carries
    no `WILL`/`DO` exchange of its own — registering the plugin at all is its whole opt-in, as its own
    documentation already said — so it reports `IsNegotiated = true` from `OnInitializeAsync` rather
    than staying false forever for want of a handshake that protocol does not have.
  - This changes no wire behaviour anywhere — every existing test still passes unmodified — only the
    accuracy of an internal signal nothing was reading correctly before.

## [2.8.3]

### Added
- **A client can now ask for an MSDP variable.** `MSDPProtocol` could negotiate the option and
  receive whatever a server chose to send, but had no way to send anything: `MSDPServerHandler`
  exists to answer a client's `LIST`, `REPORT`, `SEND`, `RESET` and `UNREPORT`, and
  `MSDPClientHandler` — the half that would build those requests — was a stub that threw
  `NotImplementedException`. A consumer negotiating MSDP as a client had the receiving half of the
  protocol and nothing to say with it. `TelnetInterpreter.SendMSDPCommand(variable, value)` sends
  the one wire shape all five commands share — `IAC SB MSDP MSDP_VAR <command> MSDP_VAL <argument>
  IAC SE` — mirroring `SendGMCPCommand`, which already did the equivalent for GMCP. `await
  telnet.SendMSDPCommand("SEND", "PLAYERS")` is the client half of asking a server what it is
  willing to report. Both `SendMSDPCommand` and the existing `SendGMCPCommand` now escape a literal
  `IAC` (0xFF) byte in their payload through the shared `TelnetSafeBytes` — the same helper
  `SendAsync`/`SendPromptAsync` already use — rather than sending it unescaped and desyncing the
  peer's state machine, or reimplementing the doubling a second time.

## [2.8.2]

### Fixed
- **`TelnetInterpreter` never declared `IAsyncDisposable`, so nothing generic ever disposed it** — the class has had a complete `DisposeAsync` for as long as it has had a processing loop: it completes the byte channel, cancels the loop, stops keep-alive, disposes every plugin (MCCP's zlib streams among them), retires the byte transforms and disposes the token source and the write lock. None of that was reachable through the type. C# binds `await using` to a `DisposeAsync` *method* by pattern, not to the interface, so the disposal ran perfectly for anyone who wrote the `await using` by hand — and not at all for a DI container, a `List<IAsyncDisposable>`, or any `is IAsyncDisposable` test, all of which look at the type and found nothing there. A server registering interpreters in a container leaked one interpreter, one processing task and one set of plugin state per connection, with no error to notice it by. The interface is now declared; the method it binds to is the one that was already there, unchanged.
- **Disposing twice threw** — which had been mostly academic while only hand-written `await using` blocks reached the method, and stops being so the moment a container can see it: the container disposes what it owns whether or not the consumer already did. `ChannelWriter.Complete()` throws `ChannelClosedException` on an already-completed channel, which is what came out first, and had it not, `CancellationTokenSource.CancelAsync()` would have thrown `ObjectDisposedException` on the token source the previous call disposed. `IAsyncDisposable` requires repeated calls to be tolerated, so the first caller now takes the whole shutdown and every later one returns having done nothing. The claim is made with `Interlocked.Exchange` rather than a `bool` check-then-set, because the two callers most likely to race are the owner of the connection and the read loop that has just noticed the connection went away, and they are on different threads.

## [2.8.1]

### Fixed
- **A client went permanently deaf when the server ended its MCCP2 stream** — the specification says a server may stop compressing whenever it likes: *"The server may terminate compression at any point by sending an orderly stream end (Z_FINISH). Following this, the connection continues as a normal telnet connection."* 2.8.0 had nothing that noticed. Once the peer's zlib stream ended, `ZLibStream` returned 0 for ever, and every byte after it — plain telnet, by the specification — was fed to the finished inflater and silently discarded. Not an error, not a log line: the connection simply stopped delivering, for the rest of its life. Reported as issue #66, where the connect screen arrives and everything after it is lost.
  - Captured off the wire from `realms.reichel.net:4000` (ROM 2.4) and checked in as `TelnetNegotiationCore.UnitTests/Fixtures/rom-mccp2-stream-end.bin`, which is what the regression test replays — no test contacts the network. The 516 bytes are: option negotiation, `IAC SB COMPRESS2 IAC SE`, 475 bytes of zlib whose last seven are `00 00 FF FF` (a `Z_SYNC_FLUSH`), `03 00` (the final empty block, i.e. `Z_FINISH`) and a four-byte Adler-32, and then **18 bytes of uncompressed telnet**: `IAC DONT TTYPE`, `IAC DONT NAWS`, `IAC DONT NEW-ENVIRON`, `IAC WONT CHARSET`, `IAC WONT MSSP`, `IAC WONT COMPRESS2`. All 18 were being thrown away, including the server's own announcement that it had stopped compressing — so the plugin went on reporting `IsMCCP2Enabled == true` over a connection it was no longer reading.
  - This is why a short session against a failing server looked fine and a longer one did not: the stream ends when the *server* decides to stop, which on ROM is when it drops the connection, so a probe that read the connect screen and disconnected never reached the end and a probe that stayed connected did. It is not a function of how many reads the payload spans.
  - `MCCPInflateTransform` now detects the end of the peer's stream, hands back any bytes the inflater declined to consume — they are past the end of the zlib stream, which makes them the first plain telnet since the marker — and passes everything after it through untouched. `MCCPProtocol` removes the inflater and fires `OnCompressionEnabled(version, false)`, so a consumer learns that compression stopped rather than inferring it from silence. Detection is the same signal on both implementations, and needs no version-specific behaviour from either: a running inflater always empties its input, so input left unconsumed means it has stopped asking, which for zlib means the stream is over.
  - A peer that ends its stream and then offers MCCP2 again now gets a fresh inflater, because the connection really is back to plain telnet at that point. A second `IAC SB MCCP2 IAC SE` *inside* a live stream is still ignored, as in 2.8.0 — that one would throw away the deflate window the rest of the stream is encoded against.
- **`IAC WONT COMPRESS2` arriving inside a live compressed stream tore the inflater out mid-stream** — an option going away is not a stream ending. Only `Z_FINISH` ends a zlib stream, and the bytes already in flight behind such a refusal are still compressed. 2.8.0 removed the inflater on the spot, which handed the rest of the peer's zlib stream to the telnet state machine as if it were telnet and left the plugin believing nothing was running — so the peer's next compression marker installed a **fresh inflater onto the middle of the old stream**, where the first byte read is not a zlib header. That is the only path by which `MCCPInflateTransform` can raise `InvalidDataException` after the first chunk has inflated, and it is the exception reported in issue #66. A refusal that arrives while the stream is open is now logged and the inflating continues until the peer actually ends the stream.
  - For the record, since the exception's text invites the wrong diagnosis: *"The archive entry was compressed using an unsupported compression method"* is .NET's message for **any** zlib `Z_DATA_ERROR`, not specifically a header check. Flipping bits 177 bytes into the deflate data of the capture above — nowhere near a header — produces exactly that message. It does not, on its own, mean the inflater was looking at a stream header.
- **Refusing an option that was not running was reported as a state change** — `IAC WONT COMPRESS2` or `IAC DONT MCCP3` fired `OnCompressionEnabled(version, false)` whether or not anything had been running, and would do so again on every repeat. A peer may refuse an option it never used, and may refuse it twice. With the stream-end handling above it would also have fired a second time on ROM's trailing `IAC WONT COMPRESS2`, which arrives *after* the stream has already ended and been reported. Only an actual stop is now announced.

## [2.8.0]

### Fixed
- **A client sent the operating-system account name to any server that asked for environment variables.** `NewEnvironProtocol` answered a server's `IAC SB NEW-ENVIRON SEND` with `USER` filled in from `Environment.GetEnvironmentVariable("USER") ?? Environment.UserName`, plus a `LANG` hardcoded to `en_US.UTF-8`. There was no opt-in and no way to turn it off — the dictionary was a local variable inside a private method, and the code's own comment said it was meant to be configurable. **The OS account name is frequently a person's real name**, the servers on the other end are run by strangers, and a player connecting to a game had neither consented to telling its administrator what their laptop account is called nor any way to find out that they had. `EnvironProtocol` (RFC 1408) leaked the same value the same way, and also reported the machine's locale as `LANG`.
  - **The default is now empty.** A client sends exactly the variables the application configured, and answers `SEND` with an empty `IAC SB NEW-ENVIRON IS IAC SE` when it configured none — which leaves the server in the same position as one talking to a client that never negotiated NEW-ENVIRON at all, which is most of them. The `SEND` handshake still completes; the server's callback still fires, with nothing in it.
  - **`USER` is never populated from the environment by this library again**, whatever else changes. It is also the wrong variable: RFC 1572 defines `USER` as *the account to log in as* — the telnet analogue of a username prompt — which has nothing to do with the local OS account. An application that genuinely has a login name to send can set one, having decided that itself.
  - **`LANG` is gone.** `en_US.UTF-8` is a straightforward false claim on any non-English system, and the RFC 1408 path's "improvement" on it — deriving the value from `CultureInfo.CurrentCulture` — reported the operator's locale to a stranger instead.
  - A test plants a sentinel in the process environment the old code read from and fails if it reaches the wire; a second test fails if any file under `Protocols/` so much as mentions `Environment.UserName`, `Environment.GetEnvironmentVariable` or `CultureInfo.CurrentCulture` again.
- **Every application built on this library introduced itself as `TNC`.** `TerminalTypeProtocol.ConfigureAsClient` seeded the terminal type list with the literals `["TNC", "XTERM", "MTTS 3853"]`, `_terminalTypes` was private and `TerminalTypes` get-only, so there was no seam a consumer could reach. MTTS defines the **first** TTYPE response as the *client name*, so the slot meant to identify the application carried the name of the library underneath it: an administrator reading their logs could not tell who was visiting, or how to ask them to stop, which is the question a TTYPE exists to answer. `MTTS 3853` was worse than useless — it asserted ANSI, UTF-8, 256 colours, truecolour, MNES and MSLP on the application's behalf, true of a terminal emulator and false of a headless crawler, with no way to correct it. An application now says who it is with `WithClientIdentity`, and a client that says nothing answers `UNKNOWN` rather than borrowing the library's name.
- **A malformed MTTS response from a peer crashed the server-side reader.** `int.Parse(MTTS.Remove(0, 5))` threw a `FormatException` inside the state machine for anything a peer chose to send that started with `MTTS` and did not continue with a number, and parsed the digits under the current culture. It is now an invariant-culture `TryParse` that logs and ignores the entry.
- **A server's `SEND` was read and then ignored: the client always replied with everything it had.** RFC 1572 lets a server ask for particular variables — `IAC SB NEW-ENVIRON SEND VAR USER VAR DISPLAY IAC SE` — and says *"if a list of variables is specified, then only those variables should be sent"*, in the order they were named, with *"a response for each 'type ...' explicitly requested"*. The client parsed those names into a field and then threw them away, answering every `SEND` with its whole variable list regardless of what was asked. Both plugins now answer the request that was actually made:
  - **Only the named variables, in the order they were named.** A server asking for two of six gets two, in its own order rather than the client's.
  - **A requested variable this client does not have is answered as undefined** — its name, carrying no value — rather than being silently dropped, which left the server waiting for something it had asked for. A variable configured with an empty value is a different answer: it is defined, and goes out with an empty `VALUE`. (Previously an empty value was skipped entirely, so an application that configured one sent nothing.)
  - **A type marker with no name after it still means "every variable of that type"**, and a `SEND` with no list at all still means everything, as before. Everything this library sends is a well-known `VAR` — MNES's own names included — so a request for every `USERVAR` is answered by there being none.
  - **Being asked is not consent.** A server that asks for `USER` by name is told the client has none; nothing goes looking for a value the application did not supply. The test for that lives with the rest of the privacy guarantee, sentinel and all.
- **A NEW-ENVIRON value carrying a control byte could end the subnegotiation early.** Names and values are now written with RFC 1572's `ESC` escapes for the `VAR`, `VALUE`, `ESC` and `USERVAR` bytes, and `IAC` is doubled (RFC 854). MNES forbids those bytes inside a value, but an application supplies these strings, so a value that carries one anyway must not be able to truncate the frame.
- **MCCP2 was negotiated but the stream was never inflated** — a client that accepted a server's MCCP2 offer lost every byte from the compression marker onward, which is worse than not implementing MCCP at all: declining the offer would have got the same text in the clear. `OnCompressionEnabled` fired, so the library reported compression was running, and then the raw deflate bytes were handed to the telnet state machine and to `OnSubmit` as if they were text. Measured against a live ROM server (`realms.reichel.net:4000`), the connect screen arrived as `HǌR]k?@?!?ւm????4???<???.?5?…`; the same 469 bytes inflate cleanly to 1108 bytes of ASCII with a plain zlib inflater. With `CharsetProtocol` negotiating UTF-8 the same bytes arrive as a wall of U+FFFD, which is what made this look like a charset fault rather than a compression one.
  - Nothing was wired to decompress. `MCCPProtocol.DecompressData` was public, correct-looking and had **zero callers** in the repository; the only other mentions of it were two comments claiming decompression was "done per-message in `DecompressData`". `CompressData` had no callers either, and the `context.SetSharedState("MCCP_Protocol", this)` that might have let a consumer reach them was never read back.
  - What the client built at the marker was a **compressor**. `CompleteMCCP2NegotiationAsync` ran on the client — the MCCP2 subnegotiation transitions were registered outside the mode branch — and constructed `new ZLibStream(buffer, CompressionMode.Compress)`. MCCP2 is server-to-client compression; the client's job at that marker is to inflate. That deflater also landed in the field `CompressData` read, so a client that had never negotiated MCCP3 would have started compressing its outbound data if anything had called it.
  - **The deflate stream was parsed as telnet.** Roughly one byte in 256 of deflate output is `0xFF`; each one was interpreted as `IAC` and drove the state machine into a negotiation state, so any real negotiation arriving later was interpreted against corrupted state. In the 469-byte sample there were four.
  - Even called per network read, `DecompressData` could not have worked: it created a fresh `ZLibStream` per call. MCCP is **one** zlib stream for the life of the connection — the back-reference window and Huffman state carry across everything the peer sends after the marker — so a per-call inflater decodes the first read and then fails on the second.
  - In a survey of 38 MU\* codebases (one live game each), 13 negotiated MCCP2: CoffeeMUD, LPMud, Evennia, DikuMUD, ROM, NarutoMUD Engine, GWM, Epiphany, FluffOS, Anatolia, Dark City, IME, LoFP. On every one of them a client using this library lost the connect screen, the whole `WHO` reply, and any MSSP that did not arrive immediately.
- **MCCP3 was announced and then not performed** — a client that answered a server's `WILL MCCP3` sent `DO MCCP3` and `IAC SB MCCP3 IAC SE`, told the consumer compression was on, and then went on sending in the clear. A server that believed the marker and started inflating got nothing usable. Both halves are now real: the client deflates everything it writes after the marker, and the server inflates everything it reads after receiving one.
- **A line of input longer than the buffer was written past the end of the array** — `TelnetInterpreter` wrote every non-negotiation byte into a fixed buffer with no bounds check, so a peer that sent more than `MaxBufferSize` bytes without a newline caused an `IndexOutOfRangeException` inside the state machine. A peer decides when to send a newline, so this is the one accumulator an untrusted peer can grow at will — and plaintext MSSP is the first thing in the library that deliberately asks a stranger for text. An over-long line is now dropped whole (never truncated: a line cut at an arbitrary point is a different line, not a shorter one), with an `Error` log naming the limit, and the connection continues with the next line.
- **Every connection allocated the whole line-buffer ceiling** — `MaxBufferSize` (5 MiB by default) was allocated up front for each connection, so a server holding a thousand connections that were each saying `look` paid 5 GiB for it. The ceiling bounds what a hostile peer may do; it is not the size of any real line. The buffer now starts at 1 KiB and doubles towards `MaxBufferSize` only as a line needs it, and is released after delivering a line that grew it past 64 KiB — the same retain policy `SubnegotiationBuffer` uses. `MaxBufferSize` means exactly what it meant, an over-long line is still dropped whole with an `Error` log, and the per-byte path is still a single comparison (capacity starts at zero, so one test covers both "not allocated yet" and "full").
- **`TelnetInterpreterBuilder.WithMaxBufferSize(bytes)` had no effect** — it logged `"MaxBufferSize cannot be set after construction. Using default."` and dropped the value, because the buffer was allocated in the constructor before the init property was assigned. The buffer is now allocated lazily from `MaxBufferSize` on the first byte of input, so the setting is honoured (and a negotiation-only connection allocates nothing). Non-positive values are rejected by the builder and by `BuildAsync`. `TelnetInterpreter.DefaultMaxBufferSize` names the 5 MiB default.
- **An `int` MSSP value was serialized with the current culture** — `CRAWL DELAY -1` would go out as `−1` (U+2212) under a culture whose `NegativeSign` is not `-`, which no peer parses as a number. Both transports now format integers with `CultureInfo.InvariantCulture`.
- **Plugins were never disposed** — `TelnetInterpreter.DisposeAsync` shut down its channel, keep-alive and processing task, but never called `ProtocolPluginManager.DisposeAllAsync`, so `OnDisposeAsync` did not run on any plugin. Harmless while no plugin held a resource; MCCP holds zlib streams.
- **`SendPromptAsync` never marked a prompt as a prompt** — every prompt went out as text followed by CR LF, on every connection, whatever had been negotiated. A prompt was therefore indistinguishable from an ordinary line, which is the one thing the method exists to prevent: a client cannot keep `HP: 100/100>` on the input line if it arrives looking like output. Both of the markers the method appeared to send were unreachable.
  - `IAC EOR` was unreachable because the interpreter's `_doEOR` was never assigned. Its four assignments live in handlers registered by `SetupEORNegotiation`, and **nothing has ever called `SetupEORNegotiation`** — the live End of Record negotiation belongs to `EORProtocol`, which keeps its own flag. So the field stayed `null` for the life of every connection and `if (_doEOR is null or false)` always won, even when the peer had negotiated EOR with `IAC DO TELOPT_EOR`.
  - `IAC GA` was unreachable a second way, independent of the first: the branches were `if (_doEOR is null or false)`, `else if (_doEOR is true)`, `else if (_doGA is not null)`, and `null`/`false`/`true` exhausts `bool?`. The third branch could not run for any value of any field. Its condition read a `_doGA` that was itself never assigned anywhere — `SuppressGoAheadProtocol` owns the real one.
  - A prompt is now terminated the way RFC 885 and RFC 854 say: `IAC EOR` where End of Record was negotiated; otherwise `IAC GA`; otherwise CR LF, where the peer negotiated RFC 858 SUPPRESS-GO-AHEAD and has been promised no Go-Ahead. The negotiated state is read from `EORProtocol.IsEOREnabled` and `SuppressGoAheadProtocol.IsGoAheadSuppressed`, which are the copies that negotiation actually updates.
  - **Behaviour change:** prompts now put `IAC EOR` or `IAC GA` on the wire where before they put CR LF. A consumer that has been reading prompts as ordinary lines — or a test asserting the trailing CR LF — will see the marker instead. Adding `SuppressGoAheadProtocol` and negotiating it restores CR LF endings.

### Added
- **`TelnetInterpreterBuilder.WithClientIdentity(...)` — one place to say who the application is.** A client introduces itself down two channels, and they carry the same fact: MTTS reads the first TTYPE response as the client name, and MNES calls it `CLIENT_NAME`. `ClientIdentity` holds that fact once — `Name`, and optionally `Version`, `TerminalType` and an `Mtts` claim — and both protocols read it, so they cannot disagree. There is also `WithClientIdentity(name, version)` for the common case, and the same call is reachable from inside a plugin chain, as `WithKeepAlive` already is.
  - **Nothing is invented in its absence.** Without an identity, TTYPE answers `UNKNOWN` — RFC 1091's own word for a terminal that will not name itself — and NEW-ENVIRON sends nothing. A part of the identity that is not set is left out rather than filled in: an application that renders nothing has no terminal type, and the library will not pick one for it.
  - `TerminalTypeProtocol.WithTerminalTypes("NAME", "TERM", "MTTS 9")` remains for an application that would rather state its whole TTYPE list itself; it is sent verbatim, in that order, and nothing is added to it.
  - `NewEnvironProtocol.WithClientEnvironmentVariables(...)` sets everything else a client wants to send, in the order to send it, with an entry overriding the identity-derived variable of the same name. MNES's names are documented on it.
- **`MttsCapabilities`, and an MTTS bitvector that is calculated rather than stated.** The flags enum replaces the bare integers on both sides of MTTS, and `MttsCapabilityNames.Expand` is now the single table a server expands a peer's bitvector through. What a client claims is the union of two different kinds of thing:
  - **What the library can see for itself**, via `TerminalTypeProtocol.ObservedCapabilities`: `Utf8` (4) while the interpreter is decoding UTF-8, and `Mnes` (512) exactly when a `NewEnvironProtocol` plugin is registered and this connection really will answer MNES. This is what the README has claimed since MNES support was added — *"automatically indicated via the MTTS flag 512 when both Terminal Type and NEW-ENVIRON protocols are enabled"* — and it was never true: the flag was a constant that happened to include 512 whether or not NEW-ENVIRON was there.
  - **What only the application can know**, via `ClientIdentity.Mtts`: colour depth, mouse tracking, a screen reader, a proxy. This library renders nothing, so it cannot observe any of them and no longer claims them. The two are OR-ed, and when the result is empty no `MTTS` response is sent at all.
- **Plaintext MSSP (`MSSP-REQUEST`), as the new `MSSPPlaintextProtocol` plugin** — MSSP's second transport, alongside telnet option 70. A client sends the literal line `MSSP-REQUEST` at the connect screen; the server answers with `\r\nMSSP-REPLY-START\r\n`, tab-separated `name<TAB>value` lines, and `MSSP-REPLY-END\r\n`. The vocabulary is identical to the subnegotiation form — multi-word official names (`MINIMUM AGE`, `PAY TO PLAY`, `XTERM 256 COLORS`) included — so it lands in the same `MSSPConfig` through the same `OnMSSP` callback; only the framing and the field split differ. A crawler that reads only option 70 records "no MSSP" for this whole population, indistinguishable from a server that genuinely has none.
  - **Adding the plugin is the entire opt-in.** There is no flag. `MSSPPlaintextProtocol` declares `MSSPProtocol` as a dependency and borrows its `OnMSSP` callback, its `MaxMessageSize` and its `WithMSSPConfig` provider rather than duplicating them, so adding it alone fails at `BuildAsync()` with the dependency error instead of going quiet on the wire. A consumer that does not add it sees no behaviour change on either side.
  - **Server side: automatic.** An incoming `MSSP-REQUEST` line — matched case-insensitively, as SMAUG's `str_cmp` does — is answered from the configured `MSSPConfig` and **consumed**, which means that word is no longer usable as a character name on that server. That is the whole consequence of registering the plugin, and registering it is the consent to it.
  - **Client side: explicit.** `await plaintext.RequestReportAsync(cancellationToken)` sends the request and returns the peer's `MSSPConfig`, or `null` for every case where the peer produced no report — never answered, reply never ended, reply over the ceiling, connection gone. A fault on the caller's side — an already-cancelled token, a disabled plugin — throws instead, so the two are never confused. The report is *also* delivered to `OnMSSP`, so a consumer wired for option 70 needs no new plumbing, while a crawler gets the value at the call site where it knows which host it just asked. `null` is not an error: a server without the plaintext form answering "Illegal name, try another." is the ordinary case.
  - **There is deliberately no timer.** No version of the MSSP specification gives timing for this exchange — the only timing concept MSSP has is `CRAWL DELAY`, which is *hours between crawls*, not when to speak within a connection. Grapevine's crawler asks 10 seconds after connecting and gives up at 20, but that is one crawler's published policy, and a library that baked it in would be choosing, for every consumer, the moment to put text on a stranger's login prompt — by which time an interactive client may already have sent a character name, and injecting a request mid-login corrupts the sequence invisibly. A crawler can rebuild Grapevine's exact policy on top of the explicit call in three lines; nobody can recover that precision back out of a baked-in timer.
  - **Bounded in bytes and in time.** The reply is counted against `MSSPProtocol.MaxMessageSize` (default 1 MiB) and is **dropped rather than truncated** past it, with an `Error` log and the existing `OnMSSPMessageTooLarge((ReceivedBytes, MaxMessageSize))` callback; the call returns `null`. `MSSPPlaintextProtocol.ReplyTimeout` (default 10 seconds) bounds a caller that passes `CancellationToken.None`, so an unanswered request cannot wait forever. Cancelling your own token throws `OperationCanceledException`; the ceiling and a dead connection return `null`, because those are answers about the peer rather than about the caller.
  - **Markers are matched as whole lines**, not as substrings of a receive buffer. Grapevine detects a reply with `string =~ "MSSP-REPLY-START"`, which on a MUD — where people type things on purpose — is trippable by saying the words out loud. Everything from the start marker to the end marker is consumed, so a reply never reaches `OnSubmit` as if a user had typed it.
  - **The field split is on the first tab and nothing else**, which is what keeps multi-word names and values containing spaces intact. A line inside a reply with no tab is not a field. An empty value is, since the specification says "The value can be an empty string".
  - Decoded and encoded with `TelnetInterpreter.CurrentEncoding`, consistent with 2.7.0. `IAC` among the encoded bytes is doubled (RFC 854) — this is text, but it is text on a telnet connection — and lines are terminated CR LF. A tab or line ending inside a name or value is replaced with a space on the way out, because this framing has no escape for one and a frame the peer cannot parse back is worse than a mangled character.
  - Nothing reaches the peer unless the consumer asked: `RequestReportAsync` refuses an already-cancelled token (`OperationCanceledException`, before the send rather than after it) and returns `null` without sending on a connection that is already closing, which is the documented no-report shape for a dead connection.
  - A disabled plugin does nothing on either side: `RequestReportAsync` throws rather than putting `MSSP-REQUEST` on the wire that nothing would then collect, and a server does not answer on behalf of an `MSSPProtocol` that has been disabled. `ProtocolPluginManager` already refuses to disable `MSSPProtocol` while this plugin is enabled — that is what declaring the dependency buys — so the server-side check only matters for a consumer calling `ITelnetProtocolPlugin.OnDisabledAsync` directly, which is public and skips that check.
  - **Specification status, stated plainly:** the plaintext form is *not* on the current [specification page](https://tintin.mudhalla.net/protocols/mssp/), nor on the mudstandards mirror, but that page's own [changelog](https://tintin.mudhalla.net/protocols/mssp/news.php) records *"Mar 20, 2009 - Plaintext version of MSSP finalized and added to specification"*, and the implementation ships across the SMAUG family and is read by Grapevine's crawler. It was specified, the page no longer carries it, and it is deployed anyway. No version of it ever gave timing guidance. The framing here is matched against `Arthmoor/SmaugFUSS` (`src/comm.c`, `src/mssp.c`) and exercised against a scripted peer; **no live host was contacted to confirm it.**
- **`MSSPConfig.Source`** — which transport delivered a report: `MSSPSource.TelnetOption`, `MSSPSource.Plaintext`, or `MSSPSource.Unspecified` for a configuration built by hand rather than received. The two transports can disagree, so which one answered is provenance a consumer needs; it rides on the report rather than on the callback so that it survives being queued, stored or handed on. `OnMSSP` is unchanged, so no existing consumer needs rewiring.
- **`IInboundByteTransform` / `IOutboundByteTransform`, installed via `IProtocolContext.SetInboundByteTransform` and `SetOutboundByteTransformAsync`** — a general seam for a protocol whose negotiation changes what every byte after it *means*, rather than MCCP knowledge hard-coded into the interpreter. `TelnetInterpreter.ProcessBytesAsync` had no interception point at all: it fired every byte off the channel straight into the state machine.
  - Inbound, the transform sits between the network and the state machine: one wire byte in, zero or many telnet bytes out. Outbound, it sits between the library and the network, inside the existing write lock, so a stateful encoder sees writes in the order the network will.
  - Installation from a state machine handler takes effect from the next byte, because handlers run on the byte-processing loop itself. MCCP relies on this: the inflater goes in on the way *out* of the completing state — the moment the marker's trailing `SE` is consumed — because that state is entered on the marker's second `IAC`, and installing on entry would feed the `SE` itself to zlib.
  - `SetOutboundByteTransformAsync` takes the interpreter's write lock, and takes an optional `sendFirst` payload it writes in the clear before the switch-over, because both halves are otherwise racy. Swapping without the lock can dispose an encoder a write is inside — an ordinary `IAC DONT MCCP2` arriving while another thread is writing was enough to throw `ObjectDisposedException` out of `WriteToNetworkAsync`, and for a zlib deflater the same window is a native use-after-free. Sending the marker and installing as two steps lets another thread's write land between them, going out in the clear after the peer has already started inflating, which destroys the peer's zlib stream.
  - The inbound side reaches the same guarantee without a lock, because only the byte-processing loop calls a decoder: swapping publishes the new transform atomically and hands the old one to the loop, which disposes it between bytes — the one point where it is provably not inside one. Disposal cannot be left to the caller, since `ProtocolPluginManager.DisablePluginAsync<T>()` is public and a consumer disabling MCCP mid-stream would otherwise dispose the inflater while the loop was reading from it: an `ObjectDisposedException` on the processing loop, which the loop's own handler turns into the connection going silently deaf, and underneath it a native use-after-free. The per-byte cost is one `volatile bool` read; the queue is only touched after an actual retirement.
  - The inbound seam is asynchronous (`DecodeAsync`) purely so a decoder that fails terminally can report it before returning. Decoding is pure computation, and the MCCP implementation returns an already-completed `ValueTask`, so the per-byte path stays allocation free.
  - **The interpreter feeds transforms exactly one byte per call, and that is load-bearing.** DEFLATE expands at most 1032:1 from a single input byte, so an inflater's output buffer plateaus at 2 KiB regardless of what the peer sends — a 16 MiB zip bomb arrives as 1032 bytes per call, 16,315 times, with the buffer never exceeding 2,048 bytes. Batching the feed would make that ceiling 1032 × batch size, chosen by the peer. Both the invariant and its reason are now pinned by a test.

### Changed
- **What a client puts on the wire about itself changed, deliberately, and a consumer relying on the old values must now set them.** No API was removed and everything still compiles; the difference is in the bytes.
  - TTYPE answered `TNC`, `XTERM`, `MTTS 3853`. It now answers `UNKNOWN`, plus an MTTS bitvector holding only what is true — `MTTS 4` for a client with nothing else registered, `MTTS 516` once NEW-ENVIRON is added. Pass `WithClientIdentity(...)` to be named, and `ClientIdentity.Mtts` to claim what the library cannot see. A consumer that wants the old three strings back can ask for them exactly: `.AddPlugin<TerminalTypeProtocol>().WithTerminalTypes("TNC", "XTERM", "MTTS 3853")`.
  - NEW-ENVIRON and ENVIRON answered a `SEND` with `USER` and `LANG`. They now answer with what was configured, which by default is nothing. A consumer that wants variables sent must pass them to `WithClientEnvironmentVariables` or set an identity. This is the direction the safety runs in: the fix cannot leak by omission.
  - `EnvironProtocol.WithClientEnvironmentVariables` and its builder extension take an `IReadOnlyDictionary<string, string>` rather than a `Dictionary<string, string>`. Source-compatible for any caller passing a `Dictionary`; a **binary** break for anything bound to the old signature and not rebuilt, alongside the ones 2.8.0 already carries.
- **`MCCPProtocol.CompressData` and `MCCPProtocol.DecompressData` are gone.** Both were dead, and `DecompressData`'s per-call `ZLibStream` was wrong for the protocol in a way no caller could have fixed. Compression is now a property of the connection, applied by the transforms above; there is nothing for a consumer to call, and there never was.
- **`IsMCCP2Enabled` and `IsMCCP3Enabled` now mean compression is actually running** in that direction — this side is deflating its output or inflating its input — rather than that a negotiation went by. On the client `IsMCCP2Enabled` becomes true at `IAC SB MCCP2 IAC SE`, not at `WILL MCCP2`; on the server `IsMCCP3Enabled` becomes true when the client's marker arrives, not at `DO MCCP3`. `OnCompressionEnabled` fires at the same moments.
- The MCCP subnegotiation transitions are now registered per mode: only the client listens for `IAC SB MCCP2 IAC SE` and only the server listens for `IAC SB MCCP3 IAC SE`, since those are the only directions in which either marker can legitimately arrive.
- A compressed stream that turns out not to be valid zlib can no longer be resynchronized, so the inflater stops for good: the error is logged, the matching `IsMCCPnEnabled` goes back to `false`, **`OnCompressionEnabled(version, false)` fires**, and nothing further is delivered from that direction. It no longer answers with `DONT`/`WONT` MCCP — MCCP has no way for a peer to stop compressing mid-stream, so that reply was noise on a connection that is already unreadable.
- **Starting compression is idempotent in both directions.** A peer chooses when markers arrive and can send a second one. Replacing a running inflater would throw away the deflate window the rest of the peer's stream is encoded against, losing every byte after it; restarting the deflater would do the same to the peer. A repeated `IAC SB MCCPn IAC SE`, or a repeated `DO MCCP2` for an option already in effect (RFC 854 loop avoidance), is now logged and ignored, and `OnCompressionEnabled` fires once rather than once per repeat.
- The four `OnDont*`/`OnWont*` handlers now share one stop path, so removing a transform, clearing the flag and notifying the consumer cannot drift apart between them.
- A host that switches on `System.IO.Compression.UseStrictValidation` makes `ZLibStream` report a base stream that has run dry as truncated data rather than returning 0. For MCCP that is never truncation — the peer has simply not sent the rest of the symbol yet — so it is now treated as "resume when more arrives", guarded so that genuine corruption, which is always detected on bytes the inflater already holds, still fails the stream. Without this, every MCCP connection in such a process died on the first partial read.
- **Reporting a window size has moved to the NAWS plugin and now covers RFC 1073's full range: `TelnetInterpreter.SendNAWS(short, short)` is gone, replaced by `NAWSProtocol.SendWindowSizeAsync(int, int)`.** RFC 1073 defines both dimensions as 16-bit **unsigned** fields, and says so as the reason the option exists at all — *"the 253 character height and width limitation is too low so the new option has a limit of 65535 characters"*. `short` reaches 32767, so the top half of that range was only expressible by passing a negative two's-complement bit pattern: `SendNAWS(-1, -1)` really did put 65535 on the wire, and nothing said so. 2.7.0 widened the **receive** path to the full unsigned range, so the library read 0–65535 and wrote 0–32767; that asymmetry is now closed. Everything else about NAWS — the callback, `ClientWidth`/`ClientHeight`, the `DO NAWS` gate, the escaping — is unchanged, and the widened sender round-trips through the existing reader, including 65535 × 65535, whose eight `0xFF` payload bytes are all doubled as the same RFC requires.
  - **Two breaks, both requiring a code change rather than just a rebuild.** A caller of `interpreter.SendNAWS(w, h)` no longer compiles: the entry point is now `interpreter.PluginManager!.GetPlugin<NAWSProtocol>()!.SendWindowSizeAsync(w, h)`, which is how every other protocol's operations are already reached (`CharsetProtocol.SendTTableAsync`, `AuthenticationProtocol.SendAuthenticationRequestAsync`, and so on). Anything compiled against the old `SendNAWS(int16, int16)` and not rebuilt gets `MissingMethodException`. 2.8.0 is binary-breaking regardless — `MCCPProtocol.CompressData`/`DecompressData` are gone in the same release — so consumers recompile once.
  - **Behaviour change: an out-of-range dimension now throws instead of wrapping.** `SendWindowSizeAsync` rejects anything outside 0–65535 with an `ArgumentOutOfRangeException` naming the parameter, because truncating an `int` into the two bytes the wire has would report a size nobody asked for: 65536 would go out as 0. This retires the `SendNAWS(-1, -1)` trick — a negative value is no longer reinterpreted as its unsigned form, it throws. Pass `65535` (or `NAWSProtocol.MaxWindowDimension`).
  - **Every unreachable duplicate of NAWS's own logic goes with it, three of them public.** Once the sender moved to the plugin, `Interpreters/TelnetNAWSInterpreter.cs` was left holding nothing but copies of what `NAWSProtocol` already does: a private `CompleteNAWSAsync` with its own capture buffer, wired into no state machine and kept alive only by a `#pragma warning disable CS0414`; and the public `RequestNAWSAsync`, whose two apparent call sites both bind to the plugin's own private overload taking an `IProtocolContext`, together with the `_WillingToDoNAWS` flag and cached `DO NAWS` bytes that existed only to serve it. `NAWSProtocol` itself held the public `ProcessNAWSByte(byte)` and `CompleteNAWSNegotiationAsync()`, plus the internal `OnNAWSNegotiatedAsync` that only the interpreter's dead copy called. Not one of them had a caller in the library, the tests, TestClient or TestServer, and the duplicated readers had already drifted apart — `CompleteNAWSNegotiationAsync` reassembled the dimensions with `+` where the live path uses `|`, so it never received the unsigned-range fix. Its only consumer hook was a `NAWS_Callback` shared-state key that nothing in the repository ever writes, read from inside the unreachable method itself, so it could not have fired even if a consumer had set it. Window size has always arrived through `.OnNAWS(...)` and the state machine's own `CaptureNAWS`/`CompleteNAWSAsync`. **Removing `RequestNAWSAsync`, `ProcessNAWSByte` and `CompleteNAWSNegotiationAsync` is a further binary break** on top of `SendNAWS` — `MissingMethodException` for anything bound to them — and there is nothing to migrate to, because none of that code ever ran. `TelnetInterpreter.ClientWidth` and `ClientHeight` are untouched: they are the live properties 2.7.0 widened to the full unsigned range, and the plugin writes them as each subnegotiation completes.

### Removed
- **`EORProtocol.SendEORMarkerAsync()` and `MSSPProtocol.ProcessMSSPMessageAsync()` are gone.** Both were public, both were unreachable, and each existed to invoke a shared-state callback key — `"Prompting_Callback"` and `"MSSP_Callback"` — that nothing in the repository has ever written. Every `SetSharedState` call in the library writes a `*_Protocol` key; across the library, the unit tests, TestClient, TestServer, `Functional`, the analyzers, the source generators and their generated output, no `*_Callback` key is written anywhere, so neither branch could fire even for a consumer who called `IProtocolContext.SetSharedState("MSSP_Callback", …)` themselves. This is the same shape as the `NAWS_Callback` removed above, and the last of it.
  - **`SendEORMarkerAsync` never sent an EOR marker.** Past its two guards and a debug log, the dead branch was its entire body — no `IAC EOR` was ever written — so calling it did nothing at all. The marker goes on the wire from `TelnetInterpreter.SendPromptAsync`, which this release taught to pick a terminator from what the peer negotiated. The inbound direction is untouched: a prompt received from a peer still reaches `.OnPrompt(...)` through the state machine's `State.Prompting`.
  - **`ProcessMSSPMessageAsync` was an unreachable duplicate of `ReadMSSPValues`**, the live handler the state machine runs on entry to `State.CompletingMSSP`, differing only in delivering its report to the never-written key instead of to `.OnMSSP(...)`. Received reports have always arrived through `.OnMSSP(...)`, from both transports.
  - **A binary break** — `MissingMethodException` for anything bound to either name — on top of the ones 2.8.0 already carries, and there is nothing to migrate to, because neither method ever ran to any effect. Send a prompt with `SendPromptAsync`; receive MSSP with `.OnMSSP(...)`.
- **`MSSPProtocol.AddMSSPVariableByte`, `AddMSSPValueByte`, `CompleteMSSPVariable` and `CompleteMSSPValue` are gone.** Four public methods for hand-driving the MSSP field parser, none of them called anywhere in the library, the tests, TestClient, TestServer, `Functional`, the analyzers or the source generators. They were left behind by the plugin migration alongside `ProcessMSSPMessageAsync`, which was the only thing that ever finished what they started.
  - With that method removed above, they became worse than dead: they write `_currentFieldIsValue` and call `FlushField` on the *same* parser state the live `ReadMSSPValues` handler uses, with nothing left to terminate a report. A consumer calling them could begin a report that could never complete, and corrupt a genuine subnegotiation already in flight. A public method that can break live parsing is worse than one that merely does nothing.
  - **A binary break**, with nothing to migrate to: they could not produce a report even when `ProcessMSSPMessageAsync` existed to end one, because nothing ever called either. Received reports arrive through `.OnMSSP(...)`; a report is sent from a configured `MSSPConfig`. The receive path is untouched — `ReadMSSPValues` still owns `_msspBytes`, `_currentFieldIsValue`, `_fieldStart`, `FlushField`, `BuildReceivedConfig` and `ClearMSSPState`, and the existing `MSSPTests` and `MSSPSpecificationTests` cover it unchanged.
- **`TelnetInterpreter.CharsetOrder` is gone.** The `init`-only property was never read: it wrote a delegate that only the interpreter's own copy of the charset offering used, and that copy was reachable only from a `Lazy<byte[]>` nothing ever evaluated. Charset order has been `CharsetProtocol.CharsetOrder` since the plugin migration, which is what `.WithCharsetOrder(...)` has always configured, so code using the builder is unaffected; code setting `CharsetOrder` in a `TelnetInterpreter` object initializer must move to `.WithCharsetOrder(...)`.

## [2.7.0]

### Fixed
- **MSSP was decoded as ASCII rather than the negotiated character set** — `MSSPProtocol` read and wrote every variable name and value with `Encoding.ASCII`, so a server whose `NAME`, `WEBSITE` or `CONTACT` is not ASCII arrived as question marks, one per *byte*: `NAME "Café Noir"` reached `OnMSSP` as `"Caf?? Noir"` under UTF-8 and `"Caf? Noir"` under ISO-8859-1. Every other subnegotiation reader in the library decodes through `TelnetInterpreter.CurrentEncoding`; this one did not, and neither did the send path, so a report received from a peer could not round-trip either.
  - The specification mandates no encoding. Its only byte-level rule is *"For ease of parsing, variables and values cannot contain the MSSP_VAL, MSSP_VAR, IAC, or NUL byte"* — four byte values, not a character set — and its own `CHARSET` variable is documented as reporting *"ASCII, BIG5, CP437, CP949, CP1251, EUC-KR, GB18030, ISO-8859-1, ISO-8859-2, KOI8-R, UTF-8"*, so a protocol whose vocabulary includes saying "I am GB18030" cannot be read as ASCII. Both directions now use `CurrentEncoding`, which is UTF-8 until RFC 2066 CHARSET negotiation settles on something else.
  - The write path now doubles an `IAC` byte among a value's encoded bytes (RFC 854: *"the IAC need be doubled to be sent as data"*). MSSP forbids that byte in a value, so this should never fire — but under ISO-8859-1 the single character `ÿ` encodes to `0xFF`, and an unescaped one would end the subnegotiation in the middle of the report.
  - **Behaviour change:** a consumer that has been reading `?` for non-ASCII MSSP data now receives the real text. Anything downstream that assumed `MSSPConfig` strings were ASCII-only — a fixed-width column, a byte-length assumption, a comparison against the mangled form — needs re-checking.
- **An escaped `IAC IAC` inside an MSSP field lost the literal byte** — `IAC IAC` in a subnegotiation is one 0xFF data byte, and the state machine's un-escape transitions (`EscapingMSSPVal → EvaluatingMSSPVal` and `EscapingMSSPVar → EvaluatingMSSPVar`, both on `Trigger.IAC`) had no capture handler registered, because the handlers are registered for every trigger *except* `IAC`. A value of `a<IAC><IAC>b` arrived as `"ab"`. Both halves of the hole are fixed; the same payload now arrives as `"aÿb"` under ISO-8859-1. MSSP forbids `IAC` inside a field, so this is only reachable on a malformed report — but RFC 854 framing still decides what the bytes mean, and a byte the peer took the trouble to escape must not be deleted in silence.
- **MSSP had no payload size cap** — GMCP, MSDP and CHARSET's TTABLE have been bounded at a configurable 1 MiB since 2.6.5; MSSP's field buffer was unbounded, so a 200 KB value arrived whole and a hostile or broken server decided how much the client allocated. This matters most for a crawler, which connects to servers it does not trust by definition. MSSP now uses the same `SubnegotiationBuffer` with the same behaviour at the ceiling: the report is **dropped rather than truncated**, with an `Error` log naming the byte count and the limit, plus the new `.OnMSSPMessageTooLarge((ReceivedBytes, MaxMessageSize))` callback. Configurable via `MSSPProtocol.MaxMessageSize` and `.WithMaxMessageSize(bytes)`, matching GMCP and MSDP.
  - The bound is over the **whole subnegotiation payload** — every variable name and value together — not over one field: a report of a hundred thousand tiny variables costs the same memory as one enormous value.
  - **Behaviour change:** an MSSP report whose payload exceeds 1 MiB is no longer delivered. No real server sends one; a consumer that wants the old behaviour can raise `MaxMessageSize`.
- **`SendNAWS` emitted a dimension byte of 255 unescaped** — RFC 1073's subnegotiation is `IAC SB NAWS WIDTH[1] WIDTH[0] HEIGHT[1] HEIGHT[0] IAC SE`, and the RFC is explicit that *"any occurrence of 255 in the subnegotiation must be doubled to distinguish it from the IAC character (which has a value of 255)"*. The four dimension bytes were written raw, so the peer read the 255 as the `IAC` that ends the subnegotiation. Measured by round-tripping a client's output through a server interpreter: `SendNAWS(255, 62)` produced `FF FA 1F 00 FF 00 3E FF F0`, the server's NAWS callback never fired, and the user's next line arrived as `">connect wizard hunter2"` — the height byte glued to the front of it. `SendNAWS(80, 255)` wedged the server in `EvaluatingNAWS` and swallowed the following line entirely. This is an ordinary terminal size, not a corner case. The receive side was already correct, so the fixed sender round-trips against the existing reader.
- **An unknown subnegotiation permanently killed the byte-processing loop** — `IAC SB 99 'a' 'b' IAC SE`, for any option with no registered plugin, logged `Bad transition from BadSubNegotiationEvaluating with trigger IAC`, threw `InvalidOperationException: Multiple permitted exit transitions are configured from state 'BadSubNegotiationEvaluating' for trigger 'Error'`, and `ProcessBytesAsync` exited: zero submissions for the rest of the connection. Reachable from any peer speaking ATCP (200), ZMP or MSP. Only the empty form `IAC SB <opt> IAC SE` recovered. RFC 855: *"the receiver may locate the end of a parameter string by searching for the SE command (i.e., the string IAC SE), even if the receiver is unable to parse the parameters."* `BadSubNegotiationEvaluating` now has that `IAC` transition, the payload is skipped, and the log names the option instead of just saying "Unsupported SubNegotiation".
  - The underlying cause was that `Trigger.Error` — the recovery trigger the interpreter fires at itself, value 257, "outside of what a byte can contain" — was in the set every `TriggerHelper.ForAllTriggers*` loop enumerates. Each such loop handed its state a second, unguarded `Error` transition on top of the safe interpreter's single `Permit(Trigger.Error, State.Accepting)`; Stateless only notices the ambiguity at fire time, which is precisely when recovery is being attempted. **22 states were affected**, including `ReadingCharacters`, `Willing`, `Refusing`, `Do`, `Dont`, `SubNegotiation`, `EvaluatingNAWS`, `EvaluatingTerminalType`, `EvaluatingCharset` and `EvaluatingLINEMODE`. `Trigger.Error` is now excluded at the source (`TriggerHelper.DataTriggers`), which fixes every one of them.
  - One malformed byte can no longer end a connection: a throw out of the state machine is now caught per byte, logged with the byte, trigger and state, and the loop continues. Previously any such throw escaped the `await foreach` and every subsequent byte on the socket was discarded for the life of the connection.
- **The default ECHO handler re-emitted a bare `0xFF`** — the byte handed to the handler has already been un-escaped, so a peer's correctly-doubled `IAC IAC` came back as a single `0xFF` and desynced the peer's parser. Reachable from one ordinary keypress: `ÿ` in ISO-8859-1, `я` in CP1251, `Ъ` in KOI8-R. Measured end to end: the peer sent `61 FF FF 62` and read back only `61`. RFC 854: *"only the IAC need be doubled to be sent as data"*. The handler now routes through the same escaping `SendAsync` applies.
- **A five-byte NAWS payload killed the connection** — `NAWSProtocol.CaptureNAWS` guarded with `_nawsIndex > _nawsByteState.Length`, which let the index reach 4 on a four-byte array and threw `IndexOutOfRangeException` out of the state machine. Surplus payload bytes are now dropped; RFC 1073 defines exactly four.

### Changed
- **NAWS dimensions above 32767 are now read unsigned.** RFC 1073's stated motivation for replacing NAOL/NAOP was range — *"the 253 character height and width limitation is too low so the new option has a limit of 65535 characters"* — but the pair was read with `BitConverter.ToInt16`, so `0xFFFF` reached `OnNAWS`, `ClientWidth` and `ClientHeight` as `-1` and `40000` as `-25536`. These properties and the callback are already `int`, so no signature changes; a consumer that special-cased the negative values needs re-checking.

## [2.6.5] - 2026-07-30

### Fixed
- **Silent truncation of large subnegotiation payloads (GMCP, MSDP, CHARSET TTABLE)** — GMCP messages were capped at 8192 bytes across the whole payload (package name, separator and data together), and everything past that was dropped. There was no error, no exception and no signal the consumer could observe: the callback fired with a shortened string, which for any JSON payload means invalid JSON that cannot be told apart from a malformed server. Measured with a client-mode interpreter: `"Ab " + 8189` bytes arrived whole, `"Ab " + 8190` arrived one byte short, and a 15-character package name left 8176 bytes for the data. The `Warning` that was logged did not help — it fired at exactly 8192 bytes whether or not anything had been lost.
  - MSDP shared the ceiling (its own 8192-byte constant, with a warning logged *per dropped byte*), as did the CHARSET TTABLE buffer (a fixed 8192-byte array); a table for a 16-bit character set legitimately exceeds it. MXP, MSSP, NAWS, TERMINAL-TYPE, ENVIRON/NEW-ENVIRON and the other subnegotiations do not accumulate an unbounded payload and were unaffected.
  - All three now share one bounded accumulator (`SubnegotiationBuffer`), which records that it overflowed instead of quietly discarding bytes. Neither the GMCP nor the MSDP specification defines a maximum message size, so the ceiling is a library policy: **1 MiB per message by default**, configurable via `GMCPProtocol.MaxMessageSize` / `MSDPProtocol.MaxMessageSize` / `CharsetProtocol.MaxTTableSize` and the matching `.WithMaxMessageSize(bytes)` / `.WithMaxTTableSize(bytes)` fluent methods.
  - At the ceiling the message is **dropped rather than truncated**, and said out loud: an `Error` level log naming the package and byte count, plus the new `.OnGMCPMessageTooLarge(...)` / `.OnMSDPMessageTooLarge(...)` callbacks for consumers that want to observe it. An oversized TTABLE is answered with `TTABLE-REJECTED` (RFC 2066). The connection is unaffected and the next message is processed normally.
  - Small messages, the overwhelmingly common case, allocate *less*: the per-message `Channel<byte>` (allocated fresh for every GMCP and MSDP subnegotiation) and the copy out of it are gone, replaced by a reused `List<byte>` that releases its backing array only after an unusually large message.
  - Removed the unreachable duplicates of the GMCP and MSDP receive paths in `Interpreters/TelnetGMCPInterpreter.cs` and `Interpreters/TelnetMSDPInterpreter.cs`, which carried their own copies of the 8192-byte limit but were never wired into the state machine. `SendGMCPCommand` is unchanged.

## [2.6.3] - 2026-07-30

### Fixed
- **MSSP multi-value variables, booleans and unknown variables** — the MSSP reader could not represent what the protocol sends, and destroyed the data before any consumer saw it.
  - Every `MSSP_VAL` under one `MSSP_VAR` was accumulated into a single byte buffer with no separator, so `PORT "80" "23" "4201"` arrived as the integer `80234201`. The specification says "It's also possible to attach several values to a single variable by using MSSP_VAL more than once, with the default value reported last."
  - The same variable repeated (`MSSP_VAR "PORT" MSSP_VAL "80" MSSP_VAR "PORT" MSSP_VAL "23"`) kept only whichever value happened to be bound last, and paired names to values by index, so one malformed field misaligned the whole report.
  - `REFERRAL` — a list by definition, and the variable a crawler runs on — came out `null`: the run-together string could not bind to its list-typed property and was dropped.
  - Booleans (`ANSI`, `UTF-8`, `PAY TO PLAY`, …) were parsed with `bool.TryParse`, which rejects MSSP's `1`/`0`, so every one of them was dropped.
  - Variables with no property on `MSSPConfig` were discarded rather than collected, and `MSSPConfig.Extended` was never populated on receive.
  - Variable names were matched case-sensitively after `ToUpper()` (culture-sensitive) and without the specification's recommended underscore-for-space substitution, so a server sending `CRAWL_DELAY` or `MINIMUM_AGE` was ignored.
  - A payload whose last field was a variable name with no value (`… MSSP_VAR "FOO" IAC SE`) hit an unhandled trigger and left the MSSP state machine wedged for the rest of the connection.
- **Bodyless GMCP messages were dropped** — a message with no data section, such as `Core.Ping`, never reached `OnGMCPMessage`. The parser required a space separator unconditionally, so the one form the specification prescribes for a command without data was the one form that was discarded: *"The `<data>` field is optional and should be separated from the package field with a space. When sending a command without a data section the space should be omitted."* The same message *with* a trailing space was delivered fine. Such messages are now delivered with `Package = "Core.Ping"` and `Info = ""` — an empty string rather than a fabricated `"{}"`, so the callback reports what was actually on the wire (Mudlet substitutes `{}` because its Lua API has no way to express "no data section"; this one does).
- **A GMCP message whose data ran into the package name was dropped without naming it** — `Char.Vitals{"hp":1}` is malformed by that same sentence, and was discarded with a log line that did not say which package it had been. A server spelling it that way was indistinguishable from a server with no GMCP at all. A package name cannot contain `{`, so the message is now split at the first character that cannot belong to a package name, delivered, and logged as a `Warning` naming the package — tolerated, but never in silence. A payload with no package name at all (`{"hp":1}` on its own) is still discarded, now with a warning quoting what was thrown away; previously it was delivered with an empty package name.
- **MSDP over GMCP delivered the package name instead of the message** — a MoG message (`IAC SB GMCP 'MSDP {"LIST" : "COMMANDS"}' IAC SE`) had its data section discarded, and the *package name bytes* were handed to the MSDP byte-encoding scanner instead. Every MoG message, whatever it carried, reached `OnMSDPMessage` as the four characters `"MSDP"`; the body never arrived at all. The GMCP specification carries MSDP as JSON, not as MSDP's own encoding — *"The data field must use the JSON data syntax with keywords being case sensitive using UTF-8 encoding"* — and that is the same shape `OnMSDPMessage` already receives from a native `IAC SB MSDP` subnegotiation (MSDP tables are JSON objects, MSDP arrays are JSON arrays), so the data section is now forwarded verbatim. No callback signature changes.
  - The package name is matched case sensitively, as the specification requires: *"When using MoG (MSDP over GMCP) the package name is considered case sensitive and MSDP must be fully capitalized."* A `msdp` package is an ordinary GMCP package.
  - A data section that is not valid JSON is discarded with an `Error` log naming the payload, rather than forwarded to a callback whose contract is JSON. Parsing happens inside the protocol, so a malformed payload cannot throw onto the read loop, and the connection continues with the next message.
  - A MoG message received with no `MSDPProtocol` plugin registered is now delivered to `OnGMCPMessage` with `Package = "MSDP"`, instead of being dropped silently.

### Added
- **`MSSPConfig.Variables`** — an ordered, canonicalized variable name → value **list** map holding everything a peer reported, which the strongly typed properties are projected from. Scalar properties take the last value (the specification's default); list-typed properties take all of them. `Default`, `Flag` and `Integer` read the default value in the shape a caller usually wants, and `OfficialNames` / `UnofficialNames` partition a report against the specification's tables.
- **`MSSPVariables`** — `Canonicalize` (upper case, underscores folded to spaces, whitespace runs collapsed), `IsOfficial`, `IsKnown`, and the official name list.
- **`MSSPConfig.Charset` and `MSSPConfig.Discord`** — official Generic variables that were missing from the model. `CHARSET` is array-capable.
- **`MSSPConfigAccessor.TrySetValues`** — binds every value of a variable at once. `TrySetProperty` is unchanged in signature and now defers to it.
- When a received `MSSPConfig` is sent back out, `Variables` is written verbatim — arrays and unknown variables included — and the typed properties and `Extended` supply only names it does not mention. A configuration built by hand has an empty map and sends exactly what it always did.

### Changed
- `MSSPConfig.MSP` is now marked `[Official(false)]`. `MSP` is not in the specification's official variable tables.

## [2.6.0] - 2026-07-29

### Added
- **Keep-alive** — opt-in idle keep-alive that stops NAT tables, load balancers and idle timers from dropping a quiet connection:
  - `.WithKeepAlive(TimeSpan? interval = null, Func<TelnetInterpreter, CancellationToken, ValueTask>? sendAsync = null)` on `TelnetInterpreterBuilder` (and on a plugin configuration chain). Off unless called, so upgrading changes nothing for existing consumers.
  - The interval is an **idle** window, not a fixed heartbeat: it is restarted by every outbound write through `WriteToNetworkAsync`, so a connection that is already sending data sends nothing extra. Defaults to 30 seconds (`TelnetInterpreter.DefaultKeepAliveInterval`).
  - The interval is bounded: at least 1 second (`TelnetInterpreter.MinimumKeepAliveInterval`) and at most 24 hours (`TelnetInterpreter.MaximumKeepAliveInterval`), inclusive. Out-of-range values throw `ArgumentOutOfRangeException` naming both bounds rather than being clamped, and the check applies both to `.WithKeepAlive(...)` and to `BuildAsync()` for anyone assigning the `KeepAliveInterval` init property directly. Under a second a keep-alive is a flood — no idle timeout it defends against is that short — and over a day it cannot keep anything alive, besides approaching the interval at which `Task.Delay` itself throws (over `int.MaxValue` ms on .NET Framework, reachable through the `netstandard2.0` target).
  - The payload is overridable via `sendAsync`; the default is `IAC NOP` (RFC 854), also available on its own as `TelnetInterpreter.SendKeepAliveAsync()`.
  - Works in both client and server mode. A failing send (typically a vanished peer) is logged as a warning and stops the keep-alive for that connection; it is never rethrown onto the host application and does not disturb the byte-processing loop.
  - **Note:** a NOP keep-alive is not peer-liveness detection. A successful send only proves the local write succeeded, not that anyone is still listening — the peer is not required to answer. Verifying the peer is alive needs a round trip it must answer, such as TIMING-MARK (RFC 860, option 6), which this library does not implement.

## [2.5.3]

### Fixed
- **NAWS negotiation direction (RFC 1073)** — the client offered `DO NAWS` (asking the server for a window it has no concept of) and then sent an unsolicited `SB NAWS` because `SendNAWS`'s guard was a no-op. A strict server answered the stray `DO NAWS` with `WONT`, and the unsolicited subnegotiation then desynced its parser and swallowed the following line, making typed logins intermittently bounce back to the login screen. The client now offers `WILL NAWS` and only reports its size once the server enables it with `DO NAWS`.

## [2.5.2]

### Fixed
- **CHARSET initiation (RFC 2066)** — the CHARSET plugin registered its proactive `WILL CHARSET` offer in both client and server mode. Two peers both offering `WILL CHARSET` collided and never resolved, leaving a stuck CHARSET state that discarded the client's first line. The initial offer is now gated to server mode, matching how GMCP and MCCP gate theirs.

## [2.5.1]

### Fixed
- **Missing `FSharp.Core` dependency** — the package bundles the F# assembly `TelnetNegotiationCore.Functional.dll` (MSDP support) but its `FSharp.Core` dependency was not declared in the nuspec (the F# project is referenced with `PrivateAssets="all"`). Consumers therefore never restored `FSharp.Core`, and the first MSDP negotiation threw `Could not load file or assembly 'FSharp.Core'` — a hard native `SIGSEGV` under Mono / .NET-Android. `FSharp.Core` is now declared as an explicit package dependency (pinned to 10.1.203 to match the bundled assembly).

## [2.5.0]

### Added
- **MXP Protocol** — `MXPProtocol` plugin implementing MUD eXtension Protocol (telnet option 91) handshake negotiation. Server sends `IAC WILL MXP`, client responds `IAC DO MXP`. Included in `AddDefaultMUDProtocols()`.
- `.OnMXPEnabled(() => ...)` fluent callback for MXP negotiation success
- `MXPProtocol.IsMXPActive` property to check negotiation state

## [2.4.2]

### Added
- **Automatic pipe/stream wiring** — `BuildAndStartAsync` overloads on `TelnetInterpreterBuilder` and `PluginConfigurationContext<T>` eliminate boilerplate read loops and `OnNegotiation` wiring:
  - `BuildAndStartAsync(IDuplexPipe, CancellationToken)` — wires negotiation output to `pipe.Output`, starts read loop; returns `(TelnetInterpreter, Task readTask)`
  - `BuildAndStartAsync(Stream, CancellationToken)` — wraps any `Stream` (e.g. `NetworkStream`, `SslStream`) using `PipeReader.Create` / `PipeWriter.Create`
  - `BuildAndStartAsync(TcpClient, CancellationToken)` — convenience overload; delegates to the `Stream` overload via `client.GetStream()`
  - `UsePipe(IDuplexPipe)` — wires `OnNegotiation` to `pipe.Output`; leaves read loop to the caller
  - `UseStream(Stream)` — wires `OnNegotiation` via `PipeWriter.Create(stream)`; leaves read loop to the caller
  - `ReadFromPipeAsync(TelnetInterpreter, PipeReader, CancellationToken)` — static helper that drives the standard read loop
- Added `System.IO.Pipelines` as an explicit package reference for `net8.0` and `netstandard2.0` targets
- **Dependency injection integration** — `AddTelnetServer()` and `AddTelnetClient()` extension methods on `IServiceCollection` register an `ITelnetInterpreterFactory` that creates pre-configured `TelnetInterpreterBuilder` instances with mode and logger resolved from DI:
  - `ITelnetInterpreterFactory` — factory interface; call `CreateBuilder()` to get a fresh builder per connection
  - `TelnetServiceCollectionExtensions.AddTelnetServer(Action<TelnetInterpreterBuilder>?)` — registers the factory in server mode
  - `TelnetServiceCollectionExtensions.AddTelnetClient(Action<TelnetInterpreterBuilder>?)` — registers the factory in client mode
  - Added `Microsoft.Extensions.DependencyInjection.Abstractions` as a package dependency
- **Modernized test projects** — TestServer updated from legacy `WebHost.CreateDefaultBuilder` + `Startup` class to `WebApplication.CreateBuilder()` minimal hosting; TestClient updated from `Host.CreateDefaultBuilder` to `Host.CreateApplicationBuilder()`; both now use `ITelnetInterpreterFactory` from DI

## [2.3.0] - 2026-02-13

### Performance Improvements
- **GMCP Protocol**: Optimized message parsing using `CollectionsMarshal.AsSpan()` for .NET 5+ to eliminate 2 `ToArray()` allocations per message
- **MSSP Protocol**: Optimized string encoding operations using `CollectionsMarshal.AsSpan()` to avoid intermediate array allocations
- **NAWS Protocol**: Replaced `BitConverter.GetBytes()` with `BinaryPrimitives.WriteInt16BigEndian()` and `stackalloc` for explicit big-endian encoding and improved performance on .NET 5+
- **TelnetStandardInterpreter**: Simplified `WriteToOutput()` method by removing unnecessary ArrayPool pattern
- **Documentation**: Added inline comments explaining design decisions for performance-critical code paths

## [2.0.0] - 2026-01-19

### Added
- **Plugin Architecture**: Class-based plugin system for protocol management
  - `ITelnetProtocolPlugin` interface for type-safe protocol contracts
  - `TelnetProtocolPluginBase` abstract base class
  - `ProtocolPluginManager` for dependency resolution and lifecycle management
  - `IProtocolContext` for plugin-to-plugin communication
  - `TelnetInterpreterBuilder` fluent API for construction
- **System.Threading.Channels Integration**: High-performance async byte processing
  - Bounded channel with 10,000 byte capacity for automatic backpressure
  - Non-blocking `InterpretAsync()` and `InterpretByteArrayAsync()` operations
  - Background processing with graceful shutdown via `IAsyncDisposable`
- **DOS Protection**: 8KB message size limits for GMCP and MSDP protocols
- **Protocol Plugins**: All 8 protocols migrated to plugin architecture
  - `GMCPProtocol` - Generic MUD Communication Protocol
  - `MSDPProtocol` - MUD Server Data Protocol
  - `NAWSProtocol` - Negotiate About Window Size (RFC 1073)
  - `TerminalTypeProtocol` - Terminal Type (RFC 1091 + MTTS)
  - `CharsetProtocol` - Character encoding (RFC 2066)
  - `MSSPProtocol` - MUD Server Status Protocol
  - `EORProtocol` - End of Record
  - `SuppressGoAheadProtocol` - Suppress Go-Ahead
- **Configurable Buffer**: `MaxBufferSize` property for line buffer (default 5MB)
- **Fluent Configuration Extensions**: Inline protocol configuration methods
  - `WithCharsetOrder()` - Configure charset order fluently on CharsetProtocol
  - `WithMSSPConfig()` - Configure MSSP settings fluently on MSSPProtocol
  - `AddDefaultMUDProtocols()` overload with optional parameters for inline configuration of all protocol callbacks and settings (onNAWS, onGMCPMessage, onMSSP, msspConfig, onMSDPMessage, onPrompt, charsetOrder)

### Changed
- Library architecture modernized with plugin-based design patterns
- Improved performance with non-blocking async operations
- Enhanced testability with independent protocol implementations

### Security
- Added comprehensive input validation and size limits
- Implemented automatic backpressure to prevent memory bloat
- DOS protection for protocol message buffers

**Note**: The legacy API remains fully supported for backward compatibility. All existing code will continue to work without modifications.

## [1.1.1] - 2024-12-30

### Fixed
- Fixed GMCP message receiving bug where the package name was incorrectly duplicated instead of the JSON message content being parsed.

### Added
- Added comprehensive test suite for GMCP functionality covering both client and server send/receive operations.

## [1.1.0] - 2025-03-16

### Changed
- Use nullable language feature for better null checks.
- Mark required items are required to assist with Validation.
- Adjusted F# code to use language features and more constants.
- Added caching for Byte -> Trigger mapping for faster performance.

## [1.0.9] - 2024-11-17

### Changed
- Fix a bug in 1.0.8 by downgrading the Stateless package.

## [1.0.8] - 2024-11-17

### Changed
- Use ValueTasks instead of Tasks for improved performance.

## [1.0.7] - 2024-03-19

### Changed
- Get NuGet to play nice about dependencies.

## [1.0.6] - 2024-01-09

### Changed
- Replaces 1.0.5, which was an invalid package update.
- Removed MoreLINQ dependency by making a copy of the function I needed and keep dependencies lower. License retained in the source file - to abide by Apache2 License. 

## [1.0.5] - 2024-01-09

### Changed
- Removed MoreLINQ dependency by making a copy of the function I needed and keep dependencies lower. License retained in the source file - to abide by Apache2 License. 

## [1.0.4] - 2024-01-09
  
### Changed
- Removed Serilog dependency in favor of Microsoft.Extensions.Logging.Abstractions, which allows one to inject the preferred logger.
 
## [1.0.3] - 2024-01-08
  
### Fixed
- Ensure that the Project Dependency on TelnetNegotiationCore.Functional is added as a DLL.
 
## [1.0.2] - 2024-01-07
  
### Added
- Add MSDP support.
- Added a helper function to convert strings to safe byte arrays.

### Changed
- Altered EOR functionality.

## [1.0.1] - 2024-01-03
  
### Added
- Add callback function for MSSP.
 
### Changed
- Target .NET 8.0.
- Change Methods to be properly async.
- Modernized TestClient example to use Pipes.
- Modernized TestServer example to use Pipes and Kestrel.
 
## [1.0.0] - 2024-01-03
  
Initial version.
 
### Added
- Initial support for RFC855 (TELOPT)
- Initial support for RFC858 (GOAHEAD)
- Initial support for RFC1091 (TTERM)
- Initial support for MTTS
- Initial support for RFC885 (EOR)
- Initial support for RFC1073 (NAWS)
- Initial support for RFC2066 (CHARSET)
- Initial support for MSSP
- Initial support for GMCP

