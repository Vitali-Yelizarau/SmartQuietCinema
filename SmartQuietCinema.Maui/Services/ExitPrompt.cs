using System.ComponentModel;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Resources.Localization;

namespace SmartQuietCinema.Maui.Services
{
    /// <summary>What the dialog before closing is about.</summary>
    public enum ExitPromptState
    {
        /// <summary>The default outputs still wait, so the application would leave Windows without sound.</summary>
        Pending,

        /// <summary>The original outputs were returned and are in use, which was read back from Windows.</summary>
        Restored,

        /// <summary>
        /// Nothing is left to restore, but Windows does not use the original outputs now: the user or Windows selected another one, the restored device
        /// disappeared again, or the outputs could not be read.
        /// </summary>
        Changed,
    }

    /// <summary>
    /// The content and the decisions of the dialog that is shown when the application should close but the default outputs cannot be restored. It
    /// does not depend on a UI framework, so all of its behavior can be tested with simulated devices.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only a button decides whether the application closes. When the restoration succeeds meanwhile, the same dialog says so and asks again. The
    /// project owner rejected closing by itself at this moment, because it looks like a crash.
    /// </para>
    /// <para>
    /// Must be created and used on one thread with a synchronization context, normally the UI thread. Notifications from other threads are posted
    /// there, so a click, a returning device and a routing change in Windows are handled one after another, and only the first decision counts.
    /// </para>
    /// </remarks>
    public sealed class ExitPrompt : INotifyPropertyChanged, IDisposable
    {
        /// <summary>Pause before the device list is read after a change, because Windows reports one connecting device as several changes.</summary>
        private static readonly TimeSpan DeviceSettleTime = TimeSpan.FromMilliseconds(500);

        /// <summary>Longest wait for Windows to switch to the selected device or to report its outputs, so a device that does not respond cannot lock the dialog.</summary>
        private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(5);

        private readonly AudioProcessingController _controller;
        private readonly IAudioOutputDeviceProvider _deviceProvider;
        private readonly IAudioEndpointMonitor _endpointMonitor;
        private readonly LocalizationService _localization;
        private readonly TimeProvider _time;
        private readonly IDiagnosticLog _log;
        private readonly SynchronizationContext _context = SynchronizationContext.Current ?? throw new InvalidOperationException("The prompt needs the synchronization context of the UI thread.");
        private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private PendingRestoration _restoration;
        private AudioOutputDevice? _selectedOutput;
        private string? _errorKey;
        private string? _unavailableOutputId;
        private bool _isListLoaded;
        private bool _isBusy;
        private bool _isRefreshRequested;
        private bool _isRefreshRunning;

        /// <summary>Creates the prompt and starts observing the devices and the restoration.</summary>
        /// <param name="restoration">What could not be restored.</param>
        /// <param name="controller">Owns the default outputs. The prompt never changes them itself.</param>
        /// <param name="deviceProvider">Supplies the selectable devices.</param>
        /// <param name="endpointMonitor">Reports device changes.</param>
        /// <param name="localization">The selected language.</param>
        /// <param name="time">The clock.</param>
        /// <param name="log">Receives technical details that the dialog does not show.</param>
        public ExitPrompt(PendingRestoration restoration, AudioProcessingController controller, IAudioOutputDeviceProvider deviceProvider, IAudioEndpointMonitor endpointMonitor, LocalizationService localization, TimeProvider time, IDiagnosticLog log)
        {
            (_restoration, _controller, _deviceProvider, _endpointMonitor, _localization, _time, _log) = (restoration, controller, deviceProvider, endpointMonitor, localization, time, log);
            _controller.StatusChanged += OnStatusChanged;
            _endpointMonitor.Changed += OnEndpointsChanged;
            _localization.PropertyChanged += OnLanguageChanged;
            UpdateRestoration(); // Covers a device that returned before the subscription.
            _ = RefreshAsync(TimeSpan.Zero);
        }

        /// <summary>Occurs when the content changed. The whole content should be read again.</summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        /// Gets the decision of the user: true to close the application, false to keep it running. No device change and no restoration completes it.
        /// </summary>
        public Task<bool> Completion => _completion.Task;

        /// <summary>Gets what the dialog is about. The device selection belongs to <see cref="ExitPromptState.Pending"/> only.</summary>
        public ExitPromptState State { get; private set; }

