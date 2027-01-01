using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>The listed applications of one output.</summary>
    /// <param name="EndpointId">The opaque ID of the output that the applications use now.</param>
    /// <param name="Routes">The applications in the order of their names.</param>
    public sealed record ApplicationRouteGroup(string EndpointId, IReadOnlyList<ApplicationRoute> Routes);

    /// <summary>
    /// The choice of the user in the dialog, without any user interface. Creating and changing it has no effect on the system. Not thread-safe: it belongs to
    /// the user interface.
    /// </summary>
    public sealed class ApplicationRouteSelection
    {
        private readonly HashSet<ApplicationIdentity> _selected = [];

        /// <summary>Lists the applications and selects those that may be selected in advance.</summary>
        /// <param name="routes">The applications that bypass processing.</param>
        /// <param name="output">The output on which the selected applications will be heard.</param>
        /// <param name="ordinaryOutputIds">The outputs on which Windows plays without processing. Empty when they are not known.</param>
        /// <param name="previous">
        /// The last confirmed choice of this run of the application, or null. It is repeated only for the same outputs, the same program and unchanged own
        /// outputs. In every other case the normal rules decide, as if the application were new.
        /// </param>
        /// <param name="processed">The applications that are processed now and stay on the same device. They are selected, because the user has agreed to exactly that.</param>
        public ApplicationRouteSelection(IEnumerable<ApplicationRoute> routes, AudioOutputDevice output, IReadOnlyList<string> ordinaryOutputIds, ConfirmedApplicationSelection? previous = null, IReadOnlyCollection<ApplicationIdentity>? processed = null)
        {
            ArgumentNullException.ThrowIfNull(routes);
            Output = output ?? throw new ArgumentNullException(nameof(output));
            OrdinaryOutputIds = ordinaryOutputIds ?? throw new ArgumentNullException(nameof(ordinaryOutputIds));
            Groups = [.. routes.GroupBy(route => route.GroupEndpointId, StringComparer.OrdinalIgnoreCase)
                .Select(group => new ApplicationRouteGroup(group.Key, [.. group.OrderBy(route => route.DisplayName, StringComparer.CurrentCultureIgnoreCase)]))];
            foreach (ApplicationRoute route in Groups.SelectMany(group => group.Routes))
                if (processed?.Contains(route.Identity) == true || (previous?.FindChoice(route, output.Id, ordinaryOutputIds) ?? FindRisks(route) == ApplicationPrivacyRisk.None)) _selected.Add(route.Identity);
        }

        /// <summary>Gets the output on which the selected applications will be heard. The dialog must name it.</summary>
        public AudioOutputDevice Output { get; }

        /// <summary>Gets the outputs on which Windows plays without processing. The consent covers only them.</summary>
        public IReadOnlyList<string> OrdinaryOutputIds { get; }

        /// <summary>Gets the applications, grouped by the output that they use now.</summary>
        public IReadOnlyList<ApplicationRouteGroup> Groups { get; }

        /// <summary>Finds the reasons for a warning before the user selects an application.</summary>
        /// <param name="route">A listed application.</param>
        /// <returns>The reasons, or none when its sound stays where it is heard already.</returns>
        public ApplicationPrivacyRisk FindRisks(ApplicationRoute route) => ApplicationRouteRules.FindRisks(route, Output.Id, OrdinaryOutputIds);

        /// <summary>Gets whether an application is selected.</summary>
        /// <param name="route">A listed application.</param>
        /// <returns>Whether it is selected.</returns>
        public bool IsSelected(ApplicationRoute route) => _selected.Contains(route.Identity);

        /// <summary>Selects an application or removes the selection.</summary>
        /// <param name="route">A listed application.</param>
        /// <param name="isSelected">The new choice.</param>
        public void Select(ApplicationRoute route, bool isSelected)
        {
            if (!Groups.Any(group => group.Routes.Contains(route))) throw new ArgumentException("The application is not listed.", nameof(route));
            if (isSelected) _selected.Add(route.Identity);
            else _selected.Remove(route.Identity);
        }

        /// <summary>Gets the state of the checkbox of an output.</summary>
        /// <param name="group">A listed output.</param>
        /// <returns>True when all applications are selected, false when none is, and null when only some are.</returns>
        public bool? GetState(ApplicationRouteGroup group)
        {
            int count = group.Routes.Count(IsSelected);
            return count == 0 ? false : count == group.Routes.Count ? true : null;
        }

        /// <summary>Turns the choice into a consent. It is checked against the situation at that moment when it is used.</summary>
        /// <returns>The consent, which can be empty: processing then runs without any redirected application.</returns>
        public ConfirmedApplicationSelection Confirm()
        {
            ApplicationRoute[] offered = [.. Groups.SelectMany(group => group.Routes)];
            return new(Output.Id, OrdinaryOutputIds, offered, [.. offered.Where(IsSelected)]);
        }
    }

    /// <summary>Whether a confirmed selection covers the present situation.</summary>
    /// <param name="Routes">The applications to redirect. Empty when the user has to be asked.</param>
    /// <param name="IsConsentRequired">Whether a selected application still bypasses processing, but the earlier consent does not cover it anymore.</param>
    public sealed record ApplicationSelectionReuse(IReadOnlyList<ApplicationRoute> Routes, bool IsConsentRequired);

    /// <summary>
    /// The consent of the user for one activation of processing. It lives only in memory and is never stored. It is not a recovery record: it says what the user
    /// wants, and a <see cref="ApplicationRecoveryEntry"/> says what was changed.
    /// </summary>
    /// <param name="OutputId">The output that the user agreed to.</param>
    /// <param name="OrdinaryOutputIds">The outputs on which Windows played without processing at that time.</param>
    /// <param name="Offered">All applications that the dialog listed.</param>
    /// <param name="Selected">The applications to redirect. Empty is a valid decision.</param>
    public sealed record ConfirmedApplicationSelection(string OutputId, IReadOnlyList<string> OrdinaryOutputIds, IReadOnlyList<ApplicationRoute> Offered, IReadOnlyList<ApplicationRoute> Selected)
    {
        /// <summary>
        /// Decides directly before processing starts, and again after a sleep, whether the consent still covers the situation. Applications that ended or use the
        /// default output now are left out, and applications that were not selected are never added.
        /// </summary>
        /// <param name="current">The applications that bypass processing now, read while their own outputs are in effect.</param>
        /// <param name="outputId">The output that processing will use.</param>
        /// <param name="ordinaryOutputIds">The outputs on which Windows plays now.</param>
        /// <returns>The applications to redirect, or that the user has to be asked again. One doubtful application makes the whole consent invalid.</returns>
        /// <remarks>
        /// A selected application whose output cannot be read now is kept as it was confirmed. The redirection reads it again, and fails visibly instead of
        /// leaving it out in silence.
        /// </remarks>
        public ApplicationSelectionReuse Reuse(ApplicationRouteSurvey current, string outputId, IReadOnlyList<string> ordinaryOutputIds)
        {
            ArgumentNullException.ThrowIfNull(current);
            (ApplicationRoute Before, ApplicationRoute Now)[] pairs = [.. from before in Selected join now in current.Routes on before.Identity equals now.Identity select (before, now)];
            if (!IsSameDestination(outputId, ordinaryOutputIds) || !pairs.All(pair => IsUnchanged(pair.Before, pair.Now))) return new([], IsConsentRequired: true);
            IEnumerable<ApplicationRoute> unreadable = Selected.Where(route => current.Unreadable.Any(application => application.Identity == route.Identity));
            return new([.. pairs.Select(pair => pair.Now), .. unreadable], IsConsentRequired: false);
        }

        /// <summary>Checks whether processing and Windows play on the same devices as at the time of the consent.</summary>
        /// <param name="outputId">The output that processing will use.</param>
        /// <param name="ordinaryOutputIds">The outputs on which Windows plays without processing.</param>
        /// <returns>Whether the user was told about exactly these devices.</returns>
        internal bool IsSameDestination(string outputId, IReadOnlyList<string> ordinaryOutputIds)
            => AudioEndpointSnapshot.IsSameEndpoint(outputId, OutputId) && OrdinaryOutputIds.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(ordinaryOutputIds);

        /// <summary>
        /// Finds the earlier choice for an application in a new dialog. Both answers, selected and left out, count only for the output and the own outputs for
        /// which they were given, and never for another program at the same path.
        /// </summary>
        /// <param name="route">The application as it is now.</param>
        /// <param name="outputId">The output of the new dialog.</param>
        /// <param name="ordinaryOutputIds">The outputs on which Windows plays without processing.</param>
        /// <returns>Whether it was selected, or null when the choice cannot be used and the normal rules apply.</returns>
        internal bool? FindChoice(ApplicationRoute route, string outputId, IReadOnlyList<string> ordinaryOutputIds)
        {
            if (Offered.FirstOrDefault(offered => offered.Identity == route.Identity) is not ApplicationRoute before) return null;
            if (!IsSameDestination(outputId, ordinaryOutputIds) || !before.HasSameOutputs(route)) return null;
            if (before.Evidence.CompareTo(before.Identity.Kind, route.Evidence) == ApplicationMatch.Replaced) return null;
            // A doubtful update keeps the refusal, because asking for less is always safe. Repeating a selection needs every condition.
            if (!Selected.Any(selected => selected.Identity == route.Identity)) return false;
            return ApplicationRouteRules.CanPreselect(route) && IsUnchanged(before, route) ? true : null;
        }

        /// <summary>Checks whether an application is still the one the user agreed to, in the same situation.</summary>
        /// <param name="before">The application at the time of the consent.</param>
        /// <param name="now">The application now.</param>
        /// <returns>Whether the program and its own outputs are the same and no new sign of a conversation appeared.</returns>
        private static bool IsUnchanged(ApplicationRoute before, ApplicationRoute now)
            => before.HasSameOutputs(now) && before.Evidence.IsReliableFor(before.Identity.Kind, now.Evidence) && (now.Communication & ~before.Communication) == CommunicationEvidence.None;
    }
}
