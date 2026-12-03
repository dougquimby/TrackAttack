using System.Buffers.Binary;
using NAudio.Codecs;
using NAudio.Wave;

namespace TrackAttack.Multiplayer;

/// <summary>Decodes a bounded section of a local track into the prototype's mono audio format.</summary>
public sealed class ClipAudioReader : IDisposable
{
    private readonly WaveStream reader;
    private readonly MediaFoundationResampler resampler;
    private long remainingSamples;

    public ClipAudioReader(string path, TimeSpan start, TimeSpan duration)
    {
        if (start < TimeSpan.Zero || duration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(duration));
        string extension = Path.GetExtension(path);
        if (!extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".flac", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Only local MP3 and FLAC tracks are supported.", nameof(path));
        reader = extension.Equals(".flac", StringComparison.OrdinalIgnoreCase)
            ? new MediaFoundationReader(path)
            : new AudioFileReader(path);
        try
        {
            if (start >= reader.TotalTime)
                throw new ArgumentOutOfRangeException(nameof(start), "The clip starts after the track ends.");
            reader.CurrentTime = start;
            remainingSamples = (long)Math.Floor(duration.TotalSeconds * AudioClip.SampleRate);
            resampler = new MediaFoundationResampler(reader, AudioClip.Format);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    public byte[] Read(int maximumSamples)
    {
        if (maximumSamples <= 0) throw new ArgumentOutOfRangeException(nameof(maximumSamples));
        var pcm = new byte[(int)Math.Min(remainingSamples, maximumSamples) * 2];
        int count = 0;
        while (count < pcm.Length)
        {
            int read = resampler.Read(pcm.AsSpan(count));
            if (read == 0) break;
            count += read;
        }
        if ((count & 1) != 0) throw new InvalidDataException("The decoder returned an incomplete sample.");
        remainingSamples -= count / 2;
        var encoded = new byte[count / 2];
        for (int i = 0; i < encoded.Length; i++)
            encoded[i] = MuLawEncoder.LinearToMuLawSample(BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i * 2, 2)));
        return encoded;
    }

    public void Dispose()
    {
        resampler.Dispose();
        reader.Dispose();
    }
}
