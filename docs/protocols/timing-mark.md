# TIMING-MARK (RFC 860)

Option 6. A marker in the stream: a `DO TM` is answered once everything before it has been processed,
so its sender can tell the far end has caught up, or measure the round trip.

```csharp
var timingMark = new TimingMarkProtocol()
    .OnTimingMark((roundTrip, acknowledged) =>
    {
        logger.LogInformation("Peer answered in {RoundTrip} ({Answer})",
            roundTrip, acknowledged ? "WILL" : "WONT");
        return ValueTask.CompletedTask;
    });

// ... AddPlugin(timingMark) ...

await timingMark.SendTimingMarkAsync();   // IAC DO TM
```

- Every `DO TM` from the peer is answered with `WILL TM`. Bytes are processed in order, so the answer
  goes out after everything that came before it. `OnTimingMarkRequested` is called after each one.
- `SendTimingMarkAsync()` sends `DO TM` and reports the round trip when `WILL` or `WONT` comes back.
  RFC 860 lets a peer that does not support the option refuse it, and the refusal marks the point just
  as well. Up to 64 marks can be outstanding; beyond that it sends nothing and returns false.
- An unsolicited `WILL TM` is refused with `DONT TM`.

The option is never left on: a second `DO TM` gets a second answer. For keeping an idle connection
open, see [keep-alive](../guides/keep-alive.md); a timing mark is the tool when you want proof the peer
is reading.
