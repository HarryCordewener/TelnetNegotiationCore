using System;
using System.Threading.Tasks;
using StateAlchemist;

namespace TelnetNegotiationCore.Machine;

// RFC 1143's Q method for one direction of one option: this side's WILL/WONT (answered by DO/DONT), or
// the peer's (answered by WILL/WONT). The opposite bit of the RFC is spelled out as its own states,
// WantNoOpposite and WantYesOpposite, so every case of section 7 is a transition.
//
// The machine is fed what a received verb means once the plugin has decided whether to honour it, and
// the user's requests as events. Replies go out through the context.

/// <summary>One direction of one option.</summary>
public struct OptionDirection : IRootState;

/// <summary>The option is off and nothing is outstanding.</summary>
[Initial]
public struct OptionNo : IState<OptionDirection>;

/// <summary>The option is on.</summary>
public struct OptionYes : IState<OptionDirection>;

/// <summary>This side asked for off and waits for the answer.</summary>
public struct OptionWantNo : IState<OptionDirection>;

/// <summary>This side asked for off, then for on again; on goes out once off is answered.</summary>
public struct OptionWantNoOpposite : IState<OptionDirection>;

/// <summary>This side asked for on and waits for the answer.</summary>
public struct OptionWantYes : IState<OptionDirection>;

/// <summary>This side asked for on, then for off again; off goes out once on is answered.</summary>
public struct OptionWantYesOpposite : IState<OptionDirection>;

/// <summary>The user asks for the option on.</summary>
public readonly struct EnableOption : IEvent;

/// <summary>The user asks for the option off.</summary>
public readonly struct DisableOption : IEvent;

/// <summary>The request just made could not be sent, so it is not outstanding.</summary>
public readonly struct OptionRequestNotSent : IEvent;

/// <summary>What a received verb means for one direction, once the plugin has decided whether to honour it.</summary>
public enum OptionVerb : byte
{
    /// <summary>WONT, or DONT for this side's direction.</summary>
    Negative,

    /// <summary>WILL, or DO for this side's direction, that this side refuses.</summary>
    Refused,

    /// <summary>WILL, or DO for this side's direction, that this side agrees to.</summary>
    Agreed,
}

/// <summary>Sends the verbs of one direction.</summary>
public sealed class OptionDirectionContext(byte option, byte yes, byte no)
{
    private const byte IAC = 255;

    internal Func<ReadOnlyMemory<byte>, ValueTask>? Send { get; set; }

    internal ValueTask SendYesAsync() => Send!(new[] { IAC, yes, option });

    internal ValueTask SendNoAsync() => Send!(new[] { IAC, no, option });
}

[Module]
public static class OptionNegotiationModule
{
    private const OptionVerb Negative = OptionVerb.Negative;
    private const OptionVerb Refused = OptionVerb.Refused;
    private const OptionVerb Agreed = OptionVerb.Agreed;

    // NO

