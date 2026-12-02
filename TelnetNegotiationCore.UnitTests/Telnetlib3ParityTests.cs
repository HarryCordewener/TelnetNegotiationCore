using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TelnetNegotiationCore.Builders;
using TelnetNegotiationCore.Functional;
using TelnetNegotiationCore.Interpreters;
using TelnetNegotiationCore.Models;
using TelnetNegotiationCore.Protocols;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace TelnetNegotiationCore.UnitTests;

/// <summary>
/// Cases taken from telnetlib3's test suite (github.com/jquast/telnetlib3, <c>telnetlib3/tests</c>),
/// restated as bytes on the wire so they apply here. Each test names the telnetlib3 test it mirrors.
/// </summary>
/// <remarks>
/// Only the protocol behaviour is carried over. telnetlib3's tests of its asyncio API, shells,
/// codecs, fingerprinting and TLS have no counterpart in this library.
/// </remarks>
public class Telnetlib3ParityTests : BaseTest
{
	private const byte IAC = 255, DONT = 254, DO = 253, WONT = 252, WILL = 251, SB = 250, SE = 240;
	private const byte NOP = 241, DM = 242, BRK = 243, IP = 244, AO = 245, AYT = 246, EC = 247, EL = 248, GA = 249;
	private const byte TTYPE = 24, NAWS = 31, UNKNOWN_OPTION = 99;

	private sealed class Harness : IAsyncDisposable
	{
		private readonly List<byte> _sent = [];
		private readonly List<string> _lines = [];

		public TelnetInterpreter Interpreter { get; private set; } = null!;

		public byte[] Sent { get { lock (_sent) return [.. _sent]; } }

		public List<string> Lines { get { lock (_lines) return [.. _lines]; } }

		public static async Task<Harness> StartAsync(
			TelnetInterpreter.TelnetMode mode,
			Func<TelnetInterpreterBuilder, TelnetInterpreterBuilder> configure = null)
		{
			var h = new Harness();
			var builder = new TelnetInterpreterBuilder()
				.UseMode(mode)
				.UseLogger(silentLogger)
				.OnSubmit((bytes, encoding, _) =>
				{
					lock (h._lines) h._lines.Add(encoding.GetString(bytes));
					return ValueTask.CompletedTask;
				})
				.OnNegotiation(frame =>
				{
					lock (h._sent) h._sent.AddRange(frame.ToArray());
					return ValueTask.CompletedTask;
				});
			h.Interpreter = await (configure?.Invoke(builder) ?? builder).BuildAsync();
			await h.Interpreter.WaitForProcessingAsync();
			await Task.Delay(100);
			h.ClearSent();
			return h;
		}

		public void ClearSent()
		{
			lock (_sent) _sent.Clear();
		}

		public async Task SendAsync(params byte[] data) => await InterpretAndWaitAsync(Interpreter, data);

		public ValueTask DisposeAsync() => Interpreter.DisposeAsync();
	}

	private static int Count(byte[] sent, params byte[] frame)
	{
		var count = 0;
		for (var i = 0; i + frame.Length <= sent.Length; i++)
		{
			if (sent.AsSpan(i, frame.Length).SequenceEqual(frame)) count++;
		}
		return count;
	}

	private static string Hex(byte[] bytes) => bytes.Length == 0 ? "(nothing)" : Convert.ToHexString(bytes);

	private static byte[] Text(string s) => Encoding.ASCII.GetBytes(s);

	// ---------------------------------------------------------------------------------------------
	// test_writer.py
	// ---------------------------------------------------------------------------------------------

	/// <summary>
	/// test_legal_2byte_iac: a two-byte command is out of band and leaves the line it interrupts intact.
	/// </summary>
	[Test]
	[Arguments(NOP)]
	[Arguments(DM)]
	[Arguments(BRK)]
	[Arguments(IP)]
	[Arguments(AO)]
	[Arguments(AYT)]
	[Arguments(GA)]
	public async Task TwoByteCommandInsideALineIsNotData(byte command)
	{
		await using var h = await Harness.StartAsync(TelnetInterpreter.TelnetMode.Server);

		await h.SendAsync([.. Text("ab"), IAC, command, .. Text("c\r\n")]);

		await Assert.That(h.Lines).IsEquivalentTo(new[] { "abc" });
	}

