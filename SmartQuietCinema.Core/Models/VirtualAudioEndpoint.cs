using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Core.Models
{
    /// <summary>
    /// The virtual audio devices whose playback can be captured for processing. The order is the priority: when several are present, the
    /// lower value is used.
    /// </summary>
    public enum VirtualAudioTransport
    {
        /// <summary>The SmartQuietCinema virtual audio driver.</summary>
        SmartQuietCinema,

        /// <summary>The standard VB-Audio VB-CABLE.</summary>
        VbCable,
    }

    /// <summary>An active render endpoint of a known virtual audio device, described by the properties that decide whether it can be used.</summary>
    /// <param name="Id">The opaque endpoint ID.</param>
    /// <param name="Transport">The virtual device, identified by its hardware ID and never by a display name.</param>
    /// <param name="IsSpeaker">
    /// Whether the endpoint has the speaker form factor. VB-CABLE has two render endpoints with the same hardware identity: CABLE Input is a
    /// speaker and CABLE In 16ch is not.
    /// </param>
    /// <param name="DriverVersion">The installed driver version, or null when it is unknown. It is required only for VB-CABLE.</param>
    /// <param name="MixFormat">The shared mix format, or null when it could not be read. Starting the route then reports the platform error.</param>
    public sealed record VirtualAudioEndpoint(string Id, VirtualAudioTransport Transport, bool IsSpeaker = true, Version? DriverVersion = null, AudioStreamFormat? MixFormat = null);
}
