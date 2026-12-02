#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO.Pipelines;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TelnetNegotiationCore.Builders;
using TelnetNegotiationCore.Connections;
using TelnetNegotiationCore.Interpreters;
using TelnetNegotiationCore.Models;
using TelnetNegotiationCore.Protocols;
using TelnetNegotiationCore.WebSockets;
using TUnit.Core;

namespace TelnetNegotiationCore.UnitTests;

/// <summary>
/// <see cref="TelnetConnection"/>, the builder's read and write hooks, and <see cref="ITelnetSession"/> run the same
/// way over a pipe and over a WebSocket.
/// </summary>
public class TelnetConnectionTests : BaseTest
{
	private static readonly byte[] DoGmcp = [(byte)Trigger.IAC, (byte)Trigger.DO, (byte)Trigger.GMCP];

	private static readonly byte[] GmcpHello =
	[
		(byte)Trigger.IAC, (byte)Trigger.SB, (byte)Trigger.GMCP,
		.. Encoding.UTF8.GetBytes("Core.Hello {\"client\":\"test\"}"),
		(byte)Trigger.IAC, (byte)Trigger.SE,
	];

	[Test]
	public async Task OnReceivedSeesEveryByteBeforeTheInterpreter()
	{
		var wire = new PipeWire();
		long received = 0;
		var connection = await ServerBuilder()
			.OnReceived(data => { Interlocked.Add(ref received, data.Length); return ValueTask.CompletedTask; })
			.StartAsync(wire.Server);

		await wire.SendAsync(DoGmcp);
		await wire.SendAsync(GmcpHello);

		await Assert.That(await PollUntilAsync(() => Interlocked.Read(ref received) == DoGmcp.Length + GmcpHello.Length)).IsTrue();
		await connection.DisposeAsync();
	}

	[Test]
	public async Task OnInputProcessedRunsAfterTheChunksCallbacksHaveRun()
	{
		var wire = new PipeWire();
		var gmcp = new ConcurrentQueue<string>();
		var seenWhenProcessed = new ConcurrentQueue<int>();
		var builder = ServerBuilder()
			.OnInputProcessed(_ => { seenWhenProcessed.Enqueue(gmcp.Count); return ValueTask.CompletedTask; })
			.AddPlugin<GMCPProtocol>()
				.OnGMCPMessage(m => { gmcp.Enqueue(m.Package); return ValueTask.CompletedTask; });
		var connection = await builder.StartAsync(wire.Server);

		await wire.SendAsync([.. DoGmcp, .. GmcpHello]);

		await Assert.That(await PollUntilAsync(() => !seenWhenProcessed.IsEmpty)).IsTrue();
		// The one chunk carried the message, and its callback had run by the time the hook did.
		await Assert.That(seenWhenProcessed.First()).IsEqualTo(1);
		await connection.DisposeAsync();
	}

	[Test]
	public async Task WrapOutputSeesEveryWriteAndTheLastWrapperIsOutermost()
	{
		var wire = new PipeWire();
		var order = new ConcurrentQueue<string>();
		long written = 0;
		var builder = ServerBuilder()
			.WrapOutput(write => async data =>
			{
				order.Enqueue("inner");
				await write(data);
				Interlocked.Add(ref written, data.Length);
			})
			.WrapOutput(write => data =>
			{
				order.Enqueue("outer");
				return write(data);
			});
		var connection = await builder.StartAsync(wire.Server);

		await connection.Interpreter.SendAsync(Encoding.ASCII.GetBytes("hello"));

		var sent = await wire.ReceiveAsync(until: bytes => bytes.Length >= 5);
		await Assert.That(Interlocked.Read(ref written)).IsEqualTo((long)sent.Length);
		await Assert.That(order.Take(2).ToArray()).IsEquivalentTo(new[] { "outer", "inner" });
		await connection.DisposeAsync();
	}

	[Test]
	public async Task TheTupleStartsApplyTheHooksToo()
	{
		var wire = new PipeWire();
		long received = 0;
		var (interpreter, read) = await ServerBuilder()
			.OnReceived(data => { Interlocked.Add(ref received, data.Length); return ValueTask.CompletedTask; })
			.BuildAndStartAsync(wire.Server);

		await wire.SendAsync(DoGmcp);

		await Assert.That(await PollUntilAsync(() => Interlocked.Read(ref received) == DoGmcp.Length)).IsTrue();
		await wire.ToServer.Writer.CompleteAsync();
		await read.WaitAsync(TimeSpan.FromSeconds(5));
		await interpreter.DisposeAsync();
	}

