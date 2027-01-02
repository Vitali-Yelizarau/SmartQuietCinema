using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Maui.Resources.Localization;

namespace SmartQuietCinema.Maui.Services
{
    /// <summary>What the button of a notification about VB-CABLE does.</summary>
    public enum VbCableNoticeAction
    {
        /// <summary>There is no button.</summary>
        None,

        /// <summary>Enables the device and CABLE Input.</summary>
        EnableDevice,

        /// <summary>Enables CABLE Input.</summary>
        EnableInput,

        /// <summary>Opens the dialog before the installation.</summary>
        Install,

        /// <summary>Returns moved default devices.</summary>
        RestoreAudio,

        /// <summary>Inspects VB-CABLE again.</summary>
        CheckAgain,

        /// <summary>Restarts Windows.</summary>
        RestartWindows,

        /// <summary>Opens the sound settings of Windows.</summary>
        OpenSoundSettings,

        /// <summary>Opens the Device Manager of Windows.</summary>
        OpenDeviceManager,

        /// <summary>Opens the page of the manufacturer.</summary>
        OpenManufacturerPage,
    }

    /// <summary>A notification about VB-CABLE with resource keys, so its language can change while it is visible.</summary>
    /// <param name="Title">The key of the title.</param>
    /// <param name="Details">The keys of the explanation, one for each paragraph.</param>
    /// <param name="Action">The button.</param>
    /// <param name="Tone">The urgency.</param>
    /// <param name="CanClose">Whether the user can close it.</param>
    /// <param name="CanCheck">Whether it has the second button for another check.</param>
    public sealed record VbCableNotice(string Title, string[] Details, VbCableNoticeAction Action, ProcessingNoticeTone Tone, bool CanClose = true, bool CanCheck = false);

    /// <summary>
    /// Turns the state of VB-CABLE into one notification with the one action that helps. Codes, versions and internal names are only in the log. Disabled optional
    /// endpoints are never mentioned.
    /// </summary>
    public static class VbCableMessages
    {
        /// <summary>Selects the notification.</summary>
        /// <param name="status">The status of the coordinator.</param>
        /// <param name="isDeviceMissing">Whether processing has no usable virtual device. Without this problem a diagnosis alone is no reason for a notification.</param>
        /// <param name="isRequested">Whether the user tried to start processing or asked for a check, so also states without a reliable explanation are shown.</param>
        /// <returns>The notification, or null.</returns>
        public static VbCableNotice? Select(VbCableManagementStatus status, bool isDeviceMissing, bool isRequested)
        {
            if (status.IsBusy) return SelectProgress(status);
            VbCableNotice? notice = status.Outcome is VbCableActionOutcome outcome ? SelectOutcome(outcome, status) : isDeviceMissing ? SelectProblem(status, isRequested) : null;
            if (status.MovedRoles.Count == 0) return notice;

            // No sound is the most noticeable problem, so its button comes first. The message about the operation itself stays visible.
            const string Moved = nameof(AppResources.VbCableMovedDevices);
            return notice is null ? new(nameof(AppResources.VbCableMovedDevicesTitle), [Moved], VbCableNoticeAction.RestoreAudio, ProcessingNoticeTone.Action) : notice with { Details = [.. notice.Details, Moved], Action = VbCableNoticeAction.RestoreAudio };
        }

        /// <summary>Gets the caption of a button.</summary>
        /// <param name="action">The action.</param>
        /// <param name="localization">The selected language.</param>
        /// <returns>The caption, or an empty text without a button.</returns>
        public static string GetCaption(VbCableNoticeAction action, LocalizationService localization) => action switch
        {
            VbCableNoticeAction.EnableDevice => localization[nameof(AppResources.VbCableEnableDevice)],
            VbCableNoticeAction.EnableInput => localization[nameof(AppResources.VbCableEnableInput)],
            VbCableNoticeAction.Install => localization[nameof(AppResources.VbCableInstall)],
            VbCableNoticeAction.RestoreAudio => localization[nameof(AppResources.VbCableRestoreAudio)],
            VbCableNoticeAction.CheckAgain => localization[nameof(AppResources.VbCableCheckAgain)],
            VbCableNoticeAction.RestartWindows => localization[nameof(AppResources.VbCableRestartWindows)],
            VbCableNoticeAction.OpenSoundSettings => localization[nameof(AppResources.VirtualOutputSettings)],
            VbCableNoticeAction.OpenDeviceManager => localization[nameof(AppResources.VbCableOpenDeviceManager)],
            VbCableNoticeAction.OpenManufacturerPage => localization[nameof(AppResources.VbCableOpenPage)],
            _ => string.Empty,
        };

