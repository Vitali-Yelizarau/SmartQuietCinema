using NAudio.CoreAudioApi;
using NAudio.Wave;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Platform.Windows.Routing
{
    /// <summary>Translates NAudio WASAPI format descriptions into the platform-independent routing format.</summary>
    internal static class WasapiStreamFormat
    {
        private const int StereoChannels = 2;

        /// <summary>
        /// Converts plain and extensible formats without treating packed PCM or an unknown speaker layout as float stereo.
        /// </summary>
        /// <param name="format">A WASAPI mix or stream format.</param>
        /// <returns>The equivalent routing format.</returns>
        /// <remarks>
        /// A plain stereo <c>WAVEFORMATEX</c> has no channel mask; Windows defines its channel order as front left then front right,
        /// so it is reported with <see cref="AudioStreamFormat.FrontLeftRightMask"/>. Other plain channel counts report no mask.
        /// </remarks>
        internal static AudioStreamFormat ToRouteFormat(WaveFormat format)
        {
            ArgumentNullException.ThrowIfNull(format);
            if (format is WaveFormatExtensible extensible)
            {
                bool isFloat = extensible.SubFormat == AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT;
                return new(format.SampleRate, format.Channels, format.BitsPerSample, extensible.ValidBitsPerSample, format.BlockAlign, isFloat, unchecked((uint)extensible.ChannelMask));
            }

            uint mask = format.Channels == StereoChannels ? AudioStreamFormat.FrontLeftRightMask : 0;
            return new(format.SampleRate, format.Channels, format.BitsPerSample, format.BitsPerSample, format.BlockAlign, format.Encoding == WaveFormatEncoding.IeeeFloat, mask);
        }
    }
}
