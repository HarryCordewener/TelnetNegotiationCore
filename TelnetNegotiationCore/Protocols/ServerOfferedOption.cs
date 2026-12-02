using System.Threading.Tasks;
using TelnetNegotiationCore.Helpers;
using TelnetNegotiationCore.Models;
using TelnetNegotiationCore.Plugins;

namespace TelnetNegotiationCore.Protocols;

/// <summary>
/// The negotiation the MUD options ZMP, ATCP and AARDWOLF share: the server offers <c>WILL</c> when the
/// connection starts and a client agrees with <c>DO</c>. Once agreed, both sides may send
/// subnegotiations.
/// </summary>
internal sealed class ServerOfferedOption(byte option)
{
    private readonly OptionStateTracker _state = new(option);

    /// <summary>Whether the option is on, in whichever direction this side's mode uses.</summary>
    public bool IsActive => _state.Local || _state.Remote;

    public async ValueTask OfferAsync(IProtocolContext context)
    {
        if (_state.RequestLocal(true) is { } will) await context.SendNegotiationAsync(will);
    }

    /// <summary>Answers a verb. Returns true when the option just turned on or off.</summary>
    public async ValueTask<bool> ReceiveAsync(byte verb, IProtocolContext context)
    {
        var server = context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server;
        // The server's direction carries the option: a server agrees to DO, a client to WILL.
        var honour = server ? verb == (byte)Trigger.DO : verb == (byte)Trigger.WILL;
        var answer = _state.Receive(verb, honour, out var changed);
        if (answer is not null) await context.SendNegotiationAsync(answer);
        return changed;
    }

    public void Reset() => _state.Reset();
}
