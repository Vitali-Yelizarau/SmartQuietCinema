using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Maui.Services
{
    /// <summary>
    /// Decides when the question after a sleep appears: once for every sleep, only when a user can see it, and never together with the dialog before closing.
    /// </summary>
    /// <remarks>Must be created and used on one thread with a synchronization context, normally the UI thread.</remarks>
    /// <param name="controller">Publishes the question.</param>
    /// <param name="presence">Tells whether a user can answer it.</param>
    /// <param name="deviceProvider">Supplies the devices for the dialog.</param>
    /// <param name="endpointMonitor">Reports device changes to the dialog.</param>
    /// <param name="localization">The selected language.</param>
    /// <param name="time">The clock.</param>
    /// <param name="log">Receives technical details.</param>
    public sealed class ResumeCoordinator(AudioProcessingController controller, IUserPresence presence, IAudioOutputDeviceProvider deviceProvider, IAudioEndpointMonitor endpointMonitor, LocalizationService localization, TimeProvider time, IDiagnosticLog log)
    {
        private readonly SynchronizationContext _context = SynchronizationContext.Current ?? throw new InvalidOperationException("The coordinator needs the synchronization context of the UI thread.");
        private Func<ResumePrompt, Task>? _showDialogAsync;
        private Func<string, int, Task<ApplicationConsent>>? _askForApplicationsAsync;
        // The user has answered, and the question about the applications decides the rest.
        private bool _isAskingForApplications;
        private ResumePrompt? _prompt;
        // Completes when the dialog of _prompt has disappeared.
        private Task _dialog = Task.CompletedTask;
        // The last sleep whose question must not appear again: the user refused, or the dialog could not be shown.
        private int _settledSleepCycle;
        // The number of requests to close the application that are being decided. The user can repeat the request.
        private int _blocks;

        /// <summary>Begins to observe the question. Must be called once, when the main window exists.</summary>
        /// <param name="showDialogAsync">Shows the dialog until <see cref="ResumePrompt.Completion"/> completes. It must not bring the window to the foreground.</param>
        /// <param name="askForApplicationsAsync">
        /// Continues processing on an output for a sleep after the user has confirmed the applications again. Without it a changed selection keeps processing off.
        /// </param>
        public void Start(Func<ResumePrompt, Task> showDialogAsync, Func<string, int, Task<ApplicationConsent>>? askForApplicationsAsync = null)
        {
            if (_showDialogAsync is not null) return;
            (_showDialogAsync, _askForApplicationsAsync) = (showDialogAsync, askForApplicationsAsync);
            controller.StatusChanged += Schedule;
            presence.Changed += Schedule;
            ShowIfPossible();
        }

        /// <summary>
        /// Prevents the question while the application is asked to close, because only one dialog can be open. An open question is withdrawn, not answered.
        /// </summary>
        /// <returns>A task that completes when no question is visible. Every call needs a later <see cref="Unblock"/>.</returns>
        public Task BlockAsync()
        {
            _blocks++;
            _prompt?.Withdraw();
            return _dialog;
        }

        /// <summary>Ends one <see cref="BlockAsync"/> because the application stays open. A question that is still current appears again.</summary>
        public void Unblock()
        {
            _blocks--;
            ShowIfPossible();
        }

        /// <summary>Checks the conditions on the UI thread. Called on other threads that must not wait.</summary>
        private void Schedule() => _context.Post(_ => ShowIfPossible(), null);

        /// <summary>Shows the question when there is one and all conditions hold. Otherwise the next change checks again.</summary>
        private void ShowIfPossible()
        {
            AudioProcessingStatus status = controller.Status;
            if (_prompt is not null || _blocks > 0 || _isAskingForApplications || status.State != AudioProcessingState.AwaitingConfirmation || status.SleepCycle == _settledSleepCycle || !presence.CanInteract) return;
            _prompt = new ResumePrompt(status, controller, deviceProvider, endpointMonitor, localization, time, log);
            _dialog = ShowAsync(_prompt);
        }

        /// <summary>Shows one question until it is answered or withdrawn.</summary>
        /// <param name="prompt">The question.</param>
        /// <returns>A task that completes when the dialog has disappeared.</returns>
        private async Task ShowAsync(ResumePrompt prompt)
        {
            try
            {
                await _showDialogAsync!(prompt);
                prompt.Decline(); // Has no effect after a decision. A dialog that was closed without one means that processing stays off.
                if (prompt.IsDeclined)
                {
                    log.Write(LogEvents.ResumeDeclined);
                    _settledSleepCycle = prompt.SleepCycle;
                }
            }
            catch (Exception exception)
            {
                // Processing stays off, and the switch on the main page still turns it on.
                log.Write(LogEvents.DialogFailed, exception, LogOperation.ResumeDialog);
                _settledSleepCycle = prompt.SleepCycle;
            }

            prompt.Dispose();
            _prompt = null;
            if (prompt.IsConsentRequired) _ = AskForApplicationsAsync(prompt.OutputId, prompt.SleepCycle);
            else Schedule(); // A newer question can have been published while this dialog was closing.
        }

        /// <summary>
        /// Lets the user confirm the applications again. It is not part of the task of the first dialog, because the second one waits for the end of that task. A
        /// refusal keeps processing off. When the question only disappeared, the one after the sleep returns.
        /// </summary>
        /// <param name="outputId">The output.</param>
        /// <param name="sleepCycle">The sleep.</param>
        /// <returns>A task that completes when the request ended.</returns>
        private async Task AskForApplicationsAsync(string outputId, int sleepCycle)
        {
            _isAskingForApplications = true;
            ApplicationConsent consent = ApplicationConsent.Refused;
            try { if (_askForApplicationsAsync is not null) consent = await _askForApplicationsAsync(outputId, sleepCycle); }
            catch (Exception exception) { log.Write(LogEvents.OperationFailed, exception, LogOperation.ApplicationConsentAfterSleep); }

            _isAskingForApplications = false;
            if (consent == ApplicationConsent.Refused)
            {
                _settledSleepCycle = sleepCycle;
                await controller.DeclineResumeAsync(sleepCycle);
            }

            Schedule();
        }
    }
}
