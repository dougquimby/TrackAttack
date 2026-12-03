using NAudio.Wave;

namespace TrackAttack.Services;

internal sealed class DelayedSampleProvider : ISampleProvider
{
    private readonly ISampleProvider source;
    private readonly float[] delay;
    private int position;
    private bool receivedSamples;
    private bool sourceEnded;
    private int tailRemaining;

    public WaveFormat WaveFormat => source.WaveFormat;

    public DelayedSampleProvider(ISampleProvider source, TimeSpan duration)
    {
        this.source = source;
        if (duration < TimeSpan.Zero || duration > TimeSpan.FromSeconds(5))
            throw new ArgumentOutOfRangeException(nameof(duration));
        int frames = checked((int)Math.Round(duration.TotalSeconds * source.WaveFormat.SampleRate));
        delay = new float[checked(frames * source.WaveFormat.Channels)];
    }

    public int Read(float[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> buffer)
    {
        if (buffer.IsEmpty) return 0;
        int read = sourceEnded ? 0 : source.Read(buffer);
        if (read == 0)
        {
            if (!sourceEnded)
            {
                sourceEnded = true;
                tailRemaining = receivedSamples ? delay.Length : 0;
            }
            int tail = Math.Min(buffer.Length, tailRemaining);
            for (int i = 0; i < tail; i++)
            {
                buffer[i] = delay[position];
                position = (position + 1) % delay.Length;
            }
            tailRemaining -= tail;
            return tail;
        }
        receivedSamples = true;
        for (int i = 0; i < read; i++)
        {
            if (delay.Length == 0) break;
            float sample = buffer[i];
            buffer[i] = delay[position];
            delay[position] = sample;
            position = (position + 1) % delay.Length;
        }
        return read;
    }
}