    [Transition(From = typeof(OptionNo), To = typeof(OptionYes)), On(Agreed)]
    public static class Accept
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(OptionDirectionContext context) => context.SendYesAsync();
    }

    [Transition(From = typeof(OptionNo)), On(Refused)]
    public static class Refuse
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(OptionDirectionContext context) => context.SendNoAsync();
    }

    /// <summary>Already off: not answered.</summary>
    [Transition(From = typeof(OptionNo)), On(Negative)]
    public static void AlreadyNo()
    {
    }

    [Transition(From = typeof(OptionNo), To = typeof(OptionWantYes)), OnEvent(typeof(EnableOption))]
    public static class AskYes
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(OptionDirectionContext context) => context.SendYesAsync();
    }

    // YES

    [Transition(From = typeof(OptionYes), To = typeof(OptionNo)), On(Negative)]
    public static class Disabled
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(OptionDirectionContext context) => context.SendNoAsync();
    }

    /// <summary>Already on: not answered.</summary>
    [Transition(From = typeof(OptionYes)), On(Agreed)]
    public static void AlreadyYesAgreed()
    {
    }

    [Transition(From = typeof(OptionYes)), On(Refused)]
    public static void AlreadyYesRefused()
    {
    }

    [Transition(From = typeof(OptionYes), To = typeof(OptionWantNo)), OnEvent(typeof(DisableOption))]
    public static class AskNo
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(OptionDirectionContext context) => context.SendNoAsync();
    }

    // WANTNO

    [Transition(From = typeof(OptionWantNo), To = typeof(OptionNo)), On(Negative)]
    public static void WantNoAnswered()
    {
    }

    /// <summary>The peer answered off with on. RFC 1143 counts that an error and leaves the option off.</summary>
    [Transition(From = typeof(OptionWantNo), To = typeof(OptionNo)), On(Agreed)]
    public static void WantNoContradictedAgreed()
    {
    }

    [Transition(From = typeof(OptionWantNo), To = typeof(OptionNo)), On(Refused)]
    public static void WantNoContradictedRefused()
    {
    }

    [Transition(From = typeof(OptionWantNo), To = typeof(OptionWantNoOpposite)), OnEvent(typeof(EnableOption))]
    public static void QueueYes()
    {
    }

    [Transition(From = typeof(OptionWantNo), To = typeof(OptionYes)), OnEvent(typeof(OptionRequestNotSent))]
    public static void NoNotSent()
    {
    }

    // WANTNO, OPPOSITE

    [Transition(From = typeof(OptionWantNoOpposite), To = typeof(OptionWantYes)), On(Negative)]
    public static class SendQueuedYes
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(OptionDirectionContext context) => context.SendYesAsync();
    }

    [Transition(From = typeof(OptionWantNoOpposite), To = typeof(OptionYes)), On(Agreed)]
    public static void WantNoOppositeContradictedAgreed()
    {
    }

    [Transition(From = typeof(OptionWantNoOpposite), To = typeof(OptionYes)), On(Refused)]
    public static void WantNoOppositeContradictedRefused()
    {
    }

    [Transition(From = typeof(OptionWantNoOpposite), To = typeof(OptionWantNo)), OnEvent(typeof(DisableOption))]
    public static void CancelQueuedYes()
    {
    }

    // WANTYES

    [Transition(From = typeof(OptionWantYes), To = typeof(OptionNo)), On(Negative)]
    public static void WantYesRefused()
    {
    }

    [Transition(From = typeof(OptionWantYes), To = typeof(OptionYes)), On(Agreed)]
    public static void WantYesAnsweredAgreed()
    {
    }

    // The peer's WILL answers our DO whether or not we would now honour a fresh one.
    [Transition(From = typeof(OptionWantYes), To = typeof(OptionYes)), On(Refused)]
    public static void WantYesAnsweredRefused()
    {
    }

    [Transition(From = typeof(OptionWantYes), To = typeof(OptionWantYesOpposite)), OnEvent(typeof(DisableOption))]
    public static void QueueNo()
    {
    }

    [Transition(From = typeof(OptionWantYes), To = typeof(OptionNo)), OnEvent(typeof(OptionRequestNotSent))]
    public static void YesNotSent()
    {
    }

    // WANTYES, OPPOSITE

    [Transition(From = typeof(OptionWantYesOpposite), To = typeof(OptionNo)), On(Negative)]
    public static void WantYesOppositeRefused()
    {
    }

    [Transition(From = typeof(OptionWantYesOpposite), To = typeof(OptionWantNo)), On(Agreed)]
    public static class SendQueuedNoAgreed
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(OptionDirectionContext context) => context.SendNoAsync();
    }

    [Transition(From = typeof(OptionWantYesOpposite), To = typeof(OptionWantNo)), On(Refused)]
    public static class SendQueuedNoRefused
    {
        public static void Transform()
        {
        }

        public static ValueTask CompletedAsync(OptionDirectionContext context) => context.SendNoAsync();
    }

    [Transition(From = typeof(OptionWantYesOpposite), To = typeof(OptionWantYes)), OnEvent(typeof(EnableOption))]
    public static void CancelQueuedNo()
    {
    }
}

/// <summary>
/// RFC 1143 for one direction of one option. A request for the state the option is already in, or about
/// to be in, has no transition and is ignored.
/// </summary>
[Machine(Root = typeof(OptionDirection), Value = typeof(OptionVerb), Context = typeof(OptionDirectionContext), Concurrency = Concurrency.Serialized, Unhandled = Unhandled.Ignore)]
[Include(typeof(OptionNegotiationModule))]
public sealed partial class OptionNegotiationMachine;
