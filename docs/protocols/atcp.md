# ATCP (Achaea Telnet Client Protocol)

Option 200. Text messages of the form `Package.Message value`. GMCP replaced it, but some servers and
clients still speak it. The server offers `WILL ATCP` when the connection starts and a client agrees
with `DO ATCP`.

## Client side

```csharp
var atcp = new ATCPProtocol()
    .WithHello("MyClient", "1.0", new Dictionary<string, bool>
    {
        ["composer"] = true,
        ["char_vitals"] = true,
        ["room_brief"] = true,
    })
    .OnMessage(message =>
    {
        logger.LogInformation("ATCP {Message}: {Value}", message.Message, message.Value);
        return ValueTask.CompletedTask;
    });
```

Once ATCP is on, the client sends its hello: `hello MyClient 1.0` followed by one `<module> 1` or
`<module> 0` line per module.

## Server side

```csharp
var atcp = new ATCPProtocol().OnMessage(HandleAtcpAsync);
// ...
await atcp.SendAsync("Char.Vitals", "H:100/100 M:50/50");
```

A message is split at its first space into a name and a value. The value may run over several lines
and may be empty. Text is read and written in the connection's current encoding.
