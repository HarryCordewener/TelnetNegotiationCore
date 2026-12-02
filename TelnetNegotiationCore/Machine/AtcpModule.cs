using System;
using System.Threading.Tasks;
using StateAlchemist;

namespace TelnetNegotiationCore.Machine;

// ATCP (option 200): a message name, a space, and its value, until IAC SE. The first space is the boundary,
// so it moves the machine from the name to the value; any later space is part of the value.

/// <summary>Reading an ATCP message's name, up to the first space.</summary>
public struct AtcpName : IState<SubNegotiation>
{
    /// <summary>An IAC has been read; the next byte says whether this ends the subnegotiation.</summary>
    public bool Escaping;
}

/// <summary>Reading an ATCP message's value, everything after the first space.</summary>
public struct AtcpValue : IState<SubNegotiation>
{
    /// <summary>An IAC has been read; the next byte says whether this ends the subnegotiation.</summary>
    public bool Escaping;
}

public abstract partial class TelnetCoreContext
{
    /// <summary>An ATCP message began.</summary>
    public abstract ValueTask AtcpStartedAsync();

    /// <summary>A stretch of the message name's bytes arrived.</summary>
    public abstract ValueTask AtcpNameDataAsync(ReadOnlyMemory<byte> data);

    /// <summary>A stretch of the value's bytes arrived.</summary>
    public abstract ValueTask AtcpValueDataAsync(ReadOnlyMemory<byte> data);

    /// <summary>The message is complete.</summary>
    public abstract ValueTask AtcpEndedAsync();
}

[Module]
public static class AtcpModule
{
    private const byte SE = 240;
    private const byte IAC = 255;
    private const byte Space = (byte)' ';
    private const byte Option = 200;

    [Transition(From = typeof(ReadingOption), To = typeof(AtcpName)), On(Option)]
    public static class Begin
    {
        public static void Transform(ref SubNegotiation parent) => parent.Option = Option;

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.AtcpStartedAsync();
    }

    [Transition(From = typeof(AtcpName), To = typeof(AtcpValue)), On(Space)]
    public static void NameEnded()
    {
    }

    [Transition(From = typeof(AtcpName)), OnAny, Run]
    public static class CaptureName
    {
        public static void Transform(ref AtcpName self, ReadOnlySpan<byte> run) => self.Escaping = false;

        public static ValueTask CompletedAsync(TelnetCoreContext context, ReadOnlyMemory<byte> run) =>
            context.AtcpNameDataAsync(run);
    }

    [Transition(From = typeof(AtcpName)), On(IAC)]
    public static class MarkName
    {
        public static void Transform(ref AtcpName self) => self.Escaping = !self.Escaping;

        public static ValueTask CompletedAsync(TelnetCoreContext context, in AtcpName self) =>
            self.Escaping ? default : context.AtcpNameDataAsync(new byte[] { IAC });
    }

    [Transition(From = typeof(AtcpName), To = typeof(Idle)), On(SE)]
    public static class EndedInName
    {
        public static bool Guard(in AtcpName self) => self.Escaping;

        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.AtcpEndedAsync();
    }

    [Transition(From = typeof(AtcpValue)), OnAny, Run]
    public static class CaptureValue
    {
        public static void Transform(ref AtcpValue self, ReadOnlySpan<byte> run) => self.Escaping = false;

        public static ValueTask CompletedAsync(TelnetCoreContext context, ReadOnlyMemory<byte> run) =>
            context.AtcpValueDataAsync(run);
    }

    [Transition(From = typeof(AtcpValue)), On(IAC)]
    public static class MarkValue
    {
        public static void Transform(ref AtcpValue self) => self.Escaping = !self.Escaping;

        public static ValueTask CompletedAsync(TelnetCoreContext context, in AtcpValue self) =>
            self.Escaping ? default : context.AtcpValueDataAsync(new byte[] { IAC });
    }

    [Transition(From = typeof(AtcpValue), To = typeof(Idle)), On(SE)]
    public static class EndedInValue
    {
        public static bool Guard(in AtcpValue self) => self.Escaping;

        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.AtcpEndedAsync();
    }
}
