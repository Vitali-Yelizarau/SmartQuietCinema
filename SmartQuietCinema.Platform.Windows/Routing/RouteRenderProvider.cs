using NAudio.Wave;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Platform.Windows.Routing
{
    /// <summary>Adapts the player's pull model to the session's render callback and declares the application stream format.</summary>
    /// <remarks>
    /// The declared format is always <see cref="AudioStreamFormat.RouteFormat"/>, never the endpoint mix format. NAudio initializes the
    /// shared stream with the provider format, so declaring another rate would play 48 kHz frames at the wrong speed.
    /// </remarks>
    /// <param name="fill">Fills one complete buffer of interleaved route frames.</param>
    internal sealed class RouteRenderProvider(AudioRenderCallback fill) : WaveProvider32(AudioStreamFormat.RouteFormat.SampleRate, AudioStreamFormat.RouteFormat.Channels)
    {
        /// <summary>Fills the complete request; a short read would make NAudio treat the source as ended.</summary>
        /// <param name="buffer">The requested float samples.</param>
        /// <returns>The full requested sample count.</returns>
        public override int Read(Span<float> buffer)
        {
            fill(buffer);
            return buffer.Length;
        }
    }
}
