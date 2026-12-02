using System.Collections.Generic;
using System.Threading.Tasks;
using StateAlchemist;

namespace TelnetNegotiationCore.Machine;

// LINEMODE (RFC 1184, option 34): one sub-command — MODE, FORWARDMASK or SLC — followed by its data, of no
// fixed length, until IAC SE. MODE and FORWARDMASK reach the context with their raw bytes; SLC is read here
// as its triplets, each one a call.

/// <summary>Reading which of MODE, FORWARDMASK or SLC this subnegotiation is.</summary>
public struct LineMode : IState<SubNegotiation>
{
}

/// <summary>Reading the sub-command's data.</summary>
public struct LineModeValue : IState<SubNegotiation>
{
    /// <summary>Which sub-command this data belongs to: MODE (1), FORWARDMASK (2) or SLC (3).</summary>
    public byte Kind;

    public List<byte>? Data;

    /// <summary>An IAC has been read; the next byte says whether this ends the subnegotiation.</summary>
    public bool Escaping;

    /// <summary>
    /// True once the peer has sent more than <see cref="LineModeModule.MaxDataBytes"/> bytes. A MODE
    /// byte, a forward mask or an SLC triple set is at most a few dozen bytes even for an elaborate
    /// configuration, so this is far above any legitimate value and exists only to bound a peer that
    /// never sends IAC SE.
    /// </summary>
    public bool Overflowed;
}

/// <summary>SLC: reading a triplet's function byte, or the end of the list.</summary>
public struct SlcFunction : IState<SubNegotiation>
{
}

/// <summary>SLC: an IAC where a function byte was due.</summary>
public struct SlcFunctionIac : IState<SubNegotiation>
{
}

/// <summary>SLC: reading a triplet's flags.</summary>
public struct SlcFlags : IState<SubNegotiation>
{
    public byte Function;
}

/// <summary>SLC: an IAC where the flags were due.</summary>
public struct SlcFlagsIac : IState<SubNegotiation>
{
    public byte Function;
}

/// <summary>SLC: reading a triplet's value.</summary>
public struct SlcValue : IState<SubNegotiation>
{
    public byte Function;

    public byte Flags;
}

/// <summary>SLC: an IAC where the value was due.</summary>
public struct SlcValueIac : IState<SubNegotiation>
{
    public byte Function;

    public byte Flags;
}

public abstract partial class TelnetCoreContext
{
    /// <summary>MODE, FORWARDMASK, or a DO/DONT/WILL/WONT for FORWARDMASK, arrived with its data, once IAC SE closes it.</summary>
    public abstract ValueTask LineModeAsync(byte kind, byte[] data);

    /// <summary>An SLC list began.</summary>
    public abstract ValueTask SlcStartedAsync();

    /// <summary>One SLC triplet: function, flags (level, ACK, FLUSHIN, FLUSHOUT) and value.</summary>
    public abstract ValueTask SlcTripletAsync(byte function, byte flags, byte value);

    /// <summary>The SLC list is complete.</summary>
    public abstract ValueTask SlcEndedAsync();
}

[Module]
public static class LineModeModule
{
    private const byte SE = 240;
    private const byte IAC = 255;
    private const byte Mode = 1;
    private const byte ForwardMask = 2;
    private const byte Slc = 3;
    private const byte Option = 34;

    /// <summary>See <see cref="LineModeValue.Overflowed"/>.</summary>
    public const int MaxDataBytes = 8192;

    [Transition(From = typeof(ReadingOption), To = typeof(LineMode)), On(Option)]
    public static void Begin(ref SubNegotiation parent) => parent.Option = Option;

    /// <summary>
    /// Anything but MODE, FORWARDMASK or SLC here is malformed. Discarded through the core's own IAC-SE
    /// skipper rather than left as a self-loop with no way out: a self-loop from this state has no
    /// reachable IAC/SE transition of its own, so a bad sub-command byte would otherwise wedge the
    /// connection for its entire remaining lifetime, not just this subnegotiation.
    /// </summary>
    [Transition(From = typeof(LineMode), To = typeof(SubNegotiating)), OnAny]
    public static void IgnoreMalformed()
    {
    }

    [Transition(From = typeof(LineMode), To = typeof(LineModeValue)), On(Mode)]
    public static void ReadingMode(ref LineModeValue to) => to.Kind = Mode;

    [Transition(From = typeof(LineMode), To = typeof(LineModeValue)), On(ForwardMask)]
    public static void ReadingForwardMask(ref LineModeValue to) => to.Kind = ForwardMask;

