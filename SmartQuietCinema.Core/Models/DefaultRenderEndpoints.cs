namespace SmartQuietCinema.Core.Models
{
    /// <summary>
    /// The default output roles that SmartQuietCinema may reassign. The communications role is deliberately absent, so no caller can
    /// request a change to it.
    /// </summary>
    public enum RoutedRenderRole
    {
        /// <summary>Games, system sounds, and voice commands.</summary>
        Console,

        /// <summary>Music, movies, and narration.</summary>
        Multimedia,
    }

    /// <summary>The default render endpoints at one point in time, one opaque ID per operating system role.</summary>
    /// <param name="ConsoleId">The endpoint of the console role, or null when there is none.</param>
    /// <param name="MultimediaId">The endpoint of the multimedia role, or null when there is none.</param>
    /// <param name="CommunicationsId">The endpoint of the communications role, or null when there is none. It is read only to verify that it did not change.</param>
    public sealed record DefaultRenderEndpoints(string? ConsoleId, string? MultimediaId, string? CommunicationsId)
    {
        /// <summary>Gets the endpoint of a role that SmartQuietCinema may reassign.</summary>
        /// <param name="role">The role to look up.</param>
        public string? this[RoutedRenderRole role] => role == RoutedRenderRole.Console ? ConsoleId : MultimediaId;
    }
}
