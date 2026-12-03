using System.Net.Sockets;

namespace TrackAttack.Multiplayer;

public static class DirectGuest
{
    public static async Task<PeerConnection> ConnectAsync(
        string address, int port, string fingerprint, string secret, CancellationToken cancellationToken)
    {
        byte[] fingerprintBytes = Convert.FromHexString(fingerprint);
        byte[] secretBytes = Convert.FromHexString(secret);
        if (fingerprintBytes.Length != 32 || secretBytes.Length != 32)
            throw new ArgumentException("Fingerprint and secret must each contain 64 hexadecimal characters.");
        var client = new TcpClient();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await client.ConnectAsync(address, port, timeout.Token);
            client.NoDelay = true;
            var tls = await SecureConnection.ConnectAsync(client.GetStream(), fingerprintBytes, secretBytes, timeout.Token);
            return new PeerConnection(tls);
        }
        catch
        {
            client.Dispose();
            throw;
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(secretBytes);
        }
    }
}
