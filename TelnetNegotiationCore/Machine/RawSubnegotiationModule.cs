using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using StateAlchemist;

namespace TelnetNegotiationCore.Machine;

// STATUS (5), SNDLOC (23), COM-PORT-OPTION (44), ZMP (93), AARDWOLF (102) and ATCP (200): options whose
// subnegotiations are short and whose meaning lives entirely in the plugin, so the machine only frames them.
// The payload arrives un-escaped and whole, in one call, and a payload past MaxPayloadBytes is dropped.

/// <summary>Reading the payload of one of the options <see cref="RawSubnegotiationModule"/> frames.</summary>
public struct RawSubnegotiationPayload : IState<SubNegotiation>
{
    /// <summary>The option this payload belongs to.</summary>
    public byte Option;

    public List<byte>? Data;

    /// <summary>An IAC has been read; the next byte says whether this ends the subnegotiation.</summary>
    public bool Escaping;

    /// <summary>
    /// True once the peer has sent more than <see cref="RawSubnegotiationModule.MaxPayloadBytes"/>. The
    /// subnegotiation is still read to its IAC SE, so the stream stays in sync, but it is not delivered.
    /// </summary>
    public bool Overflowed;
}

public abstract partial class TelnetCoreContext
{
    /// <summary>
    /// A complete subnegotiation for one of the options <see cref="RawSubnegotiationModule"/> frames, with
    /// doubled IACs already collapsed.
    /// </summary>
    public abstract ValueTask RawSubNegotiatedAsync(byte option, byte[] payload);
}

[Module]
public static class RawSubnegotiationModule
{
    private const byte SE = 240;
    private const byte IAC = 255;

    /// <summary>The option numbers this module frames.</summary>
    public const byte Status = 5, SendLocation = 23, ComPort = 44, Zmp = 93, Aardwolf = 102, Atcp = 200;

    /// <summary>See <see cref="RawSubnegotiationPayload.Overflowed"/>.</summary>
    public const int MaxPayloadBytes = 64 * 1024;

    private static void Start(ref SubNegotiation parent, ref RawSubnegotiationPayload to, byte option)
    {
        parent.Option = option;
        to.Option = option;
        to.Data = null;
        to.Escaping = false;
        to.Overflowed = false;
    }

    [Transition(From = typeof(ReadingOption), To = typeof(RawSubnegotiationPayload)), On(Status)]
    public static void BeginStatus(ref SubNegotiation parent, ref RawSubnegotiationPayload to) => Start(ref parent, ref to, Status);

    [Transition(From = typeof(ReadingOption), To = typeof(RawSubnegotiationPayload)), On(SendLocation)]
    public static void BeginSendLocation(ref SubNegotiation parent, ref RawSubnegotiationPayload to) => Start(ref parent, ref to, SendLocation);

    [Transition(From = typeof(ReadingOption), To = typeof(RawSubnegotiationPayload)), On(ComPort)]
    public static void BeginComPort(ref SubNegotiation parent, ref RawSubnegotiationPayload to) => Start(ref parent, ref to, ComPort);

    [Transition(From = typeof(ReadingOption), To = typeof(RawSubnegotiationPayload)), On(Zmp)]
    public static void BeginZmp(ref SubNegotiation parent, ref RawSubnegotiationPayload to) => Start(ref parent, ref to, Zmp);

    [Transition(From = typeof(ReadingOption), To = typeof(RawSubnegotiationPayload)), On(Aardwolf)]
    public static void BeginAardwolf(ref SubNegotiation parent, ref RawSubnegotiationPayload to) => Start(ref parent, ref to, Aardwolf);

    [Transition(From = typeof(ReadingOption), To = typeof(RawSubnegotiationPayload)), On(Atcp)]
    public static void BeginAtcp(ref SubNegotiation parent, ref RawSubnegotiationPayload to) => Start(ref parent, ref to, Atcp);

    [Transition(From = typeof(RawSubnegotiationPayload)), OnAny, Run]
    public static void Capture(ref RawSubnegotiationPayload self, ReadOnlySpan<byte> run)
    {
        // An IAC followed by anything but IAC or SE meant nothing; the byte is payload.
        self.Escaping = false;
        Append(ref self, run);
    }

    /// <summary>The first IAC of a pair waits to see what follows; the second is one literal 255.</summary>
    [Transition(From = typeof(RawSubnegotiationPayload)), On(IAC)]
    public static void Mark(ref RawSubnegotiationPayload self)
    {
        if (self.Escaping)
        {
            self.Escaping = false;
            Append(ref self, [IAC]);
            return;
        }

        self.Escaping = true;
    }

    [Transition(From = typeof(RawSubnegotiationPayload), To = typeof(Idle)), On(SE)]
    public static class Ended
    {
        public static bool Guard(in RawSubnegotiationPayload self) => self.Escaping;

        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context, in RawSubnegotiationPayload from) =>
            from.Overflowed ? default : context.RawSubNegotiatedAsync(from.Option, from.Data?.ToArray() ?? []);
    }

    private static void Append(ref RawSubnegotiationPayload self, ReadOnlySpan<byte> run)
    {
        if (self.Overflowed)
        {
            return;
        }

        self.Data ??= [];
        if (self.Data.Count + run.Length > MaxPayloadBytes)
        {
            self.Overflowed = true;
            self.Data = null;
            return;
        }

        foreach (var b in run)
        {
            self.Data.Add(b);
        }
    }
}
