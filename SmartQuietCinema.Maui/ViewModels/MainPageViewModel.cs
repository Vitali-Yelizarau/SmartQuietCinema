
using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.Maui.Controls;
using SmartQuietCinema.Maui.Models;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Maui.ViewModels
{
    /// <summary>
    /// Provides audio output device selection, the audio processing toggle, the notification about a lost output or an unrestored Windows output,
    /// the correction intensity, capture controls, and diagnostic information for the main application page.
    /// </summary>
    public sealed partial class MainPageViewModel(IAudioOutputDeviceProvider deviceProvider, IAudioEndpointMonitor endpointMonitor, IAudioCaptureSessionFactory captureFactory, AudioProcessingController processingController, CorrectionIntensitySettings intensitySettings, LocalizationService localization, DiagnosticMode diagnosticMode, ApplicationCoordinator applications, SessionRecovery sessionRecovery, VbCableCoordinator vbCable, IDiagnosticLog log)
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

        /// <summary>
        /// Gets whether the page shows the controls of the diagnostic capture. The capture itself works the same way in both modes.
        /// </summary>
        public DiagnosticMode DiagnosticMode { get; } = diagnosticMode ?? throw new ArgumentNullException(nameof(diagnosticMode));
        private readonly IAudioOutputDeviceProvider _deviceProvider = deviceProvider ?? throw new ArgumentNullException(nameof(deviceProvider));
        private readonly VbCableCoordinator _vbCable = vbCable ?? throw new ArgumentNullException(nameof(vbCable));
        private readonly IAudioEndpointMonitor _endpointMonitor = endpointMonitor ?? throw new ArgumentNullException(nameof(endpointMonitor));
        private readonly IAudioCaptureSessionFactory _captureFactory = captureFactory ?? throw new ArgumentNullException(nameof(captureFactory));
        private readonly AudioProcessingController _processingController = processingController ?? throw new ArgumentNullException(nameof(processingController));
        private readonly CorrectionIntensitySettings _intensitySettings = intensitySettings ?? throw new ArgumentNullException(nameof(intensitySettings));
        private readonly ApplicationCoordinator _applications = applications ?? throw new ArgumentNullException(nameof(applications));
        private readonly SessionRecovery _sessionRecovery = sessionRecovery ?? throw new ArgumentNullException(nameof(sessionRecovery));
        private readonly IDiagnosticLog _log = log ?? throw new ArgumentNullException(nameof(log));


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

            bool isNew = !Localization.Culture.Name.Equals(languageCode, StringComparison.OrdinalIgnoreCase);
            Localization.SetLanguage(languageCode);
            // Written in the new language, like everything from here on.
            if (isNew) _log.Write(LogEvents.LanguageChanged, LanguageCatalog.GetNativeName(Localization.Culture.Name), Localization.Culture.Name);
            if (Localization.StoreError is Exception error) _log.Write(LogEvents.SettingFailed, error, LogOperation.InterfaceLanguage);
            IsLanguageMenuOpen = false;
        }


        private IAudioCaptureSession? _captureSession;
        private AudioOutputDevice? _selectedOutputDevice;
        private Command? _startCaptureCommand;
        private Command? _stopCaptureCommand;

        private bool _isBusy;

        /// <summary>The running or the last release of a capture session, so everyone who needs its end waits for the same one.</summary>
        private Task<bool>? _captureRelease;

        /// <summary>
        /// Whether a capture session could not be released. Nobody knows then whether it still records, so the diagnostic controls with the error stay visible until
        /// the application ends.
        /// </summary>
        private bool _isCaptureUnreleased;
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
        /// Pause before the device list is read after a device change. Windows reports one connecting device as several
        /// changes within a short time. A longer pause delays the list, a shorter one reads it more often.
        /// </summary>
        private static readonly TimeSpan DeviceSettleTime = TimeSpan.FromMilliseconds(500);

        /// <summary>
        /// ID of the output that was selected last. It stays when the device disappears, so the same device is selected
        /// again when it returns and no other device takes its place meanwhile.
        /// </summary>
        private string? _preferredOutputId;

        /// <summary>
        /// Number of device queries started so far. A result is applied only if no newer query was started.
        /// </summary>
        private int _deviceQueries;

        /// <summary>
        /// How often a failed device query is repeated without a device change. The audio services of Windows can need some seconds after a sleep. A permanent
        /// error stays visible after that, and the next device change allows the same number again.
        /// </summary>
        private const int MaximumDeviceQueryRetries = 10;

        /// <summary>
        /// Number of device queries that failed since the last success.
        /// </summary>
        private int _failedDeviceQueries;

        /// <summary>
        /// Whether the device list has lacked the lost output since the loss. Only then does its presence mean that it
        /// returned: the list from before the loss still contains it.
        /// </summary>
        private bool _wasLostOutputMissing;

        private bool _isDeviceRefreshRequested;
        private bool _isDeviceRefreshRunning;
        private bool _isShuttingDown;

        /// <summary>
        /// Names of the devices that would play sound again if suspended processing were turned off, while the user is
        /// asked to confirm that; otherwise null.
        /// </summary>
        private string? _restoredOutputNames;

        private Command? _continueProcessingCommand;
        private Command? _turnOffProcessingCommand;
        private Command? _keepProcessingCommand;
        private Command? _noticeActionCommand;
        private bool _isVirtualDeviceLogged;
        private AudioProcessingFailure? _loggedVirtualDeviceProblem;
        private Command? _dismissNoticeCommand;
        private Command? _checkVbCableCommand;

        /// <summary>Whether the user tried to use the virtual device or asked about it, so an uncertain state is explained too.</summary>
        private bool _isVbCableRequested;

        /// <summary>The state whose notification the user has closed. Another state or another attempt to start processing shows it again.</summary>
        private VbCableState? _closedVbCableState;
        private Command? _showRecoveryCommand;

        /// <summary>
        /// What the page shows about single applications. It is read on the UI thread, like the processing status.
        /// </summary>
        private ApplicationProcessingStatus _applicationStatus = ApplicationProcessingStatus.Empty;

        /// <summary>
        /// Decides when the hint about the virtual device is due, and whether it is visible now.
        /// </summary>
        private readonly VirtualOutputReminder _virtualOutputReminder = new();
        private bool _isVirtualOutputHintVisible;

        /// <summary>
        /// Whether a request of the user is being carried out, including its questions. The page shows a transition until it ends.
        /// </summary>
        private bool _isRequesting;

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

        /// <summary>Occurs on the UI thread directly before the items of <see cref="OutputDevices"/> are replaced, so the page can close the list first.</summary>
        public event Action? OutputDevicesChanging;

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
                // Refreshing the list clears the selection for a moment, which is not a decision of the user.
                if (value is not null) _preferredOutputId = value.Id;

                OnPropertyChanged(nameof(SelectedOutputDevice));
                RefreshNotice();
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
            RefreshNotice();
            OnPropertyChanged(nameof(RecoveryCaption));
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
        /// Refreshes the list of available audio output devices and keeps the selection when its device is
        /// present. A selected device that disappeared leaves the selection empty until it returns or the user
        /// selects another one; only a user who never selected a device gets the preferred output for audio processing.
        /// The first call also restores default outputs that an interrupted application run left behind.
        /// Must be called from the UI thread; the devices are queried on a background thread.
        /// </summary>
        /// <returns>
        /// A task that completes when the list is current.
        /// </returns>
        /// <remarks>
        /// The list stays unchanged while a capture uses the selected device, during a transition, and while the output of
        /// a running route is not listed: its loss is reported separately. Refreshing never starts or stops processing.
        /// Recovery comes before the first query: until an output is selected the processing toggle is disabled,
        /// and the preferred output is the Windows default only after that default was restored.
        /// </remarks>
        public async Task LoadOutputDevicesAsync()
        {
            if (!_isProcessingSubscribed)
            {
                SubscribeToProcessingChanges();
                _sessionRecovery.Report(await _processingController.RecoverAsync());
                ApplyProcessingStatus(_processingController.Status);
            }

            int query = ++_deviceQueries;
            AudioEndpointSnapshot endpoints;

            try
            {
                endpoints = await Task.Run(_deviceProvider.GetActiveEndpoints);
            }
            catch (Exception ex)
            {
                _log.Write(LogEvents.DevicesUnreadable, ex, LogOperation.DeviceList);
                // Shown only while processing is off, until the next refresh succeeds.
                _idleStatus = new(AudioProcessingState.Off, AudioProcessingFailure.StartFailed, ex);
                OnPropertyChanged(nameof(ProcessingStatusText));
                if (_failedDeviceQueries++ < MaximumDeviceQueryRetries) _ = RefreshOutputDevicesAsync();
                else _failedDeviceQueries = 0;
                return;
            }

            _failedDeviceQueries = 0;
            if (query != _deviceQueries || _isBusy || _captureSession is not null || _processingStatus.State is AudioProcessingState.Starting or AudioProcessingState.Stopping) return;

            AudioOutputDevice? selected = endpoints.FindOutput(_preferredOutputId);
            if (selected is null && _processingStatus.State == AudioProcessingState.Running) return;

            if (_processingStatus.IsOutputLost && endpoints.FindOutput(_processingStatus.Output?.Id) is null) _wasLostOutputMissing = true;

            if (!OutputDevices.SequenceEqual(endpoints.OutputDevices))
            {
                OutputDevicesChanging?.Invoke();
                // Clearing the list also clears the picker selection.
                OutputDevices.Clear();
                foreach (var device in endpoints.OutputDevices) OutputDevices.Add(device);
            }

            SelectedOutputDevice = selected ?? (_preferredOutputId is null ? endpoints.FindPreferredOutput() : null);

            LogVirtualDevice(endpoints);
            _ = _vbCable.RefreshAsync(endpoints.VirtualEndpointProblem is not null);
            _idleStatus = new(AudioProcessingState.Off, endpoints.VirtualEndpointProblem, endpoints.VirtualEndpointError);
            OnPropertyChanged(nameof(ProcessingStatusText));

            bool isVirtualDefault = endpoints.VirtualEndpointIds.Contains(endpoints.DefaultOutputId, StringComparer.OrdinalIgnoreCase);
            _isVirtualOutputHintVisible = _virtualOutputReminder.Update(_processingStatus, isVirtualDefault) || (_isVirtualOutputHintVisible && isVirtualDefault && _processingStatus is { State: AudioProcessingState.Off, Restoration: null });
            RefreshNotice();
        }


        /// <summary>
        /// Records whether the virtual audio device can be used, if that has changed since the last list.
        /// </summary>
        /// <param name="endpoints">The current devices.</param>
        private void LogVirtualDevice(AudioEndpointSnapshot endpoints)
        {
            AudioProcessingFailure? problem = endpoints.VirtualEndpointProblem;
            if (_isVirtualDeviceLogged && problem == _loggedVirtualDeviceProblem) return;
            (_isVirtualDeviceLogged, _loggedVirtualDeviceProblem) = (true, problem);
            if (problem is null) _log.Write(LogEvents.VirtualDeviceFound);
            else
            {
                _log.Write(LogEvents.VirtualDeviceUnusable, endpoints.VirtualEndpointError, problem);
            }
        }

        /// <summary>
        /// Gets or sets whether audio processing is requested. Setting it starts or stops the production
        /// audio route together with the Windows default outputs; it returns to false when the start fails
        /// or a running route ends because of an error. It stays true while processing waits for a lost output or for the end of
        /// a sleep, and is false while the user is asked after a sleep.
        /// </summary>
        public bool IsProcessingEnabled
        {
            get => _processingStatus.State is AudioProcessingState.Starting or AudioProcessingState.Running or AudioProcessingState.SleepSuspended || _processingStatus.IsOutputLost;
            set
            {
                if (IsProcessingEnabled == value || !CanToggleProcessing) return;

                _ = value ? StartProcessingAsync() : _processingStatus.IsOutputLost ? TurnOffSuspendedProcessingAsync() : StopProcessingAsync();
            }
        }

        /// <summary>
        /// Gets whether the output of active processing is missing, so the user has to choose how to go on.
        /// </summary>
        public bool IsOutputLossVisible => _processingStatus.IsOutputLost;

        /// <summary>
        /// Gets whether the user should be told that the sound stopped, also when the window is not visible. Not during the first wait after
        /// a sleep: many Bluetooth devices reconnect within it, and the question after it draws attention itself.
        /// </summary>
        public bool IsAttentionNeeded => _processingStatus.State is AudioProcessingState.Reconnecting or AudioProcessingState.Suspended;

        /// <summary>
        /// Gets what the notification is about.
        /// </summary>
        internal ProcessingNoticeKind NoticeKind
        {
            get
            {
                // First, because it contains what the usual notification about waiting outputs would say.
                if (_sessionRecovery.Notice == SessionRecoveryNotice.Incomplete) return ProcessingNoticeKind.SessionRecoveryIncomplete;
                ProcessingNoticeKind kind = ProcessingNotice.Select(_processingStatus, SelectedOutputDevice, _wasLostOutputMissing);
                if (kind == ProcessingNoticeKind.None && VbCableNotice is not null) return ProcessingNoticeKind.VbCable;
                if (kind == ProcessingNoticeKind.None) kind = ProcessingNotice.SelectApplications(_processingStatus, _applicationStatus, _isVirtualOutputHintVisible);
                if (kind != ProcessingNoticeKind.None) return kind;
                return _sessionRecovery.Notice switch { SessionRecoveryNotice.Restored => ProcessingNoticeKind.SessionRecovered, SessionRecoveryNotice.Partial => ProcessingNoticeKind.SessionRecoveryPartial, _ => kind };
            }
        }

        /// <summary>
        /// Gets the notification about VB-CABLE, or null. It only appears while processing is off, because a running route proves that the device works.
        /// </summary>
        private VbCableNotice? VbCableNotice
        {
            get
            {
                if (_processingStatus.State is not (AudioProcessingState.Off or AudioProcessingState.AwaitingConfirmation)) return null;
                VbCableManagementStatus status = _vbCable.Status;
                bool isClosed = _closedVbCableState is not null && _closedVbCableState == status.Diagnosis?.State;
                return VbCableMessages.Select(status, _idleStatus.Failure is not null && !isClosed, _isVbCableRequested);
            }
        }

        /// <summary>
        /// Gets whether the notification is visible: the output is lost, or Windows did not get its own output back yet.
        /// </summary>
        public bool IsNoticeVisible => NoticeKind != ProcessingNoticeKind.None;

        /// <summary>
        /// Gets the urgency of the notification, which selects the color of its border.
        /// </summary>
        public ProcessingNoticeTone NoticeTone => NoticeKind == ProcessingNoticeKind.VbCable && VbCableNotice is VbCableNotice notice ? notice.Tone : ProcessingNotice.GetTone(NoticeKind);

        /// <summary>
        /// Gets the title of the notification, which names the situation and the device.
        /// </summary>
        public string NoticeTitle => NoticeKind == ProcessingNoticeKind.VbCable && VbCableNotice is VbCableNotice notice ? Localization[notice.Title] : IsNoticeDismissible ? ApplicationMessages.GetNoticeTitle(NoticeKind, Localization) : ProcessingMessages.GetNoticeTitle(NoticeKind, _processingStatus, SelectedOutputDevice?.Name, Localization);

        /// <summary>
        /// Gets the explanation of the notification with the remaining waiting time.
        /// </summary>
        public string NoticeDetails => NoticeKind == ProcessingNoticeKind.VbCable && VbCableNotice is VbCableNotice notice ? string.Join(Environment.NewLine, notice.Details.Select(key => Localization[key])) : NoticeKind == ProcessingNoticeKind.SessionRecoveryIncomplete ? ApplicationMessages.GetSessionRecoveryDetails(_processingStatus, _applicationStatus, Localization) : IsNoticeDismissible ? ApplicationMessages.GetNoticeDetails(NoticeKind, _applicationStatus, Localization) : ProcessingMessages.GetNoticeDetails(NoticeKind, _processingStatus, _processingController.ReconnectionTimeRemaining, _restoredOutputNames, Localization);

        /// <summary>
        /// Gets whether the notification has the row with an optional action and the button that closes it.
        /// </summary>
        public bool IsNoticeDismissible => ProcessingNotice.IsDismissible(NoticeKind);

        /// <summary>
        /// Gets whether the notification can be closed. During a change of VB-CABLE the message stays, because it explains why processing is not available.
        /// </summary>
        public bool CanCloseNotice => NoticeKind != ProcessingNoticeKind.VbCable || VbCableNotice is { CanClose: true };

        /// <summary>
        /// Gets whether the notification offers another check of VB-CABLE beside its action.
        /// </summary>
        public bool CanCheckVbCable => NoticeKind == ProcessingNoticeKind.VbCable && VbCableNotice is { CanCheck: true };

        /// <summary>
        /// Gets the command that checks VB-CABLE again.
        /// </summary>
        public Command CheckVbCableCommand => _checkVbCableCommand ??= new Command(async () => await RunVbCableAsync(VbCableNoticeAction.CheckAgain));

        /// <summary>
        /// Gets the caption of the action that an informing notification offers.
        /// </summary>
        public string NoticeActionCaption => NoticeKind == ProcessingNoticeKind.VbCable ? VbCableMessages.GetCaption(VbCableNotice?.Action ?? VbCableNoticeAction.None, Localization) : ApplicationMessages.GetNoticeAction(NoticeKind, _applicationStatus, Localization);

        /// <summary>
        /// Gets whether an informing notification offers an action.
        /// </summary>
        public bool HasNoticeAction => NoticeActionCaption.Length > 0;

        /// <summary>
        /// Gets the command for that action: the review of new applications, the sound settings of Windows, or the applications that wait for their original output. The last one
        /// leaves the notification visible until nothing waits anymore or the user closes it.
        /// </summary>
        public Command NoticeActionCommand => _noticeActionCommand ??= new Command(async () =>
        {
            if (NoticeKind == ProcessingNoticeKind.VbCable) await RunVbCableAsync(VbCableNotice?.Action ?? VbCableNoticeAction.None);
            else if (NoticeKind == ProcessingNoticeKind.ApplicationsFound) await ReviewApplicationsAsync();
            else if (NoticeKind == ProcessingNoticeKind.VirtualOutput) await OpenSoundSettingsAsync();
            else if (NoticeKind == ProcessingNoticeKind.SessionRecoveryIncomplete) await _applications.ShowRecoveryAsync();
        });

        /// <summary>
        /// Gets the command that closes an informing notification. Nothing else changes.
        /// </summary>
        public Command DismissNoticeCommand => _dismissNoticeCommand ??= new Command(async () => await DismissNoticeAsync());

        /// <summary>
        /// Gets the caption of the button for applications that wait for their original output.
        /// </summary>
        public string RecoveryCaption => ApplicationMessages.GetRecoveryCaption(_applicationStatus.Pending, Localization);

        /// <summary>
        /// Gets whether that button is visible. During processing the waiting applications use the default output as intended, and nothing can be restored.
        /// </summary>
        public bool IsRecoveryVisible => _applicationStatus.Pending.Count > 0 && _processingStatus.State is (AudioProcessingState.Off or AudioProcessingState.AwaitingConfirmation);

        /// <summary>
        /// Gets the command that shows the waiting applications.
        /// </summary>
        public Command ShowRecoveryCommand => _showRecoveryCommand ??= new Command(async () => await _applications.ShowRecoveryAsync());

        /// <summary>
        /// Gets whether the notification asks for a confirmation before sound returns to another device.
        /// </summary>
        public bool IsTurnOffWarningVisible => IsOutputLossVisible && _restoredOutputNames is not null;

        /// <summary>
        /// Gets whether the notification offers to continue or to turn processing off.
        /// </summary>
        public bool IsOutputLossChoiceVisible => IsOutputLossVisible && _restoredOutputNames is null;

        /// <summary>
        /// Refreshes the notification, whose content depends on the processing status, the listed devices, the selection and the language.
        /// </summary>
        private void RefreshNotice()
        {
            OnPropertyChanged(nameof(IsNoticeVisible));
            OnPropertyChanged(nameof(NoticeTone));
            OnPropertyChanged(nameof(NoticeTitle));
            OnPropertyChanged(nameof(NoticeDetails));
            OnPropertyChanged(nameof(IsNoticeDismissible));
            OnPropertyChanged(nameof(NoticeActionCaption));
            OnPropertyChanged(nameof(HasNoticeAction));
            OnPropertyChanged(nameof(CanCloseNotice));
            OnPropertyChanged(nameof(CanCheckVbCable));
        }

        /// <summary>
        /// Carries out a button about VB-CABLE and reads the devices again. The management itself ignores a second click.
        /// </summary>
        /// <param name="action">The action.</param>
        /// <returns>A task that completes when the result is displayed.</returns>
        private async Task RunVbCableAsync(VbCableNoticeAction action)
        {
            (_isVbCableRequested, _closedVbCableState) = (true, null);
            await _vbCable.RunAsync(action);
            // Windows reports a changed endpoint too, but not every result changes one.
            await RefreshOutputDevicesAsync();
        }

        /// <summary>
        /// Shows a new status of VB-CABLE. Must be called from the UI thread.
        /// </summary>
        private void ApplyVbCableStatus()
        {
            if (_vbCable.Status.Diagnosis?.State is VbCableState state && state != _closedVbCableState) _closedVbCableState = null;
            RefreshNotice();
            UpdateCommandStates();
        }

        /// <summary>
        /// Lets the user review the applications that appeared during processing. Afterwards they are not announced again, also if the user canceled.
        /// </summary>
        /// <returns>A task that completes when the choice was applied or canceled.</returns>
        private async Task ReviewApplicationsAsync()
        {
            if (SelectedOutputDevice is not AudioOutputDevice output || _processingStatus.State != AudioProcessingState.Running) return;
            if (await _applications.ReviewAsync(output.Id) == ApplicationConsent.Refused) await DismissNoticeAsync();
        }

        /// <summary>
        /// Opens the sound settings of Windows, where the user selects another output. The application selects none by itself.
        /// </summary>
        /// <returns>A task that completes when Windows received the request.</returns>
        private async Task OpenSoundSettingsAsync()
        {
            try { await Launcher.Default.OpenAsync(new Uri("ms-settings:sound")); }
            catch (Exception exception) { _log.Write(LogEvents.OperationFailed, exception, LogOperation.SoundSettings); }
        }

        /// <summary>
        /// Closes the informing notification.
        /// </summary>
        /// <returns>A task that completes when it is closed.</returns>
        private async Task DismissNoticeAsync()
        {
            ProcessingNoticeKind kind = NoticeKind;
            if (kind == ProcessingNoticeKind.VbCable)
            {
                (_isVbCableRequested, _closedVbCableState) = (false, _vbCable.Status.Diagnosis?.State);
                _vbCable.Dismiss();
                RefreshNotice();
            }
            else if (kind == ProcessingNoticeKind.VirtualOutput)
            {
                _isVirtualOutputHintVisible = false;
                RefreshNotice();
            }
            else if (kind is ProcessingNoticeKind.SessionRecovered or ProcessingNoticeKind.SessionRecoveryIncomplete or ProcessingNoticeKind.SessionRecoveryPartial)
            {
                _sessionRecovery.Dismiss();
                RefreshNotice();
            }
            else if (_processingController.Applications is ApplicationProcessing applications)
            {
                if (kind == ProcessingNoticeKind.ApplicationsFailed) await applications.AcknowledgeFailedAsync();
                else if (kind == ProcessingNoticeKind.ApplicationsFound) await applications.AcknowledgeNewAsync();
                else if (kind == ProcessingNoticeKind.ApplicationRecoveryLost) await applications.AcknowledgeLostRecoveryAsync();
            }
        }

        /// <summary>
        /// Reads what the page shows about single applications. Must be called from the UI thread.
        /// </summary>
        private void ApplyApplicationStatus()
        {
            _applicationStatus = _processingController.Applications?.Status ?? ApplicationProcessingStatus.Empty;
            _sessionRecovery.Update(_processingStatus, _applicationStatus);
            RefreshNotice();
            OnPropertyChanged(nameof(RecoveryCaption));
            OnPropertyChanged(nameof(IsRecoveryVisible));
        }

        /// <summary>
        /// Gets the command that continues suspended processing on the selected output.
        /// </summary>
        public Command ContinueProcessingCommand => _continueProcessingCommand ??= new Command(async () => await ContinueProcessingAsync(), () => IsOutputLossVisible && SelectedOutputDevice is { IsRouteTarget: true });

        /// <summary>
        /// Gets the command that turns suspended processing off. It asks for a confirmation when sound would return to another device.
        /// </summary>
        public Command TurnOffProcessingCommand => _turnOffProcessingCommand ??= new Command(async () => await TurnOffSuspendedProcessingAsync());

        /// <summary>
        /// Gets the command that withdraws the request to turn suspended processing off.
        /// </summary>
        public Command KeepProcessingCommand => _keepProcessingCommand ??= new Command(() => SetRestoredOutputNames(null));

        /// <summary>
        /// Updates the visible waiting time. Must be called regularly from the UI thread.
        /// </summary>
        /// <remarks>
        /// The controller measures the time and ends the wait. This method only displays it, so a delayed UI thread cannot extend the wait.
        /// </remarks>
        public void RefreshReconnectionCountdown()
        {
            if (_processingStatus.State is AudioProcessingState.Reconnecting or AudioProcessingState.WaitingAfterSleep) OnPropertyChanged(nameof(NoticeDetails));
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
        /// Gets whether the processing toggle accepts input: an output is selected or processing is active, no transition
        /// is in progress, VB-CABLE is not being changed, and no diagnostic capture uses the audio devices.
        /// </summary>
        public bool CanToggleProcessing => _processingStatus.State switch
        {
            AudioProcessingState.Off or AudioProcessingState.AwaitingConfirmation => !_isBusy && _captureSession is null && SelectedOutputDevice is not null && !_vbCable.IsChanging,
            AudioProcessingState.Starting or AudioProcessingState.Stopping => false,
            _ => true,
        };

        /// <summary>
        /// Gets whether the output device can be changed. The output of an active route is fixed until it is lost.
        /// </summary>
        public bool CanSelectOutputDevice => _processingStatus.State is AudioProcessingState.Off or AudioProcessingState.AwaitingConfirmation || _processingStatus.IsOutputLost;

        /// <summary>
        /// Gets the processing state or the reason processing is off, in the selected UI language.
        /// </summary>
        public string ProcessingStatusText
            => ProcessingMessages.GetStatus(_processingStatus is { State: AudioProcessingState.Off or AudioProcessingState.AwaitingConfirmation, Failure: null } ? _idleStatus : _processingStatus, _processingOutputName, Localization);

        /// <summary>
        /// Carries out a request of the user that can need a question about applications. The page shows the start until the end, so the switch cannot be used twice.
        /// When the user cancels, it returns to the state that is still active. Must be called from the UI thread.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>A task that completes when the outcome is displayed.</returns>
        private async Task RequestProcessingAsync(Func<Task> request)
        {
            _isRequesting = true;
            ApplyProcessingStatus(new(AudioProcessingState.Starting));
            try { await request(); }
            catch (Exception exception) { _log.Write(LogEvents.OperationFailed, exception, LogOperation.ProcessingRequest); }
            _isRequesting = false;
            ApplyProcessingStatus(_processingController.Status);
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
            (_isVbCableRequested, _closedVbCableState) = (true, null);
            await RequestProcessingAsync(() => _applications.StartAsync(output.Id));
        }

        /// <summary>
        /// Continues suspended processing on the selected output, which ends the wait for the lost one.
        /// Must be called from the UI thread.
        /// </summary>
        /// <returns>
        /// A task that completes when the route runs or its failure is displayed.
        /// </returns>
        private async Task ContinueProcessingAsync()
        {
            if (!IsOutputLossVisible || SelectedOutputDevice is not AudioOutputDevice output) return;

            _processingOutputName = output.Name;
            await RequestProcessingAsync(() => _applications.ContinueAsync(output.Id));
        }

        /// <summary>
        /// Turns suspended processing off. If that would make another device play sound, the first call only shows a warning
        /// with the names of the devices, and the next call turns processing off. Must be called from the UI thread.
        /// </summary>
        /// <returns>
        /// A task that completes when processing is off or the warning is displayed.
        /// </returns>
        private async Task TurnOffSuspendedProcessingAsync()
        {
            if (_restoredOutputNames is null)
            {
                IReadOnlyList<string> outputs = await _processingController.FindOutputsRestoredByStopAsync();

                if (outputs.Count > 0 && IsOutputLossVisible)
                {
                    SetRestoredOutputNames(string.Join(", ", outputs));
                    return;
                }
            }

            // Also reached when the output returned during the query: the request of the user is still valid then.
            if (IsProcessingEnabled) await StopProcessingAsync();
        }

        /// <summary>
        /// Shows or withdraws the warning about devices that would play sound again. Must be called from the UI thread.
        /// </summary>
        /// <param name="names">
        /// The device names, or null to withdraw the warning.
        /// </param>
        private void SetRestoredOutputNames(string? names)
        {
            _restoredOutputNames = names;

            OnPropertyChanged(nameof(IsTurnOffWarningVisible));
            OnPropertyChanged(nameof(IsOutputLossChoiceVisible));
            OnPropertyChanged(nameof(NoticeDetails));
            // Returns a switch that the user has just turned off to the state that is still active.
            OnPropertyChanged(nameof(IsProcessingEnabled));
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
        /// A task that completes when the audio devices are released. A default output that could not be restored stays in the recovery state.
        /// </returns>
        public async Task ShutdownAsync()
        {
            _isShuttingDown = true;
            Task audioRelease = Task.WhenAll(StopCaptureAsync(), _processingController.DisposeAsync().AsTask());

            // The release is already running, so writing the preference cannot delay the restoration of the default outputs.
            _intensitySettings.Save();
            await audioRelease;
            _endpointMonitor.Dispose();
        }

        /// <summary>
        /// Restores the Windows default outputs and stores the correction intensity because the Windows session ends. Blocks the calling UI
        /// thread, because the process can end as soon as this method returns.
        /// </summary>
        /// <param name="limit">
        /// The longest time to wait for the audio devices.
        /// </param>
        /// <returns>
        /// Whether the audio devices were released. Otherwise the next start counts the session as interrupted.
        /// </returns>
        public bool EndSession(TimeSpan limit)
        {
            _isShuttingDown = true;
            // Runs without the UI thread, which waits here.
            Task audioRelease = Task.Run(() => _processingController.DisposeAsync().AsTask());
            _intensitySettings.Save();

            try
            {
                if (audioRelease.Wait(limit)) return true;
                _log.Write(LogEvents.AudioNotReleased);
            }
            catch (AggregateException exception)
            {
                _log.Write(LogEvents.AudioNotReleased, exception);
            }

            return false;
        }

        /// <summary>
        /// Subscribes to controller status changes and device changes, so a route that ends by itself changes the toggle and the
        /// device list stays current. Must be called once. The objects live as long as the application, so the subscriptions are not removed.
        /// </summary>
        private void SubscribeToProcessingChanges()
        {
            // The controller raises the event on a background thread. The current status is read on the UI
            // thread, so delayed notifications cannot restore an older state.
            _processingController.StatusChanged += () => MainThread.BeginInvokeOnMainThread(UserInterfaceCallback.Observe(() => { if (!_isRequesting) ApplyProcessingStatus(_processingController.Status); }));
            if (_processingController.Applications is ApplicationProcessing applications) applications.Changed += () => MainThread.BeginInvokeOnMainThread(UserInterfaceCallback.Observe(ApplyApplicationStatus));
            _vbCable.Changed += () => MainThread.BeginInvokeOnMainThread(UserInterfaceCallback.Observe(ApplyVbCableStatus));
            // Raised on a system thread that must not wait, which posting to the UI thread does not do.
            _endpointMonitor.Changed += () => MainThread.BeginInvokeOnMainThread(UserInterfaceCallback.Observe(() => _ = RefreshOutputDevicesAsync()));
            _isProcessingSubscribed = true;
        }

        /// <summary>
        /// Refreshes the device list after a device change or a finished transition. Requests that arrive meanwhile are
        /// combined into one further refresh. Must be called from the UI thread.
        /// </summary>
        /// <returns>
        /// A task that completes when the list is current.
        /// </returns>
        private async Task RefreshOutputDevicesAsync()
        {
            _isDeviceRefreshRequested = true;
            if (_isDeviceRefreshRunning || _isShuttingDown) return;

            _isDeviceRefreshRunning = true;

            try
            {
                while (_isDeviceRefreshRequested)
                {
                    await Task.Delay(DeviceSettleTime);
                    _isDeviceRefreshRequested = false;
                    await LoadOutputDevicesAsync();
                }
            }
            finally
            {
                _isDeviceRefreshRunning = false;
            }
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
            bool isNewState = _processingStatus.State != status.State;
            if (status.IsOutputLost && !_processingStatus.IsOutputLost) _wasLostOutputMissing = false;

            // The lost output plays again by itself, or the user is asked about it after a sleep, also when another device was selected in the list but not confirmed.
            AudioOutputDevice? output = status.State switch
            {
                AudioProcessingState.Running when _processingStatus.State == AudioProcessingState.Reconnecting => _processingStatus.Output,
                AudioProcessingState.AwaitingConfirmation when isNewState => status.Output,
                _ => null,
            };
            if (output is not null) (_preferredOutputId, _processingOutputName) = (output.Id, output.Name);

            _processingStatus = status;
            _sessionRecovery.Update(status, _applicationStatus);

            OnPropertyChanged(nameof(IsOutputLossVisible));
            OnPropertyChanged(nameof(IsAttentionNeeded));
            // A new state answers the question or makes it obsolete. This also raises the toggle.
            SetRestoredOutputNames(status.IsOutputLost && !isNewState ? _restoredOutputNames : null);
            RefreshNotice();
            OnPropertyChanged(nameof(IsRecoveryVisible));
            OnPropertyChanged(nameof(CanSelectOutputDevice));
            OnPropertyChanged(nameof(ProcessingStatusText));
            UpdateCommandStates();

            // The list is not updated during a transition, and a failure can mean that the devices changed.
            if (isNewState && status.State is not (AudioProcessingState.Starting or AudioProcessingState.Stopping)) _ = RefreshOutputDevicesAsync();
        }


        /// <summary>
        /// Starts a new audio capture session for the selected device. Does nothing without the diagnostic controls, which show and stop it.
        /// </summary>
        /// <returns>
        /// A task representing the capture startup operation.
        /// </returns>
        public async Task StartCaptureAsync()
        {
            if (!CanStartCapture() || !DiagnosticMode.IsEnabled) return;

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
                _log.Write(LogEvents.CaptureStarted, selectedDevice.Name, session.SampleRate, session.Channels);
            }
            catch (Exception ex)
            {
                _log.Write(LogEvents.CaptureStartFailed, ex);
                SetCaptureStatus(nameof(AppResources.CaptureStartError));

                if (session is not null) await (_captureRelease = ReleaseCaptureAsync(session, nameof(AppResources.CaptureStartAndCleanupError)));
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
        public Task StopCaptureAsync()
        {
            if (_captureRelease is { IsCompleted: false }) return _captureRelease;

            return CanStopCapture() ? _captureRelease = StopActiveCaptureAsync() : Task.CompletedTask;
        }

        /// <summary>Stops the active capture session, or waits for a stop that already runs, and tells whether the diagnostic controls may disappear.</summary>
        /// <returns>
        /// Whether no capture can be active anymore. After a session that could not be released, the answer stays negative and the capture status shows the error,
        /// also if a later capture ended normally.
        /// </returns>
        public async Task<bool> EndCaptureAsync()
        {
            await StopCaptureAsync();
            if (_isCaptureUnreleased) SetCaptureStatus(nameof(AppResources.CaptureStopError));
            return !_isCaptureUnreleased;
        }

        /// <summary>Stops the active capture session and updates the page.</summary>
        /// <returns>Whether the session was released.</returns>
        private async Task<bool> StopActiveCaptureAsync()
        {
            _isBusy = true;
            UpdateCommandStates();

            var session = _captureSession!;
            _captureSession = null;

            SetCaptureStatus(nameof(AppResources.CaptureStopping));

            try
            {
                if (!await ReleaseCaptureAsync(session, nameof(AppResources.CaptureStopError))) return false;

                CapturedBytes = session.CapturedBytes;
                _log.Write(LogEvents.CaptureStopped, CapturedBytes);
                SetCaptureStatus(nameof(AppResources.CaptureStopped));
                return true;
            }
            finally
            {
                SetActiveCaptureSource(null);

                _isBusy = false;
                UpdateCommandStates();

                // Device changes during the capture did not update the list.
                _ = RefreshOutputDevicesAsync();
            }
        }

        /// <summary>Releases a capture session and reports an error in the capture status and in the log.</summary>
        /// <param name="session">The session.</param>
        /// <param name="errorKey">The resource key of the text for the user.</param>
        /// <returns>Whether the session was released.</returns>
        private async Task<bool> ReleaseCaptureAsync(IAudioCaptureSession session, string errorKey)
        {
            try
            {
                await session.DisposeAsync();
                return true;
            }
            catch (Exception exception)
            {
                _log.Write(LogEvents.CaptureReleaseFailed, exception);
                SetCaptureStatus(errorKey);
                _isCaptureUnreleased = true;
                return false;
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
        /// Refreshes the enabled state of capture commands and the processing toggle, which exclude each other, and of the
        /// command that continues suspended processing.
        /// </summary>
        private void UpdateCommandStates()
        {
            _startCaptureCommand?.ChangeCanExecute();
            _stopCaptureCommand?.ChangeCanExecute();
            _continueProcessingCommand?.ChangeCanExecute();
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
