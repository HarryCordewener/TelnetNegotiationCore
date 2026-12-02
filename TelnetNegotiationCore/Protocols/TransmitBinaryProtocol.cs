using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TelnetNegotiationCore.Helpers;
using TelnetNegotiationCore.Plugins;

namespace TelnetNegotiationCore.Protocols;

/// <summary>
/// TRANSMIT-BINARY, RFC 856 (option 0): each direction agrees to carry 8-bit data rather than NVT ASCII.
/// </summary>
/// <remarks>
/// <para>
/// The two directions are negotiated independently. <c>WILL BINARY</c> offers to send binary, and
/// <c>DO BINARY</c> asks the peer to. This plugin agrees to both by default and records the outcome in
/// <see cref="IsLocalBinary"/> and <see cref="IsRemoteBinary"/>.
/// </para>
/// <para>
/// This library already passes every byte value through in both directions, escaping <c>IAC</c>, so
/// the option changes no framing here. It exists so a peer that insists on it before sending UTF-8 or
/// another 8-bit charset gets its answer, and so an application can see what was agreed. telnetlib3
/// turns it on in both directions once a CHARSET other than ASCII is accepted; call
/// <see cref="RequestBinaryAsync"/> from <c>CharsetProtocol</c>'s change callback to do the same.
/// </para>
/// </remarks>
public class TransmitBinaryProtocol : TelnetProtocolPluginBase, IOptionNegotiationHandler
{
    /// <summary>The option number, 0.</summary>
    public const byte Option = 0;

    private readonly OptionStateTracker _state = new(Option);
    private Func<bool, bool, ValueTask>? _onChanged;
    private bool _accept = true;
    private bool _requestOnConnect;

    /// <inheritdoc />
    public override Type ProtocolType => typeof(TransmitBinaryProtocol);

    /// <inheritdoc />
    public override string ProtocolName => "Transmit Binary (RFC 856)";

    /// <summary>Whether this side sends binary.</summary>
    public bool IsLocalBinary => _state.Local;

    /// <summary>Whether the peer sends binary.</summary>
    public bool IsRemoteBinary => _state.Remote;

    /// <summary>
    /// Sets the callback invoked when either direction changes, with this side's direction first and
    /// the peer's second.
    /// </summary>
    public TransmitBinaryProtocol OnBinaryModeChanged(Func<bool, bool, ValueTask>? callback)
    {
        _onChanged = callback;
        return this;
    }

    /// <summary>Whether a peer's request to turn binary on is agreed to. Default true.</summary>
    public TransmitBinaryProtocol WithAcceptRequests(bool accept)
    {
        _accept = accept;
        return this;
    }

    /// <summary>Asks for binary in both directions as soon as the connection starts.</summary>
    public TransmitBinaryProtocol WithRequestOnConnect(bool request = true)
    {
        _requestOnConnect = request;
        return this;
    }

    /// <inheritdoc />
    public override void ConfigureStateMachine(IProtocolContext context)
    {
        if (_requestOnConnect)
        {
            context.RegisterInitialNegotiation(async () => await RequestBinaryAsync());
        }
    }

    /// <summary>Asks for binary in both directions. Directions already on are left alone.</summary>
    public async ValueTask RequestBinaryAsync()
    {
        if (_state.RequestLocal(true) is { } will) await Context.SendNegotiationAsync(will);
        if (_state.RequestRemote(true) is { } doFrame) await Context.SendNegotiationAsync(doFrame);
    }

    /// <summary>Turns binary off in both directions.</summary>
    public async ValueTask EndBinaryAsync()
    {
        var wasOn = _state.Local || _state.Remote;
        if (_state.RequestLocal(false) is { } wont) await Context.SendNegotiationAsync(wont);
        if (_state.RequestRemote(false) is { } dont) await Context.SendNegotiationAsync(dont);
        if (wasOn) await ChangedAsync();
    }

    async ValueTask IOptionNegotiationHandler.OnPeerNegotiatedAsync(byte verb, byte option, IProtocolContext context)
    {
        var answer = _state.Receive(verb, _accept, out var changed);
        if (answer is not null) await context.SendNegotiationAsync(answer);
        if (changed)
        {
            context.Logger.LogDebug("TRANSMIT-BINARY: local {Local}, remote {Remote}", _state.Local, _state.Remote);
            await ChangedAsync();
        }
    }

    private async ValueTask ChangedAsync()
    {
        await OnNegotiatedAsync(_state.Local || _state.Remote);
        if (_onChanged is not null) await _onChanged(_state.Local, _state.Remote);
    }

    /// <inheritdoc />
    protected internal override ValueTask OnUnannounceAsync()
    {
        _state.Reset();
        return default;
    }

    /// <inheritdoc />
    protected override ValueTask OnDisposeAsync()
    {
        _onChanged = null;
        return default;
    }
}
