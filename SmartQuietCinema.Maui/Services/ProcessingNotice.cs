using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Maui.Services
{
    /// <summary>What the notification on the main page is about.</summary>
    public enum ProcessingNoticeKind
    {
        /// <summary>Nothing needs attention, so no notification is shown.</summary>
        None,

        /// <summary>The output is missing and the application waits for it.</summary>
        Reconnecting,

        /// <summary>The missing output is listed again and the application is about to continue on it.</summary>
        Resuming,

        /// <summary>The output is missing after a sleep. The application waits for it and then asks the user.</summary>
        WaitingAfterSleep,

        /// <summary>The waiting period is over and no usable output is selected.</summary>
        TimedOut,

        /// <summary>The lost output is available again after the waiting period, and the user decides whether to continue.</summary>
        OutputReturned,

        /// <summary>The user selected another output but has not confirmed it yet.</summary>
        OtherOutputSelected,

        /// <summary>Processing could not continue although an output is selected.</summary>
        ContinueFailed,

        /// <summary>Processing is off and the default outputs wait for a missing device.</summary>
        RestorePending,

        /// <summary>Processing is off and the default outputs could not be returned to an available device.</summary>
        RestoreFailed,

        /// <summary>Processing is active, but selected applications could not be redirected.</summary>
        ApplicationsFailed,

        /// <summary>Processing is active, and applications with their own output appeared.</summary>
        ApplicationsFound,

        /// <summary>Stored original outputs of applications were damaged.</summary>
        ApplicationRecoveryLost,

        /// <summary>Processing is off, and Windows plays on the virtual device without a known reason.</summary>
        VirtualOutput,

        /// <summary>The virtual device needs an action, is being changed, or was changed. See <see cref="VbCableMessages"/>.</summary>
        VbCable,

        /// <summary>The previous session was interrupted, and all original outputs were restored at the start.</summary>
        SessionRecovered,

        /// <summary>The previous session was interrupted, and some original outputs are not restored yet.</summary>
        SessionRecoveryIncomplete,

        /// <summary>The previous session was interrupted, and Windows keeps another output than the original one for a role. Nothing waits anymore.</summary>
        SessionRecoveryPartial,
    }

    /// <summary>How urgent the notification is. It decides the color of the border, which only supports the text.</summary>
    public enum ProcessingNoticeTone
    {
        /// <summary>The application waits for a device and reacts by itself when it returns.</summary>
        Warning,

        /// <summary>The wait or an attempt failed.</summary>
        Error,

        /// <summary>A usable device is selected and the application waits for the user.</summary>
        Action,
    }

    /// <summary>
    /// Decides what the notification shows. The decision depends on the processing status and on the currently listed devices, because a device
    /// can return without a new status: nothing starts by itself after the waiting period or after a sleep.
    /// </summary>
    public static class ProcessingNotice
    {
        /// <summary>Selects the content of the notification.</summary>
        /// <param name="status">The current processing status.</param>
        /// <param name="selectedOutput">The output selected in the device list, or null.</param>
        /// <param name="hasOutputReturned">
        /// Whether the device list has lacked the lost output since the loss. A list from before the loss, or a device whose stream failed while Windows
        /// still lists it, does not mean that the device is available again.
        /// </param>
        /// <returns>The content.</returns>
        public static ProcessingNoticeKind Select(AudioProcessingStatus status, AudioOutputDevice? selectedOutput, bool hasOutputReturned)
        {
            if (!status.IsOutputLost)
            {
                if (status.State is not (AudioProcessingState.Off or AudioProcessingState.AwaitingConfirmation) || status.Restoration is not PendingRestoration restoration) return ProcessingNoticeKind.None;
                return restoration.IsFailed ? ProcessingNoticeKind.RestoreFailed : ProcessingNoticeKind.RestorePending;
            }

            bool isUsable = selectedOutput is { IsRouteTarget: true };
            bool isLostOutput = isUsable && string.Equals(selectedOutput!.Id, status.Output?.Id, StringComparison.OrdinalIgnoreCase);
            // The returned output is not announced here: it is checked first, and then the question follows at once.
            if (status.State == AudioProcessingState.WaitingAfterSleep) return isUsable && !isLostOutput ? ProcessingNoticeKind.OtherOutputSelected : ProcessingNoticeKind.WaitingAfterSleep;
            if (status.State == AudioProcessingState.Reconnecting)
            {
                if (!isLostOutput) return isUsable ? ProcessingNoticeKind.OtherOutputSelected : ProcessingNoticeKind.Reconnecting;
                return hasOutputReturned ? ProcessingNoticeKind.Resuming : ProcessingNoticeKind.Reconnecting;
            }

            // An error of the output itself concerns only that device. It says nothing about another one that is selected now, and a device that
            // disappeared after the attempt is simply unavailable. Every other error also prevents processing on another output.
            bool isOutputError = status.Failure is AudioProcessingFailure.OutputFailed or AudioProcessingFailure.InvalidOutput;
            if (status.Failure is not null && (!isOutputError || isLostOutput)) return ProcessingNoticeKind.ContinueFailed;
            if (!isUsable) return ProcessingNoticeKind.TimedOut;
            return isLostOutput ? ProcessingNoticeKind.OutputReturned : ProcessingNoticeKind.OtherOutputSelected;
        }

        /// <summary>Selects a notification about single applications or the virtual device. It appears only when nothing more important is shown.</summary>
        /// <param name="status">The current processing status.</param>
        /// <param name="applications">What there is to tell about applications.</param>
        /// <param name="isVirtualOutput">Whether the hint about the virtual device is due.</param>
        /// <returns>The content.</returns>
        public static ProcessingNoticeKind SelectApplications(AudioProcessingStatus status, ApplicationProcessingStatus applications, bool isVirtualOutput)
        {
            if (status.State == AudioProcessingState.Running && applications.Failed.Count > 0) return ProcessingNoticeKind.ApplicationsFailed;
            if (status.State == AudioProcessingState.Running && applications.New.Count > 0) return ProcessingNoticeKind.ApplicationsFound;
            if (applications.HasLostRecovery) return ProcessingNoticeKind.ApplicationRecoveryLost;
            return isVirtualOutput && status.State == AudioProcessingState.Off ? ProcessingNoticeKind.VirtualOutput : ProcessingNoticeKind.None;
        }

        /// <summary>Gets whether the user can close a notification. The others describe a state that closing would not end.</summary>
        /// <param name="kind">The content of the notification.</param>
        /// <returns>Whether it has a button for that.</returns>
        public static bool IsDismissible(ProcessingNoticeKind kind) => kind is ProcessingNoticeKind.ApplicationsFailed or ProcessingNoticeKind.ApplicationsFound or ProcessingNoticeKind.ApplicationRecoveryLost or ProcessingNoticeKind.VirtualOutput or ProcessingNoticeKind.VbCable or ProcessingNoticeKind.SessionRecovered or ProcessingNoticeKind.SessionRecoveryIncomplete or ProcessingNoticeKind.SessionRecoveryPartial;

        /// <summary>Gets the urgency of a notification.</summary>
        /// <param name="kind">The content of the notification.</param>
        /// <returns>The tone. It has no meaning while no notification is shown.</returns>
        public static ProcessingNoticeTone GetTone(ProcessingNoticeKind kind) => kind switch
        {
            ProcessingNoticeKind.TimedOut or ProcessingNoticeKind.ContinueFailed or ProcessingNoticeKind.RestoreFailed => ProcessingNoticeTone.Error,
            ProcessingNoticeKind.OutputReturned or ProcessingNoticeKind.OtherOutputSelected or ProcessingNoticeKind.ApplicationsFound or ProcessingNoticeKind.VirtualOutput or ProcessingNoticeKind.SessionRecovered => ProcessingNoticeTone.Action,
            _ => ProcessingNoticeTone.Warning,
        };
    }
}
