using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TelnetNegotiationCore.Models;
using TelnetNegotiationCore.Plugins;

namespace TelnetNegotiationCore.Protocols;

/// <summary>
/// Line Mode protocol plugin (RFC 1184)
/// Allows negotiation of line editing and signal trapping modes
/// </summary>
/// <remarks>
/// This protocol implements RFC 1184 - Telnet Linemode Option.
/// It allows the client and server to negotiate whether line editing
/// should be done locally (on the client) or remotely (on the server).
/// 
/// The protocol supports:
/// - EDIT mode: Client performs line editing locally
/// - TRAPSIG mode: Client traps signals (interrupt, quit, etc.)
/// - MODE_ACK: Mode acknowledgment bit
/// - SOFT_TAB: Soft tab processing
/// - LIT_ECHO: Literal echo of non-printable characters
/// 
/// SLC (Set Local Characters): each side keeps a table of which character performs which editing
/// or signal function (see <see cref="SlcTable"/>). A client sends its table after agreeing to
/// LINEMODE, and each side answers the other's triplets as RFC 1184 section 5 lays out: agreeing
/// with the ACK bit set, or refusing by sending its own entry back. This library does not edit
/// lines itself; the table tells an application which characters mean what.
///
/// FORWARDMASK: a server asks with <see cref="RequestForwardMaskAsync"/>, which sends
/// <c>DO FORWARDMASK</c> with the mask in the same frame (RFC 1184 section 2.3). A client agrees and
/// keeps the mask in <see cref="ForwardMask"/>; <see cref="IsForwardCharacter"/> reads it. The mask
/// is forgotten when LINEMODE ends.
/// </remarks>
public class LineModeProtocol : TelnetProtocolPluginBase
{
    // Mode bit constants per RFC 1184
    private const byte MODE_EDIT = 0x01;
    private const byte MODE_TRAPSIG = 0x02;
    private const byte MODE_ACK = 0x04;
    private const byte MODE_SOFT_TAB = 0x08;
    private const byte MODE_LIT_ECHO = 0x10;
    
    // Subnegotiation type constants
    private const int SUBNEG_TYPE_MODE = 1;
    private const int SUBNEG_TYPE_FORWARDMASK = 2;
    
    private byte _currentMode = 0;
    private bool _lineModeEnabled = false;
    
    private Func<byte, ValueTask>? _onModeChanged;
    private Func<IReadOnlyDictionary<SlcFunction, SlcEntry>, ValueTask>? _onSlcChanged;
    private Func<byte[]?, ValueTask>? _onForwardMaskChanged;
    private readonly SlcTableState _slc = new();
    private const int MaxSlcTriplets = 256;
    private readonly List<byte> _slcReply = [];
    private int _slcTriplets;
    private bool _slcChanged;
    private byte[]? _forwardMask;
    private byte[]? _pendingForwardMask;

    private const byte FORWARDMASK_OPTION = 2;

    /// <summary>This side's SLC table: which character performs each function.</summary>
    public IReadOnlyDictionary<SlcFunction, SlcEntry> SlcTable => _slc.Snapshot();

    /// <summary>Client: the forward mask the server set, or null when none is in force.</summary>
    public byte[]? ForwardMask => _forwardMask;

    /// <summary>
    /// Client: whether <paramref name="value"/> is set in the forward mask, so the line should be sent
    /// when it is typed. Bit 7 of the mask's first byte is character 0 (RFC 1184).
    /// </summary>
    public bool IsForwardCharacter(byte value)
    {
        var mask = _forwardMask;
        var index = value / 8;
        return mask is not null && index < mask.Length && (mask[index] & (0x80 >> (value % 8))) != 0;
    }

    /// <summary>Replaces this side's default for one SLC function, before or during the connection.</summary>
    public LineModeProtocol WithSlc(SlcFunction function, byte value, SlcLevel level = SlcLevel.Value)
    {
        _slc.Configure(function, new SlcEntry(level, level == SlcLevel.NoSupport ? (byte)0 : value));
        return this;
    }

    /// <summary>Sets the callback invoked after the peer's SLC triplets change this side's table.</summary>
    public LineModeProtocol OnSlcChanged(Func<IReadOnlyDictionary<SlcFunction, SlcEntry>, ValueTask>? callback)
    {
        _onSlcChanged = callback;
        return this;
    }

