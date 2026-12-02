using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TelnetNegotiationCore.Builders;
using TelnetNegotiationCore.Interpreters;
using TelnetNegotiationCore.Protocols;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace TelnetNegotiationCore.UnitTests;

/// <summary>
/// The options telnetlib3 handles that this library did not: TRANSMIT-BINARY, STATUS, TIMING-MARK,
/// LOGOUT, SNDLOC, COM-PORT-OPTION, ZMP, AARDWOLF, ATCP, and LINEMODE's SLC and FORWARDMASK.
/// </summary>
public class Telnetlib3OptionTests : BaseTest
{
	private const byte IAC = 255, DONT = 254, DO = 253, WONT = 252, WILL = 251, SB = 250, SE = 240;

	private sealed class Harness : IAsyncDisposable
	{
		private readonly List<byte> _sent = [];
		private readonly List<string> _lines = [];

		public TelnetInterpreter Interpreter { get; private set; } = null!;

		public byte[] Sent { get { lock (_sent) return [.. _sent]; } }

		public List<string> Lines { get { lock (_lines) return [.. _lines]; } }

		public byte[] Initial { get; private set; } = [];

		public static async Task<Harness> StartAsync(TelnetInterpreter.TelnetMode mode, Func<TelnetInterpreterBuilder, TelnetInterpreterBuilder> configure)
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
			h.Interpreter = await configure(builder).BuildAsync();
			await h.Interpreter.WaitForProcessingAsync();
			await Task.Delay(100);
			h.Initial = h.Sent;
			h.ClearSent();
			return h;
		}

		public void ClearSent()
		{
			lock (_sent) _sent.Clear();
		}

		public async Task SendAsync(params byte[] data)
		{
			await InterpretAndWaitAsync(Interpreter, data);
			await Task.Delay(20);
		}

