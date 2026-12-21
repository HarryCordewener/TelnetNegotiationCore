using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TelnetNegotiationCore.Attributes;
using TelnetNegotiationCore.Models;
using TelnetNegotiationCore.Plugins;

namespace TelnetNegotiationCore.Protocols;

/// <summary>
/// MCCP (Mud Client Compression Protocol) protocol plugin - MCCP2 and MCCP3, and MCCP v1's start marker
/// Implements https://tintin.mudhalla.net/protocols/mccp
/// Uses zlib compression (RFC 1950) via System.IO.Compression.ZLibStream
/// </summary>
/// <remarks>
/// MCCP2 compresses server-to-client, MCCP3 compresses client-to-server. Both work the same way:
/// the side that is going to compress announces it with <c>IAC SB MCCPn IAC SE</c>, and from the
/// byte after that <c>SE</c> the rest of the connection in that direction is a single zlib stream —
/// text and telnet negotiation alike. Nothing marks the end of a message and nothing goes back to
/// plain telnet.
///
/// So both directions are handled with a stream transform installed on the interpreter rather than
/// with per-message calls: <see cref="MCCPInflateTransform"/> on the way in, ahead of the telnet
/// state machine, and <see cref="MCCPDeflateTransform"/> on the way out, behind everything else.
///
/// MCCP v1 (option 85, COMPRESS) is never negotiated: an offer is refused and MCCP2 is what gets
/// accepted. A client still honours v1's start marker, <c>IAC SB COMPRESS WILL SE</c>, as the start
/// of the server-to-client stream, because a server can send it after <c>DO COMPRESS2</c> -- GodWars
/// derivatives do -- and the zlib that follows it is there whatever was agreed. Refusing to inflate it
/// cannot make it plain text; it only turns the rest of the connection into garbage.
///
/// RFC 1950 Compliance:
/// - Uses DEFLATE compression algorithm (compression method 8)
/// - Includes standard zlib header with checksum validation
/// - Includes ADLER-32 checksum for data integrity
/// - See https://tintin.mudhalla.net/rfc/rfc1950 for specification
/// </remarks>
[RequiredMethod("OnCompressionEnabled", Description = "Configure the callback to handle compression state changes (optional)")]
public class MCCPProtocol : TelnetProtocolPluginBase
{
    private static readonly byte[] s_willMccp2 = new byte[] { (byte)Trigger.IAC, (byte)Trigger.WILL, (byte)Trigger.MCCP2 };
    private static readonly byte[] s_willMccp3 = new byte[] { (byte)Trigger.IAC, (byte)Trigger.WILL, (byte)Trigger.MCCP3 };
    private static readonly byte[] s_doMccp2 = new byte[] { (byte)Trigger.IAC, (byte)Trigger.DO, (byte)Trigger.MCCP2 };
    private static readonly byte[] s_doMccp3 = new byte[] { (byte)Trigger.IAC, (byte)Trigger.DO, (byte)Trigger.MCCP3 };
    private static readonly byte[] s_sbMccp2 = new byte[] { (byte)Trigger.IAC, (byte)Trigger.SB, (byte)Trigger.MCCP2, (byte)Trigger.IAC, (byte)Trigger.SE };
    private static readonly byte[] s_sbMccp3 = new byte[] { (byte)Trigger.IAC, (byte)Trigger.SB, (byte)Trigger.MCCP3, (byte)Trigger.IAC, (byte)Trigger.SE };

    private bool _mccp2Enabled;
    private bool _mccp3Enabled;

    // Tracked separately from IsNegotiated itself: MCCP2 and MCCP3 negotiate independently, and
    // reporting either one's own true/false straight to OnNegotiatedAsync would let the second
    // version to resolve stomp the first -- MCCP3 being refused would clear IsNegotiated even
    // though MCCP2 compression is genuinely running. The aggregate below is what a consumer of
    // IsNegotiated actually wants to know: is compression happening in either direction at all.
    private bool _mccp2Negotiated;
    private bool _mccp3Negotiated;

    private Func<int, bool, ValueTask>? _onCompressionEnabled;