    /// <summary>Client: sets the callback invoked when the server sets or clears the forward mask.</summary>
    public LineModeProtocol OnForwardMaskChanged(Func<byte[]?, ValueTask>? callback)
    {
        _onForwardMaskChanged = callback;
        return this;
    }

    /// <summary>
    /// Server: asks the client to forward a line whenever one of the characters set in
    /// <paramref name="mask"/> is typed (up to 32 bytes, bit 7 of the first byte being character 0).
    /// The mask goes in the <c>DO FORWARDMASK</c> frame itself.
    /// </summary>
    public async ValueTask RequestForwardMaskAsync(byte[] mask)
    {
        if (mask is null || mask.Length == 0 || mask.Length > 32)
            throw new ArgumentException("A forward mask is 1 to 32 bytes.", nameof(mask));
        if (!IsEnabled || Context.Mode != Interpreters.TelnetInterpreter.TelnetMode.Server)
            return;

        _pendingForwardMask = mask;
        await Context.SendNegotiationAsync(Helpers.SubnegotiationFrame.Build(
            (byte)Trigger.LINEMODE, (byte)Trigger.DO, [FORWARDMASK_OPTION, .. mask]));
    }

    /// <summary>Sends this side's whole SLC table.</summary>
    public async ValueTask SendSlcTableAsync()
    {
        if (!IsEnabled) return;
        await Context.SendNegotiationAsync(SlcFrame(_slc.AllTriplets()));
    }

    private static byte[] SlcFrame(List<byte> triplets) => Helpers.SubnegotiationFrame.Build(
        (byte)Trigger.LINEMODE, (byte)Trigger.LINEMODE_SLC, triplets.ToArray());

    /// <summary>
    /// Gets whether line mode is currently enabled
    /// </summary>
    public bool IsLineModeEnabled => _lineModeEnabled;

    /// <summary>
    /// Gets the current line mode settings
    /// </summary>
    public byte CurrentMode => _currentMode;

    /// <summary>
    /// Gets whether EDIT mode is enabled (client does local editing)
    /// </summary>
    public bool IsEditModeEnabled => (_currentMode & MODE_EDIT) != 0;

    /// <summary>
    /// Gets whether TRAPSIG mode is enabled (client traps signals)
    /// </summary>
    public bool IsTrapSigModeEnabled => (_currentMode & MODE_TRAPSIG) != 0;

    /// <summary>
    /// Gets whether SOFT_TAB mode is enabled
    /// </summary>
    public bool IsSoftTabEnabled => (_currentMode & MODE_SOFT_TAB) != 0;

    /// <summary>
    /// Gets whether LIT_ECHO mode is enabled
    /// </summary>
    public bool IsLitEchoEnabled => (_currentMode & MODE_LIT_ECHO) != 0;

    /// <inheritdoc />
    public override Type ProtocolType => typeof(LineModeProtocol);

    /// <inheritdoc />
    public override string ProtocolName => "Line Mode (RFC 1184)";

    /// <inheritdoc />
    public override IReadOnlyCollection<Type> Dependencies => Array.Empty<Type>();

