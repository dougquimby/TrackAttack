using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace TrackAttack.Multiplayer;

public static class SecureConnection
{
    public static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=TrackAttack prototype", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        byte[] pfx = generated.Export(X509ContentType.Pkcs12);
        try
        {
            return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    public static async Task<SslStream> AcceptAsync(Stream stream, X509Certificate2 certificate, byte[] secret, CancellationToken cancellationToken)
    {
        var tls = new SslStream(stream, leaveInnerStreamOpen: false);
        try
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, cancellationToken);
            var received = new byte[32];
            await tls.ReadExactlyAsync(received, cancellationToken);
            if (secret.Length != received.Length || !CryptographicOperations.FixedTimeEquals(secret, received))
                throw new AuthenticationException("The guest's invitation secret is incorrect.");
            await tls.WriteAsync(new byte[] { 1 }, cancellationToken);
            return tls;
        }
        catch
        {
            await tls.DisposeAsync();
            throw;
        }
    }

    public static async Task<SslStream> ConnectAsync(Stream stream, byte[] fingerprint, byte[] secret, CancellationToken cancellationToken)
    {
        if (fingerprint.Length != 32 || secret.Length != 32)
            throw new ArgumentException("The fingerprint and secret must each contain 32 bytes.");

        var tls = new SslStream(stream, leaveInnerStreamOpen: false, (_, certificate, _, _) =>
            certificate != null && CryptographicOperations.FixedTimeEquals(
                fingerprint, certificate.GetCertHash(HashAlgorithmName.SHA256)));
        try
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "TrackAttack prototype",
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, cancellationToken);
            await tls.WriteAsync(secret, cancellationToken);
            var reply = new byte[1];
            await tls.ReadExactlyAsync(reply, cancellationToken);
            if (reply[0] != 1)
                throw new AuthenticationException("The host rejected the invitation.");
            return tls;
        }
        catch
        {
            await tls.DisposeAsync();
            throw;
        }
    }
}
