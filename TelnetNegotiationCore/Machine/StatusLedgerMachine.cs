using System;
using System.Threading.Tasks;
using StateAlchemist;

namespace TelnetNegotiationCore.Machine;

// STATUS (RFC 859) reports what this side last sent for each option, so its own writes are read back as
// telnet: text and subnegotiations are skipped, and each IAC WILL/WONT/DO/DONT <option> is recorded. A
// write can end in the middle of a command, so the machine carries on with the next write where it left.

/// <summary>Reading this side's outbound stream for the STATUS ledger.</summary>
public struct StatusLedgerScan : IRootState;

/// <summary>Text between commands.</summary>
[Initial]
public struct StatusLedgerData : IState<StatusLedgerScan>;

/// <summary>An IAC was written; the next byte says which command.</summary>
public struct StatusLedgerIac : IState<StatusLedgerScan>;

/// <summary>A negotiation verb was written; the next byte is its option.</summary>
public struct StatusLedgerVerb : IState<StatusLedgerScan>
{
    /// <summary>WILL, WONT, DO or DONT.</summary>
    public byte Verb;
}

/// <summary>Inside a subnegotiation, skipped up to its IAC SE.</summary>
public struct StatusLedgerSubnegotiation : IState<StatusLedgerScan>;

/// <summary>An IAC inside a subnegotiation; SE ends it, anything else is more of it.</summary>
public struct StatusLedgerSubnegotiationIac : IState<StatusLedgerScan>;

/// <summary>Where the STATUS ledger hears of each verb this side sent.</summary>
public sealed class StatusLedgerContext
{
    internal Action<byte, byte>? Sent { get; set; }

    internal ValueTask SentAsync(byte verb, byte option)
    {
        Sent?.Invoke(verb, option);
        return default;
    }
}

[Module]
public static class StatusLedgerModule
{
    private const byte SE = 240;
    private const byte SB = 250;
    private const byte WILL = 251;
    private const byte WONT = 252;
    private const byte DO = 253;
    private const byte DONT = 254;
    private const byte IAC = 255;

    [Transition(From = typeof(StatusLedgerData)), OnAny, Run]
    public static void Text(ref StatusLedgerData self, ReadOnlySpan<byte> run)
    {
    }

    [Transition(From = typeof(StatusLedgerData), To = typeof(StatusLedgerIac)), On(IAC)]
    public static void Command()
    {
    }

    [Transition(From = typeof(StatusLedgerIac), To = typeof(StatusLedgerVerb)), On(WILL)]
    public static void Will(ref StatusLedgerVerb to) => to.Verb = WILL;

    [Transition(From = typeof(StatusLedgerIac), To = typeof(StatusLedgerVerb)), On(WONT)]
    public static void Wont(ref StatusLedgerVerb to) => to.Verb = WONT;

    [Transition(From = typeof(StatusLedgerIac), To = typeof(StatusLedgerVerb)), On(DO)]
    public static void Do(ref StatusLedgerVerb to) => to.Verb = DO;

    [Transition(From = typeof(StatusLedgerIac), To = typeof(StatusLedgerVerb)), On(DONT)]
    public static void Dont(ref StatusLedgerVerb to) => to.Verb = DONT;

    [Transition(From = typeof(StatusLedgerIac), To = typeof(StatusLedgerSubnegotiation)), On(SB)]
    public static void Subnegotiation()
    {
    }

    /// <summary>IAC IAC, or a two-byte command such as GA.</summary>
    [Transition(From = typeof(StatusLedgerIac), To = typeof(StatusLedgerData)), OnAny]
    public static void OtherCommand()
    {
    }

    [Transition(From = typeof(StatusLedgerVerb), To = typeof(StatusLedgerData)), OnAny]
    public static class Negotiated
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(StatusLedgerContext context, in StatusLedgerVerb from, byte value) =>
            context.SentAsync(from.Verb, value);
    }

    [Transition(From = typeof(StatusLedgerSubnegotiation)), OnAny, Run]
    public static void SubnegotiationData(ref StatusLedgerSubnegotiation self, ReadOnlySpan<byte> run)
    {
    }

    [Transition(From = typeof(StatusLedgerSubnegotiation), To = typeof(StatusLedgerSubnegotiationIac)), On(IAC)]
    public static void SubnegotiationMark()
    {
    }

    [Transition(From = typeof(StatusLedgerSubnegotiationIac), To = typeof(StatusLedgerData)), On(SE)]
    public static void SubnegotiationEnded()
    {
    }

    [Transition(From = typeof(StatusLedgerSubnegotiationIac), To = typeof(StatusLedgerSubnegotiation)), OnAny]
    public static void SubnegotiationContinues()
    {
    }
}

/// <summary>Reads this side's writes for the verbs the STATUS ledger records.</summary>
[Machine(Root = typeof(StatusLedgerScan), Value = typeof(byte), Context = typeof(StatusLedgerContext))]
[Include(typeof(StatusLedgerModule))]
public sealed partial class StatusLedgerMachine;
