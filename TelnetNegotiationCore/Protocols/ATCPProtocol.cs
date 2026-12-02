using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TelnetNegotiationCore.Helpers;
using TelnetNegotiationCore.Plugins;

namespace TelnetNegotiationCore.Protocols;

/// <summary>
/// ATCP, the Achaea Telnet Client Protocol (option 200): text messages of the form
/// <c>Package.Message value</c>. GMCP replaced it, but some servers and clients still speak it.
/// </summary>
/// <remarks>
/// <para>
/// A server offers <c>WILL ATCP</c> when the connection starts and a client agrees with <c>DO</c>.
/// A client configured with <see cref="WithHello"/> then sends its hello message:
/// <c>hello &lt;client&gt; &lt;version&gt;</c> followed by one <c>&lt;module&gt; &lt;1|0&gt;</c>
/// line per module it wants.
/// </para>
/// <para>
/// A message is split at its first space into a name and a value. The value may run over several
/// lines and may be empty. Text is read and written in the connection's current encoding.
/// </para>
/// </remarks>
public class ATCPProtocol : TelnetProtocolPluginBase, IOptionNegotiationHandler
{
    /// <summary>The option number, 200.</summary>
    public const byte Option = 200;

    private readonly ServerOfferedOption _option = new(Option);
    private readonly SubnegotiationBuffer _name = new(SubnegotiationBuffer.ShortMessageMaxSize);
    private readonly SubnegotiationBuffer _value = new(SubnegotiationBuffer.ShortMessageMaxSize);
    private Func<(string Message, string Value), ValueTask>? _onMessage;
    private string? _hello;

    /// <inheritdoc />
    public override Type ProtocolType => typeof(ATCPProtocol);

    /// <inheritdoc />
    public override string ProtocolName => "ATCP (Achaea Telnet Client Protocol)";

    /// <summary>Whether ATCP was agreed and messages can be sent.</summary>
    public bool IsActive => _option.IsActive;

    /// <summary>Sets the callback invoked with each message the peer sends.</summary>
    public ATCPProtocol OnMessage(Func<(string Message, string Value), ValueTask>? callback)
    {
        _onMessage = callback;
        return this;
    }

    /// <summary>Client: the hello message sent once ATCP is on.</summary>
    /// <param name="client">The client's name, without spaces.</param>
    /// <param name="version">The client's version, without spaces.</param>
    /// <param name="modules">The modules to turn on (true) or off (false), such as <c>composer</c> or <c>char_vitals</c>.</param>
    public ATCPProtocol WithHello(string client, string version, IReadOnlyDictionary<string, bool>? modules = null)
    {
        if (string.IsNullOrWhiteSpace(client) || client.Contains(' ')) throw new ArgumentException("A client name cannot be empty or contain spaces.", nameof(client));
        if (string.IsNullOrWhiteSpace(version) || version.Contains(' ')) throw new ArgumentException("A version cannot be empty or contain spaces.", nameof(version));

        var hello = new StringBuilder($"{client} {version}");
        foreach (var (module, on) in modules ?? new Dictionary<string, bool>())
        {
            hello.Append('\n').Append(module).Append(on ? " 1" : " 0");
        }

        _hello = hello.ToString();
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

    /// <summary>Sends <c>message value</c>, or just <c>message</c> when the value is empty.</summary>
    /// <returns>False, and nothing is sent, when ATCP is not on.</returns>
    public async ValueTask<bool> SendAsync(string message, string value = "")
    {
        if (string.IsNullOrEmpty(message) || message.Contains(' ')) throw new ArgumentException("A message name cannot be empty or contain spaces.", nameof(message));
        if (!_option.IsActive) return false;

        await Context.SendNegotiationAsync(Encode(message, value ?? string.Empty, Context.CurrentEncoding));
        return true;
    }

    internal static byte[] Encode(string message, string value, Encoding encoding) =>
        SubnegotiationFrame.Build(Option, encoding.GetBytes(value.Length == 0 ? message : $"{message} {value}"));

    async ValueTask IOptionNegotiationHandler.OnPeerNegotiatedAsync(byte verb, byte option, IProtocolContext context)
    {
        if (!await _option.ReceiveAsync(verb, context)) return;

        await OnNegotiatedAsync(_option.IsActive);
        if (_option.IsActive && _hello is not null && context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Client)
        {
            await context.SendNegotiationAsync(Encode("hello", _hello, context.CurrentEncoding));
        }
    }

    internal void BeginMessage()
    {
        _name.Reset();
        _value.Reset();
    }

    internal void AppendName(ReadOnlySpan<byte> data) => _name.AddRange(data);

    internal void AppendValue(ReadOnlySpan<byte> data) => _value.AddRange(data);

    internal async ValueTask CompleteMessageAsync(IProtocolContext context)
    {
        if (!_option.IsActive || _name.Count == 0 || _name.Overflowed || _value.Overflowed) return;

        var message = (_name.GetString(context.CurrentEncoding), _value.GetString(context.CurrentEncoding));
        context.Logger.LogDebug("ATCP message {Message}", message.Item1);
        if (_onMessage is not null) await _onMessage(message);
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
