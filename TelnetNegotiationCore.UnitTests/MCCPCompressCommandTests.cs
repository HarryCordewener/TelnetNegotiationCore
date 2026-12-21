using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TUnit.Core;
using TelnetNegotiationCore.Builders;
using TelnetNegotiationCore.Interpreters;
using TelnetNegotiationCore.Models;
using TelnetNegotiationCore.Protocols;

namespace TelnetNegotiationCore.UnitTests;

public class MCCPCompressCommandTests : BaseTest
{
	private static readonly byte[] s_doMccp2 = [(byte)Trigger.IAC, (byte)Trigger.DO, (byte)Trigger.MCCP2];
	private static readonly byte[] s_willMccp2 = [(byte)Trigger.IAC, (byte)Trigger.WILL, (byte)Trigger.MCCP2];

	private sealed record Server(TelnetInterpreter Interpreter, MCCPProtocol Mccp, List<string> Submitted, List<byte[]> Wire)
	{
		public byte[] Output()
		{
			lock (Wire) return Wire.SelectMany(w => w).ToArray();
		}
	}

	private Task<Server> BuildServerAsync(bool withCommand) =>
		BuildServerAsync(withCommand ? m => m.WithCompressCommand() : _ => { });

	private async Task<Server> BuildServerAsync(System.Action<MCCPProtocol> configure)
	{
		var submitted = new List<string>();
		var wire = new List<byte[]>();
		var mccp = new MCCPProtocol();
		configure(mccp);

		var server = await BuildAndWaitAsync(new TelnetInterpreterBuilder()
			.UseMode(TelnetInterpreter.TelnetMode.Server)
			.UseLogger(logger)
			.OnSubmit((data, encoding, _) =>
			{
				lock (submitted) submitted.Add(encoding.GetString(data));
				return ValueTask.CompletedTask;
			})
			.OnNegotiation(data =>
			{
				lock (wire) wire.Add(data.ToArray());
				return ValueTask.CompletedTask;
			})
			.AddPlugin(mccp));

		lock (wire) wire.Clear();
		return new Server(server, mccp, submitted, wire);
	}

	private static Task SendLineAsync(Server server, string line) =>
		InterpretAndWaitAsync(server.Interpreter, Encoding.ASCII.GetBytes(line + "\r\n"));

	[Test]
	public async Task OffThenOnRestartsTheStreamAndAClientReadsAllOfIt()
	{
		var server = await BuildServerAsync(withCommand: true);
		await InterpretAndWaitAsync(server.Interpreter, s_doMccp2);
		await server.Interpreter.WriteToNetworkAsync(Encoding.ASCII.GetBytes("one\n"));

		await SendLineAsync(server, "compress off");
		await Assert.That(server.Mccp.IsMCCP2Enabled).IsFalse();
		await server.Interpreter.WriteToNetworkAsync(Encoding.ASCII.GetBytes("two\n"));

		await SendLineAsync(server, "compress on");
		await Assert.That(server.Mccp.IsMCCP2Enabled).IsTrue();
		await server.Interpreter.WriteToNetworkAsync(Encoding.ASCII.GetBytes("three\n"));

		await Assert.That(server.Submitted).IsEmpty();

		var received = new List<string>();
		var client = await BuildAndWaitAsync(new TelnetInterpreterBuilder()
			.UseMode(TelnetInterpreter.TelnetMode.Client)
			.UseLogger(logger)
			.OnSubmit((data, encoding, _) =>
			{
				lock (received) received.Add(encoding.GetString(data));
				return ValueTask.CompletedTask;
			})
			.OnNegotiation(_ => ValueTask.CompletedTask)
			.AddPlugin<MCCPProtocol>());

		await InterpretAndWaitAsync(client, s_willMccp2);
		await InterpretAndWaitAsync(client, server.Output());
		await PollUntilAsync(() => { lock (received) return received.Count >= 3; });

		await Assert.That(received).IsEquivalentTo(new[] { "one", "two", "three" });

		await client.DisposeAsync();
		await server.Interpreter.DisposeAsync();
	}

