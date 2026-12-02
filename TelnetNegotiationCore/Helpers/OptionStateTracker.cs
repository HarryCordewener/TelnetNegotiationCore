using System;
using System.Threading.Tasks;
using TelnetNegotiationCore.Models;

namespace TelnetNegotiationCore.Helpers;

/// <summary>
/// The two directions of one option, negotiated by RFC 1143's Q method: a request for the state an
/// option is already in is not answered, an answer to our own request is not answered either, and a
/// request for the opposite state made while one is outstanding is queued until the peer answers.
/// </summary>
internal sealed class OptionStateTracker(byte option)
{
	private const byte IAC = (byte)Trigger.IAC;

	private enum Q : byte { No, Yes, WantNo, WantYes }

	private Q _us;
	private Q _him;
	private bool _usOpposite;
	private bool _himOpposite;

	public byte Option { get; } = option;

	/// <summary>Whether this side has the option on (it sent or agreed to <c>WILL</c>).</summary>
	public bool Local => _us == Q.Yes;

	/// <summary>Whether the peer has the option on (it sent or agreed to <c>WILL</c>).</summary>
	public bool Remote => _him == Q.Yes;

	/// <summary>
	/// What a received verb is owed, and whether it changed <see cref="Local"/> or <see cref="Remote"/>.
	/// </summary>
	/// <param name="verb">DO, DONT, WILL or WONT.</param>
	/// <param name="honour">Whether a request to turn the option on is agreed to.</param>
	/// <returns>The frame to send in reply, or null when none is owed.</returns>
	public byte[]? Receive(byte verb, bool honour, out bool changed)
	{
		var (local, remote) = (Local, Remote);
		var reply = verb switch
		{
			(byte)Trigger.DO => ReceivePositive(ref _us, ref _usOpposite, honour, (byte)Trigger.WILL, (byte)Trigger.WONT),
			(byte)Trigger.DONT => ReceiveNegative(ref _us, ref _usOpposite, (byte)Trigger.WILL, (byte)Trigger.WONT),
			(byte)Trigger.WILL => ReceivePositive(ref _him, ref _himOpposite, honour, (byte)Trigger.DO, (byte)Trigger.DONT),
			(byte)Trigger.WONT => ReceiveNegative(ref _him, ref _himOpposite, (byte)Trigger.DO, (byte)Trigger.DONT),
			_ => null,
		};
		changed = local != Local || remote != Remote;
		return reply;
	}

	// RFC 1143 section 7: receiving WILL (or DO, for our side).
	private byte[]? ReceivePositive(ref Q state, ref bool opposite, bool honour, byte yes, byte no)
	{
		switch (state)
		{
			case Q.No:
				if (!honour) return Frame(no);
				state = Q.Yes;
				return Frame(yes);

			case Q.WantNo when opposite:
				state = Q.Yes;
				opposite = false;
				return null;

			case Q.WantNo:
				// The peer answered our disable with an enable; RFC 1143 counts that an error and stays off.
				state = Q.No;
				return null;

			case Q.WantYes when opposite:
				state = Q.WantNo;
				opposite = false;
				return Frame(no);

			case Q.WantYes:
				state = Q.Yes;
				return null;

			default:
				return null;
		}
	}

	// RFC 1143 section 7: receiving WONT (or DONT, for our side).
	private byte[]? ReceiveNegative(ref Q state, ref bool opposite, byte yes, byte no)
	{
		switch (state)
		{
			case Q.Yes:
				state = Q.No;
				return Frame(no);

			case Q.WantNo when opposite:
				state = Q.WantYes;
				opposite = false;
				return Frame(yes);

			case Q.WantNo:
			case Q.WantYes:
				state = Q.No;
				opposite = false;
				return null;

			default:
				return null;
		}
	}

	/// <summary>Asks to turn this side's direction on or off. Null when nothing needs sending.</summary>
	public byte[]? RequestLocal(bool enable) =>
		Request(ref _us, ref _usOpposite, enable, (byte)Trigger.WILL, (byte)Trigger.WONT);

	/// <summary>Asks the peer to turn its direction on or off. Null when nothing needs sending.</summary>
	public byte[]? RequestRemote(bool enable) =>
		Request(ref _him, ref _himOpposite, enable, (byte)Trigger.DO, (byte)Trigger.DONT);

	/// <summary>
	/// <see cref="RequestLocal"/>, sent through <paramref name="send"/>. When the send throws, the
	/// request is forgotten so a later one is not skipped as already outstanding.
	/// </summary>
	public ValueTask RequestLocalAsync(bool enable, Func<ReadOnlyMemory<byte>, ValueTask> send) =>
		SendRequestAsync(true, enable, send);

	/// <summary><see cref="RequestRemote"/>, sent the same way as <see cref="RequestLocalAsync"/>.</summary>
	public ValueTask RequestRemoteAsync(bool enable, Func<ReadOnlyMemory<byte>, ValueTask> send) =>
		SendRequestAsync(false, enable, send);

	private async ValueTask SendRequestAsync(bool local, bool enable, Func<ReadOnlyMemory<byte>, ValueTask> send)
	{
		var (state, opposite) = local ? (_us, _usOpposite) : (_him, _himOpposite);
		var frame = local ? RequestLocal(enable) : RequestRemote(enable);
		if (frame is null) return;

		try
		{
			await send(frame);
		}
		catch
		{
			if (local) (_us, _usOpposite) = (state, opposite);
			else (_him, _himOpposite) = (state, opposite);
			throw;
		}
	}

	// RFC 1143 section 7: the user asking for the option on or off.
	private byte[]? Request(ref Q state, ref bool opposite, bool enable, byte yes, byte no)
	{
		switch (state)
		{
			case Q.No when enable:
				state = Q.WantYes;
				return Frame(yes);

			case Q.Yes when !enable:
				state = Q.WantNo;
				return Frame(no);

			case Q.WantNo:
				// Outstanding disable: queue an enable for when it is answered, or cancel a queued one.
				opposite = enable;
				return null;

			case Q.WantYes:
				opposite = !enable;
				return null;

			default:
				return null;
		}
	}

	private byte[] Frame(byte verb) => [IAC, verb, Option];

	/// <summary>Forgets both directions, as a fresh connection would.</summary>
	public void Reset()
	{
		_us = _him = Q.No;
		_usOpposite = _himOpposite = false;
	}
}
