using System;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TelnetNegotiationCore.Helpers;
using TelnetNegotiationCore.Models;
using TelnetNegotiationCore.Plugins;

namespace TelnetNegotiationCore.Protocols;

/// <summary>The commands of RFC 2217, as the client sends them. The server answers with the same command plus 100.</summary>
public enum ComPortCommand : byte
{
    Signature = 0,
    SetBaudRate = 1,
    SetDataSize = 2,
    SetParity = 3,
    SetStopSize = 4,
    SetControl = 5,
    NotifyLineState = 6,
    NotifyModemState = 7,
    FlowControlSuspend = 8,
    FlowControlResume = 9,
    SetLineStateMask = 10,
    SetModemStateMask = 11,
    PurgeData = 12,
}

/// <summary>
/// COM-PORT-OPTION, RFC 2217 (option 44): a client configures the serial port behind a telnet
/// access server.
/// </summary>
/// <remarks>
/// <para>
/// The client offers <c>WILL COM-PORT-OPTION</c> (see <see cref="WithOfferOnConnect"/>) and the
/// server agrees with <c>DO</c>. The client then sends commands such as
/// <see cref="SetBaudRateAsync"/>; the server answers each with the command number plus 100 and the
/// value it actually applied, and may send line and modem state notifications on its own. A client
/// receives both through <see cref="OnServerMessage"/>, with the command number already reduced by
/// 100.
/// </para>
/// <para>
/// A server agrees only when <see cref="OnClientCommand"/> is set. That callback is handed each
/// command and its value and returns the value to answer with, or null to send no answer. A
/// signature request (<see cref="ComPortCommand.Signature"/> with no value) that the callback does
/// not answer is answered with <see cref="WithSignature"/>'s text, when set.
/// </para>
/// <para>
/// Values are sent as RFC 2217 lays them out: the baud rate as four bytes, most significant first,
/// and the other settings as one byte each. This plugin does not interpret them further.
/// </para>
/// </remarks>
public class ComPortProtocol : TelnetProtocolPluginBase, IOptionNegotiationHandler
{
    /// <summary>The option number, 44.</summary>
    public const byte Option = 44;

    /// <summary>What the server adds to a command number when it answers or notifies.</summary>
    public const byte ServerOffset = 100;

    private readonly OptionStateTracker _state = new(Option);
    private readonly SubnegotiationBuffer _value = new(SubnegotiationBuffer.ShortMessageMaxSize);
    private byte _code;
    private Func<ComPortCommand, byte[], ValueTask<byte[]?>>? _onClientCommand;
    private Func<ComPortCommand, byte[], ValueTask>? _onServerMessage;
    private string? _signature;
    private bool _offerOnConnect;

    /// <inheritdoc />
    public override Type ProtocolType => typeof(ComPortProtocol);

    /// <inheritdoc />
    public override string ProtocolName => "Com Port Control (RFC 2217)";

    /// <summary>Whether the option was agreed and commands can be sent.</summary>
    public bool IsActive => _state.Local || _state.Remote;

    /// <summary>Client: offers the option when the connection starts.</summary>
    public ComPortProtocol WithOfferOnConnect(bool offer = true)
    {
        _offerOnConnect = offer;
        return this;
    }

    /// <summary>Server: the text sent in answer to a signature request.</summary>
    public ComPortProtocol WithSignature(string signature)
    {
        _signature = signature;
        return this;
    }

    /// <summary>
    /// Server: sets the callback handed each client command and its value. Return the value to answer
    /// with, or null for no answer. Without it, the server refuses the option.
    /// </summary>
    public ComPortProtocol OnClientCommand(Func<ComPortCommand, byte[], ValueTask<byte[]?>>? callback)
    {
        _onClientCommand = callback;
        return this;
    }

    /// <summary>Client: sets the callback handed each server answer or notification, as the command it concerns and its value.</summary>
    public ComPortProtocol OnServerMessage(Func<ComPortCommand, byte[], ValueTask>? callback)
    {
        _onServerMessage = callback;
        return this;
    }

    /// <inheritdoc />
    public override void ConfigureStateMachine(IProtocolContext context)
    {
        if (_offerOnConnect && context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Client)
        {
            context.RegisterInitialNegotiation(async () =>
            {
                await _state.RequestLocalAsync(true, context.SendNegotiationAsync);
            });
        }
    }

