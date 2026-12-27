
namespace SmartQuietCinema.Core.Models
{
    /// <summary>
    /// Represents an audio output device available
    /// on the current operating system.
    /// </summary>
    /// <param name="Id">
    /// An opaque identifier assigned to the audio endpoint
    /// by the operating system.
    /// </param>
    /// <param name="Name">
    /// A human-readable device name intended
    /// for display in the user interface.
    /// </param>
    /// <param name="IsRouteTarget">
    /// Whether the device can be selected for processed audio: verified physical
    /// hardware with any shared mix format. Starting playback can still fail.
    /// </param>
    public sealed record AudioOutputDevice(string Id, string Name, bool IsRouteTarget = false);
}
