# SEND-LOCATION (RFC 779)

Option 23. The client tells the server where its user is, as free text.

## Server side

```csharp
var location = new SendLocationProtocol()
    .OnLocation(text =>
    {
        logger.LogInformation("Client location: {Location}", text);
        return ValueTask.CompletedTask;
    });
```

The server sends `DO SNDLOC` when the connection starts. The last location received is in `Location`.

## Client side

```csharp
var location = new SendLocationProtocol().WithLocation("Building 4, room 12");
```

A client with a location answers `DO SNDLOC` with `WILL SNDLOC` and `IAC SB SNDLOC <location> IAC SE`.
A client without one answers `WONT`. The text is ASCII, as RFC 779 has it.
