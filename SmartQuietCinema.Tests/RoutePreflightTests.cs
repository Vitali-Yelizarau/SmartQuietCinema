using SmartQuietCinema.Tools.VirtualAudioProbe;

namespace SmartQuietCinema.Tests;

/// <summary>Tests the first routing milestone without opening devices or changing the Windows playback policy.</summary>
public sealed class RoutePreflightTests
{
    /// <summary>Opaque endpoint IDs that differ only in case must still be rejected as a feedback path.</summary>
    [Fact]
    public void RejectsTheSameEndpointInBothRoles() => Assert.Throws<ArgumentException>(() => RoutePreflight.ValidateEndpointPair("Endpoint-A", "endpoint-a"));

    /// <summary>Distinct opaque IDs survive the initial check, preserving explicit selection before hardware and format validation.</summary>
    [Fact]
    public void AcceptsDistinctExplicitEndpointIds() => RoutePreflight.ValidateEndpointPair("Endpoint-A", "Endpoint-B");

    /// <summary>Allows only directly forwardable stereo float frames, preventing accidental resampling, channel remapping, or packed-PCM reinterpretation.</summary>
    [Theory]
    [InlineData(48000, 2, 32, 32, 8, true, 0x3u, true)]
    [InlineData(44100, 2, 32, 32, 8, true, 0x3u, false)]
    [InlineData(48000, 6, 32, 32, 24, true, 0x3Fu, false)]
    [InlineData(48000, 2, 32, 32, 8, false, 0x3u, false)]
    [InlineData(48000, 2, 32, 24, 8, true, 0x3u, false)]
    [InlineData(48000, 2, 32, 32, 4, true, 0x3u, false)]
    [InlineData(48000, 2, 32, 32, 8, true, 0u, false)]
    public void RequiresCompatibleStereoMixFormat(int rate, int channels, int bits, int validBits, int stride, bool isFloat, uint mask, bool expected)
        => Assert.Equal(expected, RoutePreflight.SupportsMixFormat(rate, channels, bits, validBits, stride, isFloat, mask));
}
