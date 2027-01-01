using System.ComponentModel;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Resources.Localization;

namespace SmartQuietCinema.Maui.Services
{
    /// <summary>Why the user is asked about applications.</summary>
    public enum ApplicationQuestion
    {
        /// <summary>Processing is about to start, or to continue after a sleep.</summary>
        Enable,

        /// <summary>Processing continues on another output after its output was lost.</summary>
        Continue,

        /// <summary>Processing is active and the user reviews the applications.</summary>
        Review,
    }

    /// <summary>
    /// The content and the decisions of the dialog in which the user selects applications for processing. It does not depend on a UI framework, so all of its
    /// behavior can be tested.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nothing in here changes Windows. The result is a consent that is checked again before it is used. Every way to close the dialog except the first button
    /// means that nothing changes.
    /// </para>
    /// <para>
    /// A selection that can expose private sound first shows a warning, and only its button selects the application. The dialog cannot be confirmed meanwhile, so
    /// nobody can overlook an open warning.
    /// </para>
    /// <para>Must be created and used on one thread with a synchronization context, normally the UI thread.</para>
    /// </remarks>
    public sealed class ApplicationSelectionPrompt : INotifyPropertyChanged, IDisposable
    {
        private readonly ApplicationQuestion _question;
        private readonly AudioProcessingController _controller;
        private readonly LocalizationService _localization;
        private readonly AudioProcessingStatus _status;
        private readonly SynchronizationContext _context = SynchronizationContext.Current ?? throw new InvalidOperationException("The prompt needs the synchronization context of the UI thread.");
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly bool _isRepeated;
        // The applications that are selected when the user confirms the visible warning.
        private ApplicationRoute[] _questioned = [];

        /// <summary>Creates the prompt with everything preselected that the rules allow.</summary>
        /// <param name="survey">What was found.</param>
        /// <param name="question">Why the user is asked.</param>
        /// <param name="isRepeated">Whether the situation changed after an earlier confirmation, which the dialog explains.</param>
        /// <param name="controller">Tells when the question is not current anymore.</param>
        /// <param name="localization">The selected language.</param>
        public ApplicationSelectionPrompt(ApplicationSurvey survey, ApplicationQuestion question, bool isRepeated, AudioProcessingController controller, LocalizationService localization)
        {
            (Survey, _question, _isRepeated, _controller, _localization) = (survey, question, isRepeated, controller, localization);
            Selection = survey.CreateSelection();
            _status = controller.Status;
            _controller.StatusChanged += OnStatusChanged;
            _localization.PropertyChanged += OnLanguageChanged;
        }

        /// <summary>Occurs when the content changed. The whole content should be read again.</summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Gets the task that completes when the dialog should disappear.</summary>
        public Task Completion => _completion.Task;

        /// <summary>Gets what was found.</summary>
        public ApplicationSurvey Survey { get; }

        /// <summary>Gets the choice. It must only be changed through the methods of this class.</summary>
        public ApplicationRouteSelection Selection { get; }

        /// <summary>Gets the consent, or null until the user gives it.</summary>
        public ConfirmedApplicationSelection? Result { get; private set; }

        /// <summary>Gets whether the question disappeared without a decision of the user, so it can be asked again.</summary>
        public bool IsWithdrawn { get; private set; }

        /// <summary>Gets the title. Without an application the question is only about the output.</summary>
        public string Title => _localization[Survey.HasApplications ? nameof(AppResources.ApplicationsTitle) : nameof(AppResources.ApplicationsOutputTitle)];

        /// <summary>Gets the line with the output of processing.</summary>
        public string Output => ApplicationMessages.Format(_localization, nameof(AppResources.ApplicationsOutput), Survey.Output.Name);

        /// <summary>Gets the request to select applications, or an empty text when none is listed.</summary>
        public string Description => Survey.HasApplications ? _localization[nameof(AppResources.ApplicationsDescription)] : string.Empty;

        /// <summary>Gets why the user is asked again, or an empty text.</summary>
        public string ChangeHint => _isRepeated ? _localization[nameof(AppResources.ApplicationsChanged)] : string.Empty;

        /// <summary>Gets that the applications with the default output move to another device, or an empty text.</summary>
        public string OtherDeviceHint => Survey.IsOtherDevice ? ApplicationMessages.Format(_localization, nameof(AppResources.ApplicationsOtherDevice), ApplicationMessages.GetOrdinaryOutputs(Survey, _localization), Survey.Output.Name) : string.Empty;

        /// <summary>Gets the applications that cannot be selected because their output is not known, or an empty text.</summary>
        public string UnavailableHint => Survey.Applications.Unreadable.Count == 0 ? string.Empty
            : ApplicationMessages.Format(_localization, nameof(AppResources.ApplicationsUnreadable), ApplicationMessages.Join(Survey.Applications.Unreadable.Select(application => application.DisplayName)));

