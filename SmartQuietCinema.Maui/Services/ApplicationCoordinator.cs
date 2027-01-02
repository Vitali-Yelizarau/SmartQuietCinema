using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Maui.Services
{
    /// <summary>How a request ended that can need the consent of the user.</summary>
    public enum ApplicationConsent
    {
        /// <summary>The request was passed to the controller. Its status tells whether it succeeded.</summary>
        Given,

        /// <summary>The user canceled. Nothing was changed.</summary>
        Refused,

        /// <summary>The question disappeared without an answer, or could not be asked. Nothing was changed.</summary>
        Withdrawn,
    }

    /// <summary>
    /// Connects the dialogs about single applications with the requests that need them, and makes sure that only one dialog of the application is open.
    /// </summary>
    /// <remarks>Must be used on the UI thread.</remarks>
    /// <param name="controller">Owns audio processing.</param>
    /// <param name="resume">Shows the question after a sleep, which waits while one of these dialogs is open.</param>
    /// <param name="localization">The selected language.</param>
    /// <param name="log">Receives technical details.</param>
    public sealed class ApplicationCoordinator(AudioProcessingController controller, ResumeCoordinator resume, LocalizationService localization, IDiagnosticLog log)
    {
        /// <summary>
        /// How often a request without a question is repeated when the applications change at the same moment. A question has no such limit, because the user ends it.
        /// </summary>
        private const int MaximumSilentAttempts = 3;

        private Func<ApplicationSelectionPrompt, Task>? _showSelectionAsync;
        private Func<ApplicationRecoveryPrompt, Task>? _showRecoveryAsync;
        // Withdraws the open dialog, and the task that completes when it has disappeared.
        private Action? _withdraw;
        private Task _dialog = Task.CompletedTask;
        private int _blocks;
        private bool _isAsking;

        /// <summary>Connects the dialogs. Must be called once, when the main window exists.</summary>
        /// <param name="showSelectionAsync">Shows the selection until <see cref="ApplicationSelectionPrompt.Completion"/> completes.</param>
        /// <param name="showRecoveryAsync">Shows the waiting restorations until <see cref="ApplicationRecoveryPrompt.Completion"/> completes.</param>
        public void Start(Func<ApplicationSelectionPrompt, Task> showSelectionAsync, Func<ApplicationRecoveryPrompt, Task> showRecoveryAsync) => (_showSelectionAsync, _showRecoveryAsync) = (showSelectionAsync, showRecoveryAsync);

        /// <summary>Starts processing. The user is asked first when an application has its own output, or when processing plays on another device than Windows.</summary>
        /// <param name="outputId">The output.</param>
        /// <returns>How the request ended.</returns>
        public Task<ApplicationConsent> StartAsync(string outputId) => RequestAsync(outputId, ApplicationQuestion.Enable, selection => controller.StartAsync(outputId, selection));

        /// <summary>
        /// Continues processing on an output after the loss of another one. The user has confirmed the output already, so the question appears only when applications
        /// are redirected.
        /// </summary>
        /// <param name="outputId">The output.</param>
        /// <returns>How the request ended.</returns>
        public async Task<ApplicationConsent> ContinueAsync(string outputId)
            => await controller.ResumeAsync(outputId) ? ApplicationConsent.Given : await RequestAsync(outputId, ApplicationQuestion.Continue, selection => controller.ResumeAsync(outputId, selection));

        /// <summary>Continues processing after a sleep, when the earlier consent does not fit anymore.</summary>
        /// <param name="outputId">The output.</param>
        /// <param name="sleepCycle">The sleep that the user was asked about.</param>
        /// <returns>How the request ended.</returns>
        public Task<ApplicationConsent> ContinueAfterSleepAsync(string outputId, int sleepCycle)
            => RequestAsync(outputId, ApplicationQuestion.Enable, selection => controller.ConfirmResumeAsync(sleepCycle, selection));

        /// <summary>Lets the user change the selected applications while processing is active.</summary>
        /// <param name="outputId">The output in use.</param>
        /// <returns>How the request ended.</returns>
        public Task<ApplicationConsent> ReviewAsync(string outputId) => RequestAsync(outputId, ApplicationQuestion.Review, controller.ApplySelectionAsync);

        /// <summary>Shows the applications that wait for their original output.</summary>
        /// <returns>A task that completes when the dialog has disappeared.</returns>
        public async Task ShowRecoveryAsync()
        {
            if (controller.Applications is not ApplicationProcessing applications || _showRecoveryAsync is null || _isAsking) return;
            _isAsking = true;
            try
            {
                using var prompt = new ApplicationRecoveryPrompt(controller, applications, localization);
                if (!prompt.Completion.IsCompleted) await ShowAsync(() => _showRecoveryAsync(prompt), prompt.Close);
            }
            finally { _isAsking = false; }
        }

        /// <summary>Shows another dialog of the application, if none is open.</summary>
        /// <param name="showAsync">Shows the dialog until it has disappeared.</param>
        /// <param name="withdraw">Withdraws it.</param>
        /// <returns>Whether the dialog was visible.</returns>
        public async Task<bool> AskAsync(Func<Task> showAsync, Action withdraw)
        {
            if (_isAsking) return false;
            _isAsking = true;
            try { return await ShowAsync(showAsync, withdraw); }
            finally { _isAsking = false; }
        }

        /// <summary>Withdraws an open dialog and prevents new ones while the application is asked to close.</summary>
        /// <returns>A task that completes when no dialog is visible. Every call needs a later <see cref="Unblock"/>.</returns>
        public Task BlockAsync()
        {
            _blocks++;
            _withdraw?.Invoke();
            return _dialog;
        }

        /// <summary>Ends one <see cref="BlockAsync"/> because the application stays open. A withdrawn dialog does not return by itself.</summary>
        public void Unblock() => _blocks--;

        /// <summary>Looks at the applications, asks the user if necessary, and repeats both as long as the situation changes after the answer.</summary>
        /// <param name="outputId">The output.</param>
        /// <param name="question">Why the user is asked.</param>
        /// <param name="applyAsync">Passes the consent to the controller. Its result is false when the situation has changed.</param>
        /// <returns>How the request ended.</returns>
        private async Task<ApplicationConsent> RequestAsync(string outputId, ApplicationQuestion question, Func<ConfirmedApplicationSelection, Task<bool>> applyAsync)
        {
            if (_isAsking) return ApplicationConsent.Withdrawn;
            _isAsking = true;
            try
            {
                bool isRepeated = false;
                for (int silentAttempts = 0; silentAttempts < MaximumSilentAttempts;)
                {
                    ApplicationSurvey? survey = await SurveyAsync(outputId);
                    // Without a usable output there is nothing to ask. The controller explains it.
                    bool isAsked = survey is not null && (question == ApplicationQuestion.Review || survey.IsQuestionRequired || (isRepeated && survey.HasApplications));
                    ConfirmedApplicationSelection selection;
                    if (isAsked)
                    {
                        using var prompt = new ApplicationSelectionPrompt(survey!, question, isRepeated, controller, localization);
                        if (_showSelectionAsync is null || !await ShowAsync(() => _showSelectionAsync(prompt), prompt.Withdraw)) return ApplicationConsent.Withdrawn;
                        prompt.Cancel(); // Has no effect after a decision.
                        if (prompt.Result is null)
                        {
                            if (prompt.IsWithdrawn) return ApplicationConsent.Withdrawn;
                            log.Write(LogEvents.ApplicationsCanceled);
                            return ApplicationConsent.Refused;
                        }

                        selection = prompt.Result;
                        log.Write(LogEvents.ApplicationsConfirmed, selection.Selected.Count);
                        controller.Applications!.Remember(selection);
                    }
                    else
                    {
                        silentAttempts++;
                        selection = survey?.CreateSelection().Confirm() ?? new(outputId, [], [], []);
                    }

                    if (await applyAsync(selection) || survey is null) return ApplicationConsent.Given;
                    isRepeated = true;
                }

                log.Write(LogEvents.ApplicationsChangedTooOften);
                return ApplicationConsent.Withdrawn;
            }
            finally { _isAsking = false; }
        }

        /// <summary>Looks at the applications. An error is no reason to ignore the request: the controller reads the same devices and reports it to the user.</summary>
        /// <param name="outputId">The output.</param>
        /// <returns>The survey, or null when there is nothing to ask about.</returns>
        private async Task<ApplicationSurvey?> SurveyAsync(string outputId)
        {
            try { return controller.Applications is null ? null : await controller.Applications.SurveyAsync(outputId); }
            catch (Exception exception)
            {
                log.Write(LogEvents.OperationFailed, exception, LogOperation.ApplicationSurvey);
                return null;
            }
        }

        /// <summary>Shows one dialog while the question after a sleep waits.</summary>
        /// <param name="showAsync">Shows the dialog.</param>
        /// <param name="withdraw">Withdraws it.</param>
        /// <returns>Whether the dialog was visible. False when the application is closing or the dialog failed.</returns>
        private async Task<bool> ShowAsync(Func<Task> showAsync, Action withdraw)
        {
            await resume.BlockAsync();
            try
            {
                if (_blocks > 0) return false;
                _withdraw = withdraw;
                _dialog = showAsync();
                await _dialog;
                return true;
            }
            catch (Exception exception)
            {
                log.Write(LogEvents.DialogFailed, exception, LogOperation.ApplicationDialog);
                return false;
            }
            finally
            {
                (_withdraw, _dialog) = (null, Task.CompletedTask);
                resume.Unblock();
            }
        }
    }
}
