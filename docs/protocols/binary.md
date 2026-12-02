# TRANSMIT-BINARY (RFC 856)

Option 0. Each direction agrees to carry 8-bit data instead of 7-bit NVT ASCII. `WILL BINARY` offers to
send binary, `DO BINARY` asks the peer to, and the two directions are separate.

This library already passes every byte through in both directions, escaping `IAC`, so turning the option
on changes no framing. Register the plugin when a peer wants it agreed before it sends UTF-8 or another
8-bit charset, or when you want to know what was agreed.

```csharp
var binary = new TransmitBinaryProtocol()
    .OnBinaryModeChanged((local, remote) =>
    {
        logger.LogInformation("Binary: we send {Local}, peer sends {Remote}", local, remote);
        return ValueTask.CompletedTask;
    });

var telnet = await new TelnetInterpreterBuilder()
    .UseMode(TelnetInterpreter.TelnetMode.Server)
    .UseLogger(logger)
    .OnSubmit(HandleSubmitAsync)
    .OnNegotiation(WriteToNetworkAsync)
    .AddPlugin(binary)
    .BuildAsync();
```

- Requests are agreed to by default. `WithAcceptRequests(false)` refuses them.
- `WithRequestOnConnect()` asks for binary in both directions when the connection starts.
- `RequestBinaryAsync()` and `EndBinaryAsync()` change it later. telnetlib3 turns binary on once a
  CHARSET other than ASCII is accepted; calling `RequestBinaryAsync()` from the CHARSET plugin's change
  callback does the same here.
- `IsLocalBinary` and `IsRemoteBinary` say what is on now.

A repeated request for the state an option is already in is not answered, following RFC 1143.
