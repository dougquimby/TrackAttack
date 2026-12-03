using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Channels;
using NAudio.Wave;
using TrackAttack.Models;
using TrackAttack.Multiplayer;
using TrackAttack.Services;

namespace TrackAttack.Tests;

public sealed class CooperativePlaybackTests
{
    [Fact]
    public async Task StreamsBoundedClipAndResetsOnPauseAndSeek()
    {
        string path = Path.Combine(Path.GetTempPath(), $"trackattack-stream-{Guid.NewGuid():N}.mp3");
        var format = new WaveFormat(44100, 16, 2);
        byte[] pcm = new byte[format.AverageBytesPerSecond * 3];
        for (int i = 0; i < pcm.Length / 4; i++)
        {
            short sample = (short)(Math.Sin(i * 2 * Math.PI * 440 / 44100) * 10000);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4, 2), sample);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4 + 2, 2), sample);
        }
        try
        {
            using (var source = new RawSourceWaveStream(new MemoryStream(pcm), format))
                MediaFoundationEncoder.EncodeToMp3(source, path, 128000);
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
                var messages = Channel.CreateUnbounded<PeerMessage>();
                remote.MessageReceived += message => messages.Writer.TryWrite(message);
                host.Start();
                remote.Start();
                using var playback = new CooperativePlaybackService(() => host, new FakePlayback());
                playback.PlayClip(new Song { SourcePath = path }, TimeSpan.FromSeconds(1),
                    TimeSpan.FromSeconds(1), ClipPlaybackMode.PlayOnceStop);
                var first = await ReadUntilAsync(messages.Reader, MessageKind.Audio, 0, timeout.Token);
                long firstSequence = BinaryPrimitives.ReadInt64BigEndian(first.Payload);
                Assert.InRange(first.Payload.Length, 9, 2408);
                playback.Pause();
                var reset = await ReadUntilAsync(messages.Reader, MessageKind.AudioReset, firstSequence, timeout.Token);
                long pausedSequence = BinaryPrimitives.ReadInt64BigEndian(reset.Payload);
                var pending = messages.Reader.WaitToReadAsync(timeout.Token).AsTask();
                Assert.NotSame(pending, await Task.WhenAny(pending, Task.Delay(250, timeout.Token)));
                playback.SeekClip(TimeSpan.FromMilliseconds(500));
                playback.Resume();
                var second = await ReadUntilAsync(messages.Reader, MessageKind.Audio, pausedSequence, timeout.Token);
                Assert.True(BinaryPrimitives.ReadInt64BigEndian(second.Payload) > firstSequence);
                using var expected = new ClipAudioReader(path, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(0.5));
                Assert.Equal(expected.Read(2400), second.Payload.AsSpan(8).ToArray());
                playback.Dispose();
                using var nextQuizPlayback = new CooperativePlaybackService(() => host, new FakePlayback());
                nextQuizPlayback.PlayClip(new Song { SourcePath = path }, TimeSpan.FromSeconds(1),
                    TimeSpan.FromSeconds(1), ClipPlaybackMode.PlayOnceStop);
                PeerMessage nextReset;
                do { nextReset = await ReadUntilAsync(messages.Reader, MessageKind.AudioReset, 0, timeout.Token); }
                while (BinaryPrimitives.ReadInt64BigEndian(nextReset.Payload) != 1);
                var nextAudio = await ReadUntilAsync(messages.Reader, MessageKind.Audio, 0, timeout.Token);
                Assert.Equal(2, BinaryPrimitives.ReadInt64BigEndian(nextAudio.Payload));
            }
            finally
            {
                listener.Stop();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task<PeerMessage> ReadUntilAsync(ChannelReader<PeerMessage> reader,
        MessageKind kind, long after, CancellationToken token)
    {
        while (true)
        {
            var message = await reader.ReadAsync(token);
            if (message.Kind == kind && message.Payload.Length >= 8
                && BinaryPrimitives.ReadInt64BigEndian(message.Payload) > after)
                return message;
        }
    }

    private sealed class FakePlayback : IPlaybackService
    {
        public event EventHandler? ClipEnded { add { } remove { } }
        public bool ShouldStopLooping { get; set; }
        public bool IsPlaying { get; private set; }
        public bool IsPaused { get; private set; }
        public float Volume { get; set; }
        public TimeSpan CurrentPosition { get; private set; }
        public TimeSpan ClipStartPosition { get; private set; }
        public TimeSpan ClipDuration { get; private set; }
        public TimeSpan SongPosition => ClipStartPosition + CurrentPosition;
        public TimeSpan SongDuration => TimeSpan.FromSeconds(3);
        public void PlayClip(Song song, TimeSpan startTime, TimeSpan duration, ClipPlaybackMode mode)
        {
            ClipStartPosition = startTime;
            ClipDuration = duration;
            CurrentPosition = TimeSpan.Zero;
            IsPlaying = true;
            IsPaused = false;
        }
        public void Stop() { IsPlaying = false; IsPaused = false; }
        public void Pause() { IsPlaying = false; IsPaused = true; }
        public void Resume() { IsPlaying = true; IsPaused = false; }
        public void RestartClip() { CurrentPosition = TimeSpan.Zero; IsPlaying = true; IsPaused = false; }
        public void SeekClip(TimeSpan position) => CurrentPosition = position;
        public void ExtendClip(TimeSpan newDuration) => ClipDuration = newDuration;
        public void Dispose() => Stop();
    }
}