    /// <summary>
    /// Sets the callback that is invoked when line mode settings change.
    /// </summary>
    /// <param name="callback">The callback to handle mode changes (receives the new mode byte)</param>
    /// <returns>This instance for fluent chaining</returns>
    public LineModeProtocol OnModeChanged(Func<byte, ValueTask>? callback)
    {
        _onModeChanged = callback;
        return this;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Negotiation acceptance and the subnegotiation are wired to the generated machine (see
    /// <see cref="OnPeerNegotiatedAsync"/> and <see cref="CompleteLineModeFromBytesAsync"/>); this
    /// hook survives only to register the server's initial offer, a cross-cutting mechanism
    /// independent of which machine drives byte processing.
    /// </remarks>
    public override void ConfigureStateMachine(IProtocolContext context)
    {
        if (context.Mode != Interpreters.TelnetInterpreter.TelnetMode.Client)
        {
            context.RegisterInitialNegotiation(async () => await SendDoLineModeAsync(context));
        }
    }

    private int _subnegotiationType = -1;
    private readonly List<byte> _buffer = new();

    /// <inheritdoc />
    protected override ValueTask OnInitializeAsync()
    {
        Context.Logger.LogInformation("Line Mode Protocol initialized");
        return default(ValueTask);
    }

    /// <inheritdoc />
    protected override ValueTask OnProtocolEnabledAsync()
    {
        Context.Logger.LogInformation("Line Mode Protocol enabled");
        return default(ValueTask);
    }

    /// <inheritdoc />
    protected override async ValueTask OnProtocolDisabledAsync()
    {
        Context.Logger.LogInformation("Line Mode Protocol disabled");
        await SetLineModeStateAsync(false);
        _currentMode = 0;
    }

    /// <inheritdoc />
    protected override ValueTask OnDisposeAsync()
    {
        _lineModeEnabled = false;
        _currentMode = 0;
        _onModeChanged = null;
        _buffer.Clear();
        return default(ValueTask);
    }

    #region Public API Methods

    /// <summary>
    /// Sends a MODE command to set line mode settings (server mode only)
    /// </summary>
    /// <param name="mode">Mode byte with flags (EDIT, TRAPSIG, MODE_ACK, etc.)</param>
    public async ValueTask SetModeAsync(byte mode)
    {
        if (!IsEnabled || Context.Mode != Interpreters.TelnetInterpreter.TelnetMode.Server)
            return;

        Context.Logger.LogDebug("Sending MODE command with mode byte: {Mode:X2}", mode);
        await Context.SendNegotiationAsync(ModeFrame(mode));
    }

    /// <summary>
    /// An <c>IAC SB LINEMODE MODE &lt;mode&gt; IAC SE</c> frame, with the mode byte escaped.
    /// </summary>
    /// <remarks>
    /// The mode byte is data, and RFC 1184 adds no exemption from RFC 854's rule that a literal 255
    /// in data is doubled. 255 is reachable: the bits RFC 1184 defines are EDIT, TRAPSIG, MODE_ACK,
    /// SOFT_TAB and LIT_ECHO, bits 32, 64 and 128 are undefined, and a peer's undefined bits are
    /// passed through rather than masked -- so a peer proposing <c>0xFB</c> is acknowledged with
    /// <c>0xFB | MODE_ACK</c>, which is 255. <see cref="SetModeAsync"/> is public and takes any byte,
    /// so an application reaches it without a peer being involved at all.
    /// <para>
    /// Sent unescaped, the peer reads that byte as the <c>IAC</c> that begins the end of the
    /// subnegotiation and then reads the real <c>IAC SE</c> as two more bytes of payload, so the
    /// frame never closes -- this library's own parser reports nothing at all for such a frame.
    /// </para>
    /// </remarks>
    private static byte[] ModeFrame(byte mode) => Helpers.SubnegotiationFrame.Build(
        (byte)Trigger.LINEMODE, (byte)Trigger.LINEMODE_MODE, mode);

    /// <summary>
    /// Sends a MODE command to enable EDIT mode (client does local line editing)
    /// </summary>
    public async ValueTask EnableEditModeAsync()
    {
        if (!IsEnabled || Context.Mode != Interpreters.TelnetInterpreter.TelnetMode.Server)
            return;

        var newMode = (byte)(_currentMode | MODE_EDIT);
        await SetModeAsync(newMode);
    }

    /// <summary>
    /// Sends a MODE command to disable EDIT mode (server does line editing)
    /// </summary>
    public async ValueTask DisableEditModeAsync()
    {
        if (!IsEnabled || Context.Mode != Interpreters.TelnetInterpreter.TelnetMode.Server)
            return;

        var newMode = (byte)(_currentMode & ~MODE_EDIT);
        await SetModeAsync(newMode);
    }

    /// <summary>
    /// Sends a MODE command to enable TRAPSIG mode (client traps signals)
    /// </summary>
    public async ValueTask EnableTrapSigModeAsync()
    {
        if (!IsEnabled || Context.Mode != Interpreters.TelnetInterpreter.TelnetMode.Server)
            return;

        var newMode = (byte)(_currentMode | MODE_TRAPSIG);
        await SetModeAsync(newMode);
    }

    /// <summary>
    /// Sends a MODE command to disable TRAPSIG mode (server handles signals)
    /// </summary>
    public async ValueTask DisableTrapSigModeAsync()
    {
        if (!IsEnabled || Context.Mode != Interpreters.TelnetInterpreter.TelnetMode.Server)
            return;

        var newMode = (byte)(_currentMode & ~MODE_TRAPSIG);
        await SetModeAsync(newMode);
    }

    #endregion

    #region State Machine Handlers

    private async ValueTask SetLineModeStateAsync(bool enabled)
    {
        if (_lineModeEnabled == enabled)
            return;

        _lineModeEnabled = enabled;
        Context.Logger.LogInformation("Line mode {State}", enabled ? "enabled" : "disabled");

        // A new LINEMODE negotiation starts without a forward mask.
        if (!enabled)
        {
            _pendingForwardMask = null;
            await ClearForwardMaskAsync();
        }
    }

    private async ValueTask ClearForwardMaskAsync()
    {
        if (_forwardMask is null) return;
        _forwardMask = null;
        if (_onForwardMaskChanged != null) await _onForwardMaskChanged(null);
    }

    private async ValueTask OnWillLineModeAsync(IProtocolContext context)
    {
        context.Logger.LogDebug("Connection: {ConnectionState}",
            context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server
                ? "Client is willing to use line mode"
                : "Server is willing to use line mode");
        await SetLineModeStateAsync(true);
        await OnNegotiatedAsync(true);
    }

    private async ValueTask OnWontLineModeAsync(IProtocolContext context)
    {
        context.Logger.LogDebug("Connection: {ConnectionState}",
            context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server
                ? "Client won't use line mode"
                : "Server won't use line mode");
        await SetLineModeStateAsync(false);
        await OnNegotiatedAsync(false);
    }

    /// <summary>
    /// Every verb is answered identically regardless of which side receives it -- WILL and WONT even
    /// share their handler body verbatim but for log text, and DO/DONT are wired to the exact same
    /// methods for both server and client.
    /// </summary>
    internal async ValueTask OnPeerNegotiatedAsync(byte verb, IProtocolContext context)
    {
        switch (verb)
        {
            case (byte)Trigger.WILL:
                await OnWillLineModeAsync(context);
                break;
            case (byte)Trigger.WONT:
                await OnWontLineModeAsync(context);
                break;
            case (byte)Trigger.DO:
                await WillLineModeAsync(context);
                break;
            case (byte)Trigger.DONT:
                await OnDontLineModeAsync(context);
                break;
        }
    }

    internal ValueTask CompleteLineModeFromBytesAsync(byte kind, byte[] data, IProtocolContext context)
    {
        _subnegotiationType = kind;
        _buffer.Clear();
        _buffer.AddRange(data);
        return CompleteLineModeAsync(context);
    }

    internal void BeginSlc()
    {
        _slcReply.Clear();
        _slcTriplets = 0;
        _slcChanged = false;
    }

    /// <summary>One SLC triplet, as the machine reads it.</summary>
    internal void AddSlcTriplet(byte function, byte flags, byte value)
    {
        // RFC 1184 defines 30 functions; a peer that sends far more is not negotiating.
        if (++_slcTriplets > MaxSlcTriplets) return;
        _slc.Apply(function, flags, value, Context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server, _slcReply, ref _slcChanged);
    }

    internal async ValueTask CompleteSlcAsync(IProtocolContext context)
    {
        context.Logger.LogDebug("Received SLC with {Count} triplets; answering {Reply}", _slcTriplets, _slcReply.Count / 3);
        if (_slcReply.Count > 0) await context.SendNegotiationAsync(SlcFrame(_slcReply));
        var changed = _slcChanged;
        BeginSlc();
        if (changed && _onSlcChanged != null) await _onSlcChanged(_slc.Snapshot());
    }

    private async ValueTask WillLineModeAsync(IProtocolContext context)
    {
        context.Logger.LogDebug("Client willing to use line mode - sending WILL");
        await context.SendNegotiationAsync(new byte[]
        {
            (byte)Trigger.IAC, (byte)Trigger.WILL, (byte)Trigger.LINEMODE
        });
        await SetLineModeStateAsync(true);
        await OnNegotiatedAsync(true);

        // RFC 1184: once LINEMODE is on, the client starts the SLC exchange with its own table.
        await context.SendNegotiationAsync(SlcFrame(_slc.AllTriplets()));
    }

    private async ValueTask OnDontLineModeAsync(IProtocolContext context)
    {
        context.Logger.LogDebug("Server doesn't want line mode - do nothing");
        await SetLineModeStateAsync(false);
        await OnNegotiatedAsync(false);
    }

    private async ValueTask SendDoLineModeAsync(IProtocolContext context)
    {
        context.Logger.LogDebug("Server requesting line mode support - sending DO");
        await context.SendNegotiationAsync(new byte[]
        {
            (byte)Trigger.IAC, (byte)Trigger.DO, (byte)Trigger.LINEMODE
        });
    }

    private async ValueTask CompleteLineModeAsync(IProtocolContext context)
    {
        if (_subnegotiationType == SUBNEG_TYPE_MODE)
        {
            if (_buffer.Count > 0)
            {
                var mode = _buffer[0];
                context.Logger.LogDebug("Received MODE subnegotiation: {Mode:X2}", mode);
                
                // Check if this is an acknowledgment
                var isAck = (mode & MODE_ACK) != 0;
                
                if (isAck)
                {
                    // This is an acknowledgment of a mode we sent
                    context.Logger.LogDebug("Received MODE acknowledgment");
                    // Don't send another acknowledgment back - that would create a loop
                }
                else if (Context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server)
                {
                    // Client is proposing a mode (without ACK bit) - we should acknowledge it
                    context.Logger.LogDebug("Client proposing mode, sending acknowledgment");
                    var ackMode = (byte)(mode | MODE_ACK);
                    await context.SendNegotiationAsync(ModeFrame(ackMode));
                }
                // Client mode: If we receive a mode without ACK bit, it means the server
                // is commanding us to use this mode. We should acknowledge it.
                else if (Context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Client && !isAck)
                {
                    context.Logger.LogDebug("Server commanding mode, sending acknowledgment");
                    var ackMode = (byte)(mode | MODE_ACK);
                    await context.SendNegotiationAsync(ModeFrame(ackMode));
                }
                
                // Update current mode (remove ACK bit for storage)
                _currentMode = (byte)(mode & ~MODE_ACK);
                
                // Invoke callback if registered
                if (_onModeChanged != null)
                {
                    await _onModeChanged(_currentMode);
                }
            }
        }
        else if (_subnegotiationType == SUBNEG_TYPE_FORWARDMASK)
        {
            // RFC 1184 carries the mask only inside DO FORWARDMASK; a bare FORWARDMASK frame means nothing.
            context.Logger.LogDebug("Ignoring a bare FORWARDMASK subnegotiation");
        }
        else if (_subnegotiationType is (byte)Trigger.DO or (byte)Trigger.DONT or (byte)Trigger.WILL or (byte)Trigger.WONT
            && _buffer.Count > 0 && _buffer[0] == FORWARDMASK_OPTION)
        {
            await OnForwardMaskNegotiationAsync((byte)_subnegotiationType, context);
        }
        
        _buffer.Clear();
        _subnegotiationType = -1;
    }

    /// <summary>
    /// FORWARDMASK's own negotiation, carried inside the LINEMODE subnegotiation. Only a client
    /// forwards, so a client agrees to <c>DO</c> and a server refuses it, and the reverse for <c>WILL</c>.
    /// </summary>
    private async ValueTask OnForwardMaskNegotiationAsync(byte verb, IProtocolContext context)
    {
        var client = context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Client;
        byte? answer = null;
        switch (verb)
        {
            case (byte)Trigger.DO when client:
                // IAC SB LINEMODE DO FORWARDMASK mask0 ... mask31 IAC SE
                _forwardMask = _buffer.Count > 1 ? _buffer.GetRange(1, Math.Min(_buffer.Count - 1, 32)).ToArray() : null;
                context.Logger.LogDebug("Received FORWARDMASK of {Length} bytes", _forwardMask?.Length ?? 0);
                answer = (byte)Trigger.WILL;
                if (_onForwardMaskChanged != null) await _onForwardMaskChanged(_forwardMask);
                break;
            case (byte)Trigger.DO:
                answer = (byte)Trigger.WONT;
                break;
            case (byte)Trigger.DONT when client:
                answer = (byte)Trigger.WONT;
                await ClearForwardMaskAsync();
                break;
            case (byte)Trigger.WILL when !client && _pendingForwardMask != null:
                // The client took the mask sent with DO.
                _pendingForwardMask = null;
                break;
            case (byte)Trigger.WILL:
                answer = (byte)Trigger.DONT;
                break;
            case (byte)Trigger.WONT when !client:
                _pendingForwardMask = null;
                break;
        }

        if (answer is { } a)
        {
            await context.SendNegotiationAsync(Helpers.SubnegotiationFrame.Build(
                (byte)Trigger.LINEMODE, a, FORWARDMASK_OPTION));
        }
    }

    #endregion
}
