using NAudio.Wave;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Platform.Windows.Routing;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks that the application stream keeps the internal 48 kHz stereo format while outputs with other mix formats stay selectable.
/// The conversion itself is done by Windows and is not exercised here; no audio device is opened.
/// </summary>
public sealed class RouteOutputFormatTests
{
    /// <summary>
    /// The provider that initializes the WASAPI stream must declare 48 kHz stereo float32. Prevents declaring the endpoint mix format,
    /// which would play route frames at the wrong speed on a 44.1 kHz or 96 kHz device.
    /// </summary>
    [Fact]
    public void PlaybackProviderDeclaresTheRouteFormat()
    {
        WaveFormat format = new RouteRenderProvider(_ => { }).WaveFormat;
        AudioStreamFormat route = AudioStreamFormat.RouteFormat;
        Assert.Equal((48000, 2, 32), (route.SampleRate, route.Channels, route.BitsPerSample));
        Assert.Equal(WaveFormatEncoding.IeeeFloat, format.Encoding);
        Assert.Equal((route.SampleRate, route.Channels, route.BitsPerSample, route.BlockAlign), (format.SampleRate, format.Channels, format.BitsPerSample, format.BlockAlign));
    }

    /// <summary>
    /// A read must forward the complete buffer to the session once and report all samples.
    /// Prevents a short read, which NAudio treats as the end of the source.
    /// </summary>
    [Fact]
    public void PlaybackProviderFillsTheCompleteRequest()
    {
        const int Samples = 960;
        int calls = 0;
        var provider = new RouteRenderProvider(buffer => { calls++; buffer.Fill(0.25f); });
        float[] output = new float[Samples];
        Assert.Equal(Samples, provider.Read(output.AsSpan()));
        Assert.Equal(1, calls);
        Assert.All(output, sample => Assert.Equal(0.25f, sample));
    }

    /// <summary>
    /// A physical output is selectable at every common sample rate and channel count, although only the route format itself is accepted
    /// inside the route. Prevents the output mix format from being restricted again, or the internal format from being relaxed with it.
    /// </summary>
    [Theory]
    [InlineData(48000, 2)]
    [InlineData(44100, 2)]
    [InlineData(88200, 2)]
    [InlineData(96000, 2)]
    [InlineData(176400, 2)]
    [InlineData(192000, 2)]
    [InlineData(48000, 6)]
    [InlineData(44100, 8)]
    public void PhysicalOutputIsSelectableWithAnyMixFormat(int sampleRate, int channels)
    {
        uint mask = channels switch { 2 => AudioStreamFormat.FrontLeftRightMask, 6 => 0x3Fu, _ => 0x63Fu };
        var mix = new AudioStreamFormat(sampleRate, channels, 32, 32, channels * sizeof(float), true, mask);
        Assert.True(AudioRouteRequirements.IsPlaybackCandidate(isPhysicalHardware: true, mix));
        Assert.Equal(sampleRate == 48000 && channels == 2, AudioRouteRequirements.IsSupportedFormat(mix));
    }

    /// <summary>
    /// An endpoint that is not verified physical hardware, such as the virtual endpoint, and a device whose mix format cannot be read are
    /// never offered. Prevents a feedback route now that the mix format no longer filters outputs.
    /// </summary>
    [Fact]
    public void VirtualOrUnreadableOutputIsNotSelectable()
    {
        Assert.False(AudioRouteRequirements.IsPlaybackCandidate(isPhysicalHardware: false, AudioStreamFormat.RouteFormat));
        Assert.False(AudioRouteRequirements.IsPlaybackCandidate(isPhysicalHardware: true, mixFormat: null));
        Assert.False(AudioRouteRequirements.IsPlaybackCandidate(isPhysicalHardware: true, default(AudioStreamFormat)));
    }
}
