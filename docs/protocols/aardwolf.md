# Aardwolf (option 102)

Aardwolf's own option: short binary messages, each a channel byte followed by its data. The server
offers `WILL 102` when the connection starts and a client agrees with `DO 102`.

```csharp
var aardwolf = new AardwolfProtocol()
    .OnMessage((channel, data) =>
    {
        if (channel == AardwolfProtocol.StatusChannel && data.Length > 0)
            logger.LogInformation("Player state {State}", data[0]);
        else if (channel == AardwolfProtocol.TickChannel)
            logger.LogInformation("Tick");
        return ValueTask.CompletedTask;
    });

// Client: turn one of the server's features on or off (sends <option> 1 or <option> 2).
await aardwolf.SetOptionAsync(101, true);
```

Aardwolf reports the player's state on channel 100 and ticks on channel 101. Channel numbers are the
server's, so every message goes to `OnMessage` as it arrived. `SendAsync(channel, data)` sends any
message.
