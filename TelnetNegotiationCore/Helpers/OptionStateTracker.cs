using TelnetNegotiationCore.Models;

namespace TelnetNegotiationCore.Helpers;

/// <summary>
/// The two directions of one option, and what each received verb is owed, after RFC 1143's rules: a
/// request for the state an option is already in is not answered, an answer to our own request is not
/// answered either, and only a request that changes the state gets a reply.
/// </summary>
/// <remarks>
/// A simplification of RFC 1143's Q method that keeps its guarantee against negotiation loops but not
/// its queue: asking for the opposite state while a request is outstanding is not remembered.
/// </remarks>
internal sealed class OptionStateTracker(byte option)
{
	private const byte IAC = (byte)Trigger.IAC;

	public byte Option { get; } = option;

	/// <summary>Whether this side has the option on (it sent or agreed to <c>WILL</c>).</summary>
	public bool Local { get; private set; }

	/// <summary>Whether the peer has the option on (it sent or agreed to <c>WILL</c>).</summary>
	public bool Remote { get; private set; }

	private bool _localPending;
	private bool _remotePending;

	/// <summary>
	/// What a received verb is owed, and whether it changed <see cref="Local"/> or <see cref="Remote"/>.
	/// </summary>
	/// <param name="verb">DO, DONT, WILL or WONT.</param>
	/// <param name="honour">Whether a request to turn the option on is agreed to.</param>
	/// <returns>The frame to send in reply, or null when none is owed.</returns>
	public byte[]? Receive(byte verb, bool honour, out bool changed)
	{
		changed = false;
		switch (verb)
		{
			case (byte)Trigger.DO:
				if (Local)
				{
					_localPending = false;
					return null;
				}

				if (_localPending)
				{
					_localPending = false;
					Local = changed = true;
					return null;
				}

				if (!honour)
				{
					return [IAC, (byte)Trigger.WONT, Option];
				}

				Local = changed = true;
				return [IAC, (byte)Trigger.WILL, Option];

			case (byte)Trigger.DONT:
				var wasPending = _localPending;
				_localPending = false;
				if (!Local)
				{
					return null;
				}

				Local = false;
				changed = true;
				return wasPending ? null : [IAC, (byte)Trigger.WONT, Option];

			case (byte)Trigger.WILL:
				if (Remote)
				{
					_remotePending = false;
					return null;
				}

				if (_remotePending)
				{
					_remotePending = false;
					Remote = changed = true;
					return null;
				}

				if (!honour)
				{
					return [IAC, (byte)Trigger.DONT, Option];
				}

				Remote = changed = true;
				return [IAC, (byte)Trigger.DO, Option];

			case (byte)Trigger.WONT:
				var wasRemotePending = _remotePending;
				_remotePending = false;
				if (!Remote)
				{
					return null;
				}

				Remote = false;
				changed = true;
				return wasRemotePending ? null : [IAC, (byte)Trigger.DONT, Option];
		}

		return null;
	}

	/// <summary>Asks to turn this side's direction on or off. Null when nothing needs sending.</summary>
	public byte[]? RequestLocal(bool enable)
	{
		if (enable == Local || _localPending)
		{
			return null;
		}

		if (enable)
		{
			_localPending = true;
			return [IAC, (byte)Trigger.WILL, Option];
		}

		// Turning off needs no agreement: RFC 854 lets either side refuse at any time.
		Local = false;
		_localPending = true;
		return [IAC, (byte)Trigger.WONT, Option];
	}

	/// <summary>Asks the peer to turn its direction on or off. Null when nothing needs sending.</summary>
	public byte[]? RequestRemote(bool enable)
	{
		if (enable == Remote || _remotePending)
		{
			return null;
		}

		if (enable)
		{
			_remotePending = true;
			return [IAC, (byte)Trigger.DO, Option];
		}

		Remote = false;
		_remotePending = true;
		return [IAC, (byte)Trigger.DONT, Option];
	}

	/// <summary>Forgets both directions, as a fresh connection would.</summary>
	public void Reset()
	{
		Local = Remote = _localPending = _remotePending = false;
	}
}
