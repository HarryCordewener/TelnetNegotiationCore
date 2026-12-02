# ZMP (Zenith MUD Protocol)

Option 93. Commands as NUL-terminated strings: the first names the command and the rest are its
arguments. The server offers `WILL ZMP` when the connection starts and a client agrees with `DO ZMP`;
after that either side may send commands.

```csharp
var zmp = new ZMPProtocol()
    .WithIdent("MyMUD", "1.0", "A small MUD")
    .WithSupport("color.", "subwindow.open")
    .OnCommand(command =>
    {
        logger.LogInformation("ZMP {Name} {Args}", command[0], command.Skip(1));
        return ValueTask.CompletedTask;
    });

// Later, once the peer has agreed to ZMP:
if (zmp.IsActive)
{
    await zmp.SendCommandAsync("color.define", "1", "red", "#ff0000");
    await zmp.PingAsync();
    await zmp.CheckAsync("color.");
}
```

Commands can only be sent once ZMP is on. Until then `SendCommandAsync`, `PingAsync` and `CheckAsync`
send nothing and return false.

The core `zmp.` package is answered by the plugin:

| Received | Answer |
| --- | --- |
| `zmp.ping` | `zmp.time` with the UTC time as `YYYY-MM-DD HH:MM:SS` |
| `zmp.check <name>` | `zmp.support <name>` or `zmp.no-support <name>` |
| `zmp.ident <name> <version> <about>` | kept in `PeerIdent` |

`zmp.check` is answered from `WithSupport`: a name ending in a dot is a package and covers every command
in it, a package is supported when any registered command is in it, and `zmp.` is always supported. When the option turns on, the plugin sends its own `zmp.ident`
if `WithIdent` set one. Every command, the core ones included, also goes to `OnCommand`.

Strings are read and written in the connection's current encoding. A string cannot contain NUL.
