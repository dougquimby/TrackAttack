using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using MultiplayerPrototype;
using TrackAttack.Multiplayer;
using NAudio.Wave;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };

try
{
    if (args.Length == 5 && args[0].Equals("host", StringComparison.OrdinalIgnoreCase))
    {
        int port = ParsePort(args[1]);
        double start = double.Parse(args[3], CultureInfo.InvariantCulture);
        int duration = int.Parse(args[4], CultureInfo.InvariantCulture);
        await HostAsync(port, args[2], start, duration, cancellation.Token);
    }
    else if (args.Length == 5 && args[0].Equals("join", StringComparison.OrdinalIgnoreCase))
    {
        await JoinAsync(args[1], ParsePort(args[2]), Convert.FromHexString(args[3]),
            Convert.FromHexString(args[4]), cancellation.Token);
    }
    else
    {
        Console.Error.WriteLine("Usage:\n  MultiplayerPrototype host <port> <mp3-or-flac-path> <start-seconds> <duration-seconds>\n  MultiplayerPrototype join <host-address> <port> <certificate-fingerprint> <secret>");
        return 2;
    }
    return 0;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    Console.Error.WriteLine("Cancelled.");
    return 1;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Connection or authentication timed out.");
    return 1;
}
catch (Exception ex) when (ex is IOException or SocketException or System.Security.Authentication.AuthenticationException
    or ArgumentException or FormatException or OverflowException or InvalidOperationException
    or UnauthorizedAccessException or NAudio.MmException
    or System.Runtime.InteropServices.COMException or TimeoutException)
{
    Console.Error.WriteLine($"Prototype failed: {ex.Message}");
    return 1;
}

static int ParsePort(string text)
{
    if (!int.TryParse(text, out int port) || port is < 1 or > 65535)
        throw new ArgumentException("The port must be between 1 and 65535.");
    return port;
}

static async Task HostAsync(int port, string path, double start, int duration, CancellationToken cancellationToken)
{
    Console.WriteLine("Decoding clip...");
    byte[] clip = AudioClip.Load(path, start, duration);
    using var certificate = SecureConnection.CreateCertificate();
    byte[] secret = RandomNumberGenerator.GetBytes(32);
    var listener = new TcpListener(IPAddress.Any, port);
    listener.Start();
    try
    {
        Console.WriteLine($"Listening on IPv4 port {port}. Send the guest your reachable IP address and port, plus:");
        Console.WriteLine($"Fingerprint: {Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256))}");
        Console.WriteLine($"Secret:      {Convert.ToHexString(secret)}");
        Console.WriteLine("Keep the invitation private. Waiting for one guest (Ctrl+C cancels)...");
        using TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken);
        client.NoDelay = true;
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshake.CancelAfter(TimeSpan.FromSeconds(15));
        await using var tls = await SecureConnection.AcceptAsync(client.GetStream(), certificate, secret, handshake.Token);
        Console.WriteLine("Guest authenticated. Playing and streaming clip...");
        await ClipProtocol.WriteLengthAsync(tls, clip.Length, cancellationToken);
        await SendAndPlayAsync(tls, clip, cancellationToken);
        Console.WriteLine("Clip finished.");
    }
    finally
    {
        listener.Stop();
    }
}

static async Task JoinAsync(string address, int port, byte[] fingerprint, byte[] secret, CancellationToken cancellationToken)
{
    using var client = new TcpClient();
    using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    handshake.CancelAfter(TimeSpan.FromSeconds(15));
    await client.ConnectAsync(address, port, handshake.Token);
    client.NoDelay = true;
    await using var tls = await SecureConnection.ConnectAsync(client.GetStream(), fingerprint, secret, handshake.Token);
    int total = await ClipProtocol.ReadLengthAsync(tls, cancellationToken);
    Console.WriteLine("Connected. Receiving audio...");
    using var playback = new AudioOutput();
    byte[] buffer = new byte[AudioClip.SampleRate / 10];
    int remaining = total;
    while (remaining > 0)
    {
        int read = await tls.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), cancellationToken);
        if (read == 0) throw new EndOfStreamException("The connection ended before the clip was complete.");
        playback.Add(buffer.AsSpan(0, read));
        remaining -= read;
    }
    await playback.FinishAsync(cancellationToken);
    Console.WriteLine("Clip finished.");
}

static async Task SendAndPlayAsync(Stream stream, byte[] clip, CancellationToken cancellationToken)
{
    using var playback = new AudioOutput();
    var clock = Stopwatch.StartNew();
    int blockSize = AudioClip.SampleRate / 10;
    for (int offset = 0; offset < clip.Length; offset += blockSize)
    {
        var wait = TimeSpan.FromSeconds((double)offset / AudioClip.SampleRate) - clock.Elapsed;
        if (wait > TimeSpan.Zero) await Task.Delay(wait, cancellationToken);
        int count = Math.Min(blockSize, clip.Length - offset);
        await stream.WriteAsync(clip.AsMemory(offset, count), cancellationToken);
        playback.Add(clip.AsSpan(offset, count));
    }
    await playback.FinishAsync(cancellationToken);
}

sealed class AudioOutput : IDisposable
{
    private readonly BufferedWaveProvider buffer = new(AudioClip.Format, TimeSpan.FromSeconds(3));
    private readonly WaveOut output = new();
    private volatile Exception? playbackError;
    private bool started;

    public AudioOutput()
    {
        output.PlaybackStopped += (_, e) => { if (e.Exception != null) playbackError = e.Exception; };
        output.Init(buffer);
    }

    public void Add(ReadOnlySpan<byte> encoded)
    {
        if (playbackError != null) throw new InvalidOperationException("Audio playback failed.", playbackError);
        byte[] pcm = AudioClip.Decode(encoded);
        buffer.AddSamples(pcm, 0, pcm.Length);
        if (!started && buffer.BufferedDuration >= TimeSpan.FromMilliseconds(200))
        {
            output.Play();
            started = true;
        }
    }

    public async Task FinishAsync(CancellationToken cancellationToken)
    {
        if (!started) { output.Play(); started = true; }
        while (buffer.BufferedBytes > 0)
        {
            if (playbackError != null) throw new InvalidOperationException("Audio playback failed.", playbackError);
            await Task.Delay(50, cancellationToken);
        }
        await Task.Delay(300, cancellationToken);
        if (playbackError != null) throw new InvalidOperationException("Audio playback failed.", playbackError);
    }

    public void Dispose() => output.Dispose();
}
