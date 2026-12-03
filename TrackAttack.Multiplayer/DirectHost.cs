using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace TrackAttack.Multiplayer;

/// <summary>Accepts one authenticated guest at a time and permits reconnection.</summary>
public sealed class DirectHost : IDisposable
{
    private readonly TcpListener listener;
    private readonly CancellationTokenSource cancellation = new();
    private readonly X509Certificate2 certificate;
    private readonly byte[] secret;
    private PeerConnection? current;
    private int disposed;
    private int started;

    public event Action<PeerConnection>? Connected;
    public event Action<PeerConnection, Exception?>? Disconnected;
    public event Action<Exception>? ConnectionRejected;
    public event Action<Exception>? ListenerFailed;

    public string Fingerprint { get; }
    public string Secret { get; }
    public int Port { get; }
    public PeerConnection? Current => Volatile.Read(ref current);

    public DirectHost(int port)
    {
        if (port is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        certificate = SecureConnection.CreateCertificate();
        secret = RandomNumberGenerator.GetBytes(32);
        Fingerprint = Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));
        Secret = Convert.ToHexString(secret);
        listener = new TcpListener(IPAddress.Any, port);
        try { listener.Start(); }
        catch { certificate.Dispose(); throw; }
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) != 0)
            throw new InvalidOperationException("The listener is already started.");
        _ = AcceptLoopAsync();
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(cancellation.Token);
                if (Volatile.Read(ref current) != null) continue;
                client.NoDelay = true;
                using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                handshake.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    var tls = await SecureConnection.AcceptAsync(client.GetStream(), certificate, secret, handshake.Token);
                    var connection = new PeerConnection(tls);
                    if (Interlocked.CompareExchange(ref current, connection, null) != null)
                    {
                        connection.Dispose();
                        continue;
                    }
                    connection.Disconnected += error =>
                    {
                        if (Interlocked.CompareExchange(ref current, null, connection) == connection
                            && !cancellation.IsCancellationRequested)
                            Disconnected?.Invoke(connection, error);
                    };
                    Connected?.Invoke(connection);
                    connection.Start();
                    // The client remains alive until the connection closes.
                    while (ReferenceEquals(Volatile.Read(ref current), connection))
                        await Task.Delay(100, cancellation.Token);
                }
                catch (Exception exception) when (exception is IOException or SocketException
                    or AuthenticationException or OperationCanceledException)
                {
                    if (cancellation.IsCancellationRequested) break;
                    if (ConnectionRejected is { } rejected) rejected(exception);
                    else Trace.TraceWarning($"Guest connection rejected: {exception.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
            if (!cancellation.IsCancellationRequested)
            {
                if (ListenerFailed is { } failed) failed(exception);
                else Trace.TraceError($"Multiplayer listener failed: {exception}");
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        cancellation.Cancel();
        listener.Stop();
        Interlocked.Exchange(ref current, null)?.Dispose();
        certificate.Dispose();
        CryptographicOperations.ZeroMemory(secret);
    }
}
