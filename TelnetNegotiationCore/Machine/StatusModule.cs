using System;
using System.Threading.Tasks;
using StateAlchemist;

namespace TelnetNegotiationCore.Machine;

// STATUS (RFC 859, option 5): SEND, which asks for a report, or IS followed by the report. The report is a run of
// WILL/DO/WONT/DONT <option> pairs and SB <option> <parameters> SE blocks, where an IAC or SE that is an option or
// parameter byte is doubled. A block's closing SE cannot be told from a doubled SE until the byte after it, so
// that byte is read in a state of its own, which starts the next pair or block itself.
//
// Status ── SEND ─→ StatusSend ── IAC SE ─→ Idle
//        └─ IS ───→ StatusIs ── verb ─→ StatusIsOption ── option ─→ StatusIs
//                            └─ SB ───→ StatusIsBlock ── SE ─→ StatusIsBlockClosing ── SE ─→ StatusIsBlock
//                                                                                    └─ verb/SB ─→ (as StatusIs)

/// <summary>Reading whether this is SEND or IS.</summary>
public struct Status : IState<SubNegotiation>
{
}

/// <summary>A SEND: nothing more to read but IAC SE.</summary>
public struct StatusSend : IState<SubNegotiation>
{
    /// <summary>An IAC has been read; the next byte says whether this ends the subnegotiation.</summary>
    public bool Escaping;
}

/// <summary>Between the pairs and blocks of an IS report.</summary>
public struct StatusIs : IState<SubNegotiation>
{
    /// <summary>An IAC has been read; the next byte says whether this ends the subnegotiation.</summary>
    public bool Escaping;
}

/// <summary>A verb was read; the next byte is the option it is about.</summary>
public struct StatusIsOption : IState<SubNegotiation>
{
    /// <summary>WILL, WONT, DO or DONT.</summary>
    public byte Verb;
}

/// <summary>The option byte was IAC or SE, which the report doubles; the next byte is its twin.</summary>
public struct StatusIsDoubledOption : IState<SubNegotiation>
{
    public byte Verb;

    public byte Option;
}

/// <summary>Inside an SB block of the report, which this side skips.</summary>
public struct StatusIsBlock : IState<SubNegotiation>
{
}

/// <summary>An SE inside a block: either a doubled SE or the block's end, which the next byte decides.</summary>
public struct StatusIsBlockClosing : IState<SubNegotiation>
{
}

/// <summary>An IAC inside a block: IAC SE ends the whole subnegotiation.</summary>
public struct StatusIsBlockIac : IState<SubNegotiation>
{
}

public abstract partial class TelnetCoreContext
{
    /// <summary>The peer sent STATUS SEND.</summary>
    public abstract ValueTask StatusSendAsync();

    /// <summary>A STATUS IS report began.</summary>
    public abstract ValueTask StatusIsStartedAsync();

    /// <summary>The report says <paramref name="verb"/> for <paramref name="option"/>.</summary>
    public abstract ValueTask StatusIsOptionAsync(byte verb, byte option);

    /// <summary>The report is complete.</summary>
    public abstract ValueTask StatusIsEndedAsync();
}

[Module]
public static class StatusModule
{
    private const byte SE = 240;
    private const byte SB = 250;
    private const byte Will = 251;
    private const byte Wont = 252;
    private const byte Do = 253;
    private const byte Dont = 254;
    private const byte IAC = 255;
    private const byte IsCommand = 0;
    private const byte SendCommand = 1;
    private const byte Option = 5;

    [Transition(From = typeof(ReadingOption), To = typeof(Status)), On(Option)]
    public static void Begin(ref SubNegotiation parent) => parent.Option = Option;

    [Transition(From = typeof(Status), To = typeof(StatusSend)), On(SendCommand)]
    public static void Send(ref StatusSend to) => to.Escaping = false;

    [Transition(From = typeof(Status), To = typeof(StatusIs)), On(IsCommand)]
    public static class Is
    {
        public static void Transform(ref StatusIs to) => to.Escaping = false;

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.StatusIsStartedAsync();
    }

    /// <summary>Anything but SEND or IS is malformed, and the core's IAC-SE reader discards it.</summary>
    [Transition(From = typeof(Status), To = typeof(SubNegotiating)), OnAny]
    public static void IgnoreMalformed()
    {
    }

    [Transition(From = typeof(Status), To = typeof(EndSubNegotiation)), On(IAC)]
    public static void Empty()
    {
    }

    // SEND

    [Transition(From = typeof(StatusSend)), OnAny, Run]
    public static void SendTrailing(ref StatusSend self, ReadOnlySpan<byte> run) => self.Escaping = false;

    [Transition(From = typeof(StatusSend)), On(IAC)]
    public static void SendMark(ref StatusSend self) => self.Escaping = !self.Escaping;

    [Transition(From = typeof(StatusSend), To = typeof(Idle)), On(SE)]
    public static class SendEnded
    {
        public static bool Guard(in StatusSend self) => self.Escaping;

        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.StatusSendAsync();
    }

    // IS: between pairs

    [Transition(From = typeof(StatusIs), To = typeof(StatusIsOption)), On(Will)]
    public static void IsWill(ref StatusIsOption to) => to.Verb = Will;

    [Transition(From = typeof(StatusIs), To = typeof(StatusIsOption)), On(Wont)]
    public static void IsWont(ref StatusIsOption to) => to.Verb = Wont;

    [Transition(From = typeof(StatusIs), To = typeof(StatusIsOption)), On(Do)]
    public static void IsDo(ref StatusIsOption to) => to.Verb = Do;

