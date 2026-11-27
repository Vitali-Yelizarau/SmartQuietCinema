using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Tests;

/// <summary>Checks ordering, alignment, bounds, and concurrency of the processed-audio FIFO used by routing sessions.</summary>
public sealed class InterleavedFrameFifoTests
{
    private const int Stereo = 2;

    /// <summary>
    /// Writes and reads frames in varying block sizes across many wraparounds and expects the exact frame sequence with left
    /// and right samples still paired. Prevents index arithmetic errors at the wrap point and channel swaps.
    /// </summary>
    [Fact]
    public void PreservesFrameOrderAndChannelsAcrossWraparound()
    {
        var fifo = new InterleavedFrameFifo(7, Stereo);
        int[] writeSizes = [3, 5, 1, 4, 2, 6];
        int[] readSizes = [2, 4, 3, 1, 5];
        int nextWrite = 0, nextRead = 0;
        for (int step = 0; step < 200; step++)
        {
            int frames = Math.Min(writeSizes[step % writeSizes.Length], fifo.CapacityFrames - fifo.OccupancyFrames);
            nextWrite += fifo.Write(Frames(nextWrite, frames));
            var destination = new float[readSizes[step % readSizes.Length] * Stereo];
            int read = fifo.Read(destination);
            for (int i = 0; i < read; i++, nextRead++) AssertFrame(nextRead, destination, i);
        }
        Assert.True(nextRead > 100);
    }

    /// <summary>A write larger than the free space accepts only the frames that fit and keeps the buffered frames, never growing.</summary>
    [Fact]
    public void RejectsFramesBeyondCapacityWithoutOverwriting()
    {
        var fifo = new InterleavedFrameFifo(4, Stereo);
        Assert.Equal(3, fifo.Write(Frames(0, 3)));
        Assert.Equal(1, fifo.Write(Frames(3, 3)));
        Assert.Equal(0, fifo.Write(Frames(6, 1)));
        Assert.Equal(4, fifo.OccupancyFrames);
        var destination = new float[4 * Stereo];
        Assert.Equal(4, fifo.Read(destination));
        for (int i = 0; i < 4; i++) AssertFrame(i, destination, i);
    }

    /// <summary>Reading more than is buffered copies only the available frames and leaves the rest of the destination untouched.</summary>
    [Fact]
    public void ShortReadReportsOnlyAvailableFrames()
    {
        var fifo = new InterleavedFrameFifo(8, Stereo);
        fifo.Write(Frames(0, 2));
        float[] destination = Enumerable.Repeat(-9f, 5 * Stereo).ToArray();
        Assert.Equal(2, fifo.Read(destination));
        Assert.All(destination[(2 * Stereo)..], sample => Assert.Equal(-9f, sample));
    }

    /// <summary>Partial frames are rejected so stereo alignment can never shift by one sample.</summary>
    [Fact]
    public void RejectsPartialFrames()
    {
        var fifo = new InterleavedFrameFifo(8, Stereo);
        Assert.Throws<ArgumentException>(() => fifo.Write(new float[3]));
        Assert.Throws<ArgumentException>(() => fifo.Read(new float[3]));
    }

    /// <summary>
    /// A producer and a consumer thread exchange one million frames through a small ring with irregular block sizes. Every
    /// frame must arrive once, in order, with intact channels. Detects publication-ordering races between the two counters.
    /// </summary>
    [Fact]
    public async Task ConcurrentProducerAndConsumerDeliverEveryFrameInOrder()
    {
        const int TotalFrames = 1_000_000;
        var fifo = new InterleavedFrameFifo(97, Stereo);
        var producer = Task.Run(() =>
        {
            int next = 0;
            var block = new float[13 * Stereo];
            while (next < TotalFrames)
            {
                int frames = Math.Min(1 + next % 13, TotalFrames - next);
                for (int i = 0; i < frames; i++) WriteFrame(next + i, block, i);
                next += fifo.Write(block.AsSpan(0, frames * Stereo));
            }
        });
        var consumer = Task.Run(() =>
        {
            int next = 0;
            var block = new float[11 * Stereo];
            while (next < TotalFrames)
            {
                int read = fifo.Read(block.AsSpan(0, (1 + next % 11) * Stereo));
                for (int i = 0; i < read; i++, next++)
                {
                    if (block[i * Stereo] != Left(next) || block[i * Stereo + 1] != Right(next)) throw new InvalidOperationException($"Frame {next} was corrupted or reordered.");
                }
            }
        });
        await Task.WhenAll(producer, consumer).WaitAsync(TimeSpan.FromSeconds(30));
    }

    /// <summary>Creates interleaved test frames whose values identify the frame and channel.</summary>
    internal static float[] Frames(int first, int count)
    {
        var samples = new float[count * Stereo];
        for (int i = 0; i < count; i++) WriteFrame(first + i, samples, i);
        return samples;
    }

    /// <summary>Writes the identifying values of one frame.</summary>
    private static void WriteFrame(int frame, float[] samples, int slot)
    {
        samples[slot * Stereo] = Left(frame);
        samples[slot * Stereo + 1] = Right(frame);
    }

    /// <summary>Asserts that a slot holds the identifying values of the expected frame.</summary>
    private static void AssertFrame(int frame, float[] samples, int slot)
    {
        Assert.Equal(Left(frame), samples[slot * Stereo]);
        Assert.Equal(Right(frame), samples[slot * Stereo + 1]);
    }

    /// <summary>Left-channel identifier; exactly representable as float for the tested frame counts.</summary>
    internal static float Left(int frame) => frame;

    /// <summary>Right-channel identifier, distinct from every left value.</summary>
    internal static float Right(int frame) => -frame - 0.5f;
}
