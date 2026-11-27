using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Tools.VirtualAudioProbe;

namespace SmartQuietCinema.Tests;

/// <summary>Exercises the actual HDA content gate with known source, channel, and DSP transformations.</summary>
public sealed class RouteContentTests
{
    /// <summary>
    /// Delayed processed stereo with fixed channel gains and DC offsets passes. Prevents false rejections from expected shared-mode mixing.
    /// </summary>
    [Fact]
    public void AcceptsDelayedProcessedStereoWithFixedGainAndOffset()
    {
        int rate = AudioStreamFormat.RouteFormat.SampleRate;
        int offset = rate / 3 + 17;
        float[][] reference = RouteContent.BuildReference(4 * rate, out int latency);
        var samples = new float[3 * rate * 2];
        for (int i = 0; i < samples.Length / 2; i++)
        {
            samples[2 * i] = 0.7f * reference[0][offset + i] + 0.006f;
            samples[2 * i + 1] = 0.8f * reference[1][offset + i] - 0.004f;
        }
        Assert.True(RouteContent.Verify(samples, reference, latency, rate / 2, TextWriter.Null));
    }

    /// <summary>
    /// Silence, unrelated PCM, swapped channels, and an aligned constant-gain bypass are rejected. Prevents a false DSP PASS from audio presence or correlation alone.
    /// </summary>
    /// <param name="input">The nonconforming signal supplied in place of processed stereo.</param>
    [Theory]
    [InlineData("silence")]
    [InlineData("unrelated")]
    [InlineData("swapped")]
    [InlineData("dry")]
    public void RejectsUnverifiedContent(string input)
    {
        int rate = AudioStreamFormat.RouteFormat.SampleRate;
        float[][] reference = RouteContent.BuildReference(4 * rate, out int latency);
        var samples = new float[3 * rate * 2];
        int offset = rate / 4;
        if (input == "dry") RouteContent.FillStimulus(samples, (offset - latency) * 2L, rate);
        if (input == "swapped")
        {
            for (int i = 0; i < samples.Length / 2; i++)
            {
                samples[2 * i] = reference[1][offset + i];
                samples[2 * i + 1] = reference[0][offset + i];
            }
        }
        if (input == "unrelated")
        {
            for (int i = 0; i < samples.Length; i++) samples[i] = 0.04f * MathF.Sin(i * 0.1f);
        }
        Assert.False(RouteContent.Verify(samples, reference, latency, offset, TextWriter.Null));
    }
}
