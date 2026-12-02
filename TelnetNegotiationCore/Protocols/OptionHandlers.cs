using System.Threading.Tasks;
using TelnetNegotiationCore.Plugins;

namespace TelnetNegotiationCore.Protocols;

/// <summary>
/// A plugin that answers WILL/WONT/DO/DONT for its option itself. The interpreter routes a verb for an
/// option to it once the option is mapped to the plugin's type.
/// </summary>
internal interface IOptionNegotiationHandler
{
    ValueTask OnPeerNegotiatedAsync(byte verb, byte option, IProtocolContext context);
}
