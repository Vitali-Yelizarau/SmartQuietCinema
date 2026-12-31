using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Resources.Localization;

namespace SmartQuietCinema.Maui.Services
{
    /// <summary>
    /// Turns the processing status into the localized texts of the main page, of the dialog before closing and of the question after a sleep. The texts are
    /// built when they are shown and never stored, so a language change also applies to a message that is already visible.
    /// </summary>
    /// <remarks>
    /// Exception messages are never inserted: they are often English and describe implementation details. <see cref="AudioProcessingController"/>
    /// writes them to the diagnostic log.
    /// </remarks>
    public static class ProcessingMessages
    {
        /// <summary>Describes the processing state or the reason processing is off.</summary>
        /// <param name="status">The status to describe.</param>
        /// <param name="outputName">The display name of the output that a running route uses.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The status text.</returns>
        public static string GetStatus(AudioProcessingStatus status, string outputName, LocalizationService localization)
        {
            // The details of a lost output, including a failure, are shown by the notification.
            if (status.IsOutputLost || status.State == AudioProcessingState.SleepSuspended) return localization[nameof(AppResources.ProcessingSuspended)];
            if (status.Failure is not null) return GetFailure(status, localization);
            string key = status.State switch
            {
                AudioProcessingState.Starting => nameof(AppResources.ProcessingStarting),
                AudioProcessingState.Running => nameof(AppResources.ProcessingRunning),
                AudioProcessingState.Stopping => nameof(AppResources.ProcessingStopping),
                _ => nameof(AppResources.ProcessingOff),
            };
            return Format(localization, key, outputName);
        }

        /// <summary>Gets the title of the notification. It states the situation in words, so nobody has to recognize the color.</summary>
        /// <param name="kind">The content of the notification.</param>
        /// <param name="status">The status to describe.</param>
        /// <param name="selectedOutputName">The name of the selected output, or null.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The title, or an empty text without a notification.</returns>
        public static string GetNoticeTitle(ProcessingNoticeKind kind, AudioProcessingStatus status, string? selectedOutputName, LocalizationService localization) => kind switch
        {
            ProcessingNoticeKind.Reconnecting or ProcessingNoticeKind.WaitingAfterSleep or ProcessingNoticeKind.TimedOut => Format(localization, nameof(AppResources.OutputLossTitle), status.Output?.Name),
            ProcessingNoticeKind.Resuming or ProcessingNoticeKind.OutputReturned => Format(localization, nameof(AppResources.OutputLossReturnedTitle), status.Output?.Name),
            ProcessingNoticeKind.OtherOutputSelected => Format(localization, nameof(AppResources.OutputLossOtherDeviceTitle), selectedOutputName),
            ProcessingNoticeKind.ContinueFailed => localization[nameof(AppResources.OutputLossContinueErrorTitle)],
            ProcessingNoticeKind.RestorePending => Format(localization, nameof(AppResources.RestorePendingTitle), GetOriginalOutputs(status.Restoration, localization)),
            ProcessingNoticeKind.RestoreFailed => localization[nameof(AppResources.RestoreErrorTitle)],
            _ => string.Empty,
        };

