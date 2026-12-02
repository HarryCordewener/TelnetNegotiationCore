using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TelnetNegotiationCore.Helpers;
using TelnetNegotiationCore.Plugins;

namespace TelnetNegotiationCore.Protocols;

/// <summary>
/// ZMP, the Zenith MUD Protocol (option 93): commands as NUL-terminated strings, the first naming the
/// command and the rest its arguments.
/// </summary>
/// <remarks>
/// <para>
/// A server offers <c>WILL ZMP</c> when the connection starts and a client agrees with <c>DO</c>.
/// Either side may then send commands.
/// </para>
/// <para>
/// The core <c>zmp.</c> package is answered here: <c>zmp.ping</c> with <c>zmp.time</c> (UTC, as
/// <c>YYYY-MM-DD HH:MM:SS</c>), <c>zmp.check</c> with <c>zmp.support</c> or <c>zmp.no-support</c>,
/// and a peer's <c>zmp.ident</c> is kept in <see cref="PeerIdent"/>. When the option turns on, this
/// side sends its own <c>zmp.ident</c> if <see cref="WithIdent"/> set one. Every command, the core
/// ones included, is also passed to <see cref="OnCommand"/>.
/// </para>
/// <para>
/// Strings are read and written in the connection's current encoding. A command whose last string
/// lacks its NUL is still read.
/// </para>
/// </remarks>
public class ZMPProtocol : TelnetProtocolPluginBase, IOptionNegotiationHandler
{
    /// <summary>The option number, 93.</summary>
    public const byte Option = 93;

    private readonly ServerOfferedOption _option = new(Option);
    private readonly SubnegotiationBuffer _current = new(SubnegotiationBuffer.ShortMessageMaxSize);
    private readonly List<string> _parts = [];
    private int _commandBytes;
    private bool _overflowed;
    private readonly HashSet<string> _supported = new(StringComparer.Ordinal) { "zmp." };
    private Func<IReadOnlyList<string>, ValueTask>? _onCommand;
    private string[]? _ident;

    /// <inheritdoc />
    public override Type ProtocolType => typeof(ZMPProtocol);

    /// <inheritdoc />
    public override string ProtocolName => "ZMP (Zenith MUD Protocol)";

    /// <summary>Whether ZMP was agreed and commands can be sent.</summary>
    public bool IsActive => _option.IsActive;

    /// <summary>The name, version and description the peer sent in <c>zmp.ident</c>, or null.</summary>
    public IReadOnlyList<string>? PeerIdent { get; private set; }

    /// <summary>Sets the callback invoked with every command the peer sends: the command, then its arguments.</summary>
    public ZMPProtocol OnCommand(Func<IReadOnlyList<string>, ValueTask>? callback)
    {
        _onCommand = callback;
        return this;
    }

    /// <summary>The <c>zmp.ident</c> this side sends once ZMP is on.</summary>
    public ZMPProtocol WithIdent(string name, string version, string description)
    {
        _ident = [name, version, description];
        return this;
    }

    /// <summary>
    /// Packages (ending in a dot, such as <c>color.</c>) and commands this side answers
    /// <c>zmp.check</c> for with <c>zmp.support</c>. <c>zmp.</c> is always supported.
    /// </summary>
    public ZMPProtocol WithSupport(params string[] packagesOrCommands)
    {
        foreach (var name in packagesOrCommands) _supported.Add(name);
        return this;
    }

    /// <summary>
    /// Whether <c>zmp.check</c> for <paramref name="name"/> is answered with <c>zmp.support</c>: a
    /// command is supported when it or its package is, and a package when anything in it is.
    /// </summary>
    public bool Supports(string name) =>
        _supported.Contains(name)
        || _supported.Any(p => p.EndsWith(".", StringComparison.Ordinal) && name.StartsWith(p, StringComparison.Ordinal))
        || (name.EndsWith(".", StringComparison.Ordinal) && _supported.Any(p => p.StartsWith(name, StringComparison.Ordinal)));

    /// <inheritdoc />
    public override void ConfigureStateMachine(IProtocolContext context)
    {
        if (context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server)
        {
            context.RegisterInitialNegotiation(async () => await _option.OfferAsync(context));
        }
    }

