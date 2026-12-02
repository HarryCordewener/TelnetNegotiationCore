using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TelnetNegotiationCore.Models;
using TelnetNegotiationCore.Plugins;

namespace TelnetNegotiationCore.Protocols;

/// <summary>
/// LOGOUT, RFC 727 (option 18): a client asks the server to end the session, and a server announces
/// that it is about to.
/// </summary>
/// <remarks>
/// <para>
/// Server: a client's <c>DO LOGOUT</c> is passed to <see cref="OnLogoutRequested"/>. If it returns
/// true the server answers <c>WILL LOGOUT</c>, and the application is expected to close the connection
/// after the callback returns; this plugin does not close it. Without a callback, or if the callback
/// returns false, the answer is <c>WONT LOGOUT</c>. <see cref="AnnounceLogoutAsync"/> sends an
/// unsolicited <c>WILL LOGOUT</c> before a server-side disconnect.
/// </para>
/// <para>
/// Client: <see cref="RequestLogoutAsync"/> sends <c>DO LOGOUT</c>. The server's answer, or its
/// unsolicited <c>WILL LOGOUT</c>, is reported through <see cref="OnLogoutAnswered"/>.
/// </para>
/// <para>
/// Only the server logs out, so a client refuses <c>DO LOGOUT</c> and a server refuses
/// <c>WILL LOGOUT</c>.
/// </para>
/// </remarks>
public class LogoutProtocol : TelnetProtocolPluginBase, IOptionNegotiationHandler
{
    /// <summary>The option number, 18.</summary>
    public const byte Option = 18;

    private Func<ValueTask<bool>>? _onLogoutRequested;
    private Func<bool, ValueTask>? _onLogoutAnswered;
    private bool _requested;
    private bool _announced;

    /// <inheritdoc />
    public override Type ProtocolType => typeof(LogoutProtocol);

    /// <inheritdoc />
    public override string ProtocolName => "Logout (RFC 727)";

    /// <summary>
    /// Server: sets the callback that decides a client's <c>DO LOGOUT</c>. Return true to agree, then
    /// close the connection.
    /// </summary>
    public LogoutProtocol OnLogoutRequested(Func<ValueTask<bool>>? callback)
    {
        _onLogoutRequested = callback;
        return this;
    }

    /// <summary>
    /// Client: sets the callback invoked when the server answers <c>DO LOGOUT</c>, or announces a
    /// logout. True means the server will log out.
    /// </summary>
    public LogoutProtocol OnLogoutAnswered(Func<bool, ValueTask>? callback)
    {
        _onLogoutAnswered = callback;
        return this;
    }

    /// <summary>Client: asks the server to log this session out.</summary>
    /// <exception cref="InvalidOperationException">Called on a server.</exception>
    public async ValueTask RequestLogoutAsync()
    {
        if (Context.Mode != Interpreters.TelnetInterpreter.TelnetMode.Client)
            throw new InvalidOperationException("Only a client asks for LOGOUT.");

        _requested = true;
        await Context.SendNegotiationAsync(new byte[] { (byte)Trigger.IAC, (byte)Trigger.DO, Option });
    }

    /// <summary>Server: tells the client this session is about to be logged out.</summary>
    /// <exception cref="InvalidOperationException">Called on a client.</exception>
    public async ValueTask AnnounceLogoutAsync()
    {
        if (Context.Mode != Interpreters.TelnetInterpreter.TelnetMode.Server)
            throw new InvalidOperationException("Only a server announces LOGOUT.");

        if (_announced) return;
        _announced = true;
        await Context.SendNegotiationAsync(new byte[] { (byte)Trigger.IAC, (byte)Trigger.WILL, Option });
    }

    async ValueTask IOptionNegotiationHandler.OnPeerNegotiatedAsync(byte verb, byte option, IProtocolContext context)
    {
        var server = context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server;
        switch (verb)
        {
            case (byte)Trigger.DO when server:
                if (_announced)
                {
                    // The client agreeing to our announcement.
                    await OnNegotiatedAsync(true);
                    return;
                }

                var agree = _onLogoutRequested is not null && await _onLogoutRequested();
                context.Logger.LogDebug("LOGOUT requested by the client; {Answer}", agree ? "agreeing" : "refusing");
                if (agree)
                {
                    _announced = true;
                    await OnNegotiatedAsync(true);
                }

                await context.SendNegotiationAsync(new byte[] { (byte)Trigger.IAC, agree ? (byte)Trigger.WILL : (byte)Trigger.WONT, Option });
                break;

            case (byte)Trigger.DO:
                await context.SendNegotiationAsync(new byte[] { (byte)Trigger.IAC, (byte)Trigger.WONT, Option });
                break;

            case (byte)Trigger.WILL when !server:
                if (!_requested)
                {
                    // An announcement: agree to it.
                    await context.SendNegotiationAsync(new byte[] { (byte)Trigger.IAC, (byte)Trigger.DO, Option });
                }

                _requested = false;
                await OnNegotiatedAsync(true);
                if (_onLogoutAnswered is not null) await _onLogoutAnswered(true);
                break;

            case (byte)Trigger.WILL:
                await context.SendNegotiationAsync(new byte[] { (byte)Trigger.IAC, (byte)Trigger.DONT, Option });
                break;

            case (byte)Trigger.WONT when !server && _requested:
                _requested = false;
                if (_onLogoutAnswered is not null) await _onLogoutAnswered(false);
                break;
        }
    }

    /// <inheritdoc />
    protected override ValueTask OnDisposeAsync()
    {
        _onLogoutRequested = null;
        _onLogoutAnswered = null;
        return default;
    }
}