    private ValueTask ReportAggregateNegotiationAsync() =>
        OnNegotiatedAsync(_mccp2Negotiated || _mccp3Negotiated);

    /// <summary>
    /// Sets the callback that is invoked when compression state changes.
    /// </summary>
    /// <param name="callback">
    /// The callback to handle compression changes (version: 1, 2 or 3; enabled: true/false). Version 1
    /// is reported only to a client, for a server-to-client stream the server started with MCCP v1's
    /// marker; it is the same stream as version 2's, announced differently.
    /// </param>
    /// <returns>This instance for fluent chaining</returns>
    public MCCPProtocol OnCompressionEnabled(Func<int, bool, ValueTask>? callback)
    {
        _onCompressionEnabled = callback;
        return this;
    }

    /// <summary>
    /// Indicates whether server-to-client compression is running: this side is deflating its output
    /// (server) or inflating its input (client). On a client that includes a stream the server
    /// started with MCCP v1's marker rather than MCCP2's.
    /// </summary>
    public bool IsMCCP2Enabled => _mccp2Enabled;

    /// <summary>
    /// Indicates whether MCCP3 (client-to-server) compression is running: this side is deflating
    /// its output (client) or inflating its input (server).
    /// </summary>
    public bool IsMCCP3Enabled => _mccp3Enabled;

    /// <inheritdoc />
    private int _maxExpansionRatio = MCCPInflateTransform.DefaultMaxExpansionRatio;

