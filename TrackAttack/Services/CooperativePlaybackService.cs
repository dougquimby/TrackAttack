using System.Buffers.Binary;
using System.Diagnostics;
using TrackAttack.Models;
using TrackAttack.Multiplayer;

namespace TrackAttack.Services;

/// <summary>Plays locally while sending only the active clip to a connected guest.</summary>
public sealed class CooperativePlaybackService : IPlaybackService
{
    private readonly IPlaybackService local;
    private readonly Func<PeerConnection?> getPeer;
    private readonly object gate = new();
    private CancellationTokenSource? streaming;
    private Song? song;
    private ClipPlaybackMode mode;
    private long generation;
    private bool disposed;

    public event EventHandler? ClipEnded
    {
        add => local.ClipEnded += value;
        remove => local.ClipEnded -= value;
    }

    public event Action<Exception>? StreamingFailed;
    public NAudioPlaybackService? LocalPlayback => local as NAudioPlaybackService;
    public bool ShouldStopLooping { get => local.ShouldStopLooping; set => local.ShouldStopLooping = value; }
    public bool IsPlaying => local.IsPlaying;
    public bool IsPaused => local.IsPaused;
    public float Volume { get => local.Volume; set => local.Volume = value; }
    public TimeSpan CurrentPosition => local.CurrentPosition;
    public TimeSpan ClipStartPosition => local.ClipStartPosition;
    public TimeSpan ClipDuration => local.ClipDuration;
    public TimeSpan SongPosition => local.SongPosition;
    public TimeSpan SongDuration => local.SongDuration;

    public CooperativePlaybackService(Func<PeerConnection?> getPeer, IPlaybackService? playback = null)
    {
        this.getPeer = getPeer;
        local = playback ?? new NAudioPlaybackService();
    }

    public void PlayClip(Song nextSong, TimeSpan startTime, TimeSpan duration, ClipPlaybackMode playbackMode)
    {
        CancelStream();
        song = nextSong;
        mode = playbackMode;
        local.PlayClip(nextSong, startTime, duration, playbackMode);
        SynchronizeGuest();
    }

    public void Stop()
    {
        CancelStream();
        local.Stop();
        song = null;
    }

    public void Pause()
    {
        local.Pause();
        CancelStream();
    }

    public void Resume()
    {
        local.Resume();
        SynchronizeGuest();
    }

    public void RestartClip()
    {
        CancelStream();
        local.RestartClip();
        SynchronizeGuest();
    }

    public void SeekClip(TimeSpan position)
    {
        CancelStream();
        local.SeekClip(position);
        SynchronizeGuest();
    }

    public void ExtendClip(TimeSpan newDuration)
    {
        CancelStream();
        local.ExtendClip(newDuration);
        SynchronizeGuest();
    }

    /// <summary>Starts a fresh guest stream at the host's current clip position.</summary>
    public void SynchronizeGuest()
    {
        if (disposed || song is null || !local.IsPlaying || getPeer() is null)
            return;
        var currentSong = song;
        var clipStart = local.ClipStartPosition;
        var position = local.CurrentPosition;
        var clipDuration = local.ClipDuration;
        if (position >= clipDuration) return;
        CancellationTokenSource source;
        long sequence;
        lock (gate)
        {
            streaming?.Cancel();
            source = new CancellationTokenSource();
            streaming = source;
            sequence = ++generation;
            if (!SendReset(sequence)) { streaming = null; source.Dispose(); return; }
        }
        _ = Task.Run(() => StreamClip(currentSong.SourcePath, clipStart, position, clipDuration, mode, sequence, source));
    }

    private void CancelStream()
    {
        lock (gate)
        {
            streaming?.Cancel();
            streaming = null;
            SendReset(++generation);
        }
    }

    private bool SendReset(long sequence)
    {
        var peer = getPeer();
        if (peer is null) return false;
        var payload = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(payload, sequence);
        return peer.TrySend(MessageKind.AudioReset, payload);
    }

    private void StreamClip(string path, TimeSpan start, TimeSpan position, TimeSpan duration,
        ClipPlaybackMode playbackMode, long sequence, CancellationTokenSource source)
    {
        try
        {
            var token = source.Token;
            var stopwatch = Stopwatch.StartNew();
            long samplesSent = 0;
            do
            {
                using var reader = new ClipAudioReader(path, start + position, duration - position);
                byte[] samples;
                long cycleStart = samplesSent;
                while ((samples = reader.Read(AudioClip.SampleRate / 10)).Length > 0)
                {
                    var due = TimeSpan.FromSeconds((double)samplesSent / AudioClip.SampleRate) - stopwatch.Elapsed;
                    if (due > TimeSpan.Zero && token.WaitHandle.WaitOne(due)) token.ThrowIfCancellationRequested();
                    token.ThrowIfCancellationRequested();
                    var payload = new byte[samples.Length + 8];
                    BinaryPrimitives.WriteInt64BigEndian(payload, sequence);
                    samples.CopyTo(payload, 8);
                    lock (gate)
                    {
                        if (sequence != generation || token.IsCancellationRequested) return;
                        if (getPeer()?.TrySend(MessageKind.Audio, payload) != true) return;
                    }
                    samplesSent += samples.Length;
                }
                if (samplesSent == cycleStart)
                    throw new InvalidDataException("The selected clip could not be decoded.");
                position = TimeSpan.Zero;
            } while (playbackMode == ClipPlaybackMode.Loop && !local.ShouldStopLooping && !token.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException
            or InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            if (!source.IsCancellationRequested)
            {
                if (StreamingFailed is { } failed) failed(exception);
                else Trace.TraceError($"Cooperative audio streaming failed: {exception}");
            }
        }
        finally
        {
            lock (gate)
                if (ReferenceEquals(streaming, source)) streaming = null;
            source.Dispose();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
        local.Dispose();
    }
}
