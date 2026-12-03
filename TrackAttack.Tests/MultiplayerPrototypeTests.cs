using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using MultiplayerPrototype;
using NAudio.Wave;
using TrackAttack.Multiplayer;

namespace TrackAttack.Tests;

public sealed class MultiplayerPrototypeTests
{
    [Theory]
    [InlineData(".mp3")]
    [InlineData(".flac")]
    public void LoadsOnlyRequestedClipFromLocalAudio(string extension)
    {
        string path = Path.Combine(Path.GetTempPath(), $"trackattack-prototype-{Guid.NewGuid():N}{extension}");
        try
        {
            var format = new WaveFormat(44100, 16, 2);
            byte[] pcm = new byte[format.AverageBytesPerSecond * 3];
            for (int i = 0; i < pcm.Length / 4; i++)
            {
                short sample = (short)(Math.Sin(i * 2 * Math.PI * 440 / 44100) * 10000);
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4, 2), sample);
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4 + 2, 2), sample);
            }
            using (var source = new RawSourceWaveStream(new MemoryStream(pcm), format))
            {
                if (extension == ".mp3") MediaFoundationEncoder.EncodeToMp3(source, path, 128000);
                else MediaFoundationEncoder.EncodeToFlac(source, path);
            }
            byte[] clip = AudioClip.Load(path, 1, 1);
            Assert.InRange(clip.Length, AudioClip.SampleRate - 100, AudioClip.SampleRate);
            Assert.Contains(clip, value => value != 255 && value != 127);
            using (var streaming = new ClipAudioReader(path, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)))
            {
                var chunks = new List<byte>();
                byte[] chunk;
                while ((chunk = streaming.Read(2400)).Length > 0) chunks.AddRange(chunk);
                Assert.Equal(clip, chunks.ToArray());
            }
            Assert.Throws<ArgumentException>(() => AudioClip.Load(path, 0, AudioClip.MaximumSeconds + 1));
            Assert.Throws<ArgumentException>(() => AudioClip.Load(path, 100, 1));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LoopbackAuthenticatesAndTransfersBoundedAudio()
    {
        using var certificate = SecureConnection.CreateCertificate();
        var fingerprint = certificate.GetCertHash(HashAlgorithmName.SHA256);
        var secret = RandomNumberGenerator.GetBytes(32);
        var audio = RandomNumberGenerator.GetBytes(5000);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var host = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                await using var tls = await SecureConnection.AcceptAsync(client.GetStream(), certificate, secret, timeout.Token);
                await ClipProtocol.WriteLengthAsync(tls, audio.Length, timeout.Token);
                await tls.WriteAsync(audio, timeout.Token);
            });
            using var guest = new TcpClient();
            await guest.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
            System.Net.Security.SslStream connection;
            try
            {
                connection = await SecureConnection.ConnectAsync(guest.GetStream(), fingerprint, secret, timeout.Token);
            }
            catch
            {
                await host;
                throw;
            }
            await using var ownedConnection = connection;
            var received = new byte[await ClipProtocol.ReadLengthAsync(connection, timeout.Token)];
            await connection.ReadExactlyAsync(received, timeout.Token);
            await host;
            Assert.Equal(audio, received);
            Assert.Equal(audio.Length * 2, AudioClip.Decode(received).Length);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsWrongFingerprintOrSecret(bool wrongFingerprint)
    {
        using var certificate = SecureConnection.CreateCertificate();
        var fingerprint = certificate.GetCertHash(HashAlgorithmName.SHA256);
        var secret = RandomNumberGenerator.GetBytes(32);
        var guestFingerprint = wrongFingerprint ? RandomNumberGenerator.GetBytes(32) : fingerprint;
        var guestSecret = wrongFingerprint ? secret : RandomNumberGenerator.GetBytes(32);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var host = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                await Assert.ThrowsAnyAsync<Exception>(async () =>
                {
                    await using var tls = await SecureConnection.AcceptAsync(client.GetStream(), certificate, secret, timeout.Token);
                });
            });
            using var guest = new TcpClient();
            await guest.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
            await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                await using var tls = await SecureConnection.ConnectAsync(guest.GetStream(), guestFingerprint, guestSecret, timeout.Token);
            });
            await host;
            Assert.False(timeout.IsCancellationRequested);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(AudioClip.MaximumSamples + 1)]
    public async Task RejectsInvalidClipLengths(int length)
    {
        byte[] header = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, length);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ClipProtocol.ReadLengthAsync(new MemoryStream(header), CancellationToken.None));
    }
}