    /// <summary>
    /// Sets how far a peer's compressed stream may expand before it is refused (default
    /// <c>200</c>:1).
    /// </summary>
    /// <param name="ratio">
    /// The cumulative output-to-input ratio allowed once the stream has produced more than a
    /// mebibyte. Below that it is not judged at all, so a short stream cannot be condemned by a
    /// ratio taken from a handful of bytes.
    /// </param>
    /// <returns>This instance for fluent chaining</returns>
    /// <remarks>
    /// <para>
    /// The downstream limits bound how much memory a peer can make this side hold; they do not bound
    /// the work of getting there. One compressed byte can become 1,032 through the state machine, so
    /// a peer that compresses absurdly well is buying this side's CPU with its own bandwidth:
    /// measured in Release, 4 KiB of deflate holding 4 MiB of zeros costs about 430 ms of a core,
    /// roughly 430 times the same 4 KiB of plain telnet.
    /// </para>
    /// <para>
    /// Exceeding the ratio is treated exactly as a corrupt stream is: an <c>Error</c> log, the
    /// inflater stopped for good, <c>IsMCCP2Enabled</c> / <c>IsMCCP3Enabled</c> back to
    /// <see langword="false"/>, and nothing further delivered from that direction. Nothing is thrown
    /// onto the read loop.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The ratio is less than 1.</exception>
    public MCCPProtocol WithMaxExpansionRatio(int ratio)
    {
        if (ratio < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ratio), ratio, "A compressed stream cannot be allowed to expand less than 1:1.");
        }

        _maxExpansionRatio = ratio;
        return this;
    }

    private long _expansionRatioFloor = MCCPInflateTransform.ExpansionRatioFloorBytes;

    /// <summary>
    /// Sets how much a peer's stream may inflate before <see cref="WithMaxExpansionRatio"/> is applied to it
    /// (default one mebibyte).
    /// </summary>
    /// <param name="bytes">Inflated bytes before the ratio is judged. At least 1.</param>
    /// <returns>This instance for fluent chaining</returns>
    /// <remarks>
    /// The floor stops a short stream being condemned by a ratio taken from a handful of bytes. A lower floor
    /// catches a decompression bomb sooner, after less work, at the risk of refusing a small stream that
    /// happens to compress very well.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The floor is less than 1.</exception>
    public MCCPProtocol WithExpansionRatioFloor(long bytes)
    {
        if (bytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(bytes), bytes, "The floor must be at least one byte.");
        }

        _expansionRatioFloor = bytes;
        return this;
    }

    private long _maxInflatedBytes;
    private readonly MCCPInflateBudget _mccp2Budget = new();
    private readonly MCCPInflateBudget _mccp3Budget = new();

    /// <summary>
    /// Sets the most this side will inflate from the peer over the life of the connection, in bytes. No limit
    /// unless this is called.
    /// </summary>
    /// <param name="bytes">The total. At least 1.</param>
    /// <returns>This instance for fluent chaining</returns>
    /// <remarks>
    /// <para>
    /// The total covers every compressed stream the peer starts in that direction, so ending a stream and
    /// starting another does not reset it. Going past it is treated as a corrupt stream is: an <c>Error</c>
    /// log, the inflater stopped, and <c>IsMCCP2Enabled</c> / <c>IsMCCP3Enabled</c> back to
    /// <see langword="false"/>.
    /// </para>
    /// <para>
    /// A MUD's output to a client over a long session is large and legitimate, so this is mostly for a
    /// server receiving MCCP3, where what a player types is small and a generous total is easy to set.
    /// The ratio from <see cref="WithMaxExpansionRatio"/> applies either way.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The total is less than 1.</exception>
    public MCCPProtocol WithMaxInflatedBytes(long bytes)
    {
        if (bytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(bytes), bytes, "The limit must be at least one byte.");
        }

        _maxInflatedBytes = bytes;
        return this;
    }

    private CompressionLevel _compressionLevel = CompressionLevel.Optimal;

    /// <summary>
    /// Sets how hard this side compresses what it sends (default <see cref="CompressionLevel.Optimal"/>).
    /// </summary>
    /// <param name="level">The zlib level to deflate with. Takes effect for the next stream started.</param>
    /// <returns>This instance for fluent chaining</returns>
    /// <remarks>
    /// <para>
    /// MCCP flushes after every write, so a server pays the deflater's per-flush cost on every line.
    /// Measured on net11.0 for 100,000 typical MUD lines flushed one at a time:
    /// <see cref="CompressionLevel.Fastest"/> took about a third of the CPU of
    /// <see cref="CompressionLevel.Optimal"/> (41 ms against 137 ms) for output about 11% larger
    /// (5.4:1 against 6.1:1). A server short on CPU rather than bandwidth may prefer it.
    /// </para>
    /// <para>
    /// The peer needs nothing to decode either: every level is the same zlib format.
    /// </para>
    /// </remarks>
    public MCCPProtocol WithCompressionLevel(CompressionLevel level)
    {
        _compressionLevel = level;
        return this;
    }

    private Func<TimeSpan>? _mccp2StartPause;

    /// <summary>
    /// Pauses this side's output for a moment after it sends the MCCP2 start marker, so the client reads
    /// the marker on its own before the first compressed bytes arrive. No pause unless this is set.
    /// </summary>
    /// <param name="pause">
    /// Asked each time an MCCP2 stream starts, for how long to wait; <see cref="TimeSpan.Zero"/> means
    /// no pause. It runs while the client's <c>DO MCCP2</c> is being read, so it must answer from what
    /// is already known (a terminal type already reported, say) and never wait for more input.
    /// </param>
    /// <returns>This instance for fluent chaining</returns>
    /// <remarks>
    /// <para>
    /// For clients that start inflating only from the read after the one that brought the marker.
    /// SimpleMU 4.4 is one: given the marker and compressed bytes in one read, or in back-to-back
    /// writes, it reports a compression error and shows the stream as text (SharpMUSH issue #3166).
    /// A 5 ms gap worked on loopback there, and 150 ms is what was put live.
    /// </para>
    /// <para>
    /// Nothing is written during the pause: writes made meanwhile wait, then go out compressed, so
    /// nothing can slip out in the clear between the marker and the stream. MCCP3 is not paused; the
    /// quirk is a client's reading of MCCP2.
    /// </para>
    /// </remarks>
    public MCCPProtocol WithMCCP2StartPause(Func<TimeSpan> pause)
    {
        _mccp2StartPause = pause;
        return this;
    }

    /// <summary>
    /// Pauses this side's output for <paramref name="pause"/> after every MCCP2 start marker.
    /// See <see cref="WithMCCP2StartPause(Func{TimeSpan})"/>.
    /// </summary>
    /// <param name="pause">How long to wait; <see cref="TimeSpan.Zero"/> means no pause.</param>
    /// <returns>This instance for fluent chaining</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="pause"/> is negative or longer than <see cref="MaxMCCP2StartPause"/>.
    /// </exception>
    public MCCPProtocol WithMCCP2StartPause(TimeSpan pause)
    {
        if (pause < TimeSpan.Zero || pause > MaxMCCP2StartPause)
        {
            throw new ArgumentOutOfRangeException(nameof(pause), pause,
                $"An MCCP2 start pause must be between zero and {MaxMCCP2StartPause}.");
        }

        return WithMCCP2StartPause(() => pause);
    }

    /// <summary>
    /// The longest MCCP2 start pause there is. A longer one asked for by
    /// <see cref="WithMCCP2StartPause(Func{TimeSpan})"/> is cut to this, and a negative one is none.
    /// </summary>
    public static readonly TimeSpan MaxMCCP2StartPause = TimeSpan.FromSeconds(10);

    private TimeSpan MCCP2StartPause(IProtocolContext context)
    {
        var pause = _mccp2StartPause?.Invoke() ?? TimeSpan.Zero;
        if (pause <= MaxMCCP2StartPause)
        {
            return pause < TimeSpan.Zero ? TimeSpan.Zero : pause;
        }

        context.Logger.LogWarning(
            "MCCP2: a start pause of {Pause} was asked for; pausing for {Max} instead", pause, MaxMCCP2StartPause);
        return MaxMCCP2StartPause;
    }

    private Func<bool>? _compressCommandActive;

    /// <summary>
    /// Lets a client stop and restart the server's MCCP2 stream by sending <c>compress off</c>,
    /// <c>compress on</c> or a bare <c>compress</c> (which toggles) as a line of input. Off unless set.
    /// </summary>
    /// <returns>This instance for fluent chaining</returns>
    /// <remarks>
    /// <para>
    /// The command comes from the MCCP snippet that most Diku-derived MUDs carry, and some clients rely on
    /// it to recover. SimpleMU 4.4, on failing to inflate, drops its inflater and sends <c>compress off</c>
    /// then <c>compress on</c>, expecting the server to end its stream and start a new one. Without the
    /// command the server keeps compressing, the client shows every packet as text, and the two lines
    /// reach the application as if the player had typed them.
    /// </para>
    /// <para>
    /// Server side only, and only once the client has agreed to MCCP2: a line taken as the command is
    /// consumed and never reaches <c>OnSubmit</c>. Any other line, or any line before agreement, is
    /// delivered as usual. Off ends the stream in the orderly way, as <c>DONT MCCP2</c> does. On sends
    /// a fresh start marker, so <see cref="WithMCCP2StartPause(Func{TimeSpan})"/> applies to it too.
    /// <see cref="OnCompressionEnabled"/> reports both, so the application can tell the player.
    /// </para>
    /// </remarks>
    public MCCPProtocol WithCompressCommand() => WithCompressCommand(static () => true);

    /// <summary>
    /// Lets a client stop and restart the server's MCCP2 stream with the <c>compress</c> command while
    /// <paramref name="active"/> says so. See <see cref="WithCompressCommand()"/>.
    /// </summary>
    /// <param name="active">
    /// Asked each time a line that is the command arrives; <see langword="false"/> delivers the line to
    /// the application as usual. A game can answer <see langword="true"/> only until the player has
    /// logged in, so a softcode command of the same name works once they have. It runs while input is
    /// being read, so it must answer from what is already known and never wait for more input.
    /// </param>
    /// <returns>This instance for fluent chaining</returns>
    public MCCPProtocol WithCompressCommand(Func<bool> active)
    {
        _compressCommandActive = active ?? throw new ArgumentNullException(nameof(active));
        return this;
    }

    private enum CompressCommand { None, Toggle, On, Off }

    private static CompressCommand ParseCompressCommand(byte[] line, System.Text.Encoding encoding)
    {
        if (line.Length is < 8 or > 64) return CompressCommand.None;

        var parts = encoding.GetString(line).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > 2 || !parts[0].Equals("compress", StringComparison.OrdinalIgnoreCase))
            return CompressCommand.None;

        if (parts.Length == 1) return CompressCommand.Toggle;
        if (parts[1].Equals("on", StringComparison.OrdinalIgnoreCase)) return CompressCommand.On;
        if (parts[1].Equals("off", StringComparison.OrdinalIgnoreCase)) return CompressCommand.Off;
        return CompressCommand.None;
    }

    private async ValueTask<byte[]?> OnInputLineAsync(byte[] line, System.Text.Encoding encoding, IProtocolContext context)
    {
        if (_compressCommandActive is null || !_mccp2Negotiated) return line;

        var command = ParseCompressCommand(line, encoding);
        if (command == CompressCommand.None || !_compressCommandActive()) return line;

        var on = command == CompressCommand.On || (command == CompressCommand.Toggle && !_mccp2Enabled);
        context.Logger.LogDebug("MCCP2: client sent the compress command, turning compression {State}", on ? "on" : "off");

        if (on)
            await StartDeflatingAsync(context, version: 2, s_sbMccp2);
        else
            await StopCompressionAsync(context, version: 2, inbound: false);

        return null;
    }

    public override Type ProtocolType => typeof(MCCPProtocol);

    /// <inheritdoc />
    public override string ProtocolName => "MCCP (Mud Client Compression Protocol)";

    /// <inheritdoc />
    public override IReadOnlyCollection<Type> Dependencies => Array.Empty<Type>();

    /// <inheritdoc />
    /// <remarks>
    /// Negotiation acceptance and the compression markers are wired to the generated machine (see
    /// <see cref="OnPeerNegotiatedAsync"/> and <c>OnMccp1MarkerAsync</c>/<c>OnMccp2MarkerAsync</c>/
    /// <c>OnMccp3MarkerAsync</c>); this hook registers what is independent of which machine drives byte
    /// processing: the server's initial offer, and the line observer behind
    /// <see cref="WithCompressCommand()"/>.
    /// </remarks>
    public override void ConfigureStateMachine(IProtocolContext context)
    {
        if (context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server)
        {
            context.RegisterInitialNegotiation(async () => await InitiateMCCPServerAsync(context));
            context.Interpreter.RegisterInputLineObserver((line, encoding) => OnInputLineAsync(line, encoding, context));
        }
    }

    /// <inheritdoc />
    protected override ValueTask OnInitializeAsync()
    {
        Context.Logger.LogInformation("MCCP Protocol initialized");
        return default(ValueTask);
    }

    /// <inheritdoc />
    protected override ValueTask OnProtocolEnabledAsync()
    {
        Context.Logger.LogInformation("MCCP Protocol enabled");
        return default(ValueTask);
    }

    /// <inheritdoc />
    protected override async ValueTask OnProtocolDisabledAsync()
    {
        Context.Logger.LogInformation("MCCP Protocol disabled");
        await DisableCompressionAsync();
    }

    /// <inheritdoc />
    /// <remarks>
    /// The compression this side started is ended with an orderly stream end, so the <c>WONT</c> that
    /// follows reaches the peer in the clear. MTH ends MCCP2 and MCCP3 first in its
    /// <c>unannounce_support</c> for the same reason.
    /// </remarks>
    protected internal override async ValueTask OnUnannounceAsync()
    {
        var outbound = Context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server ? 2 : 3;
        await StopCompressionAsync(Context, outbound, inbound: false);
    }

    /// <inheritdoc />
    protected override async ValueTask OnDisposeAsync()
    {
        if (IsInitialized)
        {
            await DisableCompressionAsync();
        }
    }

    /// <summary>
    /// Starts inflating everything the peer sends from here on, using one zlib stream for the rest
    /// of the connection.
    /// </summary>
    /// <remarks>
    /// A peer chooses when markers arrive and can send a second one. Replacing a running inflater
    /// would throw away the deflate window the rest of its stream is encoded against, so a repeat
    /// is ignored rather than obeyed. Once the peer has <i>ended</i> its stream, though, a marker
    /// is an ordinary fresh start and gets a fresh inflater.
    /// </remarks>
    private async ValueTask StartInflatingAsync(IProtocolContext context, int version)
    {
        if (IsCompressionRunning(version))
        {
            context.Logger.LogDebug(
                "MCCP{Version}: already inflating, ignoring a repeated compression marker", version);
            return;
        }

        context.Logger.LogInformation("MCCP{Version}: inbound stream is compressed from here on", version);

        context.SetInboundByteTransform(new MCCPInflateTransform(
            context.Logger,
            () => OnInboundStreamFailedAsync(version),
            () => OnInboundStreamEndedAsync(version),
            _maxExpansionRatio,
            _expansionRatioFloor,
            _maxInflatedBytes,
            version == 3 ? _mccp3Budget : _mccp2Budget));
        SetEnabled(version, true);

        if (_onCompressionEnabled != null)
            await _onCompressionEnabled(version, true);
    }

    /// <summary>
    /// Announces that this side is about to start compressing, and starts, as one step: the marker
    /// is the last thing that goes out in the clear and nothing can be written between the two.
    /// </summary>
    private async ValueTask StartDeflatingAsync(IProtocolContext context, int version, byte[] marker)
    {
        if (IsCompressionRunning(version))
        {
            context.Logger.LogDebug(
                "MCCP{Version}: already deflating, ignoring a repeated request to start", version);
            return;
        }

        context.Logger.LogInformation("MCCP{Version}: outbound stream is compressed from here on", version);

        // Worked out before the marker goes out, so a pause that cannot be had stops nothing midway.
        var pause = version == 2 ? MCCP2StartPause(context) : TimeSpan.Zero;
        await context.Interpreter.SetOutboundByteTransformAsync(
            new MCCPDeflateTransform(_compressionLevel), marker,
            cancellationToken: context.Interpreter.ProcessingToken, pauseAfterSendFirst: pause,
            // Recorded before the pause: a stop asked for during it must see a stream to end.
            installed: () => SetEnabled(version, true));

        if (_onCompressionEnabled != null)
            await _onCompressionEnabled(version, true);
    }

    /// <summary>
    /// Stops compressing in one direction, and says so.
    /// </summary>
    /// <remarks>
    /// Only what is actually running is stopped. A peer is entitled to refuse an option it was
    /// never using, and to refuse it twice; announcing a state change that did not happen would
    /// have consumers tearing down a compression state they never had.
    /// <para>
    /// Outbound, the stream is ended rather than abandoned. The peer goes on inflating until it reads
    /// an orderly end, so plain bytes sent without one land in the middle of its deflate stream. MCCP3
    /// says so for the client ("the client may terminate compression at any point by sending an
    /// orderly stream end (Z_FINISH)"), and MTH ends its MCCP2 stream the same way on <c>DONT</c>.
    /// </para>
    /// </remarks>
    private async ValueTask StopCompressionAsync(IProtocolContext context, int version, bool inbound)
    {
        if (!IsCompressionRunning(version))
        {
            return;
        }

        // Cleared first: once the swap below has started, compression is over whether or not the
        // write carrying the stream's end succeeds.
        SetEnabled(version, false);

        if (inbound)
            context.SetInboundByteTransform(null);
        else
            await context.Interpreter.SetOutboundByteTransformAsync(null, finishPrevious: true);

        if (_onCompressionEnabled != null)
            await _onCompressionEnabled(version, false);
    }

    /// <summary>
    /// Handles the peer refusing an option whose inbound stream may still be open.
    /// </summary>
    /// <remarks>
    /// An MCCP stream ends when the peer ends it — "an orderly stream end (Z_FINISH)" — and not a
    /// byte sooner. A refusal that arrives while the stream is still open is the peer saying what
    /// it is about to do, and the bytes already in flight behind it are still compressed. Taking
    /// the inflater out here would hand the rest of the zlib stream to the telnet state machine as
    /// if it were telnet, and leave the plugin believing nothing is running — so the peer's next
    /// compression marker would install a fresh inflater onto the middle of the old stream, where
    /// the first thing it reads is not a zlib header. That is the "unsupported compression method"
    /// in issue #66. <see cref="MCCPInflateTransform"/> reports the real end of the stream instead.
    /// </remarks>
    private async ValueTask StopInflatingOnRefusalAsync(IProtocolContext context, int version)
    {
        if (IsCompressionRunning(version))
        {
            context.Logger.LogDebug(
                "MCCP{Version}: the peer refused the option while its stream is still open; inflating "
                + "until it ends the stream", version);
            return;
        }

        await StopCompressionAsync(context, version, inbound: true);
    }

    /// <summary>
    /// The peer ended its compressed stream in the orderly way the specification describes, so the
    /// connection is plain telnet again from here and the inflater comes out.
    /// </summary>
    private async ValueTask OnInboundStreamEndedAsync(int version)
    {
        Context.SetInboundByteTransform(null);
        SetEnabled(version, false);

        if (_onCompressionEnabled != null)
            await _onCompressionEnabled(version, false);
    }

    /// <summary>
    /// A deflate stream that has gone wrong cannot be resynchronized, so the inflater stops for
    /// good and the connection carries on receiving nothing rather than receiving garbage. The
    /// consumer is told, because otherwise it would go on believing compression was live.
    /// </summary>
    private async ValueTask OnInboundStreamFailedAsync(int version)
    {
        Context.Logger.LogError("MCCP{Version}: decompression failed, no further input can be decoded", version);
        SetEnabled(version, false);

        if (_onCompressionEnabled != null)
            await _onCompressionEnabled(version, false);
    }

    // Versions 1 and 2 are the one server-to-client stream, announced two ways, so they share a flag:
    // either marker arriving while that stream runs is a repeat, and must not replace its inflater.
    private bool IsCompressionRunning(int version) => version == 3 ? _mccp3Enabled : _mccp2Enabled;

    private void SetEnabled(int version, bool enabled)
    {
        if (version == 3)
            _mccp3Enabled = enabled;
        else
            _mccp2Enabled = enabled;
    }

    private async ValueTask DisableCompressionAsync()
    {
        Context.SetInboundByteTransform(null);
        await Context.SetOutboundByteTransformAsync(null);
        _mccp2Enabled = false;
        _mccp3Enabled = false;
    }

    #region State Machine Handlers

    private async ValueTask InitiateMCCPServerAsync(IProtocolContext context)
    {
        context.Logger.LogDebug("Server announcing MCCP2 and MCCP3 support");
        await context.SendNegotiationAsync(s_willMccp2);
        await context.SendNegotiationAsync(s_willMccp3);
    }

    private async ValueTask OnDoMCCP2Async(IProtocolContext context)
    {
        context.Logger.LogDebug("Client supports MCCP2 - will start compression");
        _mccp2Negotiated = true;
        await ReportAggregateNegotiationAsync();
        await StartDeflatingAsync(context, version: 2, s_sbMccp2);
    }

    private async ValueTask OnDontMCCP2Async(IProtocolContext context)
    {
        context.Logger.LogDebug("Client doesn't support MCCP2");
        _mccp2Negotiated = false;
        await ReportAggregateNegotiationAsync();
        await StopCompressionAsync(context, version: 2, inbound: false);
    }

    private async ValueTask OnDoMCCP3Async(IProtocolContext context)
    {
        context.Logger.LogDebug("Client will use MCCP3 - awaiting IAC SB MCCP3 IAC SE before inflating");
        _mccp3Negotiated = true;
        await ReportAggregateNegotiationAsync();
    }

    /// <summary>
    /// MCCP2 and MCCP3 are two option numbers on one protocol class, each normally negotiated in the
    /// opposite direction. A client cannot honour a request to compress through MCCP2 or MCCP3, so a
    /// wrong-direction DO is explicitly refused with WONT rather than silently discarded.
    /// </summary>
    internal async ValueTask OnPeerNegotiatedAsync(byte verb, byte option, IProtocolContext context)
    {
        var server = context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server;

        if (option == (byte)Trigger.MCCP2)
        {
            if (server)
            {
                switch (verb)
                {
                    case (byte)Trigger.DO: await OnDoMCCP2Async(context); break;
                    case (byte)Trigger.DONT: await OnDontMCCP2Async(context); break;
                }
            }
            else
            {
                switch (verb)
                {
                    case (byte)Trigger.DO: await Helpers.OptionNegotiation.AnswerAsync(false, verb, option, context); break;
                    case (byte)Trigger.WILL: await OnWillMCCP2Async(context); break;
                    case (byte)Trigger.WONT: await OnWontMCCP2Async(context); break;
                }
            }
        }
        else if (option == (byte)Trigger.MCCP3)
        {
            if (server)
            {
                switch (verb)
                {
                    case (byte)Trigger.DO: await OnDoMCCP3Async(context); break;
                    case (byte)Trigger.DONT: await OnDontMCCP3Async(context); break;
                }
            }
            else
            {
                switch (verb)
                {
                    case (byte)Trigger.DO: await Helpers.OptionNegotiation.AnswerAsync(false, verb, option, context); break;
                    case (byte)Trigger.WILL: await OnWillMCCP3Async(context); break;
                    case (byte)Trigger.WONT: await OnWontMCCP3Async(context); break;
                }
            }
        }
    }

    /// <summary>MCCP2's marker only ever started an inflater on a client -- a server never configured
    /// a route to it at all, so it is a no-op there rather than an assumption about what it means.</summary>
    internal ValueTask OnMccp2MarkerAsync(IProtocolContext context) =>
        context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server
            ? default
            : StartInflatingAsync(context, version: 2);

    /// <summary>MCCP3's marker only ever started an inflater on a server -- the mirror of MCCP2's.</summary>
    internal ValueTask OnMccp3MarkerAsync(IProtocolContext context) =>
        context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server
            ? StartInflatingAsync(context, version: 3)
            : default;

    /// <summary>MCCP1's marker starts the same server-to-client stream MCCP2's does, but only a
    /// client ever inflates it; a server only ever configured itself to consume and ignore it.</summary>
    internal ValueTask OnMccp1MarkerAsync(IProtocolContext context)
    {
        if (context.Mode == Interpreters.TelnetInterpreter.TelnetMode.Server)
        {
            context.Logger.LogDebug("MCCP1: ignoring a start marker from a peer that cannot compress with it");
            return default;
        }

        return StartInflatingAsync(context, version: 1);
    }

    private async ValueTask OnDontMCCP3Async(IProtocolContext context)
    {
        context.Logger.LogDebug("Client doesn't support MCCP3");
        _mccp3Negotiated = false;
        await ReportAggregateNegotiationAsync();
        await StopInflatingOnRefusalAsync(context, version: 3);
    }

    private async ValueTask OnWillMCCP2Async(IProtocolContext context)
    {
        context.Logger.LogDebug("Server supports MCCP2 - accepting");
        _mccp2Negotiated = true;
        await ReportAggregateNegotiationAsync();
        // Compression starts at IAC SB MCCP2 IAC SE, not here.
        await context.SendNegotiationAsync(s_doMccp2);
    }

    private async ValueTask OnWontMCCP2Async(IProtocolContext context)
    {
        context.Logger.LogDebug("Server doesn't support MCCP2");
        _mccp2Negotiated = false;
        await ReportAggregateNegotiationAsync();
        await StopInflatingOnRefusalAsync(context, version: 2);
    }

    private async ValueTask OnWillMCCP3Async(IProtocolContext context)
    {
        context.Logger.LogDebug("Server supports MCCP3 - will start compressing output");
        _mccp3Negotiated = true;
        await ReportAggregateNegotiationAsync();
        await context.SendNegotiationAsync(s_doMccp3);
        await StartDeflatingAsync(context, version: 3, s_sbMccp3);
    }

    private async ValueTask OnWontMCCP3Async(IProtocolContext context)
    {
        context.Logger.LogDebug("Server doesn't support MCCP3");
        _mccp3Negotiated = false;
        await ReportAggregateNegotiationAsync();
        await StopCompressionAsync(context, version: 3, inbound: false);
    }

    #endregion
}
