namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Reports changes of the audio devices and of the default outputs without exposing a platform audio API.</summary>
    /// <remarks>
    /// The event carries no device, because the notification can be older than the current state. Observers query the current endpoints instead.
    /// Disposing the monitor ends the notifications.
    /// </remarks>
    public interface IAudioEndpointMonitor : IDisposable
    {
        /// <summary>
        /// Occurs after a device appeared, disappeared, or was enabled or disabled, after a default output changed, and after the computer resumed from sleep. It
        /// is raised on a system thread, often several times for one device, so handlers must return at once: no waiting, no audio call, and no lock that an
        /// audio operation can hold.
        /// </summary>
        event Action? Changed;
    }
}
