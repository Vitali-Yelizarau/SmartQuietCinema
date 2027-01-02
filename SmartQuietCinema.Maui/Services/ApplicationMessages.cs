using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Resources.Localization;

namespace SmartQuietCinema.Maui.Services
{
    /// <summary>
    /// Turns the situation of single applications into localized texts. The texts are built when they are shown and never stored, like those of
    /// <see cref="ProcessingMessages"/>. Names of applications and devices come from Windows and are only inserted.
    /// </summary>
    public static class ApplicationMessages
    {
        /// <summary>Names the output of one role as the user knows it.</summary>
        /// <param name="endpointId">The opaque ID, or null for the default output.</param>
        /// <param name="names">The known names.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The name, or a localized replacement.</returns>
        public static string GetOutput(string? endpointId, IReadOnlyDictionary<string, string> names, LocalizationService localization)
            => endpointId is null ? localization[nameof(AppResources.ApplicationsDefaultOutput)] : names.GetValueOrDefault(endpointId) ?? localization[nameof(AppResources.UnknownDevice)];

        /// <summary>Names all outputs of an application without repetition.</summary>
        /// <param name="route">The application.</param>
        /// <param name="names">The known names.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>One name, or two when the playback roles differ.</returns>
        public static string GetOutputs(ApplicationRoute route, IReadOnlyDictionary<string, string> names, LocalizationService localization)
            => Join(new[] { route.ConsoleEndpointId, route.MultimediaEndpointId }.Select(id => GetOutput(id, names, localization)));

        /// <summary>Names the outputs on which Windows plays without processing.</summary>
        /// <param name="survey">The survey.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The names, or the general term when they are not known.</returns>
        public static string GetOrdinaryOutputs(ApplicationSurvey survey, LocalizationService localization)
            => survey.OrdinaryOutputIds.Count == 0 ? localization[nameof(AppResources.ApplicationsDefaultOutput)] : Join(survey.OrdinaryOutputIds.Select(id => GetOutput(id, survey.OutputNames, localization)));

