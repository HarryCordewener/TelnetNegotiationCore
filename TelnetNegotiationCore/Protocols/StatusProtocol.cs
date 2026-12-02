using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TelnetNegotiationCore.Helpers;
using TelnetNegotiationCore.Models;
using TelnetNegotiationCore.Plugins;

namespace TelnetNegotiationCore.Protocols;

/// <summary>
/// STATUS, RFC 859 (option 5): either side can ask the other which options it believes are on.
/// </summary>
/// <remarks>
/// <para>
/// <c>WILL STATUS</c> offers to send status and <c>DO STATUS</c> asks for it. This plugin agrees to
/// both. Once the peer has agreed to <c>WILL STATUS</c>, <see cref="RequestStatusAsync"/> sends
/// <c>SB STATUS SEND</c> and the reply arrives through <see cref="OnStatus"/>. A <c>SEND</c> from the
/// peer is answered with <c>SB STATUS IS</c> listing <c>WILL option</c> for each option this side has
/// on and <c>DO option</c> for each the peer has on.
/// </para>
/// <para>
/// That list comes from the negotiation as it went over the wire: an option is on for this side once
/// it sent <c>WILL</c> and the peer sent <c>DO</c> (in either order), and the last <c>WONT</c> or
/// <c>DONT</c> turns it off again. TIMING-MARK is left out, because RFC 860 never leaves it on.
/// RFC 859 also lets <c>IS</c> carry the current subnegotiation parameters of each option; this
/// plugin does not report those.
/// </para>
/// </remarks>
public class StatusProtocol : TelnetProtocolPluginBase, IOptionNegotiationHandler, IRawSubnegotiationHandler
{
    /// <summary>The option number, 5.</summary>
    public const byte Option = 5;

    private const byte IS = 0, SEND = 1;

    private readonly OptionStateTracker _state = new(Option);
    private readonly object _ledgerLock = new();
    private readonly byte[] _lastSentLocal = new byte[256];
    private readonly byte[] _lastReceivedLocal = new byte[256];
    private readonly byte[] _lastSentRemote = new byte[256];
    private readonly byte[] _lastReceivedRemote = new byte[256];
    private Func<StatusReport, ValueTask>? _onStatus;
    private bool _offerOnConnect;

    /// <summary>What the peer reported in an <c>IS</c>.</summary>
    /// <param name="LocalOptions">The options the peer has on for itself (its <c>WILL</c> entries).</param>
    /// <param name="RemoteOptions">The options the peer believes this side has on (its <c>DO</c> entries).</param>
    public record StatusReport(IReadOnlyList<byte> LocalOptions, IReadOnlyList<byte> RemoteOptions);

    /// <inheritdoc />
    public override Type ProtocolType => typeof(StatusProtocol);

    /// <inheritdoc />
    public override string ProtocolName => "Status (RFC 859)";

    /// <summary>Whether the peer agreed to send status, so <see cref="RequestStatusAsync"/> can be used.</summary>
    public bool CanRequestStatus => _state.Remote;

    /// <summary>Sets the callback invoked with each status report the peer sends.</summary>
    public StatusProtocol OnStatus(Func<StatusReport, ValueTask>? callback)
    {
        _onStatus = callback;
        return this;
    }

    /// <summary>Sends <c>WILL STATUS</c> and <c>DO STATUS</c> when the connection starts.</summary>
    public StatusProtocol WithOfferOnConnect(bool offer = true)
    {
        _offerOnConnect = offer;
        return this;
    }

    /// <inheritdoc />
    public override void ConfigureStateMachine(IProtocolContext context)
    {
        if (_offerOnConnect)
        {
            context.RegisterInitialNegotiation(async () =>
            {
                await _state.RequestLocalAsync(true, context.SendNegotiationAsync);
                await _state.RequestRemoteAsync(true, context.SendNegotiationAsync);
            });
        }
    }

    /// <summary>Asks the peer for its status.</summary>
    /// <returns>False, and nothing is sent, when the peer has not agreed to send status.</returns>
    public async ValueTask<bool> RequestStatusAsync()
    {
        if (!_state.Remote) return false;
        await Context.SendNegotiationAsync(new byte[] { (byte)Trigger.IAC, (byte)Trigger.SB, Option, SEND, (byte)Trigger.IAC, (byte)Trigger.SE });
        return true;
    }

    /// <summary>The options this side has on, then the options the peer has on, as negotiated so far.</summary>
    public (IReadOnlyList<byte> Local, IReadOnlyList<byte> Remote) CurrentOptions()
    {
        var local = new List<byte>();
        var remote = new List<byte>();
        lock (_ledgerLock)
        {
            for (var option = 0; option < 256; option++)
            {
                if (option == TimingMarkProtocol.Option) continue;
                if (_lastSentLocal[option] == (byte)Trigger.WILL && _lastReceivedLocal[option] == (byte)Trigger.DO) local.Add((byte)option);
                if (_lastReceivedRemote[option] == (byte)Trigger.WILL && _lastSentRemote[option] == (byte)Trigger.DO) remote.Add((byte)option);
            }
        }

        return (local, remote);
    }

    private enum SentScan : byte { Data, Iac, Verb, Subnegotiation, SubnegotiationIac }

    // Where the scan of this side's writes stopped, so a frame split across writes is still read.
    private SentScan _sentScan;
    private byte _sentVerb;

