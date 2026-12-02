# Line mode (RFC 1184)

The Line Mode protocol (RFC 1184) allows negotiation of whether line editing should be done locally on the client or remotely on the server. This is useful for controlling how user input is processed.

## Server side
```csharp
var telnet = await new TelnetInterpreterBuilder()
    .UseMode(TelnetInterpreter.TelnetMode.Server)
    .UseLogger(logger)
    .OnSubmit((data, encoding, telnet) => HandleSubmitAsync(data, encoding, telnet))
    .OnNegotiation((data) => WriteToNetworkAsync(data))
    .AddPlugin<LineModeProtocol>()
        .OnModeChanged((mode) => 
        {
            logger.LogInformation("Line mode changed to: {Mode:X2}", mode);
            return ValueTask.CompletedTask;
        })
    .BuildAsync();

// Get the plugin to send mode commands
var lineMode = telnet.PluginManager!.GetPlugin<LineModeProtocol>();

// Enable EDIT mode (client does local line editing)
await lineMode!.EnableEditModeAsync();

// Enable TRAPSIG mode (client traps signals like Ctrl-C)
await lineMode.EnableTrapSigModeAsync();

// Or set both at once with a custom mode byte
await lineMode.SetModeAsync(0x03); // EDIT | TRAPSIG

// Disable modes
await lineMode.DisableEditModeAsync();
await lineMode.DisableTrapSigModeAsync();
```

The server automatically announces support and can control the client's line mode settings.

## Client side
The client automatically responds to server line mode commands. You can monitor mode changes:

```csharp
var telnet = await new TelnetInterpreterBuilder()
    .UseMode(TelnetInterpreter.TelnetMode.Client)
    .UseLogger(logger)
    .OnSubmit((data, encoding, telnet) => HandleSubmitAsync(data, encoding, telnet))
    .OnNegotiation((data) => WriteToNetworkAsync(data))
    .AddPlugin<LineModeProtocol>()
        .OnModeChanged((mode) =>
        {
            logger.LogInformation("Server set line mode to: {Mode:X2}", mode);
            return ValueTask.CompletedTask;
        })
    .BuildAsync();

// Check current state
var lineMode = telnet.PluginManager!.GetPlugin<LineModeProtocol>();
var isEditMode = lineMode!.IsEditModeEnabled;
var isTrapSig = lineMode.IsTrapSigModeEnabled;
```

## Line mode details
- **EDIT (0x01)**: When set, client performs local line editing; when unset, server handles all editing
- **TRAPSIG (0x02)**: When set, client traps interrupt/quit signals; when unset, signals are passed through
- **MODE_ACK (0x04)**: Acknowledgment bit used in mode negotiations
- **SOFT_TAB (0x08)**: Advises client on tab handling (expand to spaces vs. send as tab)
- **LIT_ECHO (0x10)**: Advises client to echo non-printable characters literally

## SLC (Set Local Characters)

Each side keeps a table saying which character performs which editing or signal function: interrupt
process, erase character, erase line, and so on (`SlcFunction`). The defaults are the usual Unix ones
(^C, DEL, ^U, ^W and so on). A client sends its whole table once it agrees to LINEMODE, and each side
answers the other's triplets as RFC 1184 section 5 describes:

- an entry that matches this side's is not answered;
- a value this side can take is taken and echoed back with the ACK bit set;
- a function this side has at `SlcLevel.CantChange`, or does not support, is refused by sending
  this side's own entry back;
- `SLC 0 DEFAULT 0` resets the table to its defaults and sends it.

```csharp
var lineMode = new LineModeProtocol()
    .WithSlc(SlcFunction.EraseCharacter, 0x08)                   // backspace instead of DEL
    .WithSlc(SlcFunction.EraseLine, 0x15, SlcLevel.CantChange)   // ^U, and the peer cannot change it
    .OnSlcChanged(table =>
    {
        logger.LogInformation("Erase character is now {Value}", table[SlcFunction.EraseCharacter].Value);
        return ValueTask.CompletedTask;
    });
```

`SlcTable` reads the current table. This library does not edit lines itself: the table tells an
application which characters mean what.

## FORWARDMASK

A server can ask an editing client to send the line early when certain characters are typed. Bit 7
of the mask's first byte is character 0, so `[0x00, 0x24]` selects LF (0x0A) and CR (0x0D):

```csharp
// Server: sends DO FORWARDMASK with the mask in the same frame.
await lineMode.RequestForwardMaskAsync([0x00, 0x24]);

// Client: agrees automatically and keeps the mask.
if (lineMode.IsForwardCharacter(typed)) { /* send the line now */ }
```

A client clears the mask when the server sends `DONT FORWARDMASK` or LINEMODE ends. A server refuses a client's
`DO FORWARDMASK`, since only the client forwards.

