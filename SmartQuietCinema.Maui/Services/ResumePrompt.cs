using System.ComponentModel;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Resources.Localization;

namespace SmartQuietCinema.Maui.Services
{
    /// <summary>
    /// The content and the decisions of the dialog that asks after a sleep whether audio processing should continue. It does not depend on a UI framework, so
    /// all of its behavior can be tested with simulated devices.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The question belongs to one sleep. It has no time limit, and only a button or the Escape key answers it. It is withdrawn without an answer when it is
    /// not current anymore: the computer sleeps again, processing was turned on or off elsewhere, or the application should close.
    /// </para>
    /// <para>
    /// Must be created and used on one thread with a synchronization context, normally the UI thread. Notifications from other threads are posted there.
    /// </para>
    /// </remarks>
    public sealed class ResumePrompt : INotifyPropertyChanged, IDisposable
    {
        /// <summary>Pause before the device is checked after a change, because Windows reports one connecting device as several changes.</summary>
        private static readonly TimeSpan DeviceSettleTime = TimeSpan.FromMilliseconds(500);

        /// <summary>
        /// Longest time the dialog waits for a confirmed start. It exceeds the attempts of the controller, so it only matters for a device that does not respond.
        /// The main page then shows the state, and the dialog does not lock it.
        /// </summary>
        private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);

        private readonly AudioProcessingController _controller;
        private readonly IAudioOutputDeviceProvider _deviceProvider;
        private readonly IAudioEndpointMonitor _endpointMonitor;
        private readonly LocalizationService _localization;
        private readonly TimeProvider _time;
        private readonly IDiagnosticLog _log;
        private readonly SynchronizationContext _context = SynchronizationContext.Current ?? throw new InvalidOperationException("The prompt needs the synchronization context of the UI thread.");
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private AudioProcessingStatus _status;
        private AudioOutputDevice _output;
        // The controller publishes the question only after it has checked the device.
        private bool _isOutputAvailable = true;
        private bool _isRefreshRequested;
        private bool _isRefreshRunning;

        /// <summary>Creates the prompt and starts observing the device and the question.</summary>
        /// <param name="status">The status with the question.</param>
        /// <param name="controller">Owns audio processing. The prompt never opens a route itself.</param>
        /// <param name="deviceProvider">Shows whether the device is still available.</param>
        /// <param name="endpointMonitor">Reports device changes.</param>
        /// <param name="localization">The selected language.</param>
        /// <param name="time">The clock.</param>
        /// <param name="log">Receives technical details that the dialog does not show.</param>
        public ResumePrompt(AudioProcessingStatus status, AudioProcessingController controller, IAudioOutputDeviceProvider deviceProvider, IAudioEndpointMonitor endpointMonitor, LocalizationService localization, TimeProvider time, IDiagnosticLog log)
        {
            (_status, _controller, _deviceProvider, _endpointMonitor, _localization, _time, _log) = (status, controller, deviceProvider, endpointMonitor, localization, time, log);
            _output = status.Output ?? throw new ArgumentException("The status contains no output to continue on.", nameof(status));
            _controller.StatusChanged += OnStatusChanged;
            _endpointMonitor.Changed += OnEndpointsChanged;
            _localization.PropertyChanged += OnLanguageChanged;
            UpdateStatus(); // Covers a change before the subscription.
            // The user can come back long after the question was published.
            _ = RefreshAsync(TimeSpan.Zero);
        }

        /// <summary>Occurs when the content changed. The whole content should be read again.</summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Gets the task that completes when the dialog should disappear: the question was answered or is not current anymore.</summary>
        public Task Completion => _completion.Task;

        /// <summary>Gets the sleep that the question belongs to.</summary>
        public int SleepCycle => _status.SleepCycle;

        /// <summary>Gets whether the user refused to continue, so the same question must not appear again.</summary>
        public bool IsDeclined { get; private set; }

        /// <summary>
        /// Gets whether the user wants to continue, but the applications changed during the sleep. Another dialog has to ask about them, so this one disappears.
        /// </summary>
        public bool IsConsentRequired { get; private set; }

        /// <summary>Gets the output on which processing would continue.</summary>
        public string OutputId => _output.Id;

        /// <summary>Gets whether processing is being started. The dialog accepts no decision meanwhile, because the outcome decides what is left to ask.</summary>
        public bool IsStarting { get; private set; }

        /// <summary>Gets the title.</summary>
        public string Title => _localization[nameof(AppResources.ResumeTitle)];

        /// <summary>Gets the reason for the question.</summary>
        public string Message => _localization[nameof(AppResources.ResumeMessage)];

        /// <summary>Gets whether the device can be used now, with its name.</summary>
        public string Device => ProcessingMessages.GetResumeDevice(_isOutputAvailable, _output.Name, _localization);

        /// <summary>Gets the question, or what happens at the moment.</summary>
        public string Question => _localization[IsStarting ? nameof(AppResources.ProcessingStarting) : nameof(AppResources.ResumeQuestion)];

