using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Maui.Services
{
    /// <summary>
    /// Decides whether the application may close when the user closes the window. Normally the default outputs are restored and it may. Otherwise
    /// the user decides, because the application would leave Windows without sound. The user also decides when the outputs return while the question is
    /// open: the application never disappears because of a device.
    /// </summary>
    /// <param name="controller">Owns the default outputs.</param>
    /// <param name="deviceProvider">Supplies the devices for the dialog.</param>
    /// <param name="endpointMonitor">Reports device changes to the dialog.</param>
    /// <param name="localization">The selected language.</param>
    /// <param name="time">The clock.</param>
    /// <param name="log">Receives technical details.</param>
    public sealed class ExitCoordinator(AudioProcessingController controller, IAudioOutputDeviceProvider deviceProvider, IAudioEndpointMonitor endpointMonitor, LocalizationService localization, TimeProvider time, IDiagnosticLog log)
    {
        /// <summary>
        /// Longest wait for the default outputs. A device that does not respond must not keep the application open; the stored recovery state then lets
        /// the next start restore the outputs.
        /// </summary>
        private static readonly TimeSpan RestoreTimeout = TimeSpan.FromSeconds(5);

        private bool _isRequested;

        /// <summary>Handles one request of the user to close the application. Must be called on the UI thread.</summary>
        /// <param name="showDialogAsync">
        /// Shows the dialog until <see cref="ExitPrompt.Completion"/> completes. Called only when the default outputs cannot be restored.
        /// </param>
        /// <returns>
        /// Whether the application may close now. False when the user canceled, and for every further request while the first one is still being
        /// decided, so neither the dialog nor the shutdown can run twice. After false nothing of the request is left that could close the application later.
        /// </returns>
        public async Task<bool> RequestExitAsync(Func<ExitPrompt, Task> showDialogAsync)
        {
            if (_isRequested) return false;
            _isRequested = true;
            log.Write(LogEvents.CloseRequested);

            PendingRestoration? restoration;
            try { restoration = await controller.RequestExitAsync().WaitAsync(RestoreTimeout, time); }
            catch (Exception exception)
            {
                log.Write(LogEvents.OperationFailed, exception, LogOperation.RestorationBeforeClosing);
                return true;
            }

            if (restoration is null) return true;

            using var prompt = new ExitPrompt(restoration, controller, deviceProvider, endpointMonitor, localization, time, log);
            try
            {
                await showDialogAsync(prompt);
                prompt.Cancel(); // Has no effect after a decision. A dialog that was closed without one means that the user wants to stay.
            }
            catch (Exception exception)
            {
                // Without a dialog nobody can decide, and an application that cannot be closed is worse than a restoration at the next start.
                log.Write(LogEvents.DialogFailed, exception, LogOperation.ExitDialog);
                prompt.Exit();
            }

            if (await prompt.Completion)
            {
                if (controller.Status.Restoration is not null) log.Write(LogEvents.ClosingWithoutRestoration);
                return true;
            }

            log.Write(LogEvents.CloseCanceled);
            try { await controller.CancelExitAsync().WaitAsync(RestoreTimeout, time); }
            catch (TimeoutException exception) { log.Write(LogEvents.OperationFailed, exception, LogOperation.ExitCancellation); }
            _isRequested = false;
            return false;
        }
    }
}
