namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>A change of the system power state that concerns running applications. Sleep and hibernation are not distinguished.</summary>
    public enum SystemPowerEvent
    {
        /// <summary>The computer is about to sleep or hibernate. The process can stop at any moment from now on.</summary>
        Suspending,

        /// <summary>The computer resumed. Nobody has to be present: a timer or the network can have woken it.</summary>
        Resumed,

        /// <summary>The computer resumed and a user operates it. Follows <see cref="Resumed"/>, possibly much later.</summary>
        ResumedByUser,
    }

    /// <summary>Reports sleep and resume without exposing a platform power API.</summary>
    /// <remarks>
    /// Notifications can be repeated, delayed or missing: a computer whose battery fails sleeps without a warning. <see cref="SleepTime"/> therefore shows
    /// independently of them whether the computer has slept. The display, the session lock, minimized windows and disconnected devices never cause an event.
    /// </remarks>
    public interface ISystemPowerMonitor : IDisposable
    {
        /// <summary>
        /// Occurs when the power state changes. It is raised on a system thread that the operating system waits for before it sleeps, so handlers must
        /// return at once: no waiting, no audio call, and no lock that an audio operation can hold.
        /// </summary>
        event Action<SystemPowerEvent>? Changed;

        /// <summary>
        /// Gets how long the computer has slept since it was started. It only grows while the computer sleeps, apart from a jitter of some milliseconds.
        /// Audio threads read it for every buffer, so it takes no lock and allocates nothing.
        /// </summary>
        TimeSpan SleepTime { get; }
    }
}