        /// <summary>Gets why the last attempt failed or why Windows is silent, or empty texts.</summary>
        public (string Title, string Text) Problem => IsStarting ? (string.Empty, string.Empty) : ProcessingMessages.GetResumeProblem(_status, _localization);

        /// <summary>Gets whether processing can be started. Never on a device that is not available.</summary>
        public bool CanResume => CanDecide && _isOutputAvailable;

        /// <summary>Gets whether the dialog accepts a decision.</summary>
        public bool CanDecide => !IsStarting && !Completion.IsCompleted;

        /// <summary>Starts processing because the user confirmed it. After a failure the dialog stays open and explains it.</summary>
        /// <returns>A task that completes when the outcome is displayed.</returns>
        public async Task ResumeAsync()
        {
            if (!CanResume) return;
            IsStarting = true;
            _log.Write(LogEvents.ResumeConfirmed);
            RaiseChanged();

            try { IsConsentRequired = !await _controller.ConfirmResumeAsync(SleepCycle).WaitAsync(StartTimeout, _time); }
            catch (TimeoutException exception)
            {
                _log.Write(LogEvents.OperationFailed, exception, LogOperation.ResumeProcessing);
                Complete();
            }

            IsStarting = false;
            if (IsConsentRequired) Complete();
            UpdateStatus(); // A change that arrived meanwhile was postponed.
            RaiseChanged();
            _ = RefreshAsync(TimeSpan.Zero);
        }

        /// <summary>Keeps processing off. Closing the dialog in any other way than with the first button means the same.</summary>
        public void Decline()
        {
            if (!CanDecide) return;
            IsDeclined = true;
            Complete();
            _ = _controller.DeclineResumeAsync(SleepCycle);
        }

        /// <summary>Withdraws the question without an answer. It can be asked again as long as it is current.</summary>
        public void Withdraw() => Complete();

        /// <summary>Stops observing the device and the question.</summary>
        public void Dispose()
        {
            _controller.StatusChanged -= OnStatusChanged;
            _endpointMonitor.Changed -= OnEndpointsChanged;
            _localization.PropertyChanged -= OnLanguageChanged;
        }

        /// <summary>Ends the prompt once.</summary>
        private void Complete()
        {
            if (_completion.TrySetResult()) RaiseChanged();
        }

        /// <summary>Passes a status change to the UI thread. Called on a background thread that holds the lifecycle of the controller.</summary>
        private void OnStatusChanged() => _context.Post(_ => UpdateStatus(), null);

        /// <summary>Passes a device change to the UI thread. Called on a system thread that must not wait.</summary>
        private void OnEndpointsChanged() => _context.Post(_ => _ = RefreshAsync(DeviceSettleTime), null);

        /// <summary>Shows the content in the new language.</summary>
        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => RaiseChanged();

        /// <summary>Shows a new failure of the same question, or ends the prompt when the question is not current anymore. A start in progress decides that at its end.</summary>
        private void UpdateStatus()
        {
            if (IsStarting || Completion.IsCompleted) return;
            AudioProcessingStatus status = _controller.Status;
            if (status.State != AudioProcessingState.AwaitingConfirmation || status.SleepCycle != SleepCycle) Complete();
            else if (!ReferenceEquals(_status, status))
            {
                _status = status;
                RaiseChanged();
            }
        }

        /// <summary>
        /// Checks whether the device is available. Requests that arrive meanwhile are combined into one further check, so repeated notifications cannot build up.
        /// </summary>
        /// <param name="delay">The pause before the first check.</param>
        /// <returns>A task that completes when the content is current.</returns>
        private async Task RefreshAsync(TimeSpan delay)
        {
            _isRefreshRequested = true;
            if (_isRefreshRunning) return;
            _isRefreshRunning = true;
            try
            {
                while (_isRefreshRequested && !Completion.IsCompleted)
                {
                    await Task.Delay(delay, _time);
                    delay = DeviceSettleTime;
                    _isRefreshRequested = false;
                    AudioOutputDevice? found = await FindOutputAsync();
                    (_isOutputAvailable, _output) = (found is not null, found ?? _output);
                    RaiseChanged();
                }
            }
            finally
            {
                _isRefreshRunning = false;
            }
        }

        /// <summary>Looks for the device by its ID. Another device with the same name does not count.</summary>
        /// <returns>The device, or null when it is missing or when the devices cannot be read.</returns>
        private async Task<AudioOutputDevice?> FindOutputAsync()
        {
            string outputId = _output.Id;
            try { return await Task.Run(() => _deviceProvider.GetActiveEndpoints().FindRouteTarget(outputId)); }
            catch (Exception exception)
            {
                _log.Write(LogEvents.DevicesUnreadable, exception, LogOperation.ResumeDialogDevices);
                return null;
            }
        }

        /// <summary>Announces that the content changed.</summary>
        private void RaiseChanged() => PropertyChanged?.Invoke(this, new(string.Empty));
    }
}
