#nullable enable
using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Core;
using TelnetNegotiationCore.Connections;

namespace TelnetNegotiationCore.UnitTests;

/// <summary>
/// TLS and plain telnet on one port: the first byte of a TLS ClientHello is <c>0x16</c>, which no telnet
/// client opens with.
/// </summary>
public class TlsDetectionTests
{
    private static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        // Round-tripped through PFX so the key is usable by SslStream on every platform.
#if NET9_0_OR_GREATER
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
#else
        return new X509Certificate2(cert.Export(X509ContentType.Pfx));
#endif
    }

    private static async Task<(TcpClient Server, TcpClient Client)> ConnectedPairAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var client = new TcpClient();
            var accept = listener.AcceptTcpClientAsync();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            return (await accept, client);
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task<string> ReadFirstAsync(ITelnetTransport transport)
    {
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _ = transport.ReadAsync(data =>
        {
            received.TrySetResult(Encoding.ASCII.GetString(data.Span));
            return default;
        }, stop.Token);
        return await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Test]
    public async Task APlainClientIsPlainAndKeepsItsFirstByte()
    {
        using var cert = SelfSigned();
        var (server, client) = await ConnectedPairAsync();
        using var _ = server;
        using var __ = client;

        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("connect me"));
        var result = await TelnetTransport.DetectTlsAsync(server, new TelnetTlsDetection(cert) { Timeout = TimeSpan.FromSeconds(5) });

        await Assert.That(result.IsTls).IsFalse();
        await Assert.That(await ReadFirstAsync(result.Transport)).StartsWith("c");
    }

    [Test]
    public async Task ASilentClientIsPlainOnceTheTimeoutPasses()
    {
        using var cert = SelfSigned();
        var (server, client) = await ConnectedPairAsync();
        using var _ = server;
        using var __ = client;

        var result = await TelnetTransport.DetectTlsAsync(server, new TelnetTlsDetection(cert) { Timeout = TimeSpan.FromMilliseconds(50) });

        await Assert.That(result.IsTls).IsFalse();
    }

    [Test]
    public async Task ATlsClientGetsTls()
    {
        using var cert = SelfSigned();
        var (server, client) = await ConnectedPairAsync();
        using var _ = server;
        using var __ = client;

        using var tlsClient = new SslStream(client.GetStream(), false, (_, _, _, _) => true);
        var handshake = tlsClient.AuthenticateAsClientAsync("localhost");

        var result = await TelnetTransport.DetectTlsAsync(server, new TelnetTlsDetection(cert) { Timeout = TimeSpan.FromSeconds(5) });
        await handshake;

        await Assert.That(result.IsTls).IsTrue();

        await tlsClient.WriteAsync(Encoding.ASCII.GetBytes("over tls"));
        await tlsClient.FlushAsync();
        await Assert.That(await ReadFirstAsync(result.Transport)).StartsWith("o");
    }
    [Test]
    public async Task CancellingReachesAHandshakeThatStalls()
    {
        using var cert = SelfSigned();
        var (server, client) = await ConnectedPairAsync();
        using var _ = server;
        using var __ = client;

        // The first byte of a ClientHello, and then nothing.
        await client.GetStream().WriteAsync(new byte[] { 0x16 });
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var detect = TelnetTransport.DetectTlsAsync(
            server, new TelnetTlsDetection(cert) { Timeout = TimeSpan.FromSeconds(5) }, cancel.Token);

        await Assert.That(async () => await detect.WaitAsync(TimeSpan.FromSeconds(10)))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task ClosingATlsTransportDisposesTheTlsStream()
    {
        using var cert = SelfSigned();
        var (server, client) = await ConnectedPairAsync();
        using var _ = server;
        using var __ = client;

        using var tlsClient = new SslStream(client.GetStream(), false, (_, _, _, _) => true);
        var handshake = tlsClient.AuthenticateAsClientAsync("localhost");
        var result = await TelnetTransport.DetectTlsAsync(server, new TelnetTlsDetection(cert) { Timeout = TimeSpan.FromSeconds(5) });
        await handshake;

        await result.Transport.CloseAsync(CancellationToken.None);

        await Assert.That(() => result.Tls!.Write(new byte[] { 1 })).Throws<ObjectDisposedException>();
        await Assert.That(server.Connected).IsFalse();
    }
}
