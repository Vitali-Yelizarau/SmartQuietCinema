namespace SmartQuietCinema.Core.Diagnostics
{
    /// <summary>How the previous run of the application probably ended. The log writes the name of the value.</summary>
    public enum PreviousSessionEnd
    {
        /// <summary>It ended normally, or there was none.</summary>
        Completed,

        /// <summary>The application recorded a fatal error itself.</summary>
        FatalError,

        /// <summary>The computer was started again since then, for example after a loss of power or a shutdown that did not wait for the application.</summary>
        SystemRestarted,

        /// <summary>The application was closing, but did not finish.</summary>
        ShutdownInterrupted,

        /// <summary>
        /// The process disappeared without any notice. It was ended by another program, or an error ended it that no code can intercept. These cases cannot be told
        /// apart.
        /// </summary>
        ProcessEnded,

        /// <summary>The marker of the previous run is damaged, so only its existence is known.</summary>
        Unknown,
    }

    /// <summary>What is known about the previous run. It only explains something to the user and never authorizes a change of an audio setting.</summary>
    /// <param name="End">How it probably ended.</param>
    /// <param name="StartedAt">When it started, or null when that is unknown.</param>
    public sealed record PreviousSession(PreviousSessionEnd End, DateTimeOffset? StartedAt = null)
    {
        /// <summary>Gets whether the previous run did not end normally.</summary>
        public bool IsIncomplete => End != PreviousSessionEnd.Completed;
    }
}
