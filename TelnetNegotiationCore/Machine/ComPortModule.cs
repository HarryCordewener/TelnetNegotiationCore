using System;
using System.Threading.Tasks;
using StateAlchemist;

namespace TelnetNegotiationCore.Machine;

// COM-PORT-OPTION (RFC 2217, option 44): a command byte, then that command's value, until IAC SE.

/// <summary>Reading a COM-PORT-OPTION command byte.</summary>
public struct ComPort : IState<SubNegotiation>
{
}

/// <summary>Reading the value that follows the command byte.</summary>
public struct ComPortData : IState<SubNegotiation>
{
    /// <summary>The command the data belongs to.</summary>
    public byte Command;

    /// <summary>An IAC has been read; the next byte says whether this ends the subnegotiation.</summary>
    public bool Escaping;
}

public abstract partial class TelnetCoreContext
{
    /// <summary>A ComPort message began with its command byte.</summary>
    public abstract ValueTask ComPortStartedAsync(byte command);

    /// <summary>A stretch of the message's data arrived. Called as many times as it takes.</summary>
    public abstract ValueTask ComPortDataAsync(ReadOnlyMemory<byte> data);

    /// <summary>The message is complete.</summary>
    public abstract ValueTask ComPortEndedAsync();
}

[Module]
public static class ComPortModule
{
    private const byte SE = 240;
    private const byte IAC = 255;
    private const byte Option = 44;

    [Transition(From = typeof(ReadingOption), To = typeof(ComPort)), On(Option)]
    public static void Begin(ref SubNegotiation parent) => parent.Option = Option;

    /// <summary>
    /// IAC before any command byte: an empty subnegotiation, or a malformed one. Either way the core's own
    /// IAC-SE reader finishes it, and nothing is delivered.
    /// </summary>
    [Transition(From = typeof(ComPort), To = typeof(EndSubNegotiation)), On(IAC)]
    public static void Empty()
    {
    }

    [Transition(From = typeof(ComPort), To = typeof(ComPortData)), OnAny]
    public static class Started
    {
        public static void Transform(ref ComPortData to, byte value)
        {
            to.Command = value;
            to.Escaping = false;
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context, in ComPortData to) => context.ComPortStartedAsync(to.Command);
    }

    [Transition(From = typeof(ComPortData)), OnAny, Run]
    public static class Capture
    {
        public static void Transform(ref ComPortData self, ReadOnlySpan<byte> run) => self.Escaping = false;

        public static ValueTask CompletedAsync(TelnetCoreContext context, ReadOnlyMemory<byte> run) =>
            context.ComPortDataAsync(run);
    }

    /// <summary>The first IAC of a pair waits to see whether it doubles into data or is followed by SE.</summary>
    [Transition(From = typeof(ComPortData)), On(IAC)]
    public static class Mark
    {
        public static void Transform(ref ComPortData self) => self.Escaping = !self.Escaping;

        public static ValueTask CompletedAsync(TelnetCoreContext context, in ComPortData self) =>
            self.Escaping ? default : context.ComPortDataAsync(new byte[] { IAC });
    }

    [Transition(From = typeof(ComPortData), To = typeof(Idle)), On(SE)]
    public static class Ended
    {
        public static bool Guard(in ComPortData self) => self.Escaping;

        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(TelnetCoreContext context) => context.ComPortEndedAsync();
    }
}