    [Transition(From = typeof(LineMode), To = typeof(SlcFunction)), On(Slc)]
    public static class ReadingSlc
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.SlcStartedAsync();
    }

    // SLC: function, flags, value, repeated. Each field is one byte, and a 255 in any of them is doubled, so
    // an IAC moves to that field's own IAC state: a second IAC is the field's value, SE ends the subnegotiation.

    [Transition(From = typeof(SlcFunction), To = typeof(SlcFlags)), OnAny]
    public static void FunctionRead(ref SlcFlags to, byte value) => to.Function = value;

    [Transition(From = typeof(SlcFunction), To = typeof(SlcFunctionIac)), On(IAC)]
    public static void FunctionIac()
    {
    }

    [Transition(From = typeof(SlcFunctionIac), To = typeof(SlcFlags)), OnAny]
    public static void FunctionAfterIac(ref SlcFlags to, byte value) => to.Function = value;

    [Transition(From = typeof(SlcFunctionIac), To = typeof(Idle)), On(SE)]
    public static class SlcEnded
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.SlcEndedAsync();
    }

    [Transition(From = typeof(SlcFlags), To = typeof(SlcValue)), OnAny]
    public static void FlagsRead(in SlcFlags from, ref SlcValue to, byte value)
    {
        to.Function = from.Function;
        to.Flags = value;
    }

    [Transition(From = typeof(SlcFlags), To = typeof(SlcFlagsIac)), On(IAC)]
    public static void FlagsIac(in SlcFlags from, ref SlcFlagsIac to) => to.Function = from.Function;

    [Transition(From = typeof(SlcFlagsIac), To = typeof(SlcValue)), OnAny]
    public static void FlagsAfterIac(in SlcFlagsIac from, ref SlcValue to, byte value)
    {
        to.Function = from.Function;
        to.Flags = value;
    }

    /// <summary>The subnegotiation ended part-way through a triplet, which is dropped.</summary>
    [Transition(From = typeof(SlcFlagsIac), To = typeof(Idle)), On(SE)]
    public static class SlcEndedAfterFunction
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.SlcEndedAsync();
    }

    [Transition(From = typeof(SlcValue), To = typeof(SlcFunction)), OnAny]
    public static class ValueRead
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context, in SlcValue from, byte value) =>
            context.SlcTripletAsync(from.Function, from.Flags, value);
    }

    [Transition(From = typeof(SlcValue), To = typeof(SlcValueIac)), On(IAC)]
    public static void ValueIac(in SlcValue from, ref SlcValueIac to)
    {
        to.Function = from.Function;
        to.Flags = from.Flags;
    }

    [Transition(From = typeof(SlcValueIac), To = typeof(SlcFunction)), OnAny]
    public static class ValueAfterIac
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context, in SlcValueIac from, byte value) =>
            context.SlcTripletAsync(from.Function, from.Flags, value);
    }

    /// <summary>The subnegotiation ended part-way through a triplet, which is dropped.</summary>
    [Transition(From = typeof(SlcValueIac), To = typeof(Idle)), On(SE)]
    public static class SlcEndedAfterFlags
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.SlcEndedAsync();
    }

    /// <summary>
    /// <c>DO</c>, <c>DONT</c>, <c>WILL</c> or <c>WONT</c> inside the subnegotiation: RFC 1184 negotiates
    /// FORWARDMASK this way (<c>IAC SB LINEMODE DO FORWARDMASK IAC SE</c>). The verb is the kind and the
    /// option it names is the data.
    /// </summary>
    [Transition(From = typeof(LineMode), To = typeof(LineModeValue)), On(253)]
    public static void ReadingDo(ref LineModeValue to) => to.Kind = 253;

    [Transition(From = typeof(LineMode), To = typeof(LineModeValue)), On(254)]
    public static void ReadingDont(ref LineModeValue to) => to.Kind = 254;

    [Transition(From = typeof(LineMode), To = typeof(LineModeValue)), On(251)]
    public static void ReadingWill(ref LineModeValue to) => to.Kind = 251;

    [Transition(From = typeof(LineMode), To = typeof(LineModeValue)), On(252)]
    public static void ReadingWont(ref LineModeValue to) => to.Kind = 252;

    [Transition(From = typeof(LineModeValue)), OnAny, Run]
    public static void Capture(ref LineModeValue self, System.ReadOnlySpan<byte> run)
    {
        self.Escaping = false;
        if (self.Overflowed)
        {
            return;
        }

        self.Data ??= [];
        if (self.Data.Count + run.Length > MaxDataBytes)
        {
            self.Overflowed = true;
            return;
        }

        self.Data.AddRange(run.ToArray());
    }

    [Transition(From = typeof(LineModeValue)), On(IAC)]
    public static void Mark(ref LineModeValue self)
    {
        if (self.Escaping)
        {
            self.Escaping = false;
            if (self.Overflowed)
            {
                return;
            }

            self.Data ??= [];
            if (self.Data.Count + 1 > MaxDataBytes)
            {
                self.Overflowed = true;
                return;
            }

            self.Data.Add(IAC);
            return;
        }

        self.Escaping = true;
    }

    [Transition(From = typeof(LineModeValue), To = typeof(Idle)), On(SE)]
    public static class Ended
    {
        public static bool Guard(in LineModeValue self) => self.Escaping;

        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context, in LineModeValue from) =>
            from.Overflowed ? default : context.LineModeAsync(from.Kind, from.Data?.ToArray() ?? []);
    }
}
