using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TelnetNegotiationCore.Models;
using TelnetNegotiationCore.Plugins;

namespace TelnetNegotiationCore.Protocols;

/// <summary>
/// TIMING-MARK, RFC 860 (option 6): a marker that tells the sender everything before it has been
/// processed.
/// </summary>
/// <remarks>
/// <para>
/// A <c>DO TM</c> is answered with <c>WILL TM</c> once every byte before it has gone through the
/// interpreter. Bytes are processed in order, so replying when the <c>DO</c> is read is enough. The
/// option is never considered on afterwards: RFC 860 uses the reply only as a marker, so a second
/// <c>DO TM</c> gets a second reply.
/// </para>
/// <para>
/// <see cref="SendTimingMarkAsync"/> sends <c>DO TM</c> and reports the round trip through
/// <see cref="OnTimingMark"/> when the peer's <c>WILL</c> or <c>WONT</c> comes back. Either answer
/// marks the point: RFC 860 allows a peer that does not support the option to refuse it.
/// </para>
/// </remarks>
public class TimingMarkProtocol : TelnetProtocolPluginBase, IOptionNegotiationHandler
{
    /// <summary>The option number, 6.</summary>
    public const byte Option = 6;

    /// <summary>How many marks may wait for an answer at once. <see cref="SendTimingMarkAsync"/> sends nothing beyond this.</summary>
    public const int MaxOutstandingMarks = 64;

    private static readonly byte[] s_will = [(byte)Trigger.IAC, (byte)Trigger.WILL, Option];
    private static readonly byte[] s_do = [(byte)Trigger.IAC, (byte)Trigger.DO, Option];
    private static readonly byte[] s_dont = [(byte)Trigger.IAC, (byte)Trigger.DONT, Option];

    private readonly LinkedList<long> _outstanding = new();
    private Func<TimeSpan, bool, ValueTask>? _onTimingMark;
    private Func<ValueTask>? _onTimingMarkRequested;

    /// <inheritdoc />
    public override Type ProtocolType => typeof(TimingMarkProtocol);

    /// <inheritdoc />
    public override string ProtocolName => "Timing Mark (RFC 860)";

    /// <summary>How many marks sent with <see cref="SendTimingMarkAsync"/> are still unanswered.</summary>
    public int OutstandingMarks
    {
        get { lock (_outstanding) return _outstanding.Count; }
    }

    /// <summary>
    /// Sets the callback invoked when the peer answers a mark this side sent, with the round trip and
    /// whether the peer answered <c>WILL</c> (true) or <c>WONT</c> (false).
    /// </summary>
    public TimingMarkProtocol OnTimingMark(Func<TimeSpan, bool, ValueTask>? callback)
    {
        _onTimingMark = callback;
        return this;
    }

    /// <summary>Sets the callback invoked each time the peer sends <c>DO TM</c>, after it is answered.</summary>
    public TimingMarkProtocol OnTimingMarkRequested(Func<ValueTask>? callback)
    {
        _onTimingMarkRequested = callback;
        return this;
    }

    /// <summary>Sends <c>DO TM</c>. The answer is reported through <see cref="OnTimingMark"/>.</summary>
    /// <returns>
    /// False, and nothing is sent, when <see cref="MaxOutstandingMarks"/> marks are already unanswered:
    /// answers are matched to marks in order, so none can be dropped.
    /// </returns>
    public async ValueTask<bool> SendTimingMarkAsync()
    {
        LinkedListNode<long> mark;
        lock (_outstanding)
        {
            if (_outstanding.Count >= MaxOutstandingMarks) return false;
            // Queued before sending, since the answer can arrive before the send returns.
            mark = _outstanding.AddLast(Stopwatch.GetTimestamp());
        }

        try
        {
            await Context.SendNegotiationAsync(s_do);
        }
        catch
        {
            // The peer never got this mark, so no answer will come for it.
            lock (_outstanding)
            {
                if (mark.List is not null) _outstanding.Remove(mark);
            }

            throw;
        }

        return true;
    }

    async ValueTask IOptionNegotiationHandler.OnPeerNegotiatedAsync(byte verb, byte option, IProtocolContext context)
    {
        switch (verb)
        {
            case (byte)Trigger.DO:
                await context.SendNegotiationAsync(s_will);
                if (_onTimingMarkRequested is not null) await _onTimingMarkRequested();
                break;

            case (byte)Trigger.WILL:
            case (byte)Trigger.WONT:
                long? sent = null;
                lock (_outstanding)
                {
                    if (_outstanding.First is { } first)
                    {
                        sent = first.Value;
                        _outstanding.RemoveFirst();
                    }
                }

                if (sent is null)
                {
                    // An unsolicited WILL asks this side to agree to something it never asked for.
                    if (verb == (byte)Trigger.WILL) await context.SendNegotiationAsync(s_dont);
                    return;
                }

                var elapsed = TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - sent.Value) / (double)Stopwatch.Frequency);
                context.Logger.LogDebug("TIMING-MARK answered with {Verb} after {Elapsed}", verb, elapsed);
                if (_onTimingMark is not null) await _onTimingMark(elapsed, verb == (byte)Trigger.WILL);
                break;

            // DONT TM needs nothing: the option is never left on.
        }
    }

    /// <inheritdoc />
    protected internal override ValueTask OnUnannounceAsync()
    {
        lock (_outstanding) _outstanding.Clear();
        return default;
    }

    /// <inheritdoc />
    protected override ValueTask OnDisposeAsync()
    {
        _onTimingMark = null;
        _onTimingMarkRequested = null;
        return default;
    }
}
