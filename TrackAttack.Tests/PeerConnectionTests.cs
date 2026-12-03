using System.Net;
using System.Net.Sockets;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using TrackAttack.Multiplayer;

namespace TrackAttack.Tests;

public sealed class PeerConnectionTests
{
    [Fact]
    public async Task HostAcceptsTheGuestAgainAfterDisconnect()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var host = new DirectHost(0);
        var firstConnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int connections = 0;
        host.Connected += _ =>
        {
            if (Interlocked.Increment(ref connections) == 1) firstConnected.TrySetResult();
            else reconnected.TrySetResult();
        };
        host.Disconnected += (_, _) => disconnected.TrySetResult();
        host.Start();
        using var first = await DirectGuest.ConnectAsync("127.0.0.1", host.Port, host.Fingerprint, host.Secret, timeout.Token);
        first.Start();
        await firstConnected.Task.WaitAsync(timeout.Token);
        first.Dispose();
        await disconnected.Task.WaitAsync(timeout.Token);
        using var second = await DirectGuest.ConnectAsync("127.0.0.1", host.Port, host.Fingerprint, host.Secret, timeout.Token);
        second.Start();
        await reconnected.Task.WaitAsync(timeout.Token);
        Assert.Equal(2, connections);
    }

    [Fact]
    public async Task ExchangesOrderedMessagesInBothDirections()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var certificate = SecureConnection.CreateCertificate();
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var accepting = Task.Run(async () =>
            {
                var client = await listener.AcceptTcpClientAsync(timeout.Token);
                return await SecureConnection.AcceptAsync(client.GetStream(), certificate, secret, timeout.Token);
            });
            using var guest = new TcpClient();
            await guest.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
            var guestStream = await SecureConnection.ConnectAsync(guest.GetStream(),
                certificate.GetCertHash(HashAlgorithmName.SHA256), secret, timeout.Token);
            using var host = new PeerConnection(await accepting);
            using var remote = new PeerConnection(guestStream);
            var received = new List<byte>();
            var hostReceived = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
            var remoteReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.MessageReceived += message => hostReceived.TrySetResult(message.Payload[0]);
            remote.MessageReceived += message =>
            {
                received.Add(message.Payload[0]);
                if (received.Count == 2) remoteReceived.TrySetResult();
            };
            host.Start();
            remote.Start();
            Assert.True(host.TrySend(MessageKind.State, [1]));
            Assert.True(host.TrySend(MessageKind.Audio, [2]));
            Assert.True(remote.TrySend(MessageKind.Guess, [3]));
            await remoteReceived.Task.WaitAsync(timeout.Token);
            Assert.Equal(3, await hostReceived.Task.WaitAsync(timeout.Token));
            Assert.Equal(new byte[] { 1, 2 }, received);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Theory]
    [InlineData(PeerConnection.MaximumPayloadBytes + 1, (byte)MessageKind.Guess)]
    [InlineData(0, 255)]
    public async Task InvalidFrameDisconnectsThePeer(int length, byte kind)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var certificate = SecureConnection.CreateCertificate();
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var accepting = Task.Run(async () =>
            {
                var client = await listener.AcceptTcpClientAsync(timeout.Token);
                return await SecureConnection.AcceptAsync(client.GetStream(), certificate, secret, timeout.Token);
            });
            using var guest = new TcpClient();
            await guest.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
            await using var guestStream = await SecureConnection.ConnectAsync(guest.GetStream(),
                certificate.GetCertHash(HashAlgorithmName.SHA256), secret, timeout.Token);
            using var host = new PeerConnection(await accepting);
            var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.Disconnected += error => closed.TrySetResult(error);
            host.Start();
            byte[] header = new byte[5];
            BinaryPrimitives.WriteInt32BigEndian(header, length);
            header[4] = kind;
            await guestStream.WriteAsync(header, timeout.Token);
            Assert.IsType<InvalidDataException>(await closed.Task.WaitAsync(timeout.Token));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task UnresponsivePeerIsDisconnected()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var certificate = SecureConnection.CreateCertificate();
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var accepting = Task.Run(async () =>
            {
                var client = await listener.AcceptTcpClientAsync(timeout.Token);
                return await SecureConnection.AcceptAsync(client.GetStream(), certificate, secret, timeout.Token);
            });
            using var guest = new TcpClient();
            await guest.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
            await using var guestStream = await SecureConnection.ConnectAsync(guest.GetStream(),
                certificate.GetCertHash(HashAlgorithmName.SHA256), secret, timeout.Token);
            using var host = new PeerConnection(await accepting);
            var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.Disconnected += error => closed.TrySetResult(error);
            host.Start();
            Assert.IsType<TimeoutException>(await closed.Task.WaitAsync(timeout.Token));
        }
        finally
        {
            listener.Stop();
        }
    }
}