	/// <summary>
	/// test_sb_overflow_discarded: a subnegotiation larger than any bound is dropped and the stream
	/// stays in sync after its <c>IAC SE</c>.
	/// </summary>
	[Test]
	public async Task OversizedSubnegotiationForAnUnknownOptionKeepsTheStreamInSync()
	{
		await using var h = await Harness.StartAsync(TelnetInterpreter.TelnetMode.Server);

		var payload = new byte[(1 << 20) + 16];
		payload.AsSpan().Fill((byte)'g');
		await h.SendAsync([IAC, SB, UNKNOWN_OPTION, .. payload, IAC, IAC, IAC, SE, .. Text("z\r\n")]);

		await Assert.That(h.Lines).IsEquivalentTo(new[] { "z" });
	}

	/// <summary>test_sb_overflow_discarded, for an option that buffers its payload.</summary>
	[Test]
	public async Task OversizedGmcpMessageIsDroppedAndTheStreamStaysInSync()
	{
		var gmcp = new List<string>();
		var tooLarge = 0;
		await using var h = await Harness.StartAsync(TelnetInterpreter.TelnetMode.Server, b => b
			.AddPlugin(new GMCPProtocol()
				.OnGMCPMessage(m => { gmcp.Add(m.Package); return default; })
				.OnGMCPMessageTooLarge(_ => { tooLarge++; return default; })));
		await h.SendAsync(IAC, DO, (byte)Trigger.GMCP);

		var payload = new byte[(1 << 20) + 16];
		payload.AsSpan().Fill((byte)'g');
		await h.SendAsync([IAC, SB, (byte)Trigger.GMCP, .. Text("Big.Package "), .. payload, IAC, SE, .. Text("z\r\n")]);

		await Assert.That(gmcp).IsEmpty();
		await Assert.That(tooLarge).IsEqualTo(1);
		await Assert.That(h.Lines).IsEquivalentTo(new[] { "z" });
	}

	/// <summary>
	/// test_iac_do_twice_replies_once: a repeated <c>DO</c> for an enabled option is not answered
	/// again. The server's own <c>WILL</c> offer counts as the one answer.
	/// </summary>
	[Test]
	public async Task RepeatedDoIsAnsweredOnce()
	{
		var sent = new List<byte>();
		await using var server = await new TelnetInterpreterBuilder()
			.UseMode(TelnetInterpreter.TelnetMode.Server)
			.UseLogger(silentLogger)
			.OnSubmit(NoOpSubmitCallback)
			.OnNegotiation(f => { lock (sent) sent.AddRange(f.ToArray()); return default; })
			.AddPlugin<GMCPProtocol>()
			.BuildAsync();

		await InterpretAndWaitAsync(server, [IAC, DO, (byte)Trigger.GMCP, IAC, DO, (byte)Trigger.GMCP, IAC, DO, (byte)Trigger.GMCP]);
		await Task.Delay(100);

		byte[] all;
		lock (sent) all = [.. sent];
		await Assert.That(Count(all, IAC, WILL, (byte)Trigger.GMCP)).IsEqualTo(1).Because(Hex(all));
	}

	/// <summary>test_iac_dont_dont: <c>DONT</c> for an option that is already off gets no answer.</summary>
	[Test]
	public async Task DontForADisabledOptionIsNotAnswered()
	{
		await using var h = await Harness.StartAsync(TelnetInterpreter.TelnetMode.Server);

		await h.SendAsync(IAC, DONT, UNKNOWN_OPTION, IAC, DONT, UNKNOWN_OPTION);

		await Assert.That(h.Sent).IsEmpty().Because(Hex(h.Sent));
	}

	/// <summary>test_unhandled_do_sends_wont, and its <c>WILL</c> counterpart.</summary>
	[Test]
	[Arguments(TelnetInterpreter.TelnetMode.Server)]
	[Arguments(TelnetInterpreter.TelnetMode.Client)]
	public async Task UnhandledOptionsAreRefused(TelnetInterpreter.TelnetMode mode)
	{
		await using var h = await Harness.StartAsync(mode);

		await h.SendAsync(IAC, DO, UNKNOWN_OPTION);
		await PollUntilAsync(() => h.Sent.Length >= 3, 400);
		await Assert.That(Count(h.Sent, IAC, WONT, UNKNOWN_OPTION)).IsEqualTo(1).Because(Hex(h.Sent));

		h.ClearSent();
		await h.SendAsync(IAC, WILL, UNKNOWN_OPTION);
		await PollUntilAsync(() => h.Sent.Length >= 3, 400);
		await Assert.That(Count(h.Sent, IAC, DONT, UNKNOWN_OPTION)).IsEqualTo(1).Because(Hex(h.Sent));
	}

