using System;
using System.Threading.Tasks;
using StateAlchemist;

namespace TelnetNegotiationCore.Machine;

// SEND-LOCATION (RFC 779, option 23): the client's location as text, until IAC SE.

/// <summary>Reading a SEND-LOCATION subnegotiation.</summary>
public struct SendLocation : IState<SubNegotiation>
{
    /// <summary>An IAC has been read; the next byte says whether this ends the subnegotiation.</summary>
    public bool Escaping;
}

public abstract partial class TelnetCoreContext
{
    /// <summary>A SEND-LOCATION subnegotiation began.</summary>
    public abstract ValueTask SendLocationStartedAsync();

    /// <summary>A stretch of the location's bytes arrived. Called as many times as it takes.</summary>
    public abstract ValueTask SendLocationDataAsync(ReadOnlyMemory<byte> data);

    /// <summary>The location is complete.</summary>
    public abstract ValueTask SendLocationEndedAsync();
}

[Module]
public static class SendLocationModule
{
    private const byte SE = 240;
    private const byte IAC = 255;
    private const byte Option = 23;

    [Transition(From = typeof(ReadingOption), To = typeof(SendLocation)), On(Option)]
    public static class Begin
    {
        public static void Transform(ref SubNegotiation parent) => parent.Option = Option;

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.SendLocationStartedAsync();
    }

    [Transition(From = typeof(SendLocation)), OnAny, Run]
    public static class Capture
    {
        public static void Transform(ref SendLocation self, ReadOnlySpan<byte> run) => self.Escaping = false;

        public static ValueTask CompletedAsync(TelnetCoreContext context, ReadOnlyMemory<byte> run) =>
            context.SendLocationDataAsync(run);
    }

    /// <summary>The first IAC of a pair waits to see whether it doubles into data or is followed by SE.</summary>
    [Transition(From = typeof(SendLocation)), On(IAC)]
    public static class Mark
    {
        public static void Transform(ref SendLocation self) => self.Escaping = !self.Escaping;

        public static ValueTask CompletedAsync(TelnetCoreContext context, in SendLocation self) =>
            self.Escaping ? default : context.SendLocationDataAsync(new byte[] { IAC });
    }

    [Transition(From = typeof(SendLocation), To = typeof(Idle)), On(SE)]
    public static class Ended
    {
        public static bool Guard(in SendLocation self) => self.Escaping;

        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.SendLocationEndedAsync();
    }
}
