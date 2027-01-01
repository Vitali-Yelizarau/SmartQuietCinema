namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Reports that an application begins to use audio, without exposing a platform audio API.</summary>
    public interface IAudioSessionMonitor
    {
        /// <summary>Starts to report new playback sessions on the outputs that are active at this moment. Opens no audio stream and changes nothing.</summary>
        /// <param name="onSessionCreated">
        /// Called on a system thread for every new session, also for the same application again. It must only signal: the system waits for it, and audio objects must
        /// not be used in it.
        /// </param>
        /// <returns>The registration. Disposing it ends the reports. After a change of the devices the caller has to register again.</returns>
        IDisposable Watch(Action onSessionCreated);
    }

    /// <summary>Tells whether the user watches or plays something that fills the screen, so a notification should wait.</summary>
    public interface IFullscreenState
    {
        /// <summary>Gets whether another program fills the screen now. False when the system does not tell.</summary>
        bool IsFullscreen { get; }
    }
}