        /// <summary>Explains before a selection where the sound of applications will be heard and what happens when they are closed too early.</summary>
        /// <param name="routes">The applications that the user wants to select.</param>
        /// <param name="selection">The selection, which knows the risks.</param>
        /// <param name="survey">The survey with the names.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The warning in separate lines.</returns>
        public static string GetWarning(IReadOnlyList<ApplicationRoute> routes, ApplicationRouteSelection selection, ApplicationSurvey survey, LocalizationService localization)
        {
            List<string> lines = [.. routes.Select(route => Format(localization, nameof(AppResources.ApplicationsWarningOutputs), route.DisplayName, GetOutputs(route, survey.OutputNames, localization), survey.Output.Name))];
            if (routes.Any(route => selection.FindRisks(route).HasFlag(ApplicationPrivacyRisk.Communication))) lines.Add(localization[nameof(AppResources.ApplicationsWarningCommunication)]);
            lines.Add(Format(localization, nameof(AppResources.ApplicationsWarningRestore), GetOrdinaryOutputs(survey, localization)));
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>Explains why an application still waits for its output, and what the user can do.</summary>
        /// <param name="pending">The waiting restoration.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The explanation.</returns>
        public static string GetReason(PendingApplicationRestoration pending, LocalizationService localization) => localization[pending.Obstacle switch
        {
            ApplicationRestorationObstacle.NotRunning => nameof(AppResources.RecoveryNotRunning),
            ApplicationRestorationObstacle.NotAnswering => nameof(AppResources.RecoveryNotAnswering),
            ApplicationRestorationObstacle.OutputUnavailable => nameof(AppResources.RecoveryOutputUnavailable),
            ApplicationRestorationObstacle.IdentityUncertain => nameof(AppResources.RecoveryIdentityUncertain),
            ApplicationRestorationObstacle.IdentityReplaced => nameof(AppResources.RecoveryIdentityReplaced),
            ApplicationRestorationObstacle.OwnershipUncertain => nameof(AppResources.RecoveryOwnershipUncertain),
            _ => nameof(AppResources.RecoveryFailed),
        }];

        /// <summary>Names the original outputs of a waiting application.</summary>
        /// <param name="pending">The waiting restoration.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The line.</returns>
        public static string GetOriginal(PendingApplicationRestoration pending, LocalizationService localization)
            => Format(localization, nameof(AppResources.RecoveryOriginal), pending.OriginalOutputNames.Count > 0 ? Join(pending.OriginalOutputNames) : localization[nameof(AppResources.UnknownDevice)]);

        /// <summary>Gets the caption of the button that opens the waiting restorations. It tells whether nothing happens without the user.</summary>
        /// <param name="pending">The waiting restorations.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The caption, or an empty text when nothing waits.</returns>
        public static string GetRecoveryCaption(IReadOnlyList<PendingApplicationRestoration> pending, LocalizationService localization)
        {
            if (pending.Count == 0) return string.Empty;
            int reviews = pending.Count(application => application.IsReviewRequired);
            return reviews > 0 ? Format(localization, nameof(AppResources.RecoveryReviewCount), reviews) : Format(localization, nameof(AppResources.RecoveryCount), pending.Count);
        }

        /// <summary>Gets the title of a notification about applications or the virtual device.</summary>
        /// <param name="kind">The content of the notification.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The title.</returns>
        public static string GetNoticeTitle(ProcessingNoticeKind kind, LocalizationService localization) => localization[kind switch
        {
            ProcessingNoticeKind.ApplicationsFailed => nameof(AppResources.ApplicationsFailedTitle),
            ProcessingNoticeKind.ApplicationsFound => nameof(AppResources.ApplicationsFoundTitle),
            ProcessingNoticeKind.ApplicationRecoveryLost => nameof(AppResources.RecoveryLostTitle),
            ProcessingNoticeKind.SessionRecovered or ProcessingNoticeKind.SessionRecoveryIncomplete => nameof(AppResources.SessionRecoveryTitle),
            ProcessingNoticeKind.SessionRecoveryPartial => nameof(AppResources.ExitChangedTitle),
            _ => nameof(AppResources.VirtualOutputTitle),
        }];

        /// <summary>Explains a notification about applications or the virtual device.</summary>
        /// <param name="kind">The content of the notification.</param>
        /// <param name="status">What there is to tell about applications.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The explanation.</returns>
        public static string GetNoticeDetails(ProcessingNoticeKind kind, ApplicationProcessingStatus status, LocalizationService localization) => kind switch
        {
            ProcessingNoticeKind.ApplicationsFailed => Format(localization, nameof(AppResources.ApplicationsFailed), Join(status.Failed)),
            ProcessingNoticeKind.ApplicationsFound => Format(localization, nameof(AppResources.ApplicationsFound), Join(status.New.Select(route => route.DisplayName))),
            ProcessingNoticeKind.ApplicationRecoveryLost => localization[nameof(AppResources.RecoveryLost)],
            ProcessingNoticeKind.SessionRecovered => localization[nameof(AppResources.SessionRecovered)],
            ProcessingNoticeKind.SessionRecoveryPartial => localization[nameof(AppResources.ExitChangedDetails)],
            _ => localization[nameof(AppResources.VirtualOutput)],
        };

        /// <summary>Explains an incomplete recovery after an interrupted session: what has happened, and then everything that is left, in the words of the usual notifications.</summary>
        /// <param name="status">The processing status.</param>
        /// <param name="applications">What there is to tell about applications.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The explanation in separate lines.</returns>
        public static string GetSessionRecoveryDetails(AudioProcessingStatus status, ApplicationProcessingStatus applications, LocalizationService localization)
        {
            List<string> lines = [localization[nameof(AppResources.SessionRecoveryIncomplete)]];
            ProcessingNoticeKind outputs = ProcessingNotice.Select(status, selectedOutput: null, hasOutputReturned: false);
            if (outputs != ProcessingNoticeKind.None)
            {
                lines.Add(ProcessingMessages.GetNoticeTitle(outputs, status, null, localization));
                lines.Add(ProcessingMessages.GetNoticeDetails(outputs, status, TimeSpan.Zero, null, localization));
            }

            if (status.Failure == AudioProcessingFailure.RecoveryStateInvalid) lines.Add(localization[nameof(AppResources.ProcessingRecoveryInvalid)]);
            if (applications.Pending.Count > 0) lines.Add(GetRecoveryCaption(applications.Pending, localization));
            if (applications.HasLostRecovery) lines.Add(localization[nameof(AppResources.RecoveryLost)]);
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>Gets the caption of the first button of such a notification.</summary>
        /// <param name="kind">The content of the notification.</param>
        /// <param name="applications">What there is to tell about applications.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The caption, or an empty text without an action. An incomplete recovery has one only when applications wait, because the dialog is about them.</returns>
        public static string GetNoticeAction(ProcessingNoticeKind kind, ApplicationProcessingStatus applications, LocalizationService localization) => kind switch
        {
            ProcessingNoticeKind.SessionRecoveryIncomplete when applications.Pending.Count > 0 => localization[nameof(AppResources.SessionRecoveryReview)],
            ProcessingNoticeKind.ApplicationsFound => localization[nameof(AppResources.ApplicationsReview)],
            ProcessingNoticeKind.VirtualOutput => localization[nameof(AppResources.VirtualOutputSettings)],
            _ => string.Empty,
        };

        /// <summary>Joins names without repetition.</summary>
        /// <param name="names">The names.</param>
        /// <returns>The list.</returns>
        public static string Join(IEnumerable<string> names) => string.Join(", ", names.Distinct(StringComparer.CurrentCultureIgnoreCase));

        /// <summary>Inserts values into a localized text.</summary>
        /// <param name="localization">The selected language.</param>
        /// <param name="key">The resource key.</param>
        /// <param name="arguments">The values of the placeholders.</param>
        /// <returns>The complete text.</returns>
        public static string Format(LocalizationService localization, string key, params object?[] arguments) => string.Format(localization.Culture, localization[key], arguments);
    }
}