	[Test]
	public async Task OnStartingRunsBeforeAnyInputReachesTheHooks()
	{
		var wire = new PipeWire();
		// Already waiting when the connection starts: the read loop would hand it over at once.
		await wire.SendAsync(DoGmcp);
		TelnetConnection? kept = null;
		var seen = new ConcurrentQueue<TelnetConnection?>();
		var connection = await ServerBuilder()
			.OnStarting(async started =>
			{
				// Give an early read loop every chance to run first.
				await Task.Delay(50);
				Volatile.Write(ref kept, started);
			})
			.OnReceived(_ => { seen.Enqueue(Volatile.Read(ref kept)); return ValueTask.CompletedTask; })
			.StartAsync(wire.Server);

		await Assert.That(await PollUntilAsync(() => !seen.IsEmpty)).IsTrue();
		await Assert.That(seen.First()).IsSameReferenceAs(connection);
		await connection.DisposeAsync();
	}

	[Test]
	public async Task AFailingOnStartingFailsTheStartAndReadsNothing()
	{
		var wire = new PipeWire();
		await wire.SendAsync(DoGmcp);
		var received = 0;
		var builder = ServerBuilder()
			.OnStarting(_ => throw new InvalidOperationException("refused"))
			.OnReceived(_ => { Interlocked.Increment(ref received); return ValueTask.CompletedTask; });

		var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await builder.StartAsync(wire.Server));

