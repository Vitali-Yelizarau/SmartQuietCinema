using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Maui.Services
{
    /// <summary>Connects the buttons about VB-CABLE with its management, the dialog before an installation, and the parts of Windows that the user can open.</summary>
    /// <remarks>Must be used on the UI thread. <see cref="Changed"/> can occur on any thread.</remarks>
    /// <param name="manager">Runs the operations.</param>
    /// <param name="source">Finds the downloaded package.</param>
    /// <param name="tools">Opens parts of Windows.</param>
    /// <param name="applications">Shows one dialog at a time.</param>
    /// <param name="openAsync">Opens an address in the browser or in the settings.</param>
    /// <param name="localization">The selected language.</param>
    /// <param name="timeProvider">Measures the time between two checks of an operation that has not ended.</param>
    /// <param name="log">Receives technical details.</param>
    public sealed class VbCableCoordinator(VbCableManager manager, IVbCablePackageSource source, IWindowsTools tools, ApplicationCoordinator applications, Func<Uri, Task> openAsync, LocalizationService localization, TimeProvider timeProvider, IDiagnosticLog log)
    {
        /// <summary>How often the application looks whether an operation has ended that took longer than expected.</summary>
        internal static readonly TimeSpan UnfinishedInterval = TimeSpan.FromSeconds(5);

        private static readonly Uri SoundSettings = new("ms-settings:sound");
        private Func<VbCableInstallPrompt, Task>? _showInstallationAsync;
        private bool _isWatching;

        /// <summary>Occurs when <see cref="Status"/> has changed.</summary>
        public event Action? Changed
        {
            add => manager.StatusChanged += value;
            remove => manager.StatusChanged -= value;
        }

        /// <summary>Gets the present status.</summary>
        public VbCableManagementStatus Status => manager.Status;

        /// <summary>Gets whether VB-CABLE is being changed, so processing cannot start.</summary>
        public bool IsChanging => manager.IsChanging;

        /// <summary>Connects the dialog. Must be called once, when the main window exists.</summary>
        /// <param name="showInstallationAsync">Shows the dialog until <see cref="VbCableInstallPrompt.Completion"/> completes.</param>
        public void Start(Func<VbCableInstallPrompt, Task> showInstallationAsync) => _showInstallationAsync = showInstallationAsync;

        /// <summary>Inspects VB-CABLE after the devices of Windows have changed, if this can lead to a notification or end one.</summary>
        /// <param name="isDeviceMissing">Whether processing has no usable virtual device.</param>
        /// <returns>The task. It never fails.</returns>
        public async Task RefreshAsync(bool isDeviceMissing)
        {
            if (isDeviceMissing || await Task.Run(() => manager.IsCheckNeeded)) await manager.CheckAsync(isRequested: false);
            WatchUnfinished();
        }

        /// <summary>Carries out the button of a notification.</summary>
        /// <param name="action">The action.</param>
        /// <returns>The task. A failure is in the status or in the log.</returns>
        public async Task RunAsync(VbCableNoticeAction action)
        {
            try
            {
                switch (action)
                {
                    case VbCableNoticeAction.EnableDevice or VbCableNoticeAction.EnableInput: await manager.EnableAsync(); break;
                    case VbCableNoticeAction.Install: await InstallAsync(); break;
                    case VbCableNoticeAction.RestoreAudio: await manager.RestoreAudioAsync(); break;
                    case VbCableNoticeAction.CheckAgain: await manager.CheckAsync(isRequested: true); break;
                    case VbCableNoticeAction.RestartWindows: await Task.Run(tools.Restart); break;
                    case VbCableNoticeAction.OpenDeviceManager: await Task.Run(tools.OpenDeviceManager); break;
                    case VbCableNoticeAction.OpenSoundSettings: await openAsync(SoundSettings); break;
                    case VbCableNoticeAction.OpenManufacturerPage: await OpenPageAsync(); break;
                }
            }
            catch (Exception exception) { log.Write(LogEvents.OperationFailed, exception, LogOperation.VbCableManagement); }
            WatchUnfinished();
        }

        /// <summary>Opens the page of the manufacturer with the download.</summary>
        /// <returns>The task.</returns>
        public Task OpenPageAsync() => openAsync(VbCableOfficialPackage.Page);

        /// <summary>Opens the conditions of the manufacturer.</summary>
        /// <returns>The task.</returns>
        public Task OpenConditionsAsync() => openAsync(VbCableOfficialPackage.LicensingPage);

        /// <summary>Removes the message about the last operation.</summary>
        public void Dismiss() => manager.Dismiss();

        /// <summary>Asks the user before an installation, and starts it after the consent.</summary>
        /// <returns>The task.</returns>
        private async Task InstallAsync()
        {
            if (_showInstallationAsync is null) return;
            var prompt = new VbCableInstallPrompt(source, localization);
            if (await applications.AskAsync(() => _showInstallationAsync(prompt), prompt.Cancel) && prompt.Accepted is VbCablePackageFile package) await manager.InstallAsync(package);
        }

        /// <summary>Looks regularly whether an unfinished operation has ended, because Windows reports nothing when a setup ends without an effect.</summary>
        private async void WatchUnfinished()
        {
            if (_isWatching) return;
            _isWatching = true;
            try
            {
                while (manager.IsChanging && !manager.Status.IsBusy)
                {
                    await Task.Delay(UnfinishedInterval, timeProvider);
                    await manager.CheckAsync(isRequested: false);
                }
            }
            catch (Exception exception) { log.Write(LogEvents.OperationFailed, exception, LogOperation.VbCableManagement); }
            finally { _isWatching = false; }
        }
    }
}
