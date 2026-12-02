using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace TelnetNegotiationCore.WebSockets;

/// <summary>
/// A <see cref="WebSocketSubprotocolRegistry"/> whose handlers are made from a value the application passes with each
/// connection: the client's address, whether it came over TLS, a way to abort it, or anything else the HTTP layer
/// knows that the handler or session needs.
/// </summary>
/// <remarks>
/// <para>
/// Build it once, at startup, and pass the state to <see cref="RunAsync(WebSocket, TState, CancellationToken)"/> for each
/// request. The library never sees the HTTP request; the application decides what goes into <typeparamref name="TState"/>.
/// </para>
/// <example>
/// <code>
/// record Client(string Address, bool Secure);
///
/// var registry = new WebSocketSubprotocolRegistry&lt;Client&gt;()
///     .AddTelnetSession(client =&gt; new PlayerSession(factory, client), acceptNoSubprotocol: true);
///
/// app.Map("/telnet", async (HttpContext ctx) =&gt;
/// {
///     var offered = ctx.WebSockets.WebSocketRequestedProtocols;
///     var chosen = registry.Select(offered);
///     if (!ctx.WebSockets.IsWebSocketRequest || (chosen is null &amp;&amp; (offered.Count &gt; 0 || !registry.HasFallback)))
///     {
///         ctx.Response.StatusCode = 400;
///         return;
///     }
///
///     using var socket = await ctx.WebSockets.AcceptWebSocketAsync(chosen);
///     var client = new Client(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown", ctx.Request.IsHttps);
///     await registry.RunAsync(socket, client, ctx.RequestAborted);
/// });
/// </code>
/// </example>
/// </remarks>
/// <typeparam name="TState">What each connection's handler is made from.</typeparam>
public sealed class WebSocketSubprotocolRegistry<TState>
{
	private readonly List<(string Name, Func<TState, IWebSocketSubprotocolHandler> Factory)> _entries = new();
	private Func<TState, IWebSocketSubprotocolHandler>? _fallback;

	/// <summary>Every registered name, in order of preference.</summary>
	public IReadOnlyList<string> Names => _entries.Select(e => e.Name).ToArray();

	/// <summary>
	/// Registers <paramref name="name"/>. Names registered earlier are preferred when a client offers several.
	/// </summary>
	/// <param name="name">The subprotocol name. RFC 6455 asks for one based on a domain you control.</param>
	/// <param name="factory">Makes the handler for one connection from that connection's state. Called once per connection.</param>
	/// <exception cref="ArgumentException">
	/// The name is not an HTTP token (empty, or holding a space, separator, control or non-ASCII character), or is
	/// already registered.
	/// </exception>
	public WebSocketSubprotocolRegistry<TState> Add(string name, Func<TState, IWebSocketSubprotocolHandler> factory)
	{
		if (!WebSocketSubprotocolRegistry.IsToken(name))
			throw new ArgumentException("A subprotocol name is a single non-empty HTTP token (RFC 7230).", nameof(name));
		if (factory is null) throw new ArgumentNullException(nameof(factory));
		if (Find(name) is not null)
			throw new ArgumentException($"The subprotocol '{name}' is already registered.", nameof(name));

		_entries.Add((name, factory));
		return this;
	}

	/// <summary>
	/// Registers one handler under several names, such as a name and its alias, in the given order.
	/// </summary>
	public WebSocketSubprotocolRegistry<TState> Add(IEnumerable<string> names, Func<TState, IWebSocketSubprotocolHandler> factory)
	{
		if (names is null) throw new ArgumentNullException(nameof(names));
		foreach (var name in names) Add(name, factory);
		return this;
	}

	/// <summary>
	/// The handler for a client that offers no subprotocol at all. Without one, such a socket is closed with 1002
	/// (protocol error).
	/// </summary>
	public WebSocketSubprotocolRegistry<TState> WithFallback(Func<TState, IWebSocketSubprotocolHandler> factory)
	{
		_fallback = factory ?? throw new ArgumentNullException(nameof(factory));
		return this;
	}

	/// <summary>Whether a client that offers nothing can still connect.</summary>
	public bool HasFallback => _fallback is not null;

	/// <inheritdoc cref="WebSocketSubprotocolRegistry.Select"/>
	public string? Select(IEnumerable<string>? offered)
	{
		if (offered is null) return null;
		var offers = offered.Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).ToArray();
		foreach (var (name, _) in _entries)
		{
			foreach (var offer in offers)
			{
				if (string.Equals(offer, name, StringComparison.OrdinalIgnoreCase)) return offer;
			}
		}

		return null;
	}

	/// <summary>
	/// Makes the handler for <paramref name="subprotocol"/>, or for no subprotocol when it is <see langword="null"/> or
	/// empty, from <paramref name="state"/>. Returns <see langword="null"/> when nothing is registered for it.
	/// </summary>
	public IWebSocketSubprotocolHandler? CreateHandler(string? subprotocol, TState state)
	{
		if (string.IsNullOrEmpty(subprotocol)) return _fallback?.Invoke(state);
		return Find(subprotocol!)?.Invoke(state);
	}

	/// <summary>
	/// Runs the handler registered for the socket's negotiated subprotocol, made from <paramref name="state"/>, until
	/// the socket closes.
	/// </summary>
	/// <remarks>
	/// A socket whose subprotocol has no handler is closed with 1002 and the task completes. The socket stays the
	/// caller's to dispose.
	/// </remarks>
	public Task RunAsync(WebSocket socket, TState state, CancellationToken cancellationToken = default) =>
		RunAsync(new MudWebSocketConnection(socket ?? throw new ArgumentNullException(nameof(socket))), state, cancellationToken);

	/// <inheritdoc cref="RunAsync(WebSocket, TState, CancellationToken)"/>
	public async Task RunAsync(MudWebSocketConnection connection, TState state, CancellationToken cancellationToken = default)
	{
		if (connection is null) throw new ArgumentNullException(nameof(connection));

		var handler = CreateHandler(connection.Subprotocol, state);
		if (handler is null)
		{
			await connection.CloseAsync(WebSocketCloseStatus.ProtocolError,
				string.IsNullOrEmpty(connection.Subprotocol) ? "A subprotocol is required" : "Unsupported subprotocol",
				cancellationToken);
			return;
		}

		await connection.RunAsync(handler, cancellationToken);
	}

	private Func<TState, IWebSocketSubprotocolHandler>? Find(string name)
	{
		foreach (var entry in _entries)
		{
			if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)) return entry.Factory;
		}

		return null;
	}
}
