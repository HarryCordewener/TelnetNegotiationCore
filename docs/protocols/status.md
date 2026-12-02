# STATUS (RFC 859)

Option 5. Either side can ask the other which options it believes are on. `WILL STATUS` offers to send
status and `DO STATUS` asks for it; the plugin agrees to both.

```csharp
var status = new StatusProtocol()
    .OnStatus(report =>
    {
        logger.LogInformation("Peer has on: {Local}; thinks we have on: {Remote}",
            report.LocalOptions, report.RemoteOptions);
        return ValueTask.CompletedTask;
    });

// ... AddPlugin(status) ...

if (status.CanRequestStatus)
{
    await status.RequestStatusAsync();   // IAC SB STATUS SEND IAC SE
}
```

When the peer sends `SB STATUS SEND`, the plugin answers `SB STATUS IS` with `WILL option` for each
option this side has on and `DO option` for each the peer has on.

That list comes from the negotiation as it went over the wire. An option is on for this side once it
sent `WILL` and the peer sent `DO`, in either order, and the last `WONT` or `DONT` turns it off. Only
negotiation that happens after the plugin is registered is seen, so register it with the rest.
TIMING-MARK is left out, because it is never left on.

`WithOfferOnConnect()` sends `WILL STATUS` and `DO STATUS` when the connection starts. Without it the
plugin only answers.

RFC 859 also lets `IS` carry each option's current subnegotiation parameters. The plugin does not send
those, and skips them when reading a peer's report.