		public ValueTask DisposeAsync() => Interpreter.DisposeAsync();
	}

	private static Task<Harness> Server(Func<TelnetInterpreterBuilder, TelnetInterpreterBuilder> configure) =>
		Harness.StartAsync(TelnetInterpreter.TelnetMode.Server, configure);

	private static Task<Harness> Client(Func<TelnetInterpreterBuilder, TelnetInterpreterBuilder> configure) =>
		Harness.StartAsync(TelnetInterpreter.TelnetMode.Client, configure);

	private static int Count(byte[] sent, params byte[] frame)
	{
		var count = 0;
		for (var i = 0; i + frame.Length <= sent.Length; i++)
		{
			if (sent.AsSpan(i, frame.Length).SequenceEqual(frame)) count++;
		}

		return count;
	}

	private static bool Has(byte[] sent, params byte[] frame) => Count(sent, frame) > 0;

	private static string Hex(byte[] bytes) => bytes.Length == 0 ? "(nothing)" : Convert.ToHexString(bytes);

	private static byte[] Sb(byte option, params byte[] payload) => [IAC, SB, option, .. payload, IAC, SE];

	private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

	// ---------------------------------------------------------------------------------------------
	// TIMING-MARK
	// ---------------------------------------------------------------------------------------------

	[Test]
	public async Task EveryDoTimingMarkIsAnsweredWithWill()
	{
		await using var h = await Server(b => b.AddPlugin<TimingMarkProtocol>());

		await h.SendAsync(IAC, DO, 6);
		await h.SendAsync(IAC, DO, 6);

		await Assert.That(Count(h.Sent, IAC, WILL, 6)).IsEqualTo(2).Because(Hex(h.Sent));
	}

	[Test]
	[Arguments(WILL, true)]
	[Arguments(WONT, false)]
	public async Task ATimingMarkReportsItsAnswer(byte answer, bool expected)
	{
		bool? acknowledged = null;
		var plugin = new TimingMarkProtocol().OnTimingMark((_, ack) => { acknowledged = ack; return default; });
		await using var h = await Client(b => b.AddPlugin(plugin));

		await plugin.SendTimingMarkAsync();
		await Assert.That(Has(h.Sent, IAC, DO, 6)).IsTrue();
		await Assert.That(plugin.OutstandingMarks).IsEqualTo(1);

		h.ClearSent();
		await h.SendAsync(IAC, answer, 6);

		await Assert.That(acknowledged).IsEqualTo(expected);
		await Assert.That(plugin.OutstandingMarks).IsEqualTo(0);
		await Assert.That(h.Sent).IsEmpty().Because("an answer to our own DO is not answered");
	}

	[Test]
	public async Task TimingMarksBeyondTheLimitAreNotSent()
	{
		var plugin = new TimingMarkProtocol();
		await using var h = await Server(b => b.AddPlugin(plugin));

		for (var i = 0; i < TimingMarkProtocol.MaxOutstandingMarks; i++)
		{
			await Assert.That(await plugin.SendTimingMarkAsync()).IsTrue();
		}

		h.ClearSent();
		await Assert.That(await plugin.SendTimingMarkAsync()).IsFalse();
		await Assert.That(h.Sent).IsEmpty();
		await Assert.That(plugin.OutstandingMarks).IsEqualTo(TimingMarkProtocol.MaxOutstandingMarks);
	}

	[Test]
	public async Task AnUnsolicitedWillTimingMarkIsRefused()
	{
		await using var h = await Server(b => b.AddPlugin<TimingMarkProtocol>());

		await h.SendAsync(IAC, WILL, 6);

		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, DONT, 6]));
	}

	// ---------------------------------------------------------------------------------------------
	// TRANSMIT-BINARY
	// ---------------------------------------------------------------------------------------------

	[Test]
	public async Task BinaryIsAgreedPerDirectionAndOnlyOnce()
	{
		var plugin = new TransmitBinaryProtocol();
		await using var h = await Server(b => b.AddPlugin(plugin));

		await h.SendAsync(IAC, DO, 0, IAC, DO, 0);
		await Assert.That(Count(h.Sent, IAC, WILL, 0)).IsEqualTo(1).Because(Hex(h.Sent));
		await Assert.That(plugin.IsLocalBinary).IsTrue();
		await Assert.That(plugin.IsRemoteBinary).IsFalse();

		await h.SendAsync(IAC, WILL, 0);
		await Assert.That(Count(h.Sent, IAC, DO, 0)).IsEqualTo(1).Because(Hex(h.Sent));
		await Assert.That(plugin.IsRemoteBinary).IsTrue();

		h.ClearSent();
		await h.SendAsync(IAC, DONT, 0);
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, WONT, 0]));
		await Assert.That(plugin.IsLocalBinary).IsFalse();
		await Assert.That(plugin.IsRemoteBinary).IsTrue();
	}

	[Test]
	public async Task BinaryRequestedByThisSideIsNotAnsweredAgain()
	{
		var changes = new List<(bool, bool)>();
		var plugin = new TransmitBinaryProtocol().WithRequestOnConnect()
			.OnBinaryModeChanged((l, r) => { changes.Add((l, r)); return default; });
		await using var h = await Client(b => b.AddPlugin(plugin));

		await Assert.That(Has(h.Initial, IAC, WILL, 0) && Has(h.Initial, IAC, DO, 0)).IsTrue().Because(Hex(h.Initial));

		await h.SendAsync(IAC, DO, 0, IAC, WILL, 0);

		await Assert.That(h.Sent).IsEmpty().Because(Hex(h.Sent));
		await Assert.That(plugin.IsLocalBinary && plugin.IsRemoteBinary).IsTrue();
		await Assert.That(changes.Last()).IsEqualTo((true, true));
	}

	[Test]
	public async Task BinaryCanBeRefused()
	{
		await using var h = await Server(b => b.AddPlugin(new TransmitBinaryProtocol().WithAcceptRequests(false)));

		await h.SendAsync(IAC, DO, 0, IAC, WILL, 0);

		await Assert.That(Has(h.Sent, IAC, WONT, 0) && Has(h.Sent, IAC, DONT, 0)).IsTrue().Because(Hex(h.Sent));
	}

	[Test]
	public async Task EndingBinaryBeforeThePeerAgreesIsKeptAndSentAfterwards()
	{
		var plugin = new TransmitBinaryProtocol();
		await using var h = await Client(b => b.AddPlugin(plugin));

		await plugin.RequestBinaryAsync();
		await plugin.EndBinaryAsync();
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, WILL, 0, IAC, DO, 0]));

		// The peer agrees to the first request; the queued disable goes out instead of binary staying on.
		h.ClearSent();
		await h.SendAsync(IAC, DO, 0, IAC, WILL, 0);
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, WONT, 0, IAC, DONT, 0]));
		await Assert.That(plugin.IsLocalBinary || plugin.IsRemoteBinary).IsFalse();

		h.ClearSent();
		await h.SendAsync(IAC, DONT, 0, IAC, WONT, 0);
		await Assert.That(h.Sent).IsEmpty().Because(Hex(h.Sent));
	}

	[Test]
	public async Task APositiveAnswerToADisableDoesNotTurnBinaryOn()
	{
		var plugin = new TransmitBinaryProtocol();
		await using var h = await Client(b => b.AddPlugin(plugin));
		await h.SendAsync(IAC, DO, 0);
		await plugin.EndBinaryAsync();
		h.ClearSent();

		await h.SendAsync(IAC, DO, 0);

		await Assert.That(plugin.IsLocalBinary).IsFalse();
		await Assert.That(h.Sent).IsEmpty().Because(Hex(h.Sent));
	}

	[Test]
	public async Task AFailedRequestIsNotLeftOutstanding()
	{
		var tracker = new TelnetNegotiationCore.Helpers.OptionStateTracker(0);

		await Assert.That(async () => await tracker.RequestLocalAsync(true, _ => throw new InvalidOperationException()))
			.Throws<InvalidOperationException>();

		byte[] sent = null;
		await tracker.RequestLocalAsync(true, f => { sent = f.ToArray(); return default; });
		await Assert.That(Hex(sent)).IsEqualTo(Hex([IAC, WILL, 0]));
	}

	// ---------------------------------------------------------------------------------------------
	// LOGOUT
	// ---------------------------------------------------------------------------------------------

	[Test]
	[Arguments(true)]
	[Arguments(false)]
	public async Task AServerAnswersDoLogoutAsItsCallbackDecides(bool agree)
	{
		var asked = 0;
		await using var h = await Server(b => b.AddPlugin(new LogoutProtocol()
			.OnLogoutRequested(() => { asked++; return ValueTask.FromResult(agree); })));

		await h.SendAsync(IAC, DO, 18);

		await Assert.That(asked).IsEqualTo(1);
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, agree ? WILL : WONT, 18]));
	}

	[Test]
	public async Task AServerWithoutACallbackRefusesLogout()
	{
		await using var h = await Server(b => b.AddPlugin<LogoutProtocol>());

		await h.SendAsync(IAC, DO, 18);

		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, WONT, 18]));
	}

	[Test]
	public async Task AClientRequestsLogoutAndHearsTheAnswer()
	{
		bool? answered = null;
		var plugin = new LogoutProtocol().OnLogoutAnswered(a => { answered = a; return default; });
		await using var h = await Client(b => b.AddPlugin(plugin));

		await plugin.RequestLogoutAsync();
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, DO, 18]));

		h.ClearSent();
		await h.SendAsync(IAC, WILL, 18);
		await Assert.That(answered == true).IsTrue();
		await Assert.That(h.Sent).IsEmpty();
	}

	[Test]
	public async Task AClientRefusesDoLogoutAndAgreesToAnAnnouncement()
	{
		bool? answered = null;
		await using var h = await Client(b => b.AddPlugin(new LogoutProtocol().OnLogoutAnswered(a => { answered = a; return default; })));

		await h.SendAsync(IAC, DO, 18);
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, WONT, 18]));

		h.ClearSent();
		await h.SendAsync(IAC, WILL, 18);
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, DO, 18]));
		await Assert.That(answered == true).IsTrue();
	}

	[Test]
	public async Task AServerAnnouncingLogoutIsNegotiatedOnceTheClientAgrees()
	{
		var plugin = new LogoutProtocol();
		await using var h = await Server(b => b.AddPlugin(plugin));

		await plugin.AnnounceLogoutAsync();
		await h.SendAsync(IAC, DO, 18);

		await Assert.That(plugin.IsNegotiated).IsTrue();
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, WILL, 18]));
	}

	// ---------------------------------------------------------------------------------------------
	// STATUS
	// ---------------------------------------------------------------------------------------------

	[Test]
	public async Task StatusSendIsAnsweredWithTheNegotiatedOptions()
	{
		await using var h = await Server(b => b.AddPlugin<StatusProtocol>().AddPlugin<GMCPProtocol>().AddPlugin<NAWSProtocol>());

		// The server offered WILL GMCP and DO NAWS on its own.
		await h.SendAsync(IAC, DO, 201, IAC, WILL, 31, IAC, DO, 5);
		await Assert.That(Has(h.Sent, IAC, WILL, 5)).IsTrue().Because(Hex(h.Sent));

		h.ClearSent();
		await h.SendAsync(Sb(5, 1));

		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Sb(5, 0, WILL, 5, WILL, 201, DO, 31)));
	}

	[Test]
	public async Task StatusReadsANegotiationSplitAcrossWrites()
	{
		var plugin = new StatusProtocol();
		await using var h = await Server(b => b.AddPlugin(plugin));
		await h.SendAsync(IAC, DO, 1);
		await h.Interpreter.WriteToNetworkAsync(new byte[] { IAC, WILL, 1 });
		await Assert.That(plugin.CurrentOptions().Local).Contains((byte)1);

		await h.Interpreter.WriteToNetworkAsync(new byte[] { IAC, WONT });
		await h.Interpreter.WriteToNetworkAsync(new byte[] { 1 });

		await Assert.That(plugin.CurrentOptions().Local).DoesNotContain((byte)1);
	}

	[Test]
	public async Task StatusIsNotSentBeforeThisSideAgreed()
	{
		await using var h = await Server(b => b.AddPlugin<StatusProtocol>());

		await h.SendAsync(Sb(5, 1));

		await Assert.That(h.Sent).IsEmpty();
	}

	[Test]
	public async Task StatusCanBeRequestedAndRead()
	{
		StatusProtocol.StatusReport report = null;
		var plugin = new StatusProtocol().OnStatus(r => { report = r; return default; });
		await using var h = await Client(b => b.AddPlugin(plugin));

		await Assert.That(await plugin.RequestStatusAsync()).IsFalse();

		await h.SendAsync(IAC, WILL, 5);
		await Assert.That(plugin.CanRequestStatus).IsTrue();

		h.ClearSent();
		await Assert.That(await plugin.RequestStatusAsync()).IsTrue();
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Sb(5, 1)));

		// WILL ECHO, an SB block for NAWS with a doubled SE in it, DO SGA.
		await h.SendAsync(Sb(5, 0, WILL, 1, SB, 31, 0, 80, SE, SE, 0, 24, SE, DO, 3));

		await Assert.That(report).IsNotNull();
		await Assert.That(report.LocalOptions).IsEquivalentTo(new byte[] { 1 });
		await Assert.That(report.RemoteOptions).IsEquivalentTo(new byte[] { 3 });
	}

	// ---------------------------------------------------------------------------------------------
	// SNDLOC
	// ---------------------------------------------------------------------------------------------

	[Test]
	public async Task AServerAsksForAndReadsTheLocation()
	{
		string location = null;
		var plugin = new SendLocationProtocol().OnLocation(l => { location = l; return default; });
		await using var h = await Server(b => b.AddPlugin(plugin));

		await Assert.That(Has(h.Initial, IAC, DO, 23)).IsTrue().Because(Hex(h.Initial));

		await h.SendAsync([IAC, WILL, 23, .. Sb(23, Ascii("Building 4, room 12"))]);

		await Assert.That(h.Sent).IsEmpty().Because(Hex(h.Sent));
		await Assert.That(location).IsEqualTo("Building 4, room 12");
		await Assert.That(plugin.Location).IsEqualTo("Building 4, room 12");
	}

	[Test]
	public async Task AServerIgnoresALocationTheClientRefusedToSend()
	{
		var plugin = new SendLocationProtocol();
		await using var h = await Server(b => b.AddPlugin(plugin));

		await h.SendAsync([IAC, WONT, 23, .. Sb(23, Ascii("nowhere"))]);

		await Assert.That(plugin.Location).IsNull();
	}

	[Test]
	public async Task AClientSendsItsLocationOnlyWhenItHasOne()
	{
		await using (var with = await Client(b => b.AddPlugin(new SendLocationProtocol().WithLocation("home"))))
		{
			await with.SendAsync(IAC, DO, 23);
			await Assert.That(Hex(with.Sent)).IsEqualTo(Hex([IAC, WILL, 23, .. Sb(23, Ascii("home"))]));
		}

		await using var without = await Client(b => b.AddPlugin<SendLocationProtocol>());
		await without.SendAsync(IAC, DO, 23);
		await Assert.That(Hex(without.Sent)).IsEqualTo(Hex([IAC, WONT, 23]));
	}

	// ---------------------------------------------------------------------------------------------
	// ZMP
	// ---------------------------------------------------------------------------------------------

	private static byte[] Zmp(params string[] parts) => Sb(93, [.. parts.SelectMany(p => Ascii(p).Append((byte)0))]);

	[Test]
	public async Task AServerAnswersTheCoreZmpCommands()
	{
		var commands = new List<IReadOnlyList<string>>();
		var plugin = new ZMPProtocol().WithSupport("color.").OnCommand(c => { commands.Add(c); return default; });
		await using var h = await Server(b => b.AddPlugin(plugin));

		await Assert.That(Has(h.Initial, IAC, WILL, 93)).IsTrue();
		await h.SendAsync(IAC, DO, 93);
		await Assert.That(plugin.IsActive).IsTrue();

		await h.SendAsync(Zmp("zmp.check", "color.define"));
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Zmp("zmp.support", "color.define")));

		h.ClearSent();
		await h.SendAsync(Zmp("zmp.check", "nope."));
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Zmp("zmp.no-support", "nope.")));

		h.ClearSent();
		await h.SendAsync(Zmp("zmp.ping"));
		var answer = Encoding.ASCII.GetString(h.Sent);
		await Assert.That(answer).Contains("zmp.time\0");

		await h.SendAsync(Zmp("zmp.ident", "Client", "1.0", "About"));
		await Assert.That(plugin.PeerIdent).IsEquivalentTo(new[] { "Client", "1.0", "About" });

		await h.SendAsync(Sb(93, Ascii("my.cmd\0arg")));
		await Assert.That(commands.Last()).IsEquivalentTo(new[] { "my.cmd", "arg" });
	}

	[Test]
	public async Task AZmpPackageIsSupportedWhenACommandInItIs()
	{
		var zmp = new ZMPProtocol().WithSupport("color.define");

		await Assert.That(zmp.Supports("color.")).IsTrue();
		await Assert.That(zmp.Supports("color.define")).IsTrue();
		await Assert.That(zmp.Supports("color.undefine")).IsFalse();
		await Assert.That(zmp.Supports("subwindow.")).IsFalse();
	}

	[Test]
	public async Task AClientAgreesToZmpAndIdentifiesItself()
	{
		var plugin = new ZMPProtocol().WithIdent("TNC", "1.0", "Test client");
		await using var h = await Client(b => b.AddPlugin(plugin));

		await Assert.That(await plugin.SendCommandAsync("zmp.ping")).IsFalse();
		await h.SendAsync(IAC, WILL, 93);

		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, DO, 93, .. Zmp("zmp.ident", "TNC", "1.0", "Test client")]));

		h.ClearSent();
		await Assert.That(await plugin.SendCommandAsync("a.b", "c")).IsTrue();
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Zmp("a.b", "c")));
		await Assert.That(async () => await plugin.SendCommandAsync("a.b", "bad\0arg")).Throws<ArgumentException>();
	}

	// ---------------------------------------------------------------------------------------------
	// ATCP
	// ---------------------------------------------------------------------------------------------

	[Test]
	public async Task AnAtcpClientSaysHelloAndReadsMessages()
	{
		var messages = new List<(string, string)>();
		var plugin = new ATCPProtocol()
			.WithHello("TNC", "1.0", new Dictionary<string, bool> { ["composer"] = true, ["char_vitals"] = true })
			.OnMessage(m => { messages.Add(m); return default; });
		await using var h = await Client(b => b.AddPlugin(plugin));

		await h.SendAsync(IAC, WILL, 200);
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, DO, 200, .. Sb(200, Ascii("hello TNC 1.0\ncomposer 1\nchar_vitals 1"))]));

		await h.SendAsync(Sb(200, Ascii("Char.Vitals H:100/100 M:50/50")));
		await h.SendAsync(Sb(200, Ascii("Client.Compose")));

		await Assert.That(messages).IsEquivalentTo(new[] { ("Char.Vitals", "H:100/100 M:50/50"), ("Client.Compose", "") });
	}

	[Test]
	public async Task AnAtcpServerOffersAndSends()
	{
		var plugin = new ATCPProtocol();
		await using var h = await Server(b => b.AddPlugin(plugin));

		await Assert.That(Has(h.Initial, IAC, WILL, 200)).IsTrue();
		await h.SendAsync(IAC, DO, 200);
		await plugin.SendAsync("Room.Num", "1234");

		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Sb(200, Ascii("Room.Num 1234"))));
	}

	// ---------------------------------------------------------------------------------------------
	// AARDWOLF
	// ---------------------------------------------------------------------------------------------

	[Test]
	public async Task AnAardwolfClientReadsChannelsAndTogglesOptions()
	{
		var messages = new List<(byte, byte[])>();
		var plugin = new AardwolfProtocol().OnMessage((c, d) => { messages.Add((c, d)); return default; });
		await using var h = await Client(b => b.AddPlugin(plugin));

		await h.SendAsync(IAC, WILL, 102);
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, DO, 102]));

		await h.SendAsync(Sb(102, 100, 3));
		await h.SendAsync(Sb(102, 101, 1));
		await Assert.That(messages.Count).IsEqualTo(2);
		await Assert.That(messages[0].Item1).IsEqualTo(AardwolfProtocol.StatusChannel);
		await Assert.That(messages[0].Item2).IsEquivalentTo(new byte[] { 3 });
		await Assert.That(messages[1].Item1).IsEqualTo(AardwolfProtocol.TickChannel);

		h.ClearSent();
		await plugin.SetOptionAsync(101, true);
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Sb(102, 101, 1)));
	}

	// ---------------------------------------------------------------------------------------------
	// COM-PORT-OPTION
	// ---------------------------------------------------------------------------------------------

	[Test]
	public async Task AComPortServerAnswersCommands()
	{
		var seen = new List<(ComPortCommand, byte[])>();
		await using var h = await Server(b => b.AddPlugin(new ComPortProtocol()
			.WithSignature("TNC")
			.OnClientCommand((c, v) =>
			{
				seen.Add((c, v));
				return ValueTask.FromResult<byte[]>(c == ComPortCommand.Signature ? null : v);
			})));

		await h.SendAsync(IAC, WILL, 44);
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, DO, 44]));

		h.ClearSent();
		await h.SendAsync(Sb(44, 1, 0, 0, 0x25, 0x80));
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Sb(44, 101, 0, 0, 0x25, 0x80)));
		await Assert.That(ComPortProtocol.ReadBaudRate(seen[0].Item2)).IsEqualTo(9600u);

		h.ClearSent();
		await h.SendAsync(Sb(44, 0));
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Sb(44, [100, .. Ascii("TNC")])));
	}

	[Test]
	public async Task AComPortServerWithoutAHandlerRefuses()
	{
		await using var h = await Server(b => b.AddPlugin<ComPortProtocol>());

		await h.SendAsync(IAC, WILL, 44);

		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, DONT, 44]));
	}

	[Test]
	public async Task AComPortClientOffersSendsAndReadsAnswers()
	{
		var answers = new List<(ComPortCommand, byte[])>();
		var plugin = new ComPortProtocol().WithOfferOnConnect().OnServerMessage((c, v) => { answers.Add((c, v)); return default; });
		await using var h = await Client(b => b.AddPlugin(plugin));

		await Assert.That(Hex(h.Initial)).IsEqualTo(Hex([IAC, WILL, 44]));
		await h.SendAsync(IAC, DO, 44);
		await Assert.That(h.Sent).IsEmpty();

		await plugin.SetBaudRateAsync(115200);
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Sb(44, 1, 0x00, 0x01, 0xC2, 0x00)));

		await h.SendAsync(Sb(44, 101, 0x00, 0x01, 0xC2, 0x00));
		await Assert.That(answers.Single().Item1).IsEqualTo(ComPortCommand.SetBaudRate);
		await Assert.That(ComPortProtocol.ReadBaudRate(answers.Single().Item2)).IsEqualTo(115200u);
	}

	// ---------------------------------------------------------------------------------------------
	// The shared framing
	// ---------------------------------------------------------------------------------------------

	[Test]
	public async Task AnOversizedZmpMessageIsDroppedAndTheStreamStaysInSync()
	{
		var commands = 0;
		await using var h = await Server(b => b.AddPlugin(new ZMPProtocol().OnCommand(_ => { commands++; return default; })));
		await h.SendAsync(IAC, DO, 93);

		var big = Enumerable.Repeat((byte)'x', Helpers.SubnegotiationBuffer.ShortMessageMaxSize + 1).ToArray();
		await h.SendAsync([.. Sb(93, big), .. Ascii("ok\r\n")]);

		await Assert.That(commands).IsEqualTo(0);
		await Assert.That(h.Lines).IsEquivalentTo(new[] { "ok" });

		// The next command starts clean.
		await h.SendAsync(Sb(93, [.. Ascii("x.y"), 0]));
		await Assert.That(commands).IsEqualTo(1);
	}

	[Test]
	public async Task AnAtcpValueKeepsItsSpaces()
	{
		var messages = new List<(string, string)>();
		await using var h = await Client(b => b.AddPlugin(new ATCPProtocol().OnMessage(m => { messages.Add(m); return default; })));
		await h.SendAsync(IAC, WILL, 200);

		foreach (var b in Sb(200, Ascii("Room.Brief  a b c"))) await h.SendAsync(b);

		await Assert.That(messages.Single()).IsEqualTo(("Room.Brief", " a b c"));
	}

	[Test]
	public async Task AZmpCommandSplitAcrossReadsIsOneCommand()
	{
		var commands = new List<IReadOnlyList<string>>();
		await using var h = await Server(b => b.AddPlugin(new ZMPProtocol().OnCommand(c => { commands.Add(c); return default; })));
		await h.SendAsync(IAC, DO, 93);

		var frame = Sb(93, [.. Ascii("x.say"), 0, .. Ascii("hello"), 0, .. Ascii("world"), 0]);
		foreach (var b in frame) await h.SendAsync(b);

		await Assert.That(commands.Single()).IsEquivalentTo(new[] { "x.say", "hello", "world" });
	}

	[Test]
	public async Task AQueuedEnableGoesOutOnceTheDisableIsAnswered()
	{
		var tracker = new TelnetNegotiationCore.Helpers.OptionStateTracker(0);
		var sent = new List<string>();
		ValueTask Send(ReadOnlyMemory<byte> f) { sent.Add(Hex(f.ToArray())); return default; }

		await tracker.RequestLocalAsync(true, Send);
		await tracker.ReceiveAsync(DO, honour: true, Send);
		await tracker.RequestLocalAsync(false, Send);
		await tracker.RequestLocalAsync(true, Send);
		await Assert.That(sent).IsEquivalentTo(new[] { Hex([IAC, WILL, 0]), Hex([IAC, WONT, 0]) });

		// The option counts as off from the WONT on. DONT answers it; the queued WILL goes out and waits.
		await Assert.That(tracker.Local).IsFalse();
		await Assert.That(await tracker.ReceiveAsync(DONT, honour: true, Send)).IsFalse();
		await Assert.That(sent[^1]).IsEqualTo(Hex([IAC, WILL, 0]));
		await Assert.That(tracker.Local).IsFalse();

		await Assert.That(await tracker.ReceiveAsync(DO, honour: true, Send)).IsTrue();
		await Assert.That(tracker.Local).IsTrue();
		await Assert.That(sent).Count().IsEqualTo(3);
	}

	[Test]
	public async Task ADoubledIacInAFramedPayloadIsOneByte()
	{
		var messages = new List<byte[]>();
		await using var h = await Client(b => b.AddPlugin(new AardwolfProtocol().OnMessage((_, d) => { messages.Add(d); return default; })));
		await h.SendAsync(IAC, WILL, 102);

		await h.SendAsync(Sb(102, 100, IAC, IAC, 7));

		await Assert.That(messages.Single()).IsEquivalentTo(new byte[] { 255, 7 });
	}

	// ---------------------------------------------------------------------------------------------
	// LINEMODE: SLC and FORWARDMASK
	// ---------------------------------------------------------------------------------------------

	private static byte[] Slc(params byte[] triplets) => Sb(34, [3, .. triplets]);

	[Test]
	public async Task AClientSendsItsSlcTableAfterAgreeingToLineMode()
	{
		await using var h = await Client(b => b.AddPlugin<LineModeProtocol>());

		await h.SendAsync(IAC, DO, 34);

		var sent = h.Sent;
		await Assert.That(Hex(sent[..3])).IsEqualTo(Hex([IAC, WILL, 34]));
		await Assert.That(Hex(sent[3..7])).IsEqualTo(Hex([IAC, SB, 34, 3]));
		// Eighteen functions, three bytes each, then IAC SE.
		await Assert.That(sent.Length).IsEqualTo(3 + 4 + 18 * 3 + 2);
		await Assert.That(Has(sent, 3, 2 | 0x40 | 0x20, 0x03)).IsTrue().Because("IP is ^C, flushing both ways");
	}

	[Test]
	public async Task SlcTripletsAreAgreedRefusedOrLeftAlone()
	{
		IReadOnlyDictionary<SlcFunction, SlcEntry> changed = null;
		var plugin = new LineModeProtocol()
			.WithSlc(SlcFunction.EraseLine, 0x15, SlcLevel.CantChange)
			.OnSlcChanged(t => { changed = t; return default; });
		await using var h = await Server(b => b.AddPlugin(plugin));
		await h.SendAsync(IAC, WILL, 34);
		h.ClearSent();

		// IP as it already is: nothing to say.
		await h.SendAsync(Slc(3, 2 | 0x40 | 0x20, 0x03));
		await Assert.That(h.Sent).IsEmpty().Because(Hex(h.Sent));

		// EC as backspace: agreed, with ACK.
		await h.SendAsync(Slc(10, 2, 0x08));
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Slc(10, 2 | 0x80, 0x08)));
		await Assert.That(plugin.SlcTable[SlcFunction.EraseCharacter].Value).IsEqualTo((byte)0x08);
		await Assert.That(changed).IsNotNull();

		// EL cannot change here: refused with this side's own entry.
		h.ClearSent();
		await h.SendAsync(Slc(11, 2, 0x18));
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Slc(11, 1, 0x15)));

		// A function past the table: not supported.
		h.ClearSent();
		await h.SendAsync(Slc(40, 2, 0x01));
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Slc(40, 0, 0)));

		// An ACK of something never proposed that matches: silent.
		h.ClearSent();
		await h.SendAsync(Slc(10, 2 | 0x80, 0x08));
		await Assert.That(h.Sent).IsEmpty();
	}

	[Test]
	public async Task TwoFixedSlcValuesThatDifferEndInNoSupport()
	{
		var plugin = new LineModeProtocol().WithSlc(SlcFunction.EraseCharacter, 0x7F, SlcLevel.CantChange);
		await using var h = await Server(b => b.AddPlugin(plugin));
		await h.SendAsync(IAC, WILL, 34);
		h.ClearSent();

		await h.SendAsync(Slc(10, 1, 0x08));
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Slc(10, 0, 0)));

		h.ClearSent();
		await h.SendAsync(Slc(10, 0 | 0x80, 0));
		await Assert.That(h.Sent).IsEmpty().Because(Hex(h.Sent));
		await Assert.That(plugin.SlcTable[SlcFunction.EraseCharacter].Level).IsEqualTo(SlcLevel.NoSupport);
	}

	[Test]
	[Arguments(true, (byte)0x7F)]
	[Arguments(false, (byte)0x08)]
	public async Task CrossedSlcAcknowledgmentsSettleOnTheClientsValue(bool server, byte expected)
	{
		var plugin = new LineModeProtocol();
		await using var h = server ? await Server(b => b.AddPlugin(plugin)) : await Client(b => b.AddPlugin(plugin));
		await h.SendAsync(IAC, server ? WILL : DO, 34);

		// This side holds 0x7F; the peer's proposal of 0x08 crossed ours and comes back acknowledged.
		await h.SendAsync(Slc(10, 2 | 0x80, 0x08));

		await Assert.That(plugin.SlcTable[SlcFunction.EraseCharacter].Value).IsEqualTo(expected);
	}

	[Test]
	public async Task TheForwardMaskIsForgottenWhenLineModeEnds()
	{
		byte[] last = [1];
		var plugin = new LineModeProtocol().OnForwardMaskChanged(m => { last = m; return default; });
		await using var h = await Client(b => b.AddPlugin(plugin));
		await h.SendAsync(IAC, DO, 34);
		await h.SendAsync(Sb(34, DO, 2, 0x00, 0x24));
		await Assert.That(plugin.IsForwardCharacter(0x0A)).IsTrue();

		await h.SendAsync(IAC, DONT, 34);

		await Assert.That(plugin.ForwardMask).IsNull();
		await Assert.That(last).IsNull();
	}

	[Test]
	public async Task SlcDefaultResetsTheTableAndSendsIt()
	{
		var plugin = new LineModeProtocol();
		await using var h = await Server(b => b.AddPlugin(plugin));
		await h.SendAsync(IAC, WILL, 34);
		await h.SendAsync(Slc(10, 2, 0x08));
		h.ClearSent();

		await h.SendAsync(Slc(0, 3, 0));

		await Assert.That(plugin.SlcTable[SlcFunction.EraseCharacter].Value).IsEqualTo((byte)0x7F);
		await Assert.That(h.Sent.Length).IsEqualTo(4 + 18 * 3 + 2);
	}

	[Test]
	public async Task AnSlcValueOf255IsDoubledOnTheWire()
	{
		await using var h = await Server(b => b.AddPlugin<LineModeProtocol>());
		await h.SendAsync(IAC, WILL, 34);
		h.ClearSent();

		await h.SendAsync([IAC, SB, 34, 3, 10, 2, IAC, IAC, IAC, SE]);

		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex([IAC, SB, 34, 3, 10, 2 | 0x80, IAC, IAC, IAC, SE]));
	}

	[Test]
	public async Task AServerSetsAForwardMaskOnceTheClientAgrees()
	{
		var plugin = new LineModeProtocol();
		await using var h = await Server(b => b.AddPlugin(plugin));
		await h.SendAsync(IAC, WILL, 34);
		h.ClearSent();

		byte[] mask = [0x00, 0x24];
		await plugin.RequestForwardMaskAsync(mask);
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Sb(34, DO, 2, 0x00, 0x24)));

		h.ClearSent();
		await h.SendAsync(Sb(34, WILL, 2));
		await Assert.That(h.Sent).IsEmpty();
	}

	[Test]
	public async Task AClientAgreesToAForwardMaskAndReadsIt()
	{
		var plugin = new LineModeProtocol();
		await using var h = await Client(b => b.AddPlugin(plugin));
		await h.SendAsync(IAC, DO, 34);
		h.ClearSent();

		// Bits for 0x0A (LF) and 0x0D (CR): byte 1, bits 0x20 and 0x04.
		await h.SendAsync(Sb(34, DO, 2, 0x00, 0x24));
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Sb(34, WILL, 2)));
		await Assert.That(plugin.IsForwardCharacter(0x0A)).IsTrue();
		await Assert.That(plugin.IsForwardCharacter(0x0D)).IsTrue();
		await Assert.That(plugin.IsForwardCharacter((byte)'a')).IsFalse();

		h.ClearSent();
		await h.SendAsync(Sb(34, DONT, 2));
		await Assert.That(plugin.ForwardMask).IsNull();
		await Assert.That(Hex(h.Sent)).IsEqualTo(Hex(Sb(34, WONT, 2)));
	}
}
