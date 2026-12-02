using System;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TelnetNegotiationCore.Helpers;
using TelnetNegotiationCore.Models;
using TelnetNegotiationCore.Plugins;

namespace TelnetNegotiationCore.Protocols;

/// <summary>
/// SEND-LOCATION, RFC 779 (option 23): the client tells the server where its user is.
/// </summary>
/// <remarks>
/// A server asks with <c>DO SNDLOC</c> when the connection starts. A client configured with
/// <see cref="WithLocation"/> answers <c>WILL SNDLOC</c> and sends
/// <c>IAC SB SNDLOC &lt;location&gt; IAC SE</c>; a client without one answers <c>WONT</c>. The
/// location is free text, read as ASCII as RFC 779 has it.
/// </remarks>
public class SendLocationProtocol : TelnetProtocolPluginBase, IOptionNegotiationHandler
{
    /// <summary>The option number, 23.</summary>
    public const byte Option = 23;

    private readonly OptionStateTracker _state = new(Option);
    private readonly SubnegotiationBuffer _buffer = new(SubnegotiationBuffer.ShortMessageMaxSize);
    private string? _location;
    private string? _received;
    private Func<string, ValueTask>? _onLocation;

    /// <inheritdoc />
    public override Type ProtocolType => typeof(SendLocationProtocol);

    /// <inheritdoc />
    public override string ProtocolName => "Send Location (RFC 779)";

    /// <summary>Server: the last location the client sent, or null.</summary>
    public string? Location => _received;

    /// <summary>Client: the location to send when the server asks.</summary>
    /// <exception cref="ArgumentException">The location is null or empty.</exception>
    public SendLocationProtocol WithLocation(string location)
    {
        if (string.IsNullOrEmpty(location)) throw new ArgumentException("A location cannot be empty.", nameof(location));
        _location = location;
        return this;
    }

    /// <summary>Server: sets the callback invoked with each location the client sends.</summary>
    public SendLocationProtocol OnLocation(Func<string, ValueTask>? callback)
    {
        _onLocation = callback;
        return this;
    }

    /// <inheritdoc />
    public override void ConfigureStateMachine(IProtocolContext context)
    {
        if (context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server)
        {
            context.RegisterInitialNegotiation(async () =>
            {
                await _state.RequestRemoteAsync(true, context.SendNegotiationAsync);
            });
        }
    }

    async ValueTask IOptionNegotiationHandler.OnPeerNegotiatedAsync(byte verb, byte option, IProtocolContext context)
    {
        var server = context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server;
        // A client sends its location; a server receives it. Each refuses the other direction.
        var honour = server ? verb is (byte)Trigger.WILL : verb is (byte)Trigger.DO && _location is not null;
        var answer = _state.Receive(verb, honour, out var changed);
        if (answer is not null) await context.SendNegotiationAsync(answer);
        if (!changed) return;

        await OnNegotiatedAsync(_state.Local || _state.Remote);
        if (!server && _state.Local)
        {
            await context.SendNegotiationAsync(SubnegotiationFrame.Build(Option, Encoding.ASCII.GetBytes(_location!)));
        }
    }

    internal void BeginLocation() => _buffer.Reset();

    internal void AppendLocation(ReadOnlySpan<byte> data) => _buffer.AddRange(data);

    internal async ValueTask CompleteLocationAsync(IProtocolContext context)
    {
        // Only after the client agreed with WILL (RFC 779).
        if (context.Mode != Interpreters.TelnetInterpreter.TelnetMode.Server || !_state.Remote || _buffer.Overflowed) return;

        _received = _buffer.GetString(Encoding.ASCII);
        context.Logger.LogDebug("SNDLOC: {Location}", _received);
        if (_onLocation is not null) await _onLocation(_received);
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
        _onLocation = null;
        return default;
    }
}
