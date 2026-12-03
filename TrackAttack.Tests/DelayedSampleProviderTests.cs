using NAudio.Wave;
using TrackAttack.Services;

namespace TrackAttack.Tests;

public sealed class DelayedSampleProviderTests
{
    [Fact]
    public void DelaysBothChannelsAcrossReadBoundaries()
    {
        var source = new TestSamples([1, 2, 3, 4, 5, 6, 7, 8]);
        var provider = new DelayedSampleProvider(source, TimeSpan.FromMilliseconds(2));
        var first = new float[3];
        var second = new float[5];
        Assert.Equal(3, provider.Read(first, 0, first.Length));
        Assert.Equal(5, provider.Read(second, 0, second.Length));
        Assert.Equal([0, 0, 0], first);
        Assert.Equal([0, 1, 2, 3, 4], second);
    }

    [Fact]
    public void DrainsDelayedTailWhenSourceEnds()
    {
        var provider = new DelayedSampleProvider(new TestSamples([1, 2]), TimeSpan.FromMilliseconds(2));
        var buffer = new float[4];
        Assert.Equal(2, provider.Read(buffer, 0, 2));
        Assert.Equal([0, 0], buffer[..2]);
        Assert.Equal(3, provider.Read(buffer, 0, 3));
        Assert.Equal([0, 0, 1], buffer[..3]);
        Assert.Equal(1, provider.Read(buffer, 0, 4));
        Assert.Equal(2, buffer[0]);
        Assert.Equal(0, provider.Read(buffer, 0, 4));
    }

    [Fact]
    public void EmptySourceDoesNotEmitSilence()
    {
        var provider = new DelayedSampleProvider(new TestSamples([]), TimeSpan.FromMilliseconds(2));
        Assert.Equal(0, provider.Read(new float[4], 0, 4));
    }

    [Fact]
    public void ZeroDelayPassesThroughWithoutTail()
    {
        var provider = new DelayedSampleProvider(new TestSamples([1, 2]), TimeSpan.Zero);
        var buffer = new float[4];
        Assert.Equal(2, provider.Read(buffer, 0, buffer.Length));
        Assert.Equal([1, 2], buffer[..2]);
        Assert.Equal(0, provider.Read(buffer, 0, buffer.Length));
    }

    private sealed class TestSamples(float[] samples) : ISampleProvider
    {
        private int index;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(1000, 2);
        public int Read(float[] buffer, int offset, int count)
            => Read(buffer.AsSpan(offset, count));
        public int Read(Span<float> buffer)
        {
            int read = Math.Min(buffer.Length, samples.Length - index);
            samples.AsSpan(index, read).CopyTo(buffer);
            index += read;
            return read;
        }
    }
}
