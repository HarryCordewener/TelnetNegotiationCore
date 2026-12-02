using System;
using System.Threading.Tasks;
using TelnetNegotiationCore.Machine;
using TelnetNegotiationCore.Models;

namespace TelnetNegotiationCore.Helpers;

/// <summary>
/// The two directions of one option, each an <see cref="OptionNegotiationMachine"/> running RFC 1143's
/// Q method: a request for the state an option is already in is not answered, an answer to our own
/// request is not answered either, and a request for the opposite state made while one is outstanding
/// is queued until the peer answers.
/// </summary>
internal sealed class OptionStateTracker(byte option)
{
	private Direction _us = new(option, (byte)Trigger.WILL, (byte)Trigger.WONT);
	private Direction _him = new(option, (byte)Trigger.DO, (byte)Trigger.DONT);

	public byte Option { get; } = option;

	/// <summary>Whether this side has the option on (it sent or agreed to <c>WILL</c>).</summary>
	public bool Local => _us.IsOn;

	/// <summary>Whether the peer has the option on (it sent or agreed to <c>WILL</c>).</summary>
	public bool Remote => _him.IsOn;

	/// <summary>Answers a received verb through <paramref name="send"/>, when it is owed an answer.</summary>
	/// <param name="verb">DO, DONT, WILL or WONT.</param>
	/// <param name="honour">Whether a request to turn the option on is agreed to.</param>
	/// <returns>Whether <see cref="Local"/> or <see cref="Remote"/> changed.</returns>
	public async ValueTask<bool> ReceiveAsync(byte verb, bool honour, Func<ReadOnlyMemory<byte>, ValueTask> send)
	{
		var (local, remote) = (Local, Remote);
		var positive = honour ? OptionVerb.Agreed : OptionVerb.Refused;
		switch (verb)
		{
			case (byte)Trigger.DO:
				await _us.FireAsync(positive, send);
				break;
			case (byte)Trigger.DONT:
				await _us.FireAsync(OptionVerb.Negative, send);
				break;
			case (byte)Trigger.WILL:
				await _him.FireAsync(positive, send);
				break;
			case (byte)Trigger.WONT:
				await _him.FireAsync(OptionVerb.Negative, send);
				break;
		}

		return local != Local || remote != Remote;
	}

	/// <summary>
	/// Asks to turn this side's direction on or off. When the send throws, the request is forgotten so
	/// a later one is not skipped as already outstanding.
	/// </summary>
	public ValueTask RequestLocalAsync(bool enable, Func<ReadOnlyMemory<byte>, ValueTask> send) =>
		_us.RequestAsync(enable, send);

	/// <summary>Asks the peer to turn its direction on or off, the same way as <see cref="RequestLocalAsync"/>.</summary>
	public ValueTask RequestRemoteAsync(bool enable, Func<ReadOnlyMemory<byte>, ValueTask> send) =>
		_him.RequestAsync(enable, send);

	/// <summary>Forgets both directions, as a fresh connection would.</summary>
	public void Reset()
	{
		_us = new Direction(Option, (byte)Trigger.WILL, (byte)Trigger.WONT);
		_him = new Direction(Option, (byte)Trigger.DO, (byte)Trigger.DONT);
	}

	private sealed class Direction(byte option, byte yes, byte no)
	{
		private readonly OptionDirectionContext _context = new(option, yes, no);
		private OptionNegotiationMachine? _machine;

		public bool IsOn => _machine?.IsIn<OptionYes>() == true;

		public async ValueTask FireAsync(OptionVerb meaning, Func<ReadOnlyMemory<byte>, ValueTask> send) =>
			await (await StartedAsync(send)).FireAsync(meaning);

		public async ValueTask RequestAsync(bool enable, Func<ReadOnlyMemory<byte>, ValueTask> send)
		{
			var machine = await StartedAsync(send);
			try
			{
				if (enable) await machine.FireAsync(new EnableOption());
				else await machine.FireAsync(new DisableOption());
			}
			catch
			{
				await machine.FireAsync(new OptionRequestNotSent());
				throw;
			}
		}

		private async ValueTask<OptionNegotiationMachine> StartedAsync(Func<ReadOnlyMemory<byte>, ValueTask> send)
		{
			// Every caller passes the connection's own send, so the latest is as good as any.
			_context.Send = send;
			if (_machine is not null) return _machine;

			var machine = new OptionNegotiationMachine(_context);
			await machine.StartAsync();
			return _machine = machine;
		}
	}
}
