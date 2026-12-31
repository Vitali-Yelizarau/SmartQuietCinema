namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Reports that a route ended because the computer is about to sleep or has slept since the route was opened. Its buffers contain sound from before the
    /// sleep and must not be played. This is neither a device failure nor a processing failure.
    /// </summary>
    public sealed class AudioRouteInterruptedException() : InvalidOperationException("A sleep of the computer has ended the audio route.");
}