        /// <summary>Gets the title.</summary>
        public string Title => ProcessingMessages.GetExitTitle(State, _restoration, _localization);

        /// <summary>Gets what happened to the original device.</summary>
        public string Message => ProcessingMessages.GetExitMessage(State, _restoration, _localization);

        /// <summary>Gets what that means for the sound of Windows.</summary>
        public string Details => ProcessingMessages.GetExitDetails(State, _localization);

        /// <summary>Gets the physical outputs that can be selected. Virtual devices are never listed.</summary>
        public IReadOnlyList<AudioOutputDevice> Outputs { get; private set; } = Array.Empty<AudioOutputDevice>();

        /// <summary>Gets or sets the selected output. Nothing is selected until the user does it.</summary>
        public AudioOutputDevice? SelectedOutput
        {
            get => _selectedOutput;
            set
            {
                if (Equals(_selectedOutput, value)) return;
                (_selectedOutput, _errorKey) = (value, null);
                RaiseChanged();
            }
        }

        /// <summary>Gets what prevents the user from continuing, or an empty text.</summary>
        public string Problem => _isListLoaded && Outputs.Count == 0 ? _localization[nameof(AppResources.ExitNoDevices)] : _errorKey is null ? string.Empty : _localization[_errorKey];

        /// <summary>Gets whether the selected output can be applied.</summary>
        public bool CanApply => State == ExitPromptState.Pending && _selectedOutput is not null && CanDecide;

        /// <summary>Gets whether the dialog accepts another decision. Not while Windows is being switched, because the outcome decides what is left to do.</summary>
        public bool CanDecide => !_isBusy && !Completion.IsCompleted;

        /// <summary>Gives the default outputs to the selected output and then closes the application. After a failure the dialog stays open.</summary>
        /// <returns>A task that completes when the outcome is displayed.</returns>
        /// <remarks>
        /// The dialog also stays open when the original device returned at the same moment: the sound is not where the user has just asked for it, so the
        /// confirmation does not apply anymore.
        /// </remarks>
        public async Task ApplyAsync()
        {
            if (!CanApply) return;
            string outputId = _selectedOutput!.Id; // The device can disappear from the list while Windows is being switched.
            (_isBusy, _errorKey) = (true, null);
            RaiseChanged();

            ExitOutputResult result;
            try { result = await _controller.AssignExitOutputAsync(outputId).WaitAsync(ResponseTimeout, _time); }
            catch (TimeoutException exception)
            {
                _log.Write("Windows did not switch to the output selected for the time after closing in time.", exception);
                result = ExitOutputResult.Failed;
            }

            _isBusy = false;
            if (result == ExitOutputResult.Applied)
            {
                Complete(isExit: true);
                return;
            }

            if (result != ExitOutputResult.NotNeeded)
            {
                _unavailableOutputId = outputId;
                _errorKey = result == ExitOutputResult.OutputUnavailable ? nameof(AppResources.ExitDeviceUnavailable) : nameof(AppResources.ExitApplyError);
            }

            RaiseChanged();
            UpdateRestoration(); // A change that arrived meanwhile was postponed.
            _ = RefreshAsync(TimeSpan.Zero);
        }

        /// <summary>Closes the application as it is. Recovery information of outputs that still wait stays for the next start.</summary>
        public void Exit()
        {
            if (CanDecide) Complete(isExit: true);
        }

        /// <summary>Keeps the application running.</summary>
        public void Cancel()
        {
            if (CanDecide) Complete(isExit: false);
        }

        /// <summary>Stops observing the devices and the restoration.</summary>
        public void Dispose()
        {
            _controller.StatusChanged -= OnStatusChanged;
            _endpointMonitor.Changed -= OnEndpointsChanged;
            _localization.PropertyChanged -= OnLanguageChanged;
        }

        /// <summary>Records the first decision. Later ones have no effect.</summary>
        /// <param name="isExit">Whether the application closes.</param>
        private void Complete(bool isExit)
        {
            if (_completion.TrySetResult(isExit)) RaiseChanged();
        }

        /// <summary>Passes a status change to the UI thread. Called on a background thread that holds the lifecycle of the controller.</summary>
        private void OnStatusChanged() => _context.Post(_ => UpdateRestoration(), null);

