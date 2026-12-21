# MCCP — compression

The MCCP (Mud Client Compression Protocol) provides bandwidth reduction through zlib compression. MCCP2 compresses server-to-client data, while MCCP3 compresses client-to-server data.

Both work the same way: the side that is about to compress sends `IAC SB MCCPn IAC SE`, and from the byte after that `SE` everything it sends in that direction — text *and* telnet negotiation — is one continuous zlib stream that never returns to plain telnet. This library handles that with a stream transform installed on the interpreter: inbound bytes are inflated before the telnet state machine sees them, and outbound writes are deflated after everything else in the library has had its say. There is no per-message compression call, because MCCP has no messages.

## Server side
```csharp
var telnet = await new TelnetInterpreterBuilder()
    .UseMode(TelnetInterpreter.TelnetMode.Server)
    .UseLogger(logger)
    .OnSubmit((data, encoding, telnet) => HandleSubmitAsync(data, encoding, telnet))
    .OnNegotiation((data) => WriteToNetworkAsync(data))
    .AddPlugin<MCCPProtocol>()
        .OnCompressionEnabled((version, enabled) => 
        {
            logger.LogInformation("MCCP{Version} compression {State}", 
                version, enabled ? "enabled" : "disabled");
            return ValueTask.CompletedTask;
        })
    .BuildAsync();
```

The server automatically announces MCCP2 and MCCP3 support. When the client answers `DO MCCP2` the server sends the marker and compresses everything it writes from then on; when the client sends its own `IAC SB MCCP3 IAC SE` the server starts inflating everything it reads.

### Clients that need a pause after the marker

SimpleMU 4.4 starts inflating only from the read after the one that brought the MCCP2 marker. If
compressed bytes arrive with the marker, or straight after it, it reports a compression error and shows
the stream as text. `WithMCCP2StartPause` holds the server's output back for a moment once the marker is
sent. Writes made during the pause wait, then go out compressed.

```csharp
var mccp = new MCCPProtocol()
    .WithMCCP2StartPause(() => IsSimpleMu(session) ? TimeSpan.FromMilliseconds(150) : TimeSpan.Zero);
builder.AddPlugin(mccp);
```

The function is asked each time a stream starts, while the client's `DO MCCP2` is being read, so it
must answer from what is already known and never wait for more input. A client's terminal type may
not have arrived by then. A server that decides by terminal type can offer MCCP once TTYPE has
answered.

### The `compress` command

When SimpleMU 4.4 fails to inflate, it drops its inflater and sends `compress off` and then
`compress on` as ordinary lines. That is the command from the MCCP snippet most Diku-derived MUDs
carry, and the client expects it to end the stream and start a new one. `WithCompressCommand` makes
the server do that:

```csharp
builder.AddPlugin(new MCCPProtocol().WithCompressCommand());
```

Once the client has agreed to MCCP2, the server consumes a line of `compress off`, `compress on` or a
bare `compress` (which toggles). Case and spacing don't matter, and the line never reaches `OnSubmit`.
Off ends the stream the orderly way, as `DONT MCCP2` does. On sends a new start marker, so the start
pause applies to it as well. `OnCompressionEnabled` reports both changes. Any other line, and any line
sent before the client agrees to MCCP2, is delivered as usual.

A game with a command of its own named `compress` can take the MCCP one only before login. The
function is asked each time the command arrives, and `false` sends the line on to `OnSubmit`:

```csharp
builder.AddPlugin(new MCCPProtocol().WithCompressCommand(() => !session.IsLoggedIn));
```

## Client side
The client automatically responds to server MCCP offers. On `IAC SB MCCP2 IAC SE` it starts inflating everything the server sends; when the server offers MCCP3 it starts compressing everything it writes.