    /// <summary>
    /// Sends a command with its value. On a server, <paramref name="command"/> is sent plus 100, as a
    /// notification or an unprompted answer.
    /// </summary>
    /// <returns>False, and nothing is sent, when the option is not on.</returns>
    public async ValueTask<bool> SendAsync(ComPortCommand command, params byte[] value)
    {
        if (!IsActive) return false;

        var code = Context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server ? (byte)((byte)command + ServerOffset) : (byte)command;
        await Context.SendNegotiationAsync(SubnegotiationFrame.Build(Option, code, value ?? []));
        return true;
    }

    /// <summary>Client: asks for the server's signature.</summary>
    public ValueTask<bool> RequestSignatureAsync() => SendAsync(ComPortCommand.Signature);

    /// <summary>Client: sets the baud rate. Zero asks for the current rate.</summary>
    public ValueTask<bool> SetBaudRateAsync(uint baudRate) =>
        SendAsync(ComPortCommand.SetBaudRate, (byte)(baudRate >> 24), (byte)(baudRate >> 16), (byte)(baudRate >> 8), (byte)baudRate);

    /// <summary>Client: sets the data size (5 to 8 bits). Zero asks for the current size.</summary>
    public ValueTask<bool> SetDataSizeAsync(byte dataSize) => SendAsync(ComPortCommand.SetDataSize, dataSize);

    /// <summary>Client: sets the parity (1 none, 2 odd, 3 even, 4 mark, 5 space). Zero asks for the current parity.</summary>
    public ValueTask<bool> SetParityAsync(byte parity) => SendAsync(ComPortCommand.SetParity, parity);

    /// <summary>Client: sets the stop bits (1 one, 2 two, 3 one and a half). Zero asks for the current setting.</summary>
    public ValueTask<bool> SetStopSizeAsync(byte stopSize) => SendAsync(ComPortCommand.SetStopSize, stopSize);

    /// <summary>Client: sets flow control, BREAK, DTR or RTS, by RFC 2217's SET-CONTROL value.</summary>
    public ValueTask<bool> SetControlAsync(byte control) => SendAsync(ComPortCommand.SetControl, control);

    /// <summary>Reads a baud rate value: four bytes, most significant first.</summary>
    public static uint ReadBaudRate(ReadOnlySpan<byte> value) =>
        value.Length < 4 ? 0 : (uint)(value[0] << 24 | value[1] << 16 | value[2] << 8 | value[3]);

    async ValueTask IOptionNegotiationHandler.OnPeerNegotiatedAsync(byte verb, byte option, IProtocolContext context)
    {
        var server = context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server;
        // The client carries the option (WILL); the server accepts it (DO) when it can act on it.
        var honour = server ? verb == (byte)Trigger.WILL && _onClientCommand is not null : verb == (byte)Trigger.DO;
        var answer = _state.Receive(verb, honour, out var changed);
        if (answer is not null) await context.SendNegotiationAsync(answer);
        if (changed) await OnNegotiatedAsync(IsActive);
    }

    internal void BeginMessage(byte command)
    {
        _code = command;
        _value.Reset();
    }

    internal void AppendMessage(ReadOnlySpan<byte> data) => _value.AddRange(data);

    internal async ValueTask CompleteMessageAsync(IProtocolContext context)
    {
        if (!IsActive || _value.Overflowed) return;

        var code = _code;
        var value = _value.Bytes.ToArray();
        if (context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server)
        {
            if (code >= ServerOffset) return;

            var command = (ComPortCommand)code;
            var answer = _onClientCommand is null ? null : await _onClientCommand(command, value);
            if (answer is null && command == ComPortCommand.Signature && value.Length == 0 && _signature is not null)
            {
                answer = Encoding.ASCII.GetBytes(_signature);
            }

            context.Logger.LogDebug("COM-PORT command {Command} from the client", command);
            if (answer is not null)
            {
                await context.SendNegotiationAsync(SubnegotiationFrame.Build(Option, (byte)(code + ServerOffset), answer));
            }

            return;
        }

        if (code < ServerOffset) return;
        var reported = (ComPortCommand)(code - ServerOffset);
        context.Logger.LogDebug("COM-PORT {Command} from the server", reported);
        if (_onServerMessage is not null) await _onServerMessage(reported, value);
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
        _onClientCommand = null;
        _onServerMessage = null;
        return default;
    }
}