		await Assert.That(error!.Message).IsEqualTo("refused");
		await Task.Delay(100);
		await Assert.That(Volatile.Read(ref received)).IsEqualTo(0);
	}

	[Test]
	public async Task AFailingOnStartingEndsTheConnectionItHandedOut()
	{
		var wire = new PipeWire();
		TelnetConnection? kept = null;
		var builder = ServerBuilder()
			.OnStarting(started =>
			{
				kept = started;
				throw new InvalidOperationException("refused");
			});

		await Assert.ThrowsAsync<InvalidOperationException>(async () => await builder.StartAsync(wire.Server));

		await Assert.That(kept!.Closed.IsCancellationRequested).IsTrue();
		await Assert.That(kept.ClosedByServer).IsFalse();
	}

	[Test]
	public async Task AThrowingClosedCallbackDoesNotHideAFailingOnStarting()
	{
		var wire = new PipeWire();
		TelnetConnection? kept = null;
		var builder = ServerBuilder()
			.OnStarting(started =>
			{
				kept = started;
				started.Closed.Register(() => throw new InvalidOperationException("callback"));
				throw new InvalidOperationException("refused");
			});

		var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await builder.StartAsync(wire.Server));

		await Assert.That(error!.Message).IsEqualTo("refused");
		await Assert.That(kept!.Closed.IsCancellationRequested).IsTrue();
	}

	[Test]
	public async Task CancellingTheStartTokenDuringOnStartingCancelsClosed()
	{
		var wire = new PipeWire();
		using var cts = new CancellationTokenSource();
		var hookWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var builder = ServerBuilder()
			.OnStarting(async started =>
			{
				hookWaiting.SetResult();
				try
				{
					await Task.Delay(Timeout.Infinite, started.Closed);
				}
				catch (OperationCanceledException)
				{
					// What the hook waits for.
				}
			});

		var starting = builder.StartAsync(wire.Server, cts.Token);
		await hookWaiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
		await cts.CancelAsync();

		var connection = await starting.WaitAsync(TimeSpan.FromSeconds(5));
		await connection.Completion.WaitAsync(TimeSpan.FromSeconds(5));
		await Assert.That(connection.Completion.IsCompletedSuccessfully).IsTrue();
		await Assert.That(connection.Closed.IsCancellationRequested).IsTrue();
		await connection.DisposeAsync();
	}

	[Test]
	public async Task ASessionsOnStartingRunsBeforeTheSessionAndTheReadLoop()
	{
		var wire = new PipeWire();
		await wire.SendAsync(DoGmcp);
		var order = new ConcurrentQueue<string>();
		var session = TelnetSession.Create(
			() => ServerBuilder()
				.OnStarting(_ => { order.Enqueue("starting"); return ValueTask.CompletedTask; })
				.OnReceived(_ => { order.Enqueue("received"); return ValueTask.CompletedTask; }),
			async (connection, _) =>
			{
				order.Enqueue("run");
				await wire.ToServer.Writer.CompleteAsync();
				await connection.Completion;
			});

		await TelnetConnection.RunAsync(session, TelnetTransport.Pipe(wire.Server)).WaitAsync(TimeSpan.FromSeconds(5));

		await Assert.That(order.First()).IsEqualTo("starting");
		await Assert.That(order).Contains("received");
		await Assert.That(order).Contains("run");
	}

	[Test]
	public async Task CloseAsyncUsesTheTransportsCloseAndMarksTheConnectionClosedByServer()
	{
		var wire = new PipeWire();
		var closes = 0;
		var transport = TelnetTransport.Pipe(wire.Server, () => { Interlocked.Increment(ref closes); return ValueTask.CompletedTask; });
		var connection = await ServerBuilder().StartAsync(transport);

		await connection.CloseAsync();
		await connection.CloseAsync();

		await connection.Completion.WaitAsync(TimeSpan.FromSeconds(5));
		await Assert.That(closes).IsEqualTo(1);
		await Assert.That(connection.ClosedByServer).IsTrue();
		await Assert.That(connection.Closed.IsCancellationRequested).IsTrue();

		// A write after the close goes nowhere and does not throw.
		await connection.Interpreter.SendAsync(Encoding.ASCII.GetBytes("late"));
		await connection.DisposeAsync();
	}

	[Test]
	public async Task ThePeerLeavingEndsTheConnectionWithoutCountingAsAServerClose()
	{
		var wire = new PipeWire();
		var connection = await ServerBuilder().StartAsync(wire.Server);

		await wire.ToServer.Writer.CompleteAsync();

		await connection.Completion.WaitAsync(TimeSpan.FromSeconds(5));
		await Assert.That(connection.ClosedByServer).IsFalse();
		await Assert.That(connection.Closed.IsCancellationRequested).IsTrue();
		await connection.CloseAsync(); // too late: does nothing
		await Assert.That(connection.ClosedByServer).IsFalse();
		await connection.DisposeAsync();
	}

	// The start token can be cancelled (the client's connection token, say) and a cleanup close arrive before the read
	// loop has reached its finally. That close ended nothing and is not the server's.
	[Test]
	public async Task ACloseAfterTheStartTokenWasCancelledIsNotAServerClose()
	{
		var closes = 0;
		var transport = new HeldReadTransport(() => Interlocked.Increment(ref closes));
		using var cts = new CancellationTokenSource();
		var connection = await ServerBuilder().StartAsync(transport, cts.Token);
		await transport.Reading.Task.WaitAsync(TimeSpan.FromSeconds(5));

		await cts.CancelAsync();
		await connection.CloseAsync();
		await connection.CloseAsync();

		await Assert.That(connection.Completion.IsCompleted).IsFalse();
		await Assert.That(connection.ClosedByServer).IsFalse();
		await Assert.That(connection.Closed.IsCancellationRequested).IsTrue();
		await Assert.That(closes).IsEqualTo(1);

		transport.Release.SetResult();
		await connection.Completion.WaitAsync(TimeSpan.FromSeconds(5));
		await Assert.That(connection.ClosedByServer).IsFalse();

		// A write after the close goes nowhere and does not throw.
		var writes = transport.Writes;
		await connection.Interpreter.SendAsync(Encoding.ASCII.GetBytes("late"));
		await Assert.That(transport.Writes).IsEqualTo(writes);
		await connection.DisposeAsync();
	}

	// A token runs its callbacks newest first, so a cleanup registered on the start token, or on Closed, runs before
	// the linked reading token is cancelled. Its close is still not the server's.
	[Test]
	public async Task ACloseFromAStartTokenCallbackIsNotAServerClose()
	{
		var wire = new PipeWire();
		using var cts = new CancellationTokenSource();
		var connection = await ServerBuilder().StartAsync(wire.Server, cts.Token);
		using var registration = cts.Token.Register(() => _ = connection.CloseAsync());

		await cts.CancelAsync();

		await connection.Completion.WaitAsync(TimeSpan.FromSeconds(5));
		await Assert.That(connection.ClosedByServer).IsFalse();
		await connection.DisposeAsync();
	}

	[Test]
	public async Task ACloseFromAClosedCallbackDuringDisposeIsNotAServerClose()
	{
		var wire = new PipeWire();
		var connection = await ServerBuilder().StartAsync(wire.Server);
		connection.Closed.Register(() => _ = connection.CloseAsync());

		await connection.DisposeAsync();

		await Assert.That(connection.ClosedByServer).IsFalse();
	}

	// The other order: the server closes first, then the start token is cancelled. That close stays the server's.
	[Test]
	public async Task AServerCloseStaysOneWhenTheStartTokenIsCancelledAfterIt()
	{
		var transport = new HeldReadTransport(() => { });
		using var cts = new CancellationTokenSource();
		var connection = await ServerBuilder().StartAsync(transport, cts.Token);
		await transport.Reading.Task.WaitAsync(TimeSpan.FromSeconds(5));

		await connection.CloseAsync();
		await cts.CancelAsync();
		transport.Release.SetResult();

		await connection.Completion.WaitAsync(TimeSpan.FromSeconds(5));
		await Assert.That(connection.ClosedByServer).IsTrue();
		await connection.DisposeAsync();
	}

	[Test]
	public async Task CancellingTheStartTokenEndsTheConnectionNormally()
	{
		var wire = new PipeWire();
		using var cts = new CancellationTokenSource();
		var connection = await ServerBuilder().StartAsync(wire.Server, cts.Token);

		await cts.CancelAsync();

		await connection.Completion.WaitAsync(TimeSpan.FromSeconds(5));
		await Assert.That(connection.Completion.IsCompletedSuccessfully).IsTrue();
		await Assert.That(connection.Closed.IsCancellationRequested).IsTrue();
		await connection.DisposeAsync();
	}

	[Test]
	public async Task DisposeStopsReadingAndDisposesTheInterpreterButLeavesTheTransportOpen()
	{
		var wire = new PipeWire();
		var closes = 0;
		var transport = TelnetTransport.Pipe(wire.Server, () => { closes++; return ValueTask.CompletedTask; });
		var connection = await ServerBuilder().StartAsync(transport);
		var (interpreter, read) = connection;

		await connection.DisposeAsync();
		await connection.DisposeAsync();

		await Assert.That(read).IsSameReferenceAs(connection.Completion);
		await Assert.That(interpreter).IsSameReferenceAs(connection.Interpreter);
		await Assert.That(read.IsCompletedSuccessfully).IsTrue();
		await Assert.That(connection.Closed.IsCancellationRequested).IsTrue();
		await Assert.That(connection.ClosedByServer).IsFalse();
		await Assert.That(closes).IsEqualTo(0);
	}

	[Test]
	public async Task OneSessionClassRunsOverAPipe()
	{
		var wire = new PipeWire();
		var closes = 0;
		var session = new GmcpSession();
		var run = TelnetConnection.RunAsync(session,
			TelnetTransport.Pipe(wire.Server, () => { closes++; return ValueTask.CompletedTask; }));

		await wire.SendAsync([.. DoGmcp, .. GmcpHello]);

		await run.WaitAsync(TimeSpan.FromSeconds(5));
		await Assert.That(session.Hello).IsEqualTo("{\"client\":\"test\"}");
		await Assert.That(session.Connection!.ClosedByServer).IsTrue();
		await Assert.That(closes).IsEqualTo(1);
	}

	[Test]
	public async Task OneSessionClassRunsOverARegistryWebSocket()
	{
		var (serverSocket, clientSocket) = WebSocketPair.Create(MudWebSocketSubprotocols.Telnet);
		var session = new GmcpSession();
		var registry = new WebSocketSubprotocolRegistry().AddTelnetSession(() => session);
		var run = registry.RunAsync(serverSocket);

		await clientSocket.SendAsync(new byte[][] { DoGmcp, GmcpHello }.SelectMany(b => b).ToArray(),
			WebSocketMessageType.Binary, true, CancellationToken.None);

		// The session returns once it has its hello, and the socket is closed with 1000.
		var status = await ReceiveCloseAsync(clientSocket);
		await Assert.That(status).IsEqualTo(WebSocketCloseStatus.NormalClosure);
		await clientSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
		await run.WaitAsync(TimeSpan.FromSeconds(5));

		await Assert.That(session.Hello).IsEqualTo("{\"client\":\"test\"}");
		await Assert.That(session.Connection!.ClosedByServer).IsTrue();
	}

	[Test]
	public async Task ARegistrySessionEndsWhenThePeerCloses()
	{
		var (serverSocket, clientSocket) = WebSocketPair.Create(null);
		TelnetConnection? seen = null;
		var sessionEnded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		var registry = new WebSocketSubprotocolRegistry().AddTelnetSession(
			() => ServerBuilder(),
			async (connection, ct) =>
			{
				seen = connection;
				try { await Task.Delay(Timeout.Infinite, ct); }
				catch (OperationCanceledException) { }
				sessionEnded.SetResult(true);
			},
			acceptNoSubprotocol: true);
		var run = registry.RunAsync(serverSocket);

		await Assert.That(await PollUntilAsync(() => seen is not null)).IsTrue();
		await clientSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
		await run.WaitAsync(TimeSpan.FromSeconds(5));

		await Assert.That(sessionEnded.Task.IsCompleted).IsTrue();
		await Assert.That(seen!.ClosedByServer).IsFalse();
		await Assert.That(seen.Completion.IsCompletedSuccessfully).IsTrue();
	}

	[Test]
	public async Task AVanishedPeerFaultsARegistrySessionsCompletion()
	{
		var (serverSocket, clientSocket) = WebSocketPair.Create(MudWebSocketSubprotocols.Telnet);
		TelnetConnection? seen = null;
		var registry = new WebSocketSubprotocolRegistry().AddTelnetSession(
			() => ServerBuilder(),
			async (connection, _) =>
			{
				seen = connection;
				await connection.Completion;
			});
		var run = registry.RunAsync(serverSocket);

		await Assert.That(await PollUntilAsync(() => seen is not null)).IsTrue();
		// No close frame: the stream just ends, as when a player's network drops.
		clientSocket.Dispose();

		await Assert.ThrowsAsync<WebSocketException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));
		await Assert.That(seen!.Completion.IsFaulted).IsTrue();
		await Assert.That(seen.Completion.Exception!.InnerException).IsTypeOf<WebSocketException>();
	}

	[Test]
	public async Task ARegistrySessionsFailureFaultsTheRun()
	{
		var (serverSocket, clientSocket) = WebSocketPair.Create(MudWebSocketSubprotocols.Telnet);
		var registry = new WebSocketSubprotocolRegistry().AddTelnetSession(
			() => ServerBuilder(),
			(_, _) => throw new InvalidOperationException("session failed"));
		var run = registry.RunAsync(serverSocket);

		var status = await ReceiveCloseAsync(clientSocket);
		await Assert.That(status).IsEqualTo(WebSocketCloseStatus.NormalClosure);
		await clientSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);

		await Assert.ThrowsAsync<InvalidOperationException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));
	}

	[Test]
	public async Task CloseAsyncOnAWebSocketSendsANormalClose()
	{
		var (serverSocket, clientSocket) = WebSocketPair.Create(MudWebSocketSubprotocols.Telnet);
		var connection = await ServerBuilder().StartAsync(serverSocket);

		await connection.CloseAsync();

		var status = await ReceiveCloseAsync(clientSocket);
		await Assert.That(status).IsEqualTo(WebSocketCloseStatus.NormalClosure);
		await connection.Completion.WaitAsync(TimeSpan.FromSeconds(5));
		await Assert.That(connection.ClosedByServer).IsTrue();
		await connection.DisposeAsync();
	}

	[Test]
	public async Task AnUnansweredCloseAbortsTheSocketAfterTheCloseTimeout()
	{
		var (serverSocket, clientSocket) = WebSocketPair.Create(MudWebSocketSubprotocols.Telnet);
		var socket = new MudWebSocketConnection(serverSocket) { CloseTimeout = TimeSpan.FromMilliseconds(200) };
		var connection = await ServerBuilder().StartAsync(TelnetTransport.WebSocket(socket));

		// The client never reads, so it never answers the close.
		await connection.CloseAsync();

		await connection.Completion.WaitAsync(TimeSpan.FromSeconds(5));
		await Assert.That(connection.Completion.IsCompletedSuccessfully).IsTrue();
		await Assert.That(serverSocket.State).IsEqualTo(WebSocketState.Aborted);
		await connection.DisposeAsync();
		clientSocket.Dispose();
	}

	[Test]
	public async Task CancelPendingReadEndsThePipeReadLoopWithoutAnException()
	{
		var wire = new PipeWire();
		var connection = await ServerBuilder().StartAsync(wire.Server);

		wire.ToServer.Reader.CancelPendingRead();

		await connection.Completion.WaitAsync(TimeSpan.FromSeconds(5));
		await Assert.That(connection.Completion.IsCompletedSuccessfully).IsTrue();
		await Assert.That(connection.ClosedByServer).IsFalse();
		await connection.DisposeAsync();
	}

	[Test]
	public async Task AWebSocketWithAnotherSubprotocolIsRefused()
	{
		var (serverSocket, _) = WebSocketPair.Create(MudWebSocketSubprotocols.Gmcp);
		var refused = await Assert.ThrowsAsync<ArgumentException>(() => ServerBuilder().StartAsync(serverSocket));
		await Assert.That(refused!.ParamName).IsEqualTo("socket");
	}

	[Test]
	public async Task AFailedCloseDoesNotReplaceTheSessionsException()
	{
		var wire = new PipeWire();
		var session = TelnetSession.Create(ServerBuilder, (_, _) => throw new InvalidOperationException("session failed"));

		var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => TelnetConnection.RunAsync(session,
			TelnetTransport.Pipe(wire.Server, () => throw new System.IO.IOException("close failed"))));

		await Assert.That(thrown!.Message).IsEqualTo("session failed");
	}

	[Test]
	public async Task AFailedCloseAfterTheSessionReturnedIsNotThrown()
	{
		var wire = new PipeWire();
		var closes = 0;
		var session = TelnetSession.Create(ServerBuilder, (_, _) => Task.CompletedTask);

		await TelnetConnection.RunAsync(session, TelnetTransport.Pipe(wire.Server, () =>
		{
			closes++;
			throw new System.IO.IOException("close failed");
		})).WaitAsync(TimeSpan.FromSeconds(5));

		// The close was tried; its failure went to the logger.
		await Assert.That(closes).IsEqualTo(1);
	}

	[Test]
	public async Task AStatefulRegistryHandsEachConnectionItsOwnState()
	{
		var seen = new ConcurrentQueue<string>();
		var registry = new WebSocketSubprotocolRegistry<string>()
			.AddTelnetSession(state => TelnetSession.Create(ServerBuilder, (_, _) =>
			{
				seen.Enqueue("telnet:" + state);
				return Task.CompletedTask;
			}), acceptNoSubprotocol: true)
			.AddTelnetSessionBase64(state => TelnetSession.Create(ServerBuilder, (_, _) =>
			{
				seen.Enqueue("base64:" + state);
				return Task.CompletedTask;
			}));

		await Assert.That(registry.Names).IsEquivalentTo(new[]
		{
			MudWebSocketSubprotocols.Telnet, MudWebSocketSubprotocols.TelnetAlias, MudWebSocketSubprotocols.TelnetBase64,
		});
		await Assert.That(registry.HasFallback).IsTrue();
		await Assert.That(registry.Select(["TELNETB64.mudstandards.org", "telnet"])).IsEqualTo("telnet");

		foreach (var (subprotocol, state) in new[]
		         {
			         (MudWebSocketSubprotocols.TelnetAlias, "10.0.0.1"),
			         (MudWebSocketSubprotocols.TelnetBase64, "10.0.0.2"),
			         ((string?)null, "10.0.0.3"),
		         })
		{
			var (serverSocket, clientSocket) = WebSocketPair.Create(subprotocol);
			var run = registry.RunAsync(serverSocket, state);

			// Each session returns at once, and the socket is closed with 1000.
			await Assert.That(await ReceiveCloseAsync(clientSocket)).IsEqualTo(WebSocketCloseStatus.NormalClosure);
			await clientSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
			await run.WaitAsync(TimeSpan.FromSeconds(5));
		}

		await Assert.That(seen).IsEquivalentTo(new[] { "telnet:10.0.0.1", "base64:10.0.0.2", "telnet:10.0.0.3" });
	}

	[Test]
	public async Task AStatefulRegistryClosesASocketItHasNoHandlerFor()
	{
		var registry = new WebSocketSubprotocolRegistry<int>()
			.AddTelnet(_ => ServerBuilder());
		var (serverSocket, clientSocket) = WebSocketPair.Create(null);

		var run = registry.RunAsync(serverSocket, 7);

		await Assert.That(await ReceiveCloseAsync(clientSocket)).IsEqualTo(WebSocketCloseStatus.ProtocolError);
		await clientSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
		await run.WaitAsync(TimeSpan.FromSeconds(5));
	}

	/// <summary>A server session that waits for the client's GMCP hello, keeps it, and returns.</summary>
	private sealed class GmcpSession : ITelnetSession
	{
		private readonly TaskCompletionSource<string> _hello = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public string? Hello { get; private set; }

		public TelnetConnection? Connection { get; private set; }

		public TelnetInterpreterBuilder CreateBuilder() =>
			ServerBuilder()
				.AddPlugin<GMCPProtocol>()
					.OnGMCPMessage(m =>
					{
						if (m.Package == "Core.Hello") _hello.TrySetResult(m.Info);
						return ValueTask.CompletedTask;
					});

		public async Task RunAsync(TelnetConnection connection, CancellationToken cancellationToken)
		{
			Connection = connection;
			Hello = await _hello.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
		}
	}

	private static TelnetInterpreterBuilder ServerBuilder() =>
		new TelnetInterpreterBuilder()
			.UseMode(TelnetInterpreter.TelnetMode.Server)
			.UseLogger(logger)
			.OnSubmit(NoOpSubmitCallback);

	private static async Task<WebSocketCloseStatus?> ReceiveCloseAsync(WebSocket socket)
	{
		var buffer = new byte[4096];
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		while (true)
		{
			var result = await socket.ReceiveAsync(buffer, timeout.Token);
			if (result.MessageType == WebSocketMessageType.Close) return result.CloseStatus;
		}
	}

	/// <summary>A server-side duplex pipe and the two pipes behind it.</summary>
	/// <summary>A transport whose read loop does not see cancellation until the test releases it.</summary>
	private sealed class HeldReadTransport(Action onClose) : ITelnetTransport
	{
		private int _writes;

		public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public int Writes => Volatile.Read(ref _writes);

		public async Task ReadAsync(Func<ReadOnlyMemory<byte>, ValueTask> onData, CancellationToken cancellationToken)
		{
			Reading.TrySetResult();
			await Release.Task;
			cancellationToken.ThrowIfCancellationRequested();
		}

		public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
		{
			Interlocked.Increment(ref _writes);
			return ValueTask.CompletedTask;
		}

		public ValueTask CloseAsync(CancellationToken cancellationToken)
		{
			onClose();
			return ValueTask.CompletedTask;
		}
	}

	private sealed class PipeWire
	{
		public Pipe ToServer { get; } = new();

		public Pipe ToClient { get; } = new();

		public IDuplexPipe Server => new Duplex(ToServer.Reader, ToClient.Writer);

		public async Task SendAsync(byte[] data) => await ToServer.Writer.WriteAsync(data);

		public async Task<byte[]> ReceiveAsync(Func<byte[], bool> until)
		{
			var all = new List<byte>();
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
			while (!until([.. all]))
			{
				var result = await ToClient.Reader.ReadAsync(timeout.Token);
				foreach (var segment in result.Buffer) all.AddRange(segment.ToArray());
				ToClient.Reader.AdvanceTo(result.Buffer.End);
				if (result.IsCompleted) break;
			}

			return [.. all];
		}

		private sealed record Duplex(PipeReader Input, PipeWriter Output) : IDuplexPipe;
	}
}