        /// <summary>Passes a device change to the UI thread. Called on a system thread that must not wait.</summary>
        private void OnEndpointsChanged() => _context.Post(_ => _ = RefreshAsync(DeviceSettleTime), null);

        /// <summary>Shows the content in the new language.</summary>
        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => RaiseChanged();

        /// <summary>
        /// Shows the current restoration problem. When nothing is left to restore, the result is read from Windows before the dialog mentions it. While a
        /// selected output is being applied, its outcome comes first.
        /// </summary>
        private void UpdateRestoration()
        {
            if (_isBusy) return;
            if (_controller.Status.Restoration is not PendingRestoration restoration) _ = RefreshAsync(TimeSpan.Zero);
            else if (!ReferenceEquals(_restoration, restoration))
            {
                (_restoration, State) = (restoration, ExitPromptState.Pending);
                RaiseChanged();
            }
        }

        /// <summary>
        /// Reads what the current state of the dialog needs: the selectable devices, or the result of the finished restoration. Requests that arrive
        /// meanwhile are combined into one further query, so repeated notifications cannot build up.
        /// </summary>
        /// <param name="delay">The pause before the first query.</param>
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
                    if (_controller.Status.Restoration is null && !_isBusy) await CheckRestorationAsync();
                    else await ReadOutputsAsync();
                }
            }
            finally
            {
                _isRefreshRunning = false;
            }
        }

        /// <summary>
        /// Asks Windows whether the original outputs are in use and shows the answer. The same check follows every later device change, so the dialog
        /// does not keep reporting a success after the device has disappeared again. It never changes an output.
        /// </summary>
        /// <returns>A task that completes when the result is displayed.</returns>
        private async Task CheckRestorationAsync()
        {
            bool isInEffect = false;
            try { isInEffect = await _controller.IsRestorationInEffectAsync().WaitAsync(ResponseTimeout, _time); }
            catch (Exception exception) { _log.Write("The restored outputs could not be verified for the dialog before closing.", exception); }

            ExitPromptState state = isInEffect ? ExitPromptState.Restored : ExitPromptState.Changed;
            if (State == state) return;
            (State, _selectedOutput, _errorKey) = (state, null, null);
            RaiseChanged();
        }

        /// <summary>Reads the device list. Without a readable list nothing can be selected.</summary>
        /// <returns>A task that completes when the list is displayed.</returns>
        private async Task ReadOutputsAsync()
        {
            try
            {
                AudioEndpointSnapshot endpoints = await Task.Run(_deviceProvider.GetActiveEndpoints);
                ShowOutputs(endpoints.OutputDevices.Where(device => device.IsRouteTarget).ToArray());
            }
            catch (Exception exception)
            {
                _log.Write("The output devices could not be read for the dialog before closing.", exception);
                ShowOutputs(Array.Empty<AudioOutputDevice>());
            }
        }

        /// <summary>
        /// Replaces the list. A selected device that disappeared is not replaced by another one: the user has to select again, also when it returns. The
        /// message about it disappears with its return.
        /// </summary>
        /// <param name="outputs">The selectable devices.</param>
        private void ShowOutputs(IReadOnlyList<AudioOutputDevice> outputs)
        {
            AudioOutputDevice? Find(string? id) => outputs.FirstOrDefault(output => string.Equals(output.Id, id, StringComparison.OrdinalIgnoreCase));
            string? errorBefore = _errorKey;
            bool isListChanged = !_isListLoaded || !outputs.SequenceEqual(Outputs);
            if (isListChanged) (Outputs, _isListLoaded) = (outputs, true);
            if (_selectedOutput is AudioOutputDevice selected && (_selectedOutput = Find(selected.Id)) is null)
                (_errorKey, _unavailableOutputId) = (nameof(AppResources.ExitDeviceUnavailable), selected.Id);
            if (_errorKey == nameof(AppResources.ExitDeviceUnavailable) && Find(_unavailableOutputId) is not null) _errorKey = null;
            if (isListChanged || _errorKey != errorBefore) RaiseChanged();
        }

        /// <summary>Announces that the content changed.</summary>
        private void RaiseChanged() => PropertyChanged?.Invoke(this, new(string.Empty));
    }
}
