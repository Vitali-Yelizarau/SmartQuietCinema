namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Tells whether somebody can see and answer a question of the application, without exposing a platform session API.</summary>
    public interface IUserPresence
    {
        /// <summary>Gets whether a user operates the computer and the session of the application is not locked. Assumed until the first sleep.</summary>
        bool CanInteract { get; }

        /// <summary>Occurs when <see cref="CanInteract"/> may have changed. Can be raised on any thread, so handlers must return at once.</summary>
        event Action? Changed;
    }
}
