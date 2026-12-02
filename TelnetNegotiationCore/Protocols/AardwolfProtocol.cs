using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TelnetNegotiationCore.Helpers;
using TelnetNegotiationCore.Plugins;

namespace TelnetNegotiationCore.Protocols;

/// <summary>
/// Aardwolf's telnet option 102: short binary messages, each a channel byte followed by its data.
/// </summary>
/// <remarks>
/// <para>
/// A server offers <c>WILL 102</c> when the connection starts and a client agrees with <c>DO</c>.
/// The server then sends <c>IAC SB 102 &lt;channel&gt; &lt;data&gt; IAC SE</c>: Aardwolf uses
/// channel 100 for the player's state (a single byte) and 101 for the tick. A client turns a feature
/// on or off with <see cref="SetOptionAsync"/>, which sends <c>&lt;option&gt; 1</c> or
/// <c>&lt;option&gt; 2</c>.
/// </para>
/// <para>
/// Channel numbers are the server's, so every message is passed to <see cref="OnMessage"/> as it
/// arrived.
/// </para>
/// </remarks>
public class AardwolfProtocol : TelnetProtocolPluginBase, IOptionNegotiationHandler
{
    /// <summary>The option number, 102.</summary>
    public const byte Option = 102;

    /// <summary>The channel Aardwolf reports the player's state on.</summary>
    public const byte StatusChannel = 100;

    /// <summary>The channel Aardwolf reports ticks on.</summary>
    public const byte TickChannel = 101;

    private readonly ServerOfferedOption _option = new(Option);
    private readonly SubnegotiationBuffer _data = new(SubnegotiationBuffer.ShortMessageMaxSize);
    private byte _channel;
    private Func<byte, byte[], ValueTask>? _onMessage;

    /// <inheritdoc />
    public override Type ProtocolType => typeof(AardwolfProtocol);

    /// <inheritdoc />
    public override string ProtocolName => "Aardwolf (option 102)";

    /// <summary>Whether the option was agreed and messages can be sent.</summary>
    public bool IsActive => _option.IsActive;

    /// <summary>Sets the callback invoked with each message: its channel, then the bytes after it.</summary>
    public AardwolfProtocol OnMessage(Func<byte, byte[], ValueTask>? callback)
    {
        _onMessage = callback;
        return this;
    }

    /// <inheritdoc />
    public override void ConfigureStateMachine(IProtocolContext context)
    {
        if (context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server)
        {
            context.RegisterInitialNegotiation(async () => await _option.OfferAsync(context));
        }
    }

    /// <summary>Sends a channel byte and its data.</summary>
    /// <returns>False, and nothing is sent, when the option is not on.</returns>
    public async ValueTask<bool> SendAsync(byte channel, params byte[] data)
    {
        if (!_option.IsActive) return false;

        var payload = new byte[1 + (data?.Length ?? 0)];
        payload[0] = channel;
        data?.CopyTo(payload, 1);
        await Context.SendNegotiationAsync(SubnegotiationFrame.Build(Option, payload));
        return true;
    }

    /// <summary>Client: turns one of the server's features on (sends 1) or off (sends 2).</summary>
    public ValueTask<bool> SetOptionAsync(byte option, bool on) => SendAsync(option, on ? (byte)1 : (byte)2);

    async ValueTask IOptionNegotiationHandler.OnPeerNegotiatedAsync(byte verb, byte option, IProtocolContext context)
    {
        if (await _option.ReceiveAsync(verb, context)) await OnNegotiatedAsync(_option.IsActive);
    }

    internal void BeginMessage(byte channel)
    {
        _channel = channel;
        _data.Reset();
    }

    internal void AppendMessage(ReadOnlySpan<byte> data) => _data.AddRange(data);

    internal async ValueTask CompleteMessageAsync(IProtocolContext context)
    {
        if (!_option.IsActive || _data.Overflowed) return;

        context.Logger.LogDebug("Aardwolf message on channel {Channel}, {Length} bytes", _channel, _data.Count);
        if (_onMessage is not null) await _onMessage(_channel, _data.Bytes.ToArray());
    }

    /// <inheritdoc />
    protected internal override ValueTask OnUnannounceAsync()
    {
        _option.Reset();
        return default;
    }

    /// <inheritdoc />
    protected override ValueTask OnDisposeAsync()
    {
        _onMessage = null;
        return default;
    }
}
