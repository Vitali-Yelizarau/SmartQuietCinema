
using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.Maui.Controls;
using SmartQuietCinema.Maui.Models;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Maui.ViewModels
{
    /// <summary>
    /// Provides audio output device selection, the audio processing toggle, the correction intensity,
    /// capture controls, and diagnostic information for the main application page.
    /// </summary>
    public sealed partial class MainPageViewModel(IAudioOutputDeviceProvider deviceProvider, IAudioCaptureSessionFactory captureFactory, AudioProcessingController processingController, CorrectionIntensitySettings intensitySettings, LocalizationService localization)
        : INotifyPropertyChanged
    {
        /// <summary>
        /// Currently active audio capture device name, or null if no capture is active.
        /// </summary>
        private string? _activeCaptureDeviceName;

        /// <summary>
        /// Gets whether an active audio capture source is available.
        /// </summary>
        public bool HasActiveCaptureSource => _activeCaptureDeviceName is not null;

        /// <summary>
        /// Gets the localized description of the active
        /// audio capture source.
        /// </summary>
        public string ActiveCaptureSourceText =>
            _activeCaptureDeviceName is null
                ? string.Empty
                : string.Format(Localization.Culture, Localization[nameof(AppResources.CaptureSource)], _activeCaptureDeviceName);

        /// <summary>
        /// Gets the languages available for selection.
        /// </summary>
        public IReadOnlyList<LanguageOption> Languages => LanguageCatalog.AvailableLanguages;

        /// <summary>
        /// Gets the display code of the currently selected language.
        /// </summary>
        public string SelectedLanguageCode => LanguageCatalog.GetDisplayCode(Localization.Culture.Name);

        /// <summary>
        /// Gets the localization service used to provide
        /// translated strings to the user interface.
        /// </summary>
        public LocalizationService Localization { get; } = localization ?? throw new ArgumentNullException(nameof(localization));
        private readonly IAudioOutputDeviceProvider _deviceProvider = deviceProvider ?? throw new ArgumentNullException(nameof(deviceProvider));
        private readonly IAudioCaptureSessionFactory _captureFactory = captureFactory ?? throw new ArgumentNullException(nameof(captureFactory));
        private readonly AudioProcessingController _processingController = processingController ?? throw new ArgumentNullException(nameof(processingController));
        private readonly CorrectionIntensitySettings _intensitySettings = intensitySettings ?? throw new ArgumentNullException(nameof(intensitySettings));


        private bool _isLanguageMenuOpen;

        private Command? _toggleLanguageMenuCommand;
        private Command<string>? _changeLanguageCommand;

        /// <summary>
        /// Gets or sets whether the language selection menu is visible.
        /// </summary>
        public bool IsLanguageMenuOpen
        {
            get => _isLanguageMenuOpen;
            private set
            {
                if (_isLanguageMenuOpen == value) return;

                _isLanguageMenuOpen = value;
                OnPropertyChanged(nameof(IsLanguageMenuOpen));
            }
        }


        /// <summary>
        /// Gets the command used to toggle the language menu.
        /// </summary>
        public Command ToggleLanguageMenuCommand => _toggleLanguageMenuCommand ??= new Command(() => IsLanguageMenuOpen = !IsLanguageMenuOpen);

        /// <summary>
        /// Gets the command used to change the application language.
        /// </summary>
        public Command<string> ChangeLanguageCommand => _changeLanguageCommand ??= new Command<string>(ChangeLanguage);

        /// <summary>
        /// Changes the application language if it is supported.
        /// </summary>
        /// <param name="languageCode">
        /// The language code to apply.
        /// </param>
        private void ChangeLanguage(string? languageCode)
        {
            if (string.IsNullOrWhiteSpace(languageCode) || !LanguageCatalog.IsSupported(languageCode)) return;

            Localization.SetLanguage(languageCode);
            IsLanguageMenuOpen = false;
        }


        private IAudioCaptureSession? _captureSession;
        private AudioOutputDevice? _selectedOutputDevice;
        private Command? _startCaptureCommand;
        private Command? _stopCaptureCommand;

        private bool _isBusy;
        private long _capturedBytes;

        /// <summary>
        /// Processing state shown by the UI. It is set to Starting or Stopping as soon as the
        /// toggle changes, before the controller reports it, so a second click finds it disabled.
        /// </summary>
        private AudioProcessingStatus _processingStatus = new(AudioProcessingState.Off);

        /// <summary>
        /// Status shown while processing is off and has not failed. It names the problem of the virtual
        /// endpoint that the last device refresh found, if there was one.
        /// </summary>
        private AudioProcessingStatus _idleStatus = new(AudioProcessingState.Off);

        /// <summary>
        /// Name of the output used by the current processing activation.
        /// </summary>
        private string _processingOutputName = string.Empty;

        /// <summary>
        /// Indicates whether the ViewModel is subscribed to processing status changes.
        /// </summary>
        private bool _isProcessingSubscribed;

        /// <summary>
        /// Indicates whether the ViewModel is subscribed
        /// to application language changes.
        /// </summary>
        private bool _isLocalizationSubscribed;

        /// <summary>
        /// Resource key identifying the current capture status.
        /// </summary>
        private string _captureStatusKey = nameof(AppResources.CaptureNotStarted);

        /// <summary>
        /// Arguments used to format the localized capture status.
        /// </summary>
        private object?[] _captureStatusArguments = [];

        /// <summary>
        /// Occurs when a ViewModel property changes.
        /// </summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        /// Gets the available audio output devices.
        /// </summary>
        public ObservableCollection<AudioOutputDevice> OutputDevices { get; } = [];

        /// <summary>
        /// Gets or sets the selected audio output device.
        /// </summary>
        public AudioOutputDevice? SelectedOutputDevice
        {
            get => _selectedOutputDevice;
            set
            {
                if (Equals(_selectedOutputDevice, value)) return;

                _selectedOutputDevice = value;

                OnPropertyChanged(nameof(SelectedOutputDevice));
                UpdateCommandStates();
            }
        }


        /// <summary>
        /// Subscribes to application language changes
        /// and refreshes localized diagnostic properties.
        /// </summary>
        public void SubscribeToLanguageChanges()
        {
            if (_isLocalizationSubscribed) return;

            Localization.PropertyChanged += OnLocalizationChanged;
            _isLocalizationSubscribed = true;

            RefreshLocalizedDiagnostics();
        }

        /// <summary>
        /// Unsubscribes from application language changes
        /// to prevent unnecessary event handling and memory leaks.
        /// </summary>
        public void UnsubscribeFromLanguageChanges()
        {
            if (!_isLocalizationSubscribed) return;

            Localization.PropertyChanged -= OnLocalizationChanged;
            _isLocalizationSubscribed = false;
        }

        /// <summary>
        /// Handles changes to the selected application language.
        /// </summary>
        /// <param name="sender">
        /// The localization service that raised the event.
        /// </param>
        /// <param name="e">
        /// Information about the changed property.
        /// </param>

        private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(LocalizationService.Culture)) return;

            OnPropertyChanged(nameof(CaptureStatus));
            OnPropertyChanged(nameof(ProcessingStatusText));
            OnPropertyChanged(nameof(ActiveCaptureSourceText));
            OnPropertyChanged(nameof(CapturedBytesText));
            OnPropertyChanged(nameof(CorrectionIntensityText));
            OnPropertyChanged(nameof(SelectedLanguageCode));
        }


        /// <summary>
        /// Notifies the UI that localized capture diagnostics
        /// must be evaluated again.
        /// </summary>
        private void RefreshLocalizedDiagnostics()
        {
            OnPropertyChanged(nameof(CaptureStatus));
            OnPropertyChanged(nameof(ProcessingStatusText));
            OnPropertyChanged(nameof(CapturedBytesText));
        }


        /// <summary>
        /// Gets the number of captured audio bytes.
        /// </summary>
        public long CapturedBytes
        {
            get => _capturedBytes;
            private set
            {
                if (_capturedBytes == value) return;

                _capturedBytes = value;

                OnPropertyChanged(nameof(CapturedBytes));
                OnPropertyChanged(nameof(CapturedBytesText));
            }
        }


        /// <summary>
        /// Gets the captured byte count formatted
        /// according to the selected UI culture.
        /// </summary>
        public string CapturedBytesText => string.Format(Localization.Culture, Localization[nameof(AppResources.CapturedBytes)], CapturedBytes);



        /// <summary>
        /// Gets the current capture status in the selected UI language.
        /// </summary>
        public string CaptureStatus => string.Format(Localization.Culture, Localization[_captureStatusKey], _captureStatusArguments);


        /// <summary>
        /// Gets the command used to start audio capture.
        /// </summary>
        public Command StartCaptureCommand => _startCaptureCommand ??= new Command(async () => await StartCaptureAsync(), CanStartCapture);

        /// <summary>
        /// Gets the command used to stop audio capture.
        /// </summary>
        public Command StopCaptureCommand => _stopCaptureCommand ??= new Command(async () => await StopCaptureAsync(), CanStopCapture);


        /// <summary>
        /// Updates the current capture status using a localization
        /// resource key and optional formatting arguments.
        /// </summary>
        /// <param name="resourceKey">
        /// Resource key defined in AppResources.
        /// </param>
        /// <param name="arguments">
        /// Values inserted into the localized message.
        /// </param>
        private void SetCaptureStatus(string resourceKey, params object?[] arguments)
        {
            _captureStatusKey = resourceKey;
            _captureStatusArguments = arguments;

            OnPropertyChanged(nameof(CaptureStatus));
        }


        /// <summary>
        /// Refreshes the list of available audio output devices, keeps the selection when its device
        /// is still present, and otherwise selects the preferred output for audio processing.
        /// The first call also restores default outputs that an interrupted application run left behind.
        /// Must be called from the UI thread; the devices are queried on a background thread.
        /// </summary>
        /// <returns>
        /// A task that completes when the list is current.
        /// </returns>
        /// <remarks>
        /// The list stays unchanged while a capture or processing session uses the selected device.
        /// Recovery comes before the first query: until an output is selected the processing toggle is disabled,
        /// and the preferred output is the Windows default only after that default was restored.
        /// </remarks>
        public async Task LoadOutputDevicesAsync()
        {
            if (!_isProcessingSubscribed)
            {
                SubscribeToProcessingChanges();
                await _processingController.RecoverAsync();
                ApplyProcessingStatus(_processingController.Status);
            }

            AudioEndpointSnapshot endpoints;

            try
            {
                endpoints = await Task.Run(_deviceProvider.GetActiveEndpoints);
            }
            catch (Exception ex)
            {
                ApplyProcessingStatus(new(AudioProcessingState.Off, AudioProcessingFailure.StartFailed, ex));
                return;
            }

            if (_isBusy || _captureSession is not null || _processingStatus.State != AudioProcessingState.Off) return;

            string? selectedId = SelectedOutputDevice?.Id;

            if (!OutputDevices.SequenceEqual(endpoints.OutputDevices))
            {
                // Clearing the list also clears the picker selection.
                OutputDevices.Clear();
                foreach (var device in endpoints.OutputDevices) OutputDevices.Add(device);
            }

            SelectedOutputDevice = OutputDevices.FirstOrDefault(device => device.Id == selectedId) ?? endpoints.FindPreferredOutput();

            _idleStatus = new(AudioProcessingState.Off, endpoints.VirtualEndpointProblem, endpoints.VirtualEndpointError);
            OnPropertyChanged(nameof(ProcessingStatusText));
        }


        /// <summary>
        /// Gets or sets whether audio processing is requested. Setting it starts or stops the production
        /// audio route together with the Windows default outputs; it returns to false when the start fails
        /// or a running route ends by itself.
        /// </summary>
        public bool IsProcessingEnabled
        {
            get => _processingStatus.State is AudioProcessingState.Starting or AudioProcessingState.Running;
            set
            {
                if (IsProcessingEnabled == value || !CanToggleProcessing) return;

                _ = value ? StartProcessingAsync() : StopProcessingAsync();
            }
        }

        /// <summary>
        /// Gets or sets the position of the correction intensity slider in percent. A new position applies to a running route
        /// immediately and otherwise to the next activation. It does not depend on the processing state.
        /// </summary>
        /// <remarks>
        /// The rounded value is not sent back to the slider: that would cancel keyboard steps smaller than one percent.
        /// </remarks>
        public double CorrectionIntensityPercent
        {
            get => _intensitySettings.Percent;
            set
            {
                if (_intensitySettings.Select(value)) OnPropertyChanged(nameof(CorrectionIntensityText));
            }
        }

        /// <summary>
        /// Gets the correction intensity as a whole percentage in the format of the selected UI language.
        /// </summary>
        public string CorrectionIntensityText => (_intensitySettings.Percent / 100.0).ToString("P0", Localization.Culture);

        /// <summary>
        /// Stores a changed correction intensity once the slider rests. Must be called regularly from the UI thread.
        /// </summary>
        public void SaveSettledCorrectionIntensity() => _intensitySettings.SaveIfSettled();

        /// <summary>
        /// Gets whether the processing toggle accepts input: an output is selected, no transition
        /// is in progress, and no diagnostic capture uses the audio devices.
        /// </summary>
        public bool CanToggleProcessing => _processingStatus.State switch
        {
            AudioProcessingState.Off => !_isBusy && _captureSession is null && SelectedOutputDevice is not null,
            AudioProcessingState.Running => true,
            _ => false,
        };

        /// <summary>
        /// Gets whether the output device can be changed. The output of an active route is fixed.
        /// </summary>
        public bool CanSelectOutputDevice => _processingStatus.State == AudioProcessingState.Off;

        /// <summary>
        /// Gets the processing state or the reason processing is off, in the selected UI language.
        /// </summary>
        public string ProcessingStatusText
        {
            get
            {
                AudioProcessingStatus status = _processingStatus is { State: AudioProcessingState.Off, Failure: null } ? _idleStatus : _processingStatus;

                string key = status.Failure switch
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
                    AudioProcessingFailure.RestoreFailed => nameof(AppResources.ProcessingRestoreError),
                    AudioProcessingFailure.VirtualStillDefault => nameof(AppResources.ProcessingVirtualStillDefault),
                    AudioProcessingFailure.RecoveryStateInvalid => nameof(AppResources.ProcessingRecoveryInvalid),
                    _ => status.State switch
                    {
                        AudioProcessingState.Starting => nameof(AppResources.ProcessingStarting),
                        AudioProcessingState.Running => nameof(AppResources.ProcessingRunning),
                        AudioProcessingState.Stopping => nameof(AppResources.ProcessingStopping),
                        _ => nameof(AppResources.ProcessingOff),
                    },
                };

                object? argument = status.Failure is null ? _processingOutputName : status.Error?.Message;

                return string.Format(Localization.Culture, Localization[key], argument);
            }
        }

        /// <summary>
        /// Starts the production audio route into the selected output device and directs the Windows
        /// default outputs to it. Must be called from the UI thread.
        /// </summary>
        /// <returns>
        /// A task that completes when the route runs or its failure is displayed.
        /// </returns>
        private async Task StartProcessingAsync()
        {
            AudioOutputDevice output = SelectedOutputDevice!;

            _processingOutputName = output.Name;
            ApplyProcessingStatus(new(AudioProcessingState.Starting));

            await _processingController.StartAsync(output.Id);

            ApplyProcessingStatus(_processingController.Status);

            // The failure can mean that the devices changed since the list was loaded.
            if (_processingStatus.Failure is not null) await LoadOutputDevicesAsync();
        }

        /// <summary>
        /// Restores the Windows default outputs and stops the production audio route.
        /// Must be called from the UI thread.
        /// </summary>
        /// <returns>
        /// A task that completes when the audio devices are released.
        /// </returns>
        private async Task StopProcessingAsync()
        {
            ApplyProcessingStatus(new(AudioProcessingState.Stopping));

            await _processingController.StopAsync();

            ApplyProcessingStatus(_processingController.Status);
        }

        /// <summary>
        /// Restores the Windows default outputs and releases the diagnostic capture and the audio route
        /// before the application exits, and stores a correction intensity that is still pending. Later activations have no effect.
        /// </summary>
        /// <returns>
        /// Null after a complete shutdown, or a localized message when Windows still plays to the silent
        /// virtual device and the user has to know before the window disappears.
        /// </returns>
        public async Task<string?> ShutdownAsync()
        {
            Task audioRelease = Task.WhenAll(StopCaptureAsync(), _processingController.DisposeAsync().AsTask());

            // The release is already running, so writing the preference cannot delay the restoration of the default outputs.
            _intensitySettings.Save();
            await audioRelease;

            AudioProcessingStatus status = _processingController.Status;
            if (status.Failure != AudioProcessingFailure.RestoreFailed) return null;

            ApplyProcessingStatus(status);
            return ProcessingStatusText;
        }

        /// <summary>
        /// Subscribes to controller status changes, so a route that ends by itself turns the toggle off. Must be called once.
        /// Both objects live as long as the application, so the subscription is not removed.
        /// </summary>
        private void SubscribeToProcessingChanges()
        {
            // The controller raises the event on a background thread. The current status is read on the UI
            // thread, so delayed notifications cannot restore an older state.
            _processingController.StatusChanged += () => MainThread.BeginInvokeOnMainThread(() => ApplyProcessingStatus(_processingController.Status));
            _isProcessingSubscribed = true;
        }

        /// <summary>
        /// Stores the displayed processing status and refreshes everything that depends on it.
        /// Must be called from the UI thread.
        /// </summary>
        /// <param name="status">
        /// The status to display.
        /// </param>
        private void ApplyProcessingStatus(AudioProcessingStatus status)
        {
            _processingStatus = status;

            OnPropertyChanged(nameof(IsProcessingEnabled));
            OnPropertyChanged(nameof(CanSelectOutputDevice));
            OnPropertyChanged(nameof(ProcessingStatusText));
            UpdateCommandStates();
        }


        /// <summary>
        /// Starts a new audio capture session for the selected device.
        /// </summary>
        /// <returns>
        /// A task representing the capture startup operation.
        /// </returns>
        public async Task StartCaptureAsync()
        {
            if (!CanStartCapture()) return;

            var selectedDevice = SelectedOutputDevice!;

            _isBusy = true;
            UpdateCommandStates();

            SetCaptureStatus(nameof(AppResources.CaptureStarting));
            CapturedBytes = 0;

            IAudioCaptureSession? session = null;

            try
            {
                session = _captureFactory.Create();
                session.Start(selectedDevice.Id);

                _captureSession = session;

                SetActiveCaptureSource(selectedDevice.Name);

                SetCaptureStatus(nameof(AppResources.CaptureStarted), session.SampleRate, session.Channels);
            }
            catch (Exception ex)
            {
                SetCaptureStatus(nameof(AppResources.CaptureStartError), ex.Message);

                if (session is not null)
                {
                    try
                    {
                        await session.DisposeAsync();
                    }
                    catch (Exception cleanupException)
                    {
                        SetCaptureStatus(nameof(AppResources.CaptureStartAndCleanupError), ex.Message, cleanupException.Message);
                    }
                }
            }
            finally
            {
                _isBusy = false;
                UpdateCommandStates();
            }
        }



        /// <summary>
        /// Stops the active capture session and releases its resources.
        /// The last captured byte count is preserved.
        /// </summary>
        /// <returns>
        /// A task representing the capture shutdown operation.
        /// </returns>
        public async Task StopCaptureAsync()
        {
            if (!CanStopCapture()) return;

            _isBusy = true;
            UpdateCommandStates();

            var session = _captureSession!;
            _captureSession = null;

            SetCaptureStatus(nameof(AppResources.CaptureStopping));

            try
            {
                await session.DisposeAsync();

                CapturedBytes = session.CapturedBytes;
                SetCaptureStatus(nameof(AppResources.CaptureStopped));
            }
            catch (Exception ex)
            {
                SetCaptureStatus(nameof(AppResources.CaptureStopError), ex.Message);
            }
            finally
            {
                SetActiveCaptureSource(null);

                _isBusy = false;
                UpdateCommandStates();
            }
        }


        /// <summary>
        /// Stops the active audio capture session when the
        /// selected output device changes.
        /// </summary>
        /// <returns>
        /// A task representing the asynchronous stop operation.
        /// </returns>
        public Task StopCaptureOnDeviceChangeAsync()
        {
            if (_captureSession is null) return Task.CompletedTask;

            return StopCaptureAsync();
        }

        /// <summary>
        /// Updates the captured byte count from the active session.
        /// Must be called from the UI thread.
        /// </summary>
        public void RefreshCaptureStatistics()
        {
            if (_captureSession is not null) CapturedBytes = _captureSession.CapturedBytes;
        }

        /// <summary>
        /// Determines whether audio capture can be started.
        /// </summary>
        private bool CanStartCapture() => !_isBusy && _captureSession is null && SelectedOutputDevice is not null && _processingStatus.State == AudioProcessingState.Off;

        /// <summary>
        /// Determines whether the active capture can be stopped.
        /// </summary>
        private bool CanStopCapture() => !_isBusy && _captureSession is not null;

        /// <summary>
        /// Refreshes the enabled state of capture commands and the processing toggle, which exclude each other.
        /// </summary>
        private void UpdateCommandStates()
        {
            _startCaptureCommand?.ChangeCanExecute();
            _stopCaptureCommand?.ChangeCanExecute();
            OnPropertyChanged(nameof(CanToggleProcessing));
        }

        /// <summary>
        /// Raises a property change notification.
        /// </summary>
        /// <param name="propertyName">
        /// Name of the property that has changed.
        /// </param>
        private void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        /// <summary>
        /// Updates the active capture source and notifies
        /// the user interface about the changes.
        /// </summary>
        /// <param name="deviceName">
        /// The name of the active audio device,
        /// or null when capture is stopped.
        /// </param>
        private void SetActiveCaptureSource(string? deviceName)
        {
            if (string.Equals(_activeCaptureDeviceName, deviceName, StringComparison.Ordinal)) return;

            _activeCaptureDeviceName = deviceName;

            OnPropertyChanged(nameof(HasActiveCaptureSource));
            OnPropertyChanged(nameof(ActiveCaptureSourceText));
        }
    }
}