        /// <summary>Describes a running operation. It has no buttons, so a second click is impossible.</summary>
        /// <param name="status">The status.</param>
        /// <returns>The notification.</returns>
        private static VbCableNotice SelectProgress(VbCableManagementStatus status) => status.Phase switch
        {
            VbCablePhase.WaitingForPermission => new(nameof(AppResources.VbCableWaitingTitle), [nameof(AppResources.VbCableWaiting)], VbCableNoticeAction.None, ProcessingNoticeTone.Action, CanClose: false),
            VbCablePhase.Working => new(status.Operation == VbCableOperation.Install ? nameof(AppResources.VbCableInstallingTitle) : nameof(AppResources.VbCableEnablingTitle), [nameof(AppResources.VbCableWorking)], VbCableNoticeAction.None, ProcessingNoticeTone.Warning, CanClose: false),
            _ => new(nameof(AppResources.VbCableCheckingTitle), [nameof(AppResources.VbCableWorking)], VbCableNoticeAction.None, ProcessingNoticeTone.Warning, CanClose: false),
        };

        /// <summary>Describes the result of an operation.</summary>
        /// <param name="outcome">The result.</param>
        /// <param name="status">The status with the operation.</param>
        /// <returns>The notification.</returns>
        private static VbCableNotice SelectOutcome(VbCableActionOutcome outcome, VbCableManagementStatus status)
        {
            (VbCableNoticeAction repeat, VbCableNoticeAction manual) = status.Operation switch
            {
                VbCableOperation.Install => (VbCableNoticeAction.Install, VbCableNoticeAction.OpenManufacturerPage),
                VbCableOperation.EnableEndpoints => (VbCableNoticeAction.EnableInput, VbCableNoticeAction.OpenSoundSettings),
                VbCableOperation.EnableDevice => (VbCableNoticeAction.EnableDevice, VbCableNoticeAction.OpenDeviceManager),
                _ => (VbCableNoticeAction.CheckAgain, VbCableNoticeAction.CheckAgain),
            };
            return outcome switch
            {
                VbCableActionOutcome.Succeeded when status.IsRestartRecommended => new(nameof(AppResources.VbCableReadyTitle), [nameof(AppResources.VbCableRestartRecommended)], VbCableNoticeAction.RestartWindows, ProcessingNoticeTone.Action),
                VbCableActionOutcome.Succeeded or VbCableActionOutcome.NotNeeded => new(nameof(AppResources.VbCableReadyTitle), [nameof(AppResources.VbCableReady)], VbCableNoticeAction.None, ProcessingNoticeTone.Action),
                VbCableActionOutcome.Declined => Failed(nameof(AppResources.VbCableUnchangedTitle), nameof(AppResources.VbCableDeclined), repeat, ProcessingNoticeTone.Warning),
                VbCableActionOutcome.Blocked => Failed(nameof(AppResources.VbCableUnchangedTitle), nameof(AppResources.VbCableBlocked), repeat, ProcessingNoticeTone.Warning),
                VbCableActionOutcome.HelperMissing => Failed(nameof(AppResources.VbCableUnchangedTitle), nameof(AppResources.VbCableHelperMissing), manual),
                VbCableActionOutcome.Unprotected => Failed(nameof(AppResources.VbCableUnchangedTitle), nameof(AppResources.VbCableUnprotected), manual, ProcessingNoticeTone.Warning),
                VbCableActionOutcome.PackageRejected => Failed(nameof(AppResources.VbCableUnchangedTitle), nameof(AppResources.VbCablePackageRejected), repeat),
                VbCableActionOutcome.Busy => Failed(nameof(AppResources.VbCableUnchangedTitle), nameof(AppResources.VbCableBusy), repeat, ProcessingNoticeTone.Warning),
                VbCableActionOutcome.AccessDenied => Failed(nameof(AppResources.VbCableFailedTitle), nameof(AppResources.VbCableAccessDenied), repeat),
                VbCableActionOutcome.RestartRequired => Failed(nameof(AppResources.VbCableRestartTitle), nameof(AppResources.VbCableRestartRequired), VbCableNoticeAction.RestartWindows, ProcessingNoticeTone.Action),
                // Closing it would leave a disabled processing switch without an explanation.
                VbCableActionOutcome.StillRunning => new(nameof(AppResources.VbCableStillRunningTitle), [nameof(AppResources.VbCableStillRunning)], VbCableNoticeAction.CheckAgain, ProcessingNoticeTone.Warning, CanClose: false),
                VbCableActionOutcome.Failed => Failed(nameof(AppResources.VbCableFailedTitle), nameof(AppResources.VbCableFailed), VbCableNoticeAction.RestartWindows),
                _ => new(nameof(AppResources.VbCableUncertainTitle), [nameof(AppResources.VbCableUncertain)], VbCableNoticeAction.CheckAgain, ProcessingNoticeTone.Error),
            };
        }

