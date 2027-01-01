using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>An application that bypasses processing because it has its own active output. It can be redirected if the user agrees.</summary>
    /// <param name="Identity">The application.</param>
    /// <param name="Evidence">What is known about the program.</param>
    /// <param name="DisplayName">The name for the user interface.</param>
    /// <param name="ConsoleEndpointId">The own output of the console role, or null when this role does not bypass processing.</param>
    /// <param name="MultimediaEndpointId">The own output of the multimedia role, or null when this role does not bypass processing.</param>
    /// <param name="Communication">The observed signs of a conversation.</param>
    public sealed record ApplicationRoute(ApplicationIdentity Identity, ApplicationEvidence Evidence, string DisplayName, string? ConsoleEndpointId, string? MultimediaEndpointId, CommunicationEvidence Communication = CommunicationEvidence.None)
    {
        /// <summary>Gets the own output of a role, or null when the role does not bypass processing.</summary>
        /// <param name="role">The role.</param>
        public string? this[RoutedRenderRole role] => role == RoutedRenderRole.Console ? ConsoleEndpointId : MultimediaEndpointId;

        /// <summary>Gets the output under which the application is listed. Media players use the multimedia role, so it decides when the roles differ.</summary>
        public string GroupEndpointId => MultimediaEndpointId ?? ConsoleEndpointId ?? throw new InvalidOperationException("The application has no own output.");

        /// <summary>Gets whether both roles have the same own output. Otherwise it is not clear where the application is heard.</summary>
        public bool IsUniform => ConsoleEndpointId is not null && AudioEndpointSnapshot.IsSameEndpoint(ConsoleEndpointId, MultimediaEndpointId);

        /// <summary>Checks whether two observations show the same own outputs.</summary>
        /// <param name="other">The other observation.</param>
        /// <returns>Whether both roles are equal.</returns>
        public bool HasSameOutputs(ApplicationRoute other)
            => AudioEndpointSnapshot.IsSameEndpoint(ConsoleEndpointId, other.ConsoleEndpointId) && AudioEndpointSnapshot.IsSameEndpoint(MultimediaEndpointId, other.MultimediaEndpointId);
    }

    /// <summary>An application whose output could not be read. It can neither be selected nor be called unaffected.</summary>
    /// <param name="Identity">The application.</param>
    /// <param name="DisplayName">The name for the user interface.</param>
    public sealed record UnreadableApplication(ApplicationIdentity Identity, string DisplayName);

    /// <summary>The result of one look at the running applications.</summary>
    /// <param name="Routes">The applications that bypass processing, one entry per application.</param>
    /// <param name="Unreadable">The applications whose output could not be read.</param>
    /// <param name="IsRetryUseful">Whether an unreadable application only does not answer yet, as after its start, so that another look soon can succeed.</param>
    public sealed record ApplicationRouteSurvey(IReadOnlyList<ApplicationRoute> Routes, IReadOnlyList<UnreadableApplication> Unreadable, bool IsRetryUseful = false);

    /// <summary>
    /// Why the sound of an application could reach people who did not hear it before, if the application were processed. Derived from facts and never from the
    /// name of a program. Any reason prevents the automatic selection and requires a warning before a manual one.
    /// </summary>
    [Flags]
    public enum ApplicationPrivacyRisk
    {
        /// <summary>The sound stays on the device where it is heard without processing as well.</summary>
        None = 0,

        /// <summary>The application has its own output on another device than the one of processing.</summary>
        OtherDevice = 1,

        /// <summary>The two playback roles have different outputs, so it is not clear where the application is heard.</summary>
        ConflictingOutputs = 2,

        /// <summary>A sign of a conversation was observed, or it could not be checked.</summary>
        Communication = 4,

        /// <summary>
        /// Windows normally plays on another device than processing, or its output is not known. If the application has to wait for its restoration, it would
        /// then be heard there.
        /// </summary>
        OtherDefaultOutput = 8,
    }

    /// <summary>Decides which applications bypass processing and which of them may be selected in advance.</summary>
    public static class ApplicationRouteRules
    {
        /// <summary>Evaluates the running applications. Reads their outputs and changes nothing.</summary>
        /// <param name="applications">The running processes. The caller keeps and disposes them.</param>
        /// <param name="virtualEndpointId">The virtual endpoint that processing uses. An application assigned to it is processed anyway.</param>
        /// <returns>The applications with an own active output, and those that could not be read.</returns>
        public static ApplicationRouteSurvey Evaluate(IEnumerable<IAudioApplication> applications, string virtualEndpointId)
        {
            ArgumentNullException.ThrowIfNull(applications);
            ArgumentException.ThrowIfNullOrWhiteSpace(virtualEndpointId);
            List<ApplicationRoute> routes = [];
            List<UnreadableApplication> unreadable = [];
            bool isRetryUseful = false;
            foreach (IGrouping<ApplicationIdentity, IAudioApplication> instances in applications.GroupBy(application => application.Identity))
            {
                ApplicationAnswer answer = ApplicationAnswer.Ask(instances);
                if (answer.Process is not IAudioApplication process) continue;
                isRetryUseful |= answer.State == ApplicationAnswerState.NotAnswering;
                if (answer.State != ApplicationAnswerState.Confirmed) { unreadable.Add(new(process.Identity, process.DisplayName)); continue; }
                string? console = FindBypass(answer.Console, virtualEndpointId), multimedia = FindBypass(answer.Multimedia, virtualEndpointId);
                if (console is null && multimedia is null) continue;
                // A browser or a messenger records in another process than the one that plays, so the signs of all processes count.
                CommunicationEvidence communication = instances.Aggregate(CommunicationEvidence.None, (signs, instance) => signs | instance.Communication);
                routes.Add(new(process.Identity, process.Evidence, process.DisplayName, console, multimedia, communication));
            }

            return new(routes, unreadable, isRetryUseful);
        }

        /// <summary>
        /// Finds applications that are confirmed to use the default output and still play only on another output while processing is active. This is an
        /// observation without a known reason: the application can choose its output itself, use the communications role, or not have followed the change. An
        /// inactive session on the former output is normal after a change and does not count.
        /// </summary>
        /// <param name="applications">The running processes. The caller keeps and disposes them.</param>
        /// <param name="virtualEndpointId">The virtual endpoint that processing uses.</param>
        /// <returns>The applications, one entry for each.</returns>
        public static IReadOnlyList<ApplicationIdentity> FindOutside(IEnumerable<IAudioApplication> applications, string virtualEndpointId)
        {
            ArgumentNullException.ThrowIfNull(applications);
            ArgumentException.ThrowIfNullOrWhiteSpace(virtualEndpointId);
            return [.. from instances in applications.GroupBy(application => application.Identity)
                let active = instances.SelectMany(instance => instance.Sessions).Where(session => session.IsActive).ToArray()
                where active.Length > 0 && !active.Any(session => AudioEndpointSnapshot.IsSameEndpoint(session.EndpointId, virtualEndpointId))
                let answer = ApplicationAnswer.Ask(instances)
                where answer.State == ApplicationAnswerState.Confirmed && answer.Console.FollowsDefault && answer.Multimedia.FollowsDefault
                select instances.Key];
        }

        /// <summary>
        /// Finds the reasons against an automatic selection. Without any, the sound of the application stays on the device where it is heard already, before, during
        /// and after processing, so nothing private can appear on another one.
        /// </summary>
        /// <param name="route">The application.</param>
        /// <param name="outputId">The output of processing.</param>
        /// <param name="ordinaryOutputIds">The outputs on which Windows plays without processing, see <see cref="ApplicationSurvey.OrdinaryOutputIds"/>.</param>
        /// <returns>The reasons. An application without any is selected in advance.</returns>
        public static ApplicationPrivacyRisk FindRisks(ApplicationRoute route, string outputId, IReadOnlyList<string> ordinaryOutputIds)
        {
            ArgumentNullException.ThrowIfNull(route);
            ArgumentNullException.ThrowIfNull(ordinaryOutputIds);
            ApplicationPrivacyRisk risks = ApplicationPrivacyRisk.None;
            if (!route.IsUniform) risks |= ApplicationPrivacyRisk.ConflictingOutputs;
            if (new[] { route.ConsoleEndpointId, route.MultimediaEndpointId }.Any(id => id is not null && !AudioEndpointSnapshot.IsSameEndpoint(id, outputId))) risks |= ApplicationPrivacyRisk.OtherDevice;
            if (route.Communication != CommunicationEvidence.None) risks |= ApplicationPrivacyRisk.Communication;
            if (ordinaryOutputIds.Count == 0 || IsOtherDevice(ordinaryOutputIds, outputId)) risks |= ApplicationPrivacyRisk.OtherDefaultOutput;
            return risks;
        }

        /// <summary>Checks whether processing plays on another device than Windows does without it. Then every application with the default output moves there.</summary>
        /// <param name="ordinaryOutputIds">The outputs on which Windows plays without processing. Unknown outputs are no difference that could be explained to the user.</param>
        /// <param name="outputId">The output of processing.</param>
        /// <returns>Whether at least one output differs.</returns>
        internal static bool IsOtherDevice(IReadOnlyList<string> ordinaryOutputIds, string outputId) => ordinaryOutputIds.Any(id => !AudioEndpointSnapshot.IsSameEndpoint(id, outputId));

        /// <summary>Checks the conditions that no earlier choice of the user can replace.</summary>
        /// <param name="route">The application.</param>
        /// <returns>False for different outputs of both roles and for every sign of a conversation, including an unknown one.</returns>
        internal static bool CanPreselect(ApplicationRoute route) => route.IsUniform && route.Communication == CommunicationEvidence.None;

        /// <summary>Finds the output that keeps one role away from processing.</summary>
        /// <param name="preference">The confirmed stored output.</param>
        /// <param name="virtualEndpointId">The virtual endpoint that processing uses.</param>
        /// <returns>The endpoint ID, or null. An unavailable output does not count, because Windows ignores it until the device returns.</returns>
        private static string? FindBypass(ApplicationPreference preference, string virtualEndpointId)
            => preference.State == ApplicationPreferenceState.Explicit && !preference.IsAssignment(virtualEndpointId) ? preference.EndpointId : null;
    }
}
