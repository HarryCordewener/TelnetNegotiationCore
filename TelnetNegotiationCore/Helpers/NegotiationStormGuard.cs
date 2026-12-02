using System;
using System.Diagnostics;
using System.Threading;

namespace TelnetNegotiationCore.Helpers;

/// <summary>
/// Counts the peer's <c>WILL</c>, <c>WONT</c>, <c>DO</c> and <c>DONT</c> in a fixed window, and says when the
/// count has gone past what any real client or server sends.
/// </summary>
/// <remarks>
/// <para>
/// RFC 1143 answers every refused request, and a request for an option this side does not know is refused
/// every time it is made. So a peer can make this side write three bytes for every three it sends, for as long
/// as it likes. Past the threshold the interpreter stops answering negotiation until the window ends.
/// </para>
/// <para>
/// Only touched from the interpreter's processing loop, which handles one command at a time, so the counts
/// need no lock. <see cref="Suppressed"/> is read from anywhere, and is written with an interlocked add.
/// </para>
/// </remarks>
internal sealed class NegotiationStormGuard
{
	private readonly int _threshold;
	private readonly long _windowTicks;
	private readonly Func<long> _clock;
	private long _windowStart;
	private int _count;
	private long _suppressed;
	private bool _started;

	/// <param name="threshold">Commands allowed in one window before answers stop.</param>
	/// <param name="window">How long one window lasts.</param>
	/// <param name="clock">
	/// The time, in <see cref="Stopwatch"/> ticks. Tests pass their own; the default is
	/// <see cref="Stopwatch.GetTimestamp"/>.
	/// </param>
	public NegotiationStormGuard(int threshold, TimeSpan window, Func<long>? clock = null)
	{
		_threshold = threshold;
		_windowTicks = (long)(window.Ticks * (double)Stopwatch.Frequency / TimeSpan.TicksPerSecond);
		_clock = clock ?? Stopwatch.GetTimestamp;
	}

	public int Threshold => _threshold;

	/// <summary>How many answers have been held back, over the life of the connection.</summary>
	public long Suppressed => Interlocked.Read(ref _suppressed);

	/// <summary>
	/// Counts one inbound command. True when it is past the threshold for the current window, and so should
	/// not be answered.
	/// </summary>
	/// <param name="stormBegan">True only for the first command past the threshold in a window.</param>
	public bool NoteInbound(out bool stormBegan)
	{
		var now = _clock();
		if (!_started || now - _windowStart >= _windowTicks)
		{
			_started = true;
			_windowStart = now;
			_count = 0;
		}

		// Saturates rather than wraps: a window long enough to see two billion commands is still a storm.
		if (_count < int.MaxValue) _count++;

		stormBegan = _count == _threshold + 1;
		return _count > _threshold;
	}

	public void NoteSuppressed() => Interlocked.Increment(ref _suppressed);

	/// <summary>
	/// Whether a write is a bare negotiation answer: <c>IAC</c>, one of the four verbs, and an option byte.
	/// </summary>
	public static bool IsNegotiationAnswer(ReadOnlySpan<byte> data) =>
		data.Length == 3
		&& data[0] == 255
		&& data[1] is >= 251 and <= 254;
}
