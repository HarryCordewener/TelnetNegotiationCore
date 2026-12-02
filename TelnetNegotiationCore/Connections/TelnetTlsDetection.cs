using System;
using System.Diagnostics;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace TelnetNegotiationCore.Connections;

/// <summary>
/// How <see cref="TelnetTransport.DetectTlsAsync"/> tells a TLS client from a plain one on the same port, and
/// what it does with a TLS one.
/// </summary>
public sealed class TelnetTlsDetection
{
	/// <summary>The default for <see cref="Timeout"/>: 250 milliseconds.</summary>
	public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMilliseconds(250);

	/// <param name="serverCertificate">The certificate a TLS client is shown.</param>
	public TelnetTlsDetection(X509Certificate serverCertificate)
	{
		ServerCertificate = serverCertificate ?? throw new ArgumentNullException(nameof(serverCertificate));
	}

	/// <summary>The certificate a TLS client is shown.</summary>
	public X509Certificate ServerCertificate { get; }

	/// <summary>
	/// How long to wait for the client's first byte before deciding it is plain telnet.
	/// </summary>
	/// <remarks>
	/// A TLS client speaks first, with a ClientHello. A plain telnet client often waits for the server instead,
	/// and it waits this long, in silence, before the server says anything. Keep it short.
	/// </remarks>
	public TimeSpan Timeout { get; init; } = DefaultTimeout;

	/// <summary>
	/// Runs the server side of the handshake. Leave it null to call
	/// <see cref="SslStream.AuthenticateAsServerAsync(X509Certificate, bool, SslProtocols, bool)"/> with
	/// <see cref="ServerCertificate"/>, no client certificate and the system's default protocols.
	/// </summary>
	public Func<SslStream, CancellationToken, Task>? AuthenticateAsync { get; init; }
}

/// <summary>What <see cref="TelnetTransport.DetectTlsAsync"/> found, and the transport to run on.</summary>
public sealed class TelnetTlsDetectionResult
{
	internal TelnetTlsDetectionResult(ITelnetTransport transport, SslStream? tls)
	{
		Transport = transport;
		Tls = tls;
	}

	/// <summary>The transport to start the connection on. Closing it closes the client.</summary>
	public ITelnetTransport Transport { get; }

	/// <summary>The TLS stream, when the client opened with a ClientHello; otherwise null.</summary>
	public SslStream? Tls { get; }

	/// <summary>Whether the client is speaking TLS.</summary>
	public bool IsTls => Tls is not null;
}

public static partial class TelnetTransport
{
	/// <summary>The first byte of a TLS record carrying a handshake message, which a ClientHello is.</summary>
	private const byte TlsHandshakeRecord = 0x16;

	private static readonly TimeSpan s_detectionPollInterval = TimeSpan.FromMilliseconds(10);

	/// <summary>
	/// Serves TLS and plain telnet on one port: looks at a newly accepted client's first byte without reading
	/// it, and starts TLS when it opens a TLS handshake.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Call it before anything is written to the client, since a plain client is detected by its silence. A
	/// TLS ClientHello always starts with <c>0x16</c>, and no telnet client sends that byte first: it is a
	/// control character, and a telnet command would start with <c>IAC</c>.
	/// </para>
	/// <para>
	/// A client that sends nothing within <see cref="TelnetTlsDetection.Timeout"/>, or closes, is plain
	/// telnet. The byte is peeked, never consumed, so a plain client's first byte still reaches the
	/// interpreter.
	/// </para>
	/// <para>
	/// A failed handshake throws, and the client is left to the caller to close.
	/// </para>
	/// </remarks>
	/// <param name="client">A client just accepted, that nothing has written to.</param>
	/// <param name="detection">The certificate and the timeout.</param>
	/// <param name="cancellationToken">Cancels the wait and the handshake.</param>
	/// <returns>The transport to start the connection on, and whether it is TLS.</returns>
	public static async Task<TelnetTlsDetectionResult> DetectTlsAsync(
		TcpClient client, TelnetTlsDetection detection, CancellationToken cancellationToken = default)
	{
		if (client is null) throw new ArgumentNullException(nameof(client));
		if (detection is null) throw new ArgumentNullException(nameof(detection));

		if (!await OpensWithTlsAsync(client.Client, detection.Timeout, cancellationToken))
		{
			return new TelnetTlsDetectionResult(Tcp(client), null);
		}

		var tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
		try
		{
			if (detection.AuthenticateAsync is { } authenticate)
			{
				await authenticate(tls, cancellationToken);
			}
			else
			{
				await AuthenticateAsServerAsync(tls, detection.ServerCertificate, cancellationToken);
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException && cancellationToken.IsCancellationRequested)
		{
			// netstandard2.0 cancels by disposing the stream, which surfaces as an I/O error.
#if NETSTANDARD2_0
			tls.Dispose();
#else
			await tls.DisposeAsync();
#endif
			throw new OperationCanceledException(cancellationToken);
		}
		catch
		{
#if NETSTANDARD2_0
			tls.Dispose();
#else
			await tls.DisposeAsync();
#endif
			throw;
		}

		return new TelnetTlsDetectionResult(new StreamTransport(tls, async () =>
		{
			try
			{
#if NETSTANDARD2_0
				tls.Dispose();
				await Task.CompletedTask;
#else
				await tls.DisposeAsync();
#endif
			}
			finally
			{
				client.Close();
			}
		}), tls);
	}

	/// <summary>The default handshake: no client certificate, the system's protocols, and the caller's
	/// cancellation reaching the handshake itself.</summary>
	private static async Task AuthenticateAsServerAsync(
		SslStream tls, X509Certificate certificate, CancellationToken cancellationToken)
	{
#if NETSTANDARD2_0
		// No overload here takes a token, so cancelling closes the stream under the handshake.
		using (cancellationToken.Register(static state => ((SslStream)state!).Dispose(), tls))
		{
			await tls.AuthenticateAsServerAsync(
				certificate,
				clientCertificateRequired: false,
				enabledSslProtocols: SslProtocols.None,
				checkCertificateRevocation: false);
		}
#else
		await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
		{
			ServerCertificate = certificate,
			ClientCertificateRequired = false,
			EnabledSslProtocols = SslProtocols.None,
			CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
		}, cancellationToken);
#endif
	}

	/// <summary>
	/// Waits up to <paramref name="timeout"/> for the first byte and peeks at it. Polls rather than posting a
	/// peeking receive, so no receive is left outstanding on the socket when the transport starts its own.
	/// </summary>
	internal static async Task<bool> OpensWithTlsAsync(Socket socket, TimeSpan timeout, CancellationToken cancellationToken)
	{
		var clock = Stopwatch.StartNew();
		var first = new byte[1];
		while (true)
		{
			if (socket.Available > 0)
			{
				return socket.Receive(first, 0, 1, SocketFlags.Peek) == 1 && first[0] == TlsHandshakeRecord;
			}

			// Readable with nothing to read is a closed connection. Checked twice, since a byte can land
			// between the two calls.
			if (socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0)
			{
				return false;
			}

			var remaining = timeout - clock.Elapsed;
			if (remaining <= TimeSpan.Zero)
			{
				return false;
			}

			await Task.Delay(remaining < s_detectionPollInterval ? remaining : s_detectionPollInterval, cancellationToken);
		}
	}
}
