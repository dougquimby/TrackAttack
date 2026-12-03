using System.Buffers.Binary;
using NAudio.Codecs;
using NAudio.Wave;

namespace TrackAttack.Multiplayer;

public static class AudioClip
{
    public const int SampleRate = 24000;
    public const int MaximumSeconds = 30;
    public const int MaximumSamples = SampleRate * MaximumSeconds;
    public static WaveFormat Format => new(SampleRate, 16, 1);

    public static byte[] Load(string path, double startSeconds, int durationSeconds)
    {
        if (startSeconds < 0 || !double.IsFinite(startSeconds) ||
            durationSeconds is < 1 or > MaximumSeconds)
            throw new ArgumentException("Start must be nonnegative and duration must be between 1 and 30 seconds.");
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".flac", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a local MP3 or FLAC file.");

        using WaveStream reader = extension.Equals(".flac", StringComparison.OrdinalIgnoreCase)
            ? new MediaFoundationReader(path)
            : new AudioFileReader(path);
        if (startSeconds >= reader.TotalTime.TotalSeconds)
            throw new ArgumentException("The start position must be within the track.");
        reader.CurrentTime = TimeSpan.FromSeconds(startSeconds);
        using var resampler = new MediaFoundationResampler(reader, Format);
        var pcm = new byte[durationSeconds * SampleRate * 2];
        int count = 0;
        while (count < pcm.Length)
        {
            int read = resampler.Read(pcm.AsSpan(count));
            if (read == 0) break;
            count += read;
        }
        if (count < 2 || count % 2 != 0)
            throw new InvalidDataException("The decoder returned no complete audio samples.");
        var encoded = new byte[count / 2];
        for (int i = 0; i < encoded.Length; i++)
            encoded[i] = MuLawEncoder.LinearToMuLawSample(BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i * 2, 2)));
        return encoded;
    }

    public static byte[] Decode(ReadOnlySpan<byte> encoded)
    {
        var pcm = new byte[encoded.Length * 2];
        for (int i = 0; i < encoded.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2, 2), MuLawDecoder.MuLawToLinearSample(encoded[i]));
        return pcm;
    }
}