        /// <summary>Explains what happens next, what the user can do, and what turning processing off would cause.</summary>
        /// <param name="kind">The content of the notification.</param>
        /// <param name="status">The status to describe.</param>
        /// <param name="remaining">The time left for the return of the output.</param>
        /// <param name="restoredOutputs">
        /// The names of the devices that would play sound again after turning processing off, when the user has to confirm that; otherwise null.
        /// </param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The text, or an empty text without a notification.</returns>
        public static string GetNoticeDetails(ProcessingNoticeKind kind, AudioProcessingStatus status, TimeSpan remaining, string? restoredOutputs, LocalizationService localization)
        {
            if (status.IsOutputLost && restoredOutputs is not null) return Format(localization, nameof(AppResources.OutputLossTurnOffWarning), restoredOutputs);

            string continueButton = localization[nameof(AppResources.OutputLossContinue)];
            // A started second counts as a full one, so the countdown shows 30 first and reaches 0 only when the time is over.
            int seconds = (int)Math.Ceiling(remaining.TotalSeconds);
            return kind switch
            {
                ProcessingNoticeKind.Reconnecting => Format(localization, nameof(AppResources.OutputLossReconnecting), seconds),
                ProcessingNoticeKind.Resuming => localization[nameof(AppResources.OutputLossResuming)],
                ProcessingNoticeKind.WaitingAfterSleep => Format(localization, nameof(AppResources.OutputLossAfterSleep), seconds),
                ProcessingNoticeKind.TimedOut => localization[nameof(AppResources.OutputLossTimeout)],
                ProcessingNoticeKind.OutputReturned => Format(localization, nameof(AppResources.OutputLossReturned), continueButton),
                ProcessingNoticeKind.OtherOutputSelected when status.State == AudioProcessingState.Reconnecting => Format(localization, nameof(AppResources.OutputLossOtherDeviceReconnecting), continueButton, seconds),
                ProcessingNoticeKind.OtherOutputSelected when status.State == AudioProcessingState.WaitingAfterSleep => Format(localization, nameof(AppResources.OutputLossOtherDeviceAfterSleep), continueButton, seconds),
                ProcessingNoticeKind.OtherOutputSelected => Format(localization, nameof(AppResources.OutputLossOtherDevice), continueButton),
                ProcessingNoticeKind.ContinueFailed => GetFailure(status, localization),
                ProcessingNoticeKind.RestorePending => localization[nameof(AppResources.RestorePending)],
                ProcessingNoticeKind.RestoreFailed => Format(localization, nameof(AppResources.ProcessingRestoreError), GetOriginalOutputs(status.Restoration, localization)),
                _ => string.Empty,
            };
        }

        /// <summary>Gets the title of the dialog that is shown before the application closes with unrestored default outputs.</summary>
        /// <param name="state">What the dialog is about now.</param>
        /// <param name="restoration">What could not be restored at first.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The title.</returns>
        public static string GetExitTitle(ExitPromptState state, PendingRestoration restoration, LocalizationService localization) => localization[state switch
        {
            ExitPromptState.Restored => nameof(AppResources.ExitRestoredTitle),
            ExitPromptState.Changed => nameof(AppResources.ExitChangedTitle),
            _ => restoration.IsFailed ? nameof(AppResources.RestoreErrorTitle) : nameof(AppResources.ExitTitle),
        }];

        /// <summary>Explains in that dialog what happened to the original device.</summary>
        /// <param name="state">What the dialog is about now.</param>
        /// <param name="restoration">What could not be restored at first. It names the device also after the restoration.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The explanation.</returns>
        public static string GetExitMessage(ExitPromptState state, PendingRestoration restoration, LocalizationService localization)
        {
            string key = state switch
            {
                ExitPromptState.Restored => nameof(AppResources.ExitRestoredMessage),
                ExitPromptState.Changed => nameof(AppResources.ExitChangedMessage),
                _ => restoration.IsFailed ? nameof(AppResources.ExitMessageRejected) : nameof(AppResources.ExitMessage),
            };
            return Format(localization, key, GetOriginalOutputs(restoration, localization));
        }

        /// <summary>Explains in that dialog what closing means for the sound of Windows.</summary>
        /// <param name="state">What the dialog is about now.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The explanation.</returns>
        public static string GetExitDetails(ExitPromptState state, LocalizationService localization) => localization[state switch
        {
            ExitPromptState.Restored => nameof(AppResources.ExitRestoredDetails),
            ExitPromptState.Changed => nameof(AppResources.ExitChangedDetails),
            _ => nameof(AppResources.ExitConsequence),
        }];

        /// <summary>Tells in the question after a sleep whether the output can be used now.</summary>
        /// <param name="isAvailable">Whether the output is available.</param>
        /// <param name="outputName">The name of the output.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The text.</returns>
        public static string GetResumeDevice(bool isAvailable, string outputName, LocalizationService localization)
            => Format(localization, isAvailable ? nameof(AppResources.ResumeDeviceAvailable) : nameof(AppResources.ResumeDeviceUnavailable), outputName);