    [Transition(From = typeof(StatusIs), To = typeof(StatusIsOption)), On(Dont)]
    public static void IsDont(ref StatusIsOption to) => to.Verb = Dont;

    [Transition(From = typeof(StatusIs), To = typeof(StatusIsBlock)), On(SB)]
    public static void IsBlock()
    {
    }

    /// <summary>A byte that starts nothing the report defines. Skipped.</summary>
    [Transition(From = typeof(StatusIs)), OnAny]
    public static void IsSkip(ref StatusIs self) => self.Escaping = false;

    [Transition(From = typeof(StatusIs)), On(IAC)]
    public static void IsMark(ref StatusIs self) => self.Escaping = !self.Escaping;

    [Transition(From = typeof(StatusIs), To = typeof(Idle)), On(SE)]
    public static class IsEnded
    {
        public static bool Guard(in StatusIs self) => self.Escaping;

        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.StatusIsEndedAsync();
    }

    // IS: the option after a verb

    [Transition(From = typeof(StatusIsOption), To = typeof(StatusIs)), OnAny]
    public static class OptionRead
    {
        public static void Transform(ref StatusIs to) => to.Escaping = false;

        public static ValueTask CompletedAsync(TelnetCoreContext context, in StatusIsOption from, byte value) =>
            context.StatusIsOptionAsync(from.Verb, value);
    }

    [Transition(From = typeof(StatusIsOption), To = typeof(StatusIsDoubledOption)), On(IAC)]
    public static void OptionIsIac(in StatusIsOption from, ref StatusIsDoubledOption to)
    {
        to.Verb = from.Verb;
        to.Option = IAC;
    }

    [Transition(From = typeof(StatusIsOption), To = typeof(StatusIsDoubledOption)), On(SE)]
    public static void OptionIsSe(in StatusIsOption from, ref StatusIsDoubledOption to)
    {
        to.Verb = from.Verb;
        to.Option = SE;
    }

    /// <summary>The twin of a doubled IAC or SE option byte.</summary>
    [Transition(From = typeof(StatusIsDoubledOption), To = typeof(StatusIs)), OnAny]
    public static class DoubledOptionRead
    {
        public static void Transform(ref StatusIs to) => to.Escaping = false;

        public static ValueTask CompletedAsync(TelnetCoreContext context, in StatusIsDoubledOption from) =>
            context.StatusIsOptionAsync(from.Verb, from.Option);
    }

    /// <summary>
    /// A verb, then IAC, then SE: the report ended where an option was due. Nothing is reported for the verb.
    /// </summary>
    [Transition(From = typeof(StatusIsDoubledOption), To = typeof(Idle)), On(SE)]
    public static class EndedAtOption
    {
        public static bool Guard(in StatusIsDoubledOption self) => self.Option == IAC;

        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.StatusIsEndedAsync();
    }

    // IS: an SB block, skipped

    [Transition(From = typeof(StatusIsBlock)), OnAny, Run]
    public static void BlockSkip(ref StatusIsBlock self, ReadOnlySpan<byte> run)
    {
    }

    [Transition(From = typeof(StatusIsBlock), To = typeof(StatusIsBlockClosing)), On(SE)]
    public static void BlockSe()
    {
    }

    [Transition(From = typeof(StatusIsBlock), To = typeof(StatusIsBlockIac)), On(IAC)]
    public static void BlockIac()
    {
    }

    [Transition(From = typeof(StatusIsBlockIac), To = typeof(Idle)), On(SE)]
    public static class EndedInBlock
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.StatusIsEndedAsync();
    }

    [Transition(From = typeof(StatusIsBlockIac), To = typeof(StatusIsBlock)), OnAny]
    public static void BlockIacData()
    {
    }

    /// <summary>SE SE: a doubled SE among the block's parameters.</summary>
    [Transition(From = typeof(StatusIsBlockClosing), To = typeof(StatusIsBlock)), On(SE)]
    public static void BlockDoubledSe()
    {
    }

    // The block ended at the SE before this byte, which is the report's next pair or block.

    [Transition(From = typeof(StatusIsBlockClosing), To = typeof(StatusIsOption)), On(Will)]
    public static void AfterBlockWill(ref StatusIsOption to) => to.Verb = Will;

    [Transition(From = typeof(StatusIsBlockClosing), To = typeof(StatusIsOption)), On(Wont)]
    public static void AfterBlockWont(ref StatusIsOption to) => to.Verb = Wont;

    [Transition(From = typeof(StatusIsBlockClosing), To = typeof(StatusIsOption)), On(Do)]
    public static void AfterBlockDo(ref StatusIsOption to) => to.Verb = Do;

    [Transition(From = typeof(StatusIsBlockClosing), To = typeof(StatusIsOption)), On(Dont)]
    public static void AfterBlockDont(ref StatusIsOption to) => to.Verb = Dont;

    [Transition(From = typeof(StatusIsBlockClosing), To = typeof(StatusIsBlock)), On(SB)]
    public static void AfterBlockBlock()
    {
    }

    [Transition(From = typeof(StatusIsBlockClosing), To = typeof(StatusIs)), On(IAC)]
    public static void AfterBlockIac(ref StatusIs to) => to.Escaping = true;

    [Transition(From = typeof(StatusIsBlockClosing), To = typeof(StatusIs)), OnAny]
    public static void AfterBlockSkip(ref StatusIs to) => to.Escaping = false;
}
