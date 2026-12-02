using System;
using System.Threading.Tasks;
using StateAlchemist;

namespace TelnetNegotiationCore.Machine;

// Aardwolf's option 102: a channel byte, then that channel's data, until IAC SE.

/// <summary>Reading an Aardwolf message's channel byte.</summary>
public struct Aardwolf : IState<SubNegotiation>
{
}

/// <summary>Reading the data that follows the channel byte.</summary>
public struct AardwolfData : IState<SubNegotiation>
{
    /// <summary>The channel the data belongs to.</summary>
    public byte Channel;

    /// <summary>An IAC has been read; the next byte says whether this ends the subnegotiation.</summary>
    public bool Escaping;
}

public abstract partial class TelnetCoreContext
{
    /// <summary>A Aardwolf message began with its channel byte.</summary>
    public abstract ValueTask AardwolfStartedAsync(byte channel);

    /// <summary>A stretch of the message's data arrived. Called as many times as it takes.</summary>
    public abstract ValueTask AardwolfDataAsync(ReadOnlyMemory<byte> data);

    /// <summary>The message is complete.</summary>
    public abstract ValueTask AardwolfEndedAsync();
}

[Module]
public static class AardwolfModule
{
    private const byte SE = 240;
    private const byte IAC = 255;
    private const byte Option = 102;

    [Transition(From = typeof(ReadingOption), To = typeof(Aardwolf)), On(Option)]
    public static void Begin(ref SubNegotiation parent) => parent.Option = Option;

    /// <summary>
    /// IAC before any channel byte: an empty subnegotiation, or a malformed one. Either way the core's own
    /// IAC-SE reader finishes it, and nothing is delivered.
    /// </summary>
    [Transition(From = typeof(Aardwolf), To = typeof(EndSubNegotiation)), On(IAC)]
    public static void Empty()
    {
    }

    [Transition(From = typeof(Aardwolf), To = typeof(AardwolfData)), OnAny]
    public static class Started
    {
        public static void Transform(ref AardwolfData to, byte value)
        {
            to.Channel = value;
            to.Escaping = false;
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context, in AardwolfData to) => context.AardwolfStartedAsync(to.Channel);
    }

    [Transition(From = typeof(AardwolfData)), OnAny, Run]
    public static class Capture
    {
        public static void Transform(ref AardwolfData self, ReadOnlySpan<byte> run) => self.Escaping = false;

        public static ValueTask CompletedAsync(TelnetCoreContext context, ReadOnlyMemory<byte> run) =>
            context.AardwolfDataAsync(run);
    }

    /// <summary>The first IAC of a pair waits to see whether it doubles into data or is followed by SE.</summary>
    [Transition(From = typeof(AardwolfData)), On(IAC)]
    public static class Mark
    {
        public static void Transform(ref AardwolfData self) => self.Escaping = !self.Escaping;

        public static ValueTask CompletedAsync(TelnetCoreContext context, in AardwolfData self) =>
            self.Escaping ? default : context.AardwolfDataAsync(new byte[] { IAC });
    }

    [Transition(From = typeof(AardwolfData), To = typeof(Idle)), On(SE)]
    public static class Ended
    {
        public static bool Guard(in AardwolfData self) => self.Escaping;

        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.AardwolfEndedAsync();
    }
}