```csharp
var telnet = await new TelnetInterpreterBuilder()
    .UseMode(TelnetInterpreter.TelnetMode.Client)
    .UseLogger(logger)
    .OnSubmit((data, encoding, telnet) => HandleSubmitAsync(data, encoding, telnet))
    .OnNegotiation((data) => WriteToNetworkAsync(data))
    .AddPlugin<MCCPProtocol>()
        .OnCompressionEnabled((version, enabled) => 
        {
            logger.LogInformation("MCCP{Version} compression {State}", 
                version, enabled ? "enabled" : "disabled");
            return ValueTask.CompletedTask;
        })
    .BuildAsync();

// Compression is handled automatically - no manual intervention needed.
// OnSubmit still receives plain text, and OnNegotiation is still given plain
// telnet: the compression happens on the far side of both callbacks.
```

## Ending a stream

When this side stops compressing on purpose, it ends the stream properly: the final deflate block and
the zlib checksum go out before anything that follows is sent in the clear. MCCP2 and MCCP3 both call
this "an orderly stream end (Z_FINISH)", and an inflater that sees the stream simply stop
has no way to tell a deliberate end from a cut-off. This happens when a server receives
`DONT MCCP2`, when a client sends `WONT MCCP3`, and in `UnannounceSupportAsync` (see
[the server guide](../guides/server.md#copyover)).

## What it buys
- **MCCP2**: Reduces server-to-client bandwidth by 75-90%
- **MCCP3**: Reduces client-to-server bandwidth. It is compression and nothing more — zlib gives no confidentiality and no integrity, and a stream that looks unreadable to a person is not encrypted. Use [ENCRYPT](encryption.md), or TLS underneath, for anything that needs protecting
- **Automatic**: Compression/decompression is transparent once negotiated, including for telnet negotiation that arrives inside the compressed stream
- **Standards-compliant**: Uses zlib (RFC 1950) compression via `System.IO.Compression.ZLibStream` (SharpZipLib on `netstandard2.0`), as one stream per connection per direction

## How far a stream may expand

Compression is an amplifier, and an inflater with no ceiling lets a peer spend a little of its own
bandwidth to spend a lot of this side's CPU — see
[Limits on untrusted input](../concepts/limits.md#compression-and-the-work-a-peer-can-buy) for the
measurement. A peer's stream may expand **200:1** cumulatively, once it has produced more than a
mebibyte:

```csharp
.AddPlugin<MCCPProtocol>()
    .WithMaxExpansionRatio(50)      // default: 200
```

Past it, the stream is treated exactly as a corrupt one: an `Error` log naming the bytes and the
ratio, the inflater stopped for good, `IsMCCP2Enabled` back to `false`, and nothing further delivered
from that direction. Nothing is thrown onto the read loop.

The default leaves an order of magnitude over anything a real server sends — MCCP's own claim is a
75–90% reduction, which is 4:1 to 10:1 — and zlib's 32 KiB window means a sustained ratio far above
that takes input built for the purpose.

Two more settings, both about inflated bytes:

```csharp
.AddPlugin<MCCPProtocol>()
    .WithExpansionRatioFloor(64 * 1024)      // default: 1 MiB before the ratio is judged
    .WithMaxInflatedBytes(16 * 1024 * 1024)  // default: no limit
```

The floor is how much a stream may inflate before the ratio applies. A lower one stops a bomb after
less work, at the risk of refusing a small stream that happens to compress very well.

`WithMaxInflatedBytes` is a total for the whole connection in that direction, across every stream the
peer starts, so ending a stream and starting another does not reset it. A MUD's output over a long
session is large and legitimate, so this suits a server receiving MCCP3 more than a client. Going past
it is handled as the ratio is.

## Failure handling
A deflate stream that goes wrong cannot be resynchronized, so if the peer's compressed stream turns out not to be valid zlib the inflater stops for good: the error is logged, `IsMCCP2Enabled` / `IsMCCP3Enabled` goes back to `false`, and nothing further is delivered from that direction rather than garbage being delivered.