    /// <summary>Records the negotiation verbs in a write this side made.</summary>
    internal void NoteSent(ReadOnlySpan<byte> data)
    {
        lock (_ledgerLock)
        {
            if (_sentScan == SentScan.Data && data.IndexOf((byte)Trigger.IAC) < 0) return;

            foreach (var b in data)
            {
                switch (_sentScan)
                {
                    case SentScan.Data:
                        if (b == (byte)Trigger.IAC) _sentScan = SentScan.Iac;
                        break;

                    case SentScan.Iac:
                        switch (b)
                        {
                            case (byte)Trigger.WILL or (byte)Trigger.WONT or (byte)Trigger.DO or (byte)Trigger.DONT:
                                _sentVerb = b;
                                _sentScan = SentScan.Verb;
                                break;
                            case (byte)Trigger.SB:
                                _sentScan = SentScan.Subnegotiation;
                                break;
                            default:
                                // IAC IAC, or a two-byte command.
                                _sentScan = SentScan.Data;
                                break;
                        }

                        break;

                    case SentScan.Verb:
                        if (_sentVerb is (byte)Trigger.WILL or (byte)Trigger.WONT) _lastSentLocal[b] = _sentVerb;
                        else _lastSentRemote[b] = _sentVerb;
                        _sentScan = SentScan.Data;
                        break;

                    case SentScan.Subnegotiation:
                        if (b == (byte)Trigger.IAC) _sentScan = SentScan.SubnegotiationIac;
                        break;

                    case SentScan.SubnegotiationIac:
                        _sentScan = b == (byte)Trigger.SE ? SentScan.Data : SentScan.Subnegotiation;
                        break;
                }
            }
        }
    }

    /// <summary>Records a negotiation verb the peer sent.</summary>
    internal void NoteReceived(byte verb, byte option)
    {
        lock (_ledgerLock)
        {
            switch (verb)
            {
                case (byte)Trigger.DO or (byte)Trigger.DONT:
                    _lastReceivedLocal[option] = verb;
                    break;
                case (byte)Trigger.WILL or (byte)Trigger.WONT:
                    _lastReceivedRemote[option] = verb;
                    break;
            }
        }
    }

    async ValueTask IOptionNegotiationHandler.OnPeerNegotiatedAsync(byte verb, byte option, IProtocolContext context)
    {
        var answer = _state.Receive(verb, honour: true, out var changed);
        if (answer is not null) await context.SendNegotiationAsync(answer);
        if (changed) await OnNegotiatedAsync(_state.Local || _state.Remote);
    }

    async ValueTask IRawSubnegotiationHandler.OnSubnegotiationAsync(byte option, byte[] payload, IProtocolContext context)
    {
        if (payload.Length == 0) return;

        switch (payload[0])
        {
            case SEND when _state.Local:
                await context.SendNegotiationAsync(BuildIs());
                break;

            case SEND:
                context.Logger.LogDebug("STATUS SEND ignored: this side has not agreed to WILL STATUS");
                break;

            case IS when _state.Remote:
                var report = Parse(payload.AsSpan(1));
                context.Logger.LogDebug("STATUS IS: {Local} local, {Remote} remote", report.LocalOptions.Count, report.RemoteOptions.Count);
                if (_onStatus is not null) await _onStatus(report);
                break;
        }
    }

    private byte[] BuildIs()
    {
        var (local, remote) = CurrentOptions();
        var frame = new List<byte> { (byte)Trigger.IAC, (byte)Trigger.SB, Option, IS };
        foreach (var o in local)
        {
            frame.Add((byte)Trigger.WILL);
            AppendOption(frame, o);
        }

        foreach (var o in remote)
        {
            frame.Add((byte)Trigger.DO);
            AppendOption(frame, o);
        }

        frame.Add((byte)Trigger.IAC);
        frame.Add((byte)Trigger.SE);
        return [.. frame];
    }

    /// <summary>RFC 859: an IAC among the parameters is doubled, and so is an SE.</summary>
    private static void AppendOption(List<byte> frame, byte option)
    {
        frame.Add(option);
        if (option is (byte)Trigger.IAC or (byte)Trigger.SE) frame.Add(option);
    }

    /// <summary>Reads the WILL/DO pairs of an IS, skipping any SB blocks it carries.</summary>
    internal static StatusReport Parse(ReadOnlySpan<byte> body)
    {
        var local = new List<byte>();
        var remote = new List<byte>();
        for (var i = 0; i < body.Length; i++)
        {
            var command = body[i];
            if (i + 1 >= body.Length) break;
            var option = body[i + 1];
            var width = 2;
            // A doubled SE (or IAC) is one option byte.
            if (option is (byte)Trigger.IAC or (byte)Trigger.SE && i + 2 < body.Length && body[i + 2] == option) width = 3;

            switch (command)
            {
                case (byte)Trigger.WILL:
                    local.Add(option);
                    break;
                case (byte)Trigger.DO:
                    remote.Add(option);
                    break;
                case (byte)Trigger.SB:
                    // SB option <parameters> SE, where a parameter SE is doubled.
                    var j = i + 2;
                    while (j < body.Length)
                    {
                        if (body[j] == (byte)Trigger.SE)
                        {
                            if (j + 1 < body.Length && body[j + 1] == (byte)Trigger.SE) { j += 2; continue; }
                            break;
                        }

                        j++;
                    }

                    i = j;
                    continue;
            }

            i += width - 1;
        }

        return new StatusReport(local, remote);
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
        _onStatus = null;
        return default;
    }
}