        /// <summary>Describes why the virtual device cannot be used.</summary>
        /// <param name="status">The status with the diagnosis.</param>
        /// <param name="isRequested">Whether the user needs the device now.</param>
        /// <returns>The notification, or null.</returns>
        private static VbCableNotice? SelectProblem(VbCableManagementStatus status, bool isRequested) => status.Recommendation switch
        {
            VbCableRecommendation.EnableDevice => Failed(nameof(AppResources.VbCableDeviceDisabledTitle), nameof(AppResources.VbCableDeviceDisabled), VbCableNoticeAction.EnableDevice, ProcessingNoticeTone.Action),
            VbCableRecommendation.EnableEndpoints => Failed(nameof(AppResources.VbCableInputDisabledTitle), nameof(AppResources.VbCableInputDisabled), VbCableNoticeAction.EnableInput, ProcessingNoticeTone.Action),
            VbCableRecommendation.Install => Failed(nameof(AppResources.VbCableMissingTitle), nameof(AppResources.VbCableMissing), VbCableNoticeAction.Install, ProcessingNoticeTone.Action),
            // Possibly removed on purpose. It is no defect, so it is only mentioned to a user who needs it.
            VbCableRecommendation.InstallOnRequest when isRequested => Failed(nameof(AppResources.VbCableMissingTitle), nameof(AppResources.VbCableMissing), VbCableNoticeAction.Install, ProcessingNoticeTone.Action),
            VbCableRecommendation.RestartWindows => Failed(nameof(AppResources.VbCableRestartTitle), nameof(AppResources.VbCableRestartRequired), VbCableNoticeAction.RestartWindows, ProcessingNoticeTone.Action),
            VbCableRecommendation.ReviewManually when status.Diagnosis!.State == VbCableState.PossiblyIncompatible => Failed(nameof(AppResources.VbCableFailedTitle), nameof(AppResources.VbCableIncompatible), VbCableNoticeAction.OpenManufacturerPage),
            VbCableRecommendation.ReviewManually => Failed(nameof(AppResources.VbCableFailedTitle), nameof(AppResources.VbCableProblem), VbCableNoticeAction.OpenDeviceManager),
            VbCableRecommendation.InspectAgain when isRequested => new(nameof(AppResources.VbCableUncertainTitle), [nameof(AppResources.VbCableUncertain)], VbCableNoticeAction.CheckAgain, ProcessingNoticeTone.Warning),
            _ => null,
        };

        /// <summary>Creates a notification about something that is not solved yet, with the possibility of another check.</summary>
        /// <param name="title">The key of the title.</param>
        /// <param name="details">The key of the explanation.</param>
        /// <param name="action">The button.</param>
        /// <param name="tone">The urgency.</param>
        /// <returns>The notification.</returns>
        private static VbCableNotice Failed(string title, string details, VbCableNoticeAction action, ProcessingNoticeTone tone = ProcessingNoticeTone.Error) => new(title, [details], action, tone, CanCheck: action != VbCableNoticeAction.CheckAgain);
    }
}