    /// <summary>Sends a command and its arguments.</summary>
    /// <returns>False, and nothing is sent, when ZMP is not on.</returns>
    /// <exception cref="ArgumentException">No command was given, or a string contains a NUL.</exception>
    public async ValueTask<bool> SendCommandAsync(params string[] commandAndArguments)
    {
        if (commandAndArguments is null || commandAndArguments.Length == 0 || string.IsNullOrEmpty(commandAndArguments[0]))
            throw new ArgumentException("A ZMP command needs a name.", nameof(commandAndArguments));
        if (commandAndArguments.Any(s => s is null || s.Contains('\0')))
            throw new ArgumentException("ZMP strings cannot contain NUL.", nameof(commandAndArguments));

        if (!_option.IsActive) return false;
        await Context.SendNegotiationAsync(Encode(commandAndArguments, Context.CurrentEncoding));
        return true;
    }

    /// <summary>Sends <c>zmp.ping</c>; the peer answers with <c>zmp.time</c>.</summary>
    public ValueTask<bool> PingAsync() => SendCommandAsync("zmp.ping");

    /// <summary>Asks whether the peer supports a package (ending in a dot) or command.</summary>
    public ValueTask<bool> CheckAsync(string packageOrCommand) => SendCommandAsync("zmp.check", packageOrCommand);

    internal static byte[] Encode(IReadOnlyList<string> parts, Encoding encoding)
    {
        var payload = new List<byte>();
        foreach (var part in parts)
        {
            payload.AddRange(encoding.GetBytes(part));
            payload.Add(0);
        }

        return SubnegotiationFrame.Build(Option, payload.ToArray());
    }

    async ValueTask IOptionNegotiationHandler.OnPeerNegotiatedAsync(byte verb, byte option, IProtocolContext context)
    {
        if (!await _option.ReceiveAsync(verb, context)) return;

        await OnNegotiatedAsync(_option.IsActive);
        if (_option.IsActive && _ident is not null)
        {
            await context.SendNegotiationAsync(Encode(["zmp.ident", .. _ident], context.CurrentEncoding));
        }
    }

    internal void BeginCommand()
    {
        _current.Reset();
        _parts.Clear();
        _commandBytes = 0;
        _overflowed = false;
    }

    internal void AppendCommand(ReadOnlySpan<byte> data)
    {
        _commandBytes += data.Length;
        if (_commandBytes > SubnegotiationBuffer.ShortMessageMaxSize) _overflowed = true;
        if (!_overflowed) _current.AddRange(data);
    }

    internal void EndString(IProtocolContext context)
    {
        if (_overflowed) return;
        _parts.Add(_current.GetString(context.CurrentEncoding));
        _current.Reset();
    }

    internal async ValueTask CompleteCommandAsync(IProtocolContext context)
    {
        if (!_option.IsActive || _overflowed) return;

        // A last string without its NUL still counts.
        if (_current.Count > 0) EndString(context);
        var parts = _parts.ToArray();
        _parts.Clear();
        if (parts.Length == 0 || parts[0].Length == 0) return;

        context.Logger.LogDebug("ZMP command {Command} with {Count} arguments", parts[0], parts.Length - 1);
        switch (parts[0])
        {
            case "zmp.ping":
                var now = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                await context.SendNegotiationAsync(Encode(["zmp.time", now], context.CurrentEncoding));
                break;

            case "zmp.check" when parts.Length > 1:
                await context.SendNegotiationAsync(Encode([Supports(parts[1]) ? "zmp.support" : "zmp.no-support", parts[1]], context.CurrentEncoding));
                break;

            case "zmp.ident":
                PeerIdent = parts.Skip(1).ToArray();
                break;
        }

        if (_onCommand is not null) await _onCommand(parts);
    }

    /// <inheritdoc />
    protected internal override ValueTask OnUnannounceAsync()
    {
        _option.Reset();
        PeerIdent = null;
        return default;
    }

    /// <inheritdoc />
    protected override ValueTask OnDisposeAsync()
    {
        _onCommand = null;
        return default;
    }
}