        /// <summary>Gets what happens to applications with the default output, and when selected applications get their own output back.</summary>
        public string Explanation => Survey.HasApplications
            ? _localization[nameof(AppResources.ApplicationsDefaultFollow)] + Environment.NewLine + _localization[nameof(AppResources.ApplicationsRestore)]
            : _localization[nameof(AppResources.ApplicationsDefaultFollow)];

        /// <summary>Gets the visible warning, or null.</summary>
        public string? Warning => _questioned.Length == 0 ? null : ApplicationMessages.GetWarning(_questioned, Selection, Survey, _localization);

        /// <summary>Gets the caption of the first button.</summary>
        public string ConfirmCaption => _localization[_question switch
        {
            ApplicationQuestion.Enable => nameof(AppResources.ApplicationsEnable),
            ApplicationQuestion.Continue => nameof(AppResources.OutputLossContinue),
            _ => nameof(AppResources.ApplicationsApply),
        }];

        /// <summary>Gets whether the choice can be confirmed. An empty choice is one as well.</summary>
        public bool CanConfirm => _questioned.Length == 0 && !Completion.IsCompleted;

        /// <summary>Names an output of the list.</summary>
        /// <param name="group">The group.</param>
        /// <returns>The name of the device, or a general term for applications with two different outputs.</returns>
        public string GetGroupName(ApplicationRouteGroup group) => group.Routes.All(route => route.IsUniform)
            ? ApplicationMessages.GetOutput(group.EndpointId, Survey.OutputNames, _localization)
            : _localization[nameof(AppResources.ApplicationsDifferentOutputs)];

        /// <summary>Describes what is special about an application.</summary>
        /// <param name="route">The application.</param>
        /// <returns>Its outputs if they differ, and a sign of a conversation, or an empty text.</returns>
        public string GetDetails(ApplicationRoute route)
        {
            List<string> details = [];
            if (!route.IsUniform) details.Add(ApplicationMessages.GetOutputs(route, Survey.OutputNames, _localization));
            if (route.Communication != CommunicationEvidence.None) details.Add(_localization[nameof(AppResources.ApplicationsCommunication)]);
            return string.Join(" · ", details);
        }

        /// <summary>Applies a click on an application.</summary>
        /// <param name="route">The application.</param>
        public void Toggle(ApplicationRoute route) => Change(new[] { route }, !Selection.IsSelected(route));

        /// <summary>Applies a click on an output: clears a complete selection, and completes an empty or partial one.</summary>
        /// <param name="group">The output.</param>
        public void Toggle(ApplicationRouteGroup group) => Change(group.Routes, Selection.GetState(group) != true);

        /// <summary>Selects the applications of the warning, because the user accepted it.</summary>
        public void AcceptWarning()
        {
            foreach (ApplicationRoute route in _questioned) Selection.Select(route, true);
            DismissWarning();
        }

        /// <summary>Closes the warning without a selection.</summary>
        public void DismissWarning()
        {
            _questioned = [];
            RaiseChanged();
        }

        /// <summary>Confirms the choice. Has no effect while a warning is open.</summary>
        public void Confirm()
        {
            if (!CanConfirm) return;
            Result = Selection.Confirm();
            Complete();
        }

        /// <summary>Closes the dialog without any change. Has no effect after a decision.</summary>
        public void Cancel() => Complete();

        /// <summary>Withdraws the question because another one is more important or the situation is a different one. It is not a decision.</summary>
        public void Withdraw()
        {
            if (Completion.IsCompleted) return;
            IsWithdrawn = true;
            Complete();
        }

        /// <summary>Stops observing the situation.</summary>
        public void Dispose()
        {
            _controller.StatusChanged -= OnStatusChanged;
            _localization.PropertyChanged -= OnLanguageChanged;
        }

        /// <summary>Changes the selection of applications. Those with a risk wait for the warning; the others follow at once.</summary>
        /// <param name="routes">The applications.</param>
        /// <param name="isSelected">Whether they should be selected.</param>
        private void Change(IReadOnlyList<ApplicationRoute> routes, bool isSelected)
        {
            if (Completion.IsCompleted) return;
            _questioned = isSelected ? [.. routes.Where(route => !Selection.IsSelected(route) && Selection.FindRisks(route) != ApplicationPrivacyRisk.None)] : [];
            foreach (ApplicationRoute route in routes.Except(_questioned)) Selection.Select(route, isSelected);
            RaiseChanged(); // Also returns the clicked checkbox to the real state.
        }

        /// <summary>Withdraws the question when processing was started, stopped or interrupted meanwhile. Called on a background thread.</summary>
        private void OnStatusChanged() => _context.Post(_ => { if ((_controller.Status.State, _controller.Status.SleepCycle) != (_status.State, _status.SleepCycle)) Withdraw(); }, null);

        /// <summary>Shows the content in the new language.</summary>
        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => RaiseChanged();

        /// <summary>Ends the prompt once.</summary>
        private void Complete()
        {
            if (_completion.TrySetResult()) RaiseChanged();
        }

        /// <summary>Announces that the content changed.</summary>
        private void RaiseChanged() => PropertyChanged?.Invoke(this, new(string.Empty));
    }
}