	[Test]
	public async Task ABareCompressTogglesAndTheCommandIgnoresCaseAndSpacing()
	{
		var server = await BuildServerAsync(withCommand: true);
		await InterpretAndWaitAsync(server.Interpreter, s_doMccp2);

		await SendLineAsync(server, "compress");
		await Assert.That(server.Mccp.IsMCCP2Enabled).IsFalse();
		await SendLineAsync(server, "  COMPRESS  ");
		await Assert.That(server.Mccp.IsMCCP2Enabled).IsTrue();
		await SendLineAsync(server, "Compress   Off");
		await Assert.That(server.Mccp.IsMCCP2Enabled).IsFalse();

		await Assert.That(server.Submitted).IsEmpty();

		await server.Interpreter.DisposeAsync();
	}

	[Test]
	[Arguments("compress sideways")]
	[Arguments("compress on now")]
	[Arguments("compression")]
	[Arguments("say compress off")]
	public async Task OtherLinesReachTheApplication(string line)
	{
		var server = await BuildServerAsync(withCommand: true);
		await InterpretAndWaitAsync(server.Interpreter, s_doMccp2);

		await SendLineAsync(server, line);

		await Assert.That(server.Submitted).IsEquivalentTo(new[] { line });
		await Assert.That(server.Mccp.IsMCCP2Enabled).IsTrue();

		await server.Interpreter.DisposeAsync();
	}

	[Test]
	public async Task BeforeTheClientAgreesToMCCP2TheLineReachesTheApplication()
	{
		var server = await BuildServerAsync(withCommand: true);

		await SendLineAsync(server, "compress on");

		await Assert.That(server.Submitted).IsEquivalentTo(new[] { "compress on" });
		await Assert.That(server.Mccp.IsMCCP2Enabled).IsFalse();

		await server.Interpreter.DisposeAsync();
	}

	[Test]
	public async Task WithoutTheOptInTheLinesReachTheApplicationAndCompressionStaysOn()
	{
		var server = await BuildServerAsync(withCommand: false);
		await InterpretAndWaitAsync(server.Interpreter, s_doMccp2);

		await SendLineAsync(server, "compress off");
		await SendLineAsync(server, "compress on");

		await Assert.That(server.Submitted).IsEquivalentTo(new[] { "compress off", "compress on" });
		await Assert.That(server.Mccp.IsMCCP2Enabled).IsTrue();

		await server.Interpreter.DisposeAsync();
	}

	[Test]
	public async Task TheCommandIsTakenOnlyWhileTheFunctionSaysItIsActive()
	{
		var loggedIn = false;
		var server = await BuildServerAsync(m => m.WithCompressCommand(() => !loggedIn));
		await InterpretAndWaitAsync(server.Interpreter, s_doMccp2);

		await SendLineAsync(server, "compress off");
		await SendLineAsync(server, "compress on");
		await Assert.That(server.Submitted).IsEmpty();
		await Assert.That(server.Mccp.IsMCCP2Enabled).IsTrue();

		loggedIn = true;
		await SendLineAsync(server, "compress off");

		await Assert.That(server.Submitted).IsEquivalentTo(new[] { "compress off" });
		await Assert.That(server.Mccp.IsMCCP2Enabled).IsTrue();

		await server.Interpreter.DisposeAsync();
	}

	[Test]
	public async Task TheFunctionIsAskedOnlyForTheCommand()
	{
		var asked = 0;
		var server = await BuildServerAsync(m => m.WithCompressCommand(() => { asked++; return true; }));
		await InterpretAndWaitAsync(server.Interpreter, s_doMccp2);

		await SendLineAsync(server, "look");
		await SendLineAsync(server, "compress off");

		await Assert.That(asked).IsEqualTo(1);
		await Assert.That(server.Submitted).IsEquivalentTo(new[] { "look" });

		await server.Interpreter.DisposeAsync();
	}
}
