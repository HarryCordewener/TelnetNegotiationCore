using System;
using System.Threading.Tasks;
using StateAlchemist;

namespace TelnetNegotiationCore.Machine;

// ZMP (option 93): a command and its arguments, each a string ended by NUL, until IAC SE. The NUL is the
// structure, so it is a transition of its own; the strings' bytes stream to the context between them.

/// <summary>Reading a ZMP command: strings and the NULs that end them.</summary>
public struct Zmp : IState<SubNegotiation>
{
    /// <summary>An IAC has been read; the next byte says whether this ends the subnegotiation.</summary>
    public bool Escaping;
}

public abstract partial class TelnetCoreContext
{
    /// <summary>A ZMP command began.</summary>
    public abstract ValueTask ZmpStartedAsync();

    /// <summary>A stretch of the current string's bytes arrived. Called as many times as it takes.</summary>
    public abstract ValueTask ZmpDataAsync(ReadOnlyMemory<byte> data);

    /// <summary>A NUL ended the current string.</summary>
    public abstract ValueTask ZmpStringEndedAsync();

    /// <summary>The command is complete.</summary>
    public abstract ValueTask ZmpEndedAsync();
}

[Module]
public static class ZmpModule
{
    private const byte SE = 240;
    private const byte IAC = 255;
    private const byte Nul = 0;
    private const byte Option = 93;

    [Transition(From = typeof(ReadingOption), To = typeof(Zmp)), On(Option)]
    public static class Begin
    {
        public static void Transform(ref SubNegotiation parent) => parent.Option = Option;

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.ZmpStartedAsync();
    }

    [Transition(From = typeof(Zmp)), On(Nul)]
    public static class StringEnded
    {
        public static void Transform(ref Zmp self) => self.Escaping = false;

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.ZmpStringEndedAsync();
    }

    [Transition(From = typeof(Zmp)), OnAny, Run]
    public static class Capture
    {
        public static void Transform(ref Zmp self, ReadOnlySpan<byte> run) => self.Escaping = false;

        public static ValueTask CompletedAsync(TelnetCoreContext context, ReadOnlyMemory<byte> run) =>
            context.ZmpDataAsync(run);
    }

    /// <summary>The first IAC of a pair waits to see whether it doubles into data or is followed by SE.</summary>
    [Transition(From = typeof(Zmp)), On(IAC)]
    public static class Mark
    {
        public static void Transform(ref Zmp self) => self.Escaping = !self.Escaping;

        public static ValueTask CompletedAsync(TelnetCoreContext context, in Zmp self) =>
            self.Escaping ? default : context.ZmpDataAsync(new byte[] { IAC });
    }

    [Transition(From = typeof(Zmp), To = typeof(Idle)), On(SE)]
    public static class Ended
    {
        public static bool Guard(in Zmp self) => self.Escaping;

        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.ZmpEndedAsync();
    }
}
