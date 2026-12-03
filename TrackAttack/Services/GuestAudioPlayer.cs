using System.Buffers.Binary;
using NAudio.Wave;
using TrackAttack.Multiplayer;

namespace TrackAttack.Services;

internal interface IGuestAudioPlayer : IDisposable
{
    event Action<Exception>? PlaybackFailed;
    float Volume { get; set; }
    void Process(PeerMessage message);
    void Reset(bool newQuiz);
}

/// <summary>Plays the host's current bounded stream, discarding stale audio after a reset.</summary>
public sealed class GuestAudioPlayer : IGuestAudioPlayer
{
    private readonly object gate = new();
    private readonly BufferedWaveProvider buffer = new(AudioClip.Format, TimeSpan.FromSeconds(3));
    private readonly WaveOut output = new();
    private long generation;
    private bool started;
    private bool disposed;

    public event Action<Exception>? PlaybackFailed;

    /// <summary>Gets or sets the guest's local playback gain from 0 to 1.</summary>
    public float Volume
    {
        get { lock (gate) return output.Volume; }
        set
        {
            if (!float.IsFinite(value) || value is < 0 or > 1)
                throw new ArgumentOutOfRangeException(nameof(value));
            lock (gate)
            {
                if (!disposed) output.Volume = value;
            }
        }
    }

    public GuestAudioPlayer()
    {
        output.PlaybackStopped += OnPlaybackStopped;
        try { output.Init(buffer); }
        catch
        {
            output.PlaybackStopped -= OnPlaybackStopped;
            output.Dispose();
            throw;
        }
    }

    /// <summary>Stops buffered audio and optionally starts a fresh sequence for a new quiz.</summary>
    public void Reset(bool newQuiz)
    {
        lock (gate)
        {
            if (disposed) return;
            output.Stop();
            buffer.ClearBuffer();
            started = false;
            if (newQuiz) generation = 0;
        }
    }

    public void Process(PeerMessage message)
    {
        if (message.Kind is not (MessageKind.Audio or MessageKind.AudioReset)) return;
        if (message.Payload.Length < 8 || (message.Kind == MessageKind.AudioReset && message.Payload.Length != 8))
            throw new InvalidDataException("Invalid audio message.");
        long sequence = BinaryPrimitives.ReadInt64BigEndian(message.Payload);
        if (sequence < 1) throw new InvalidDataException("Invalid audio sequence.");
        lock (gate)
        {
            if (disposed) return;
            if (message.Kind == MessageKind.AudioReset)
            {
                if (sequence <= generation) return;
                generation = sequence;
                output.Stop();
                buffer.ClearBuffer();
                started = false;
                return;
            }
            if (sequence != generation) return;
            if (message.Payload.Length == 8) throw new InvalidDataException("Empty audio message.");
            var pcm = AudioClip.Decode(message.Payload.AsSpan(8));
            buffer.AddSamples(pcm, 0, pcm.Length);
            if (!started && buffer.BufferedDuration >= TimeSpan.FromMilliseconds(200))
            {
                output.Play();
                started = true;
            }
        }
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
            PlaybackFailed?.Invoke(e.Exception);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            output.PlaybackStopped -= OnPlaybackStopped;
            output.Dispose();
        }
    }
}