	/// <summary>
	/// test_handle_will_then_do_unsupported_sends_both_dont_and_wont: both directions of an
	/// unsupported option are refused independently.
	/// </summary>
	[Test]
	public async Task WillThenDoForAnUnsupportedOptionRefusesBothDirections()
	{
		await using var h = await Harness.StartAsync(TelnetInterpreter.TelnetMode.Server);

		await h.SendAsync(IAC, WILL, UNKNOWN_OPTION, IAC, DO, UNKNOWN_OPTION);
		await PollUntilAsync(() => h.Sent.Length >= 6, 400);

		await Assert.That(Count(h.Sent, IAC, DONT, UNKNOWN_OPTION)).IsEqualTo(1).Because(Hex(h.Sent));
		await Assert.That(Count(h.Sent, IAC, WONT, UNKNOWN_OPTION)).IsEqualTo(1).Because(Hex(h.Sent));
	}

	/// <summary>test_telnet_client_and_server_escape_iac_binary: <c>IAC IAC</c> in data is one 0xFF byte.</summary>
	[Test]
	public async Task EscapedIacInDataIsOneByte()
	{
		var received = new List<byte[]>();
		await using var interpreter = await new TelnetInterpreterBuilder()
			.UseMode(TelnetInterpreter.TelnetMode.Server)
			.UseLogger(silentLogger)
			.OnSubmit((bytes, _, _) => { received.Add(bytes); return default; })
			.OnNegotiation(_ => default)
			.BuildAsync();

		await InterpretAndWaitAsync(interpreter, [(byte)'a', IAC, IAC, (byte)'b', (byte)'\r', (byte)'\n']);

		await Assert.That(received.Count).IsEqualTo(1);
		await Assert.That(received[0].SequenceEqual(new byte[] { (byte)'a', 0xFF, (byte)'b' })).IsTrue()
			.Because(Hex(received[0]));
	}

	// ---------------------------------------------------------------------------------------------
	// test_naws.py
	// ---------------------------------------------------------------------------------------------

	/// <summary>test_telnet_client_send_naws_65534: 65535 by 0 arrives escaped and decodes exactly.</summary>
	[Test]
	public async Task NawsBoundaryValuesDecode()
	{
		(int Height, int Width)? size = null;
		await using var h = await Harness.StartAsync(TelnetInterpreter.TelnetMode.Server, b => b
			.AddPlugin(new NAWSProtocol().OnNAWS((height, width) => { size = (height, width); return default; })));

		await h.SendAsync(IAC, WILL, NAWS);
		await h.SendAsync(IAC, SB, NAWS, 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00, IAC, SE);

		await Assert.That(size).IsEqualTo((0, 65535));
	}

	/// <summary>
	/// test_naws_without_will: telnetlib3 accepts a NAWS report from a client that never sent
	/// <c>WILL NAWS</c>.
	/// </summary>
	[Test]
	public async Task NawsReportWithoutWillIsAccepted()
	{
		(int Height, int Width)? size = null;
		await using var h = await Harness.StartAsync(TelnetInterpreter.TelnetMode.Server, b => b
			.AddPlugin(new NAWSProtocol().OnNAWS((height, width) => { size = (height, width); return default; })));

		await h.SendAsync(IAC, SB, NAWS, 0, 132, 0, 43, IAC, SE);

		await Assert.That(size).IsEqualTo((43, 132));
	}

	// ---------------------------------------------------------------------------------------------
	// test_ttype.py
	// ---------------------------------------------------------------------------------------------

	private static byte[] TtypeIs(string name) => [IAC, SB, TTYPE, 0, .. Text(name), IAC, SE];