        /// <summary>
        /// Explains in the question after a sleep why the last attempt failed. Without a failure it explains why Windows is still silent, if that is so.
        /// </summary>
        /// <param name="status">The status with the question.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>A title, which is empty when the text needs none, and the text. Both are empty without a problem.</returns>
        public static (string Title, string Text) GetResumeProblem(AudioProcessingStatus status, LocalizationService localization)
        {
            // The line about the device already says that it is missing. The other texts of the main page also fit here, except the request to select a device.
            if (status.Failure == AudioProcessingFailure.OutputFailed) return (string.Empty, localization[nameof(AppResources.ResumeOutputError)]);
            if (status.Failure is not (null or AudioProcessingFailure.InvalidOutput)) return (string.Empty, GetFailure(status, localization));
            ProcessingNoticeKind kind = ProcessingNotice.Select(status, selectedOutput: null, hasOutputReturned: false);
            return (GetNoticeTitle(kind, status, null, localization), GetNoticeDetails(kind, status, TimeSpan.Zero, null, localization));
        }

        /// <summary>Names the original outputs of a pending restoration.</summary>
        /// <param name="restoration">The restoration, or null.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The names, or a localized replacement when Windows does not know the device anymore.</returns>
        private static string GetOriginalOutputs(PendingRestoration? restoration, LocalizationService localization)
            => restoration is { OutputNames.Count: > 0 } ? string.Join(", ", restoration.OutputNames) : localization[nameof(AppResources.UnknownDevice)];

        /// <summary>Explains a failure without technical details.</summary>
        /// <param name="status">A status with a failure.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The explanation. Only a value that reads the same in every language is inserted.</returns>
        private static string GetFailure(AudioProcessingStatus status, LocalizationService localization) => Format(localization, GetFailureKey(status.Failure), (status.Error as AudioRoutingException)?.Detail);

        /// <summary>Finds the text of a failure.</summary>
        /// <param name="failure">The failure.</param>
        /// <returns>The resource key.</returns>
        private static string GetFailureKey(AudioProcessingFailure? failure) => failure switch
        {
            AudioProcessingFailure.VirtualEndpointMissing => nameof(AppResources.ProcessingNoVirtualDevice),
            AudioProcessingFailure.MultipleVirtualEndpoints => nameof(AppResources.ProcessingMultipleVirtualDevices),
            AudioProcessingFailure.VirtualEndpointUnsupported => nameof(AppResources.ProcessingVirtualDeviceUnsupported),
            AudioProcessingFailure.VirtualFormatUnsupported => nameof(AppResources.ProcessingVirtualDeviceFormat),
            AudioProcessingFailure.VirtualEndpointInUse => nameof(AppResources.ProcessingVirtualDeviceInUse),
            AudioProcessingFailure.InvalidOutput => nameof(AppResources.ProcessingInvalidOutput),
            AudioProcessingFailure.OutputFailed => nameof(AppResources.ProcessingOutputError),
            AudioProcessingFailure.StartFailed => nameof(AppResources.ProcessingStartError),
            AudioProcessingFailure.RouteFailed => nameof(AppResources.ProcessingRouteError),
            AudioProcessingFailure.StopFailed => nameof(AppResources.ProcessingStopError),
            AudioProcessingFailure.RoutingInUse => nameof(AppResources.ProcessingRoutingInUse),
            AudioProcessingFailure.SwitchFailed => nameof(AppResources.ProcessingSwitchError),
            AudioProcessingFailure.VirtualStillDefault => nameof(AppResources.ProcessingVirtualStillDefault),
            AudioProcessingFailure.RecoveryStateInvalid => nameof(AppResources.ProcessingRecoveryInvalid),
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        };

        /// <summary>Inserts values into a localized text.</summary>
        /// <param name="localization">The selected language.</param>
        /// <param name="key">The resource key.</param>
        /// <param name="arguments">The values of the placeholders. A text without placeholders ignores them.</param>
        /// <returns>The complete text.</returns>
        private static string Format(LocalizationService localization, string key, params object?[] arguments) => string.Format(localization.Culture, localization[key], arguments);
    }
}
