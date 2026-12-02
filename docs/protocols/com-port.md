# COM-PORT-OPTION (RFC 2217)

Option 44. A client configures the serial port behind a telnet access server: baud rate, data size,
parity, stop bits, flow control and the modem lines. This is for serial-port servers, not MUDs.

## Client side

```csharp
var comPort = new ComPortProtocol()
    .WithOfferOnConnect()   // IAC WILL COM-PORT-OPTION
    .OnServerMessage((command, value) =>
    {
        if (command == ComPortCommand.SetBaudRate)
            logger.LogInformation("Baud rate is {Rate}", ComPortProtocol.ReadBaudRate(value));
        return ValueTask.CompletedTask;
    });

// once the server answers DO:
await comPort.SetBaudRateAsync(115200);
await comPort.SetDataSizeAsync(8);
await comPort.SetParityAsync(1);     // none
await comPort.SetStopSizeAsync(1);   // one
```

The server answers each command with its number plus 100 and the value it applied, and may send line
and modem state notifications on its own. `OnServerMessage` receives both, with the 100 already taken
off. `SendAsync(command, value)` sends any command, including the ones without a helper.

## Server side

```csharp
var comPort = new ComPortProtocol()
    .WithSignature("My access server")
    .OnClientCommand(async (command, value) =>
    {
        // Apply it to the real port, then answer with what was actually set.
        return await ApplyAsync(command, value);   // null sends no answer
    });
```

A server agrees to the option only when `OnClientCommand` is set. A signature request the callback does
not answer is answered with `WithSignature`'s text. On a server, `SendAsync` adds 100 to the command, for
`NotifyLineState` and `NotifyModemState`.

Values are laid out as RFC 2217 has them: the baud rate as four bytes, most significant first, and the
other settings as one byte each. The plugin does not interpret them further.