	/// <summary>
	/// test_telnet_server_on_ttype_variants: an empty report is not taken as a terminal type, and
	/// (as in telnetlib3's on_ttype) ends the cycle rather than being answered with another SEND.
	/// </summary>
	[Test]
	public async Task EmptyTerminalTypeReportIsIgnored()
	{
		var plugin = new TerminalTypeProtocol();
		await using var h = await Harness.StartAsync(TelnetInterpreter.TelnetMode.Server, b => b.AddPlugin(plugin));

		await h.SendAsync(IAC, WILL, TTYPE);
		await h.SendAsync(TtypeIs("ALPHA"));
		h.ClearSent();
		await h.SendAsync(TtypeIs(""));
		await Assert.That(h.Sent).IsEmpty().Because(Hex(h.Sent));
		await h.SendAsync(TtypeIs("BETA"));

		await Assert.That(plugin.TerminalTypes).IsEquivalentTo(new[] { "ALPHA", "BETA" });
		await Assert.That(plugin.CurrentTerminalType).IsEqualTo("BETA");
	}

	/// <summary>
	/// test_telnet_server_on_ttype_beyond_max: a client that never repeats itself does not keep the
	/// server asking forever.
	/// </summary>
	[Test]
	public async Task ServerStopsAskingAClientThatNeverRepeats()
	{
		var plugin = new TerminalTypeProtocol();
		await using var h = await Harness.StartAsync(TelnetInterpreter.TelnetMode.Server, b => b.AddPlugin(plugin));
		byte[] send = [IAC, SB, TTYPE, 1, IAC, SE];

		await h.SendAsync(IAC, WILL, TTYPE);
		var requests = 0;
		for (var n = 0; n < 200; n++)
		{
			var before = Count(h.Sent, send);
			await h.SendAsync(TtypeIs($"TERM{n}"));
			if (Count(h.Sent, send) == before) break;
			requests++;
		}

		await Assert.That(requests).IsLessThanOrEqualTo(plugin.MaxTerminalTypes)
			.Because("the request loop has to end");
		await Assert.That(plugin.TerminalTypes.Count).IsEqualTo(plugin.MaxTerminalTypes);
		await Assert.That(plugin.CurrentTerminalType).IsEqualTo($"TERM{plugin.MaxTerminalTypes - 1}");
	}

	/// <summary>The cap is the application's to raise for a client with a longer list.</summary>
	[Test]
	public async Task TheTerminalTypeCapIsConfigurable()
	{
		var plugin = new TerminalTypeProtocol().WithMaxTerminalTypes(40);
		await using var h = await Harness.StartAsync(TelnetInterpreter.TelnetMode.Server, b => b.AddPlugin(plugin));

		await h.SendAsync(IAC, WILL, TTYPE);
		for (var n = 0; n < 50; n++) await h.SendAsync(TtypeIs($"TERM{n}"));

		await Assert.That(plugin.TerminalTypes.Count).IsEqualTo(40);
		await Assert.That(() => new TerminalTypeProtocol().WithMaxTerminalTypes(0)).Throws<ArgumentOutOfRangeException>();
	}

	// ---------------------------------------------------------------------------------------------
	// test_mud.py: MSDP decoding
	// ---------------------------------------------------------------------------------------------

	private const byte MSDP_VAR = 1, MSDP_VAL = 2, MSDP_TABLE_OPEN = 3, MSDP_TABLE_CLOSE = 4, MSDP_ARRAY_OPEN = 5, MSDP_ARRAY_CLOSE = 6;

	private static string MsdpJson(params byte[] payload) => MSDPLibrary.ScanToJson(payload, Encoding.ASCII);

	/// <summary>test_msdp_simple, test_msdp_multiple, test_msdp_empty_value.</summary>
	[Test]
	public async Task MsdpScalars()
	{
		await Assert.That(MsdpJson([MSDP_VAR, .. Text("FOO"), MSDP_VAL, .. Text("bar")])).IsEqualTo("""{"FOO":"bar"}""");
		await Assert.That(MsdpJson([MSDP_VAR, .. Text("A"), MSDP_VAL, .. Text("1"), MSDP_VAR, .. Text("B"), MSDP_VAL, .. Text("2")]))
			.IsEqualTo("""{"A":"1","B":"2"}""");
		await Assert.That(MsdpJson([MSDP_VAR, .. Text("KEY"), MSDP_VAL])).IsEqualTo("""{"KEY":""}""");
	}

