namespace SmartQuietCinema.Core.Models
{
    /// <summary>What a query about the stored output of an application really showed.</summary>
    public enum ApplicationPreferenceState
    {
        /// <summary>The query failed or gave an answer without a verified meaning. Deliberately the value of an uninitialized variable.</summary>
        Unknown,

        /// <summary>Confirmed: the application uses the default output of the system.</summary>
        Default,

        /// <summary>Confirmed: nothing is stored for the application, so it uses the default output of the system.</summary>
        NotStored,

        /// <summary>Confirmed: the application has its own output, and the output is active.</summary>
        Explicit,

        /// <summary>Confirmed: the application has its own output, but the output is not active. Windows plays on the default output meanwhile.</summary>
        ExplicitUnavailable,

        /// <summary>The system refused the query, for example for a protected application.</summary>
        AccessDenied,

        /// <summary>This version of the system offers no known way to read the output.</summary>
        Unsupported,

        /// <summary>
        /// The system does not answer through this process, although it runs. This is normal for a helper process without audio and for an application that has
        /// just started. Another process of the application or a later query can answer.
        /// </summary>
        NotAnswering,

        /// <summary>The process ended before or during the query.</summary>
        ProcessEnded,
    }

    /// <summary>
    /// The stored output of one application for one role. A failure is a state of its own and never looks like the default output, because a wrong
    /// conclusion would overwrite a setting of the user.
    /// </summary>
    public sealed record ApplicationPreference
    {
        /// <summary>The application is confirmed to use the default output.</summary>
        public static readonly ApplicationPreference Default = new(ApplicationPreferenceState.Default, null);

        /// <summary>The system is confirmed to have no stored output.</summary>
        public static readonly ApplicationPreference NotStored = new(ApplicationPreferenceState.NotStored, null);

        /// <summary>Creates a consistent result.</summary>
        /// <param name="state">The state.</param>
        /// <param name="endpointId">The endpoint, only for explicit states.</param>
        private ApplicationPreference(ApplicationPreferenceState state, string? endpointId) => (State, EndpointId) = (state, endpointId);

        /// <summary>Gets what the query showed.</summary>
        public ApplicationPreferenceState State { get; }

        /// <summary>Gets the opaque ID of the own output, or null in every state that is not explicit.</summary>
        public string? EndpointId { get; }

        /// <summary>Gets whether the query succeeded with a verified meaning. Nothing may be changed on the basis of another result.</summary>
        public bool IsConfirmed => FollowsDefault || EndpointId is not null;

        /// <summary>Gets whether the application is confirmed to have no own output.</summary>
        public bool FollowsDefault => State is ApplicationPreferenceState.Default or ApplicationPreferenceState.NotStored;

        /// <summary>Creates a confirmed own output.</summary>
        /// <param name="endpointId">The opaque ID of the endpoint. An empty answer of the system is not an endpoint.</param>
        /// <param name="isActive">Whether the endpoint is active.</param>
        /// <returns>The result.</returns>
        public static ApplicationPreference ForEndpoint(string endpointId, bool isActive = true)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
            return new(isActive ? ApplicationPreferenceState.Explicit : ApplicationPreferenceState.ExplicitUnavailable, endpointId);
        }

        /// <summary>Creates the result of a query that confirmed nothing.</summary>
        /// <param name="reason">Why. A confirmed state is refused.</param>
        /// <returns>The result.</returns>
        public static ApplicationPreference Unconfirmed(ApplicationPreferenceState reason) => reason is ApplicationPreferenceState.Unknown or ApplicationPreferenceState.AccessDenied or ApplicationPreferenceState.Unsupported or ApplicationPreferenceState.NotAnswering or ApplicationPreferenceState.ProcessEnded
            ? new(reason, null) : throw new ArgumentOutOfRangeException(nameof(reason), reason, "The state is a confirmed one.");

        /// <summary>Checks whether the result is confirmed and names a certain assignment.</summary>
        /// <param name="endpointId">The endpoint, or null for the default output of the system.</param>
        /// <returns>Whether it is that assignment. Always false for an unconfirmed result.</returns>
        public bool IsAssignment(string? endpointId) => endpointId is null ? FollowsDefault : AudioEndpointSnapshot.IsSameEndpoint(EndpointId, endpointId);
    }
}
