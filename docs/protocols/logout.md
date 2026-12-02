# LOGOUT (RFC 727)

Option 18. A client asks the server to end the session, and a server can announce that it is about to.

## Server side

```csharp
var logout = new LogoutProtocol()
    .OnLogoutRequested(async () =>
    {
        await SaveCharacterAsync();
        return true;   // answer WILL LOGOUT
    });
```

When the callback returns true, the server answers `WILL LOGOUT`. Close the connection after it
returns; the plugin does not close it. Without a callback, or when it returns false, the answer is
`WONT LOGOUT`.

`AnnounceLogoutAsync()` sends an unsolicited `WILL LOGOUT` before a server-side disconnect.

## Client side

```csharp
var logout = new LogoutProtocol()
    .OnLogoutAnswered(willLogOut =>
    {
        logger.LogInformation(willLogOut ? "Server is logging us out" : "Server refused");
        return ValueTask.CompletedTask;
    });

await logout.RequestLogoutAsync();   // IAC DO LOGOUT
```

A server's announcement is agreed to with `DO LOGOUT` and reported through the same callback.

Only a server logs out, so a client refuses `DO LOGOUT` and a server refuses `WILL LOGOUT`.