	/// <summary>test_msdp_nested_table, test_msdp_array, test_msdp_mixed.</summary>
	[Test]
	public async Task MsdpTablesAndArrays()
	{
		await Assert.That(MsdpJson([
				MSDP_VAR, .. Text("ROOM"), MSDP_VAL, MSDP_TABLE_OPEN,
				MSDP_VAR, .. Text("NAME"), MSDP_VAL, .. Text("Inn"),
				MSDP_VAR, .. Text("EXITS"), MSDP_VAL, .. Text("north,south"),
				MSDP_TABLE_CLOSE]))
			.IsEqualTo("""{"ROOM":{"EXITS":"north,south","NAME":"Inn"}}""");

		await Assert.That(MsdpJson([
				MSDP_VAR, .. Text("LIST"), MSDP_VAL, MSDP_ARRAY_OPEN,
				MSDP_VAL, .. Text("a"), MSDP_VAL, .. Text("b"), MSDP_VAL, .. Text("c"),
				MSDP_ARRAY_CLOSE]))
			.IsEqualTo("""{"LIST":["a","b","c"]}""");
	}

	/// <summary>test_msdp_array_terminator_preserved: a variable after an array is still read.</summary>
	[Test]
	public async Task MsdpVariableAfterAnArrayIsRead()
	{
		await Assert.That(MsdpJson([
				MSDP_VAR, .. Text("a"), MSDP_VAL, MSDP_ARRAY_OPEN, MSDP_VAL, MSDP_ARRAY_CLOSE,
				MSDP_VAR, .. Text("b"), MSDP_VAL, .. Text("x")]))
			.IsEqualTo("""{"a":[""],"b":"x"}""");
	}

	/// <summary>
	/// test_msdp_empty_value, followed by another variable: the empty value does not swallow it.
	/// </summary>
	[Test]
	public async Task MsdpEmptyValueBeforeAnotherVariable()
	{
		await Assert.That(MsdpJson([MSDP_VAR, .. Text("A"), MSDP_VAL, MSDP_VAR, .. Text("B"), MSDP_VAL, .. Text("x")]))
			.IsEqualTo("""{"A":"","B":"x"}""");
		await Assert.That(MsdpJson([
				MSDP_VAR, .. Text("T"), MSDP_VAL, MSDP_TABLE_OPEN, MSDP_VAR, .. Text("K"), MSDP_VAL, MSDP_TABLE_CLOSE,
				MSDP_VAR, .. Text("B"), MSDP_VAL, .. Text("x")]))
			.IsEqualTo("""{"B":"x","T":{"K":""}}""");
	}

	/// <summary>test_msdp_nesting_limit / test_msdp_array_nesting_limit: deep nesting is rejected, not a stack overflow.</summary>
	[Test]
	public async Task MsdpDeepNestingIsRejected()
	{
		var deep = new List<byte>();
		for (var i = 0; i < 10_000; i++) deep.AddRange([MSDP_VAR, (byte)'k', MSDP_VAL, MSDP_TABLE_OPEN]);
		for (var i = 0; i < 10_000; i++) deep.Add(MSDP_TABLE_CLOSE);

		await Assert.That(() => MSDPLibrary.ScanToJson(deep, Encoding.ASCII)).Throws<InvalidDataException>();
	}

	/// <summary>test_gmcp_nesting_limit, at the wire: deeply nested JSON neither crashes nor desyncs the stream.</summary>
	[Test]
	public async Task GmcpDeeplyNestedJsonDoesNotBreakTheConnection()
	{
		await using var h = await Harness.StartAsync(TelnetInterpreter.TelnetMode.Server, b => b
			.AddPlugin(new GMCPProtocol().OnGMCPMessage(_ => default)));
		await h.SendAsync(IAC, DO, (byte)Trigger.GMCP);

		var json = new string('[', 10_000) + new string(']', 10_000);
		await h.SendAsync([IAC, SB, (byte)Trigger.GMCP, .. Text("pkg " + json), IAC, SE, .. Text("z\r\n")]);

		await Assert.That(h.Lines).IsEquivalentTo(new[] { "z" });
	}
}
