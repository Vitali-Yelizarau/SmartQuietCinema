using NAudio.CoreAudioApi;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Platform.Windows.Devices
{
    /// <summary>
    /// Forwards the endpoint notifications of the MMDevice API: added, removed, enabled, disabled, plugged and unplugged audio devices, and changed
    /// default outputs. It opens no stream and changes nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The handlers run on the notification thread of Windows, without a detour over the UI thread. Windows forbids blocking and registering
    /// or releasing audio objects there, which is why <see cref="IAudioEndpointMonitor.Changed"/> may only signal. Property changes are not
    /// observed, because every volume change is one. Changed default outputs are forwarded, because an output that the user selects in Windows
    /// answers the question how sound returns after processing ended. Changed recording devices are ignored.
    /// </para>
    /// <para>
    /// A resumed computer counts as a change, because devices can have appeared or disappeared during the sleep without a notification.
    /// </para>
    /// <para>
    /// If Windows rejects the registration, the application still works. A lost output is then detected by the stream error and found again by the
    /// periodic check during the waiting period. The device list no longer refreshes by itself, and default outputs that wait for a missing device
    /// after processing ended are restored only by the next activation, by closing, or by the next start.
    /// </para>
    /// </remarks>
    public sealed class WindowsAudioEndpointMonitor : IAudioEndpointMonitor
    {
        private readonly MMDeviceEnumerator? _enumerator;
        private readonly MMDeviceNotificationClient? _client;
        private readonly ISystemPowerMonitor _power;

        /// <summary>Registers for notifications. They continue until <see cref="Dispose"/>.</summary>
        /// <param name="power">Reports a resumed computer. The monitor does not dispose it.</param>
        /// <param name="log">Receives a rejected registration.</param>
        public WindowsAudioEndpointMonitor(ISystemPowerMonitor power, IDiagnosticLog log)
        {
            _power = power ?? throw new ArgumentNullException(nameof(power));
            _power.Changed += OnPowerChanged;
            try
            {
                // The enumerator holds the registration, so both objects live equally long.
                _enumerator = new MMDeviceEnumerator();
                _client = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
                _client.DeviceStateChanged += (_, _) => Changed?.Invoke();
                _client.DeviceAdded += (_, _) => Changed?.Invoke();
                _client.DeviceRemoved += (_, _) => Changed?.Invoke();
                _client.DefaultDeviceChanged += (_, change) => { if (change.Flow == DataFlow.Render) Changed?.Invoke(); };
            }
            catch (Exception exception)
            {
                log.Write(LogEvents.DeviceNotificationsUnavailable, exception);
            }
        }

        /// <inheritdoc />
        public event Action? Changed;

        /// <summary>Ends the registration. Must not be called from a notification.</summary>
        public void Dispose()
        {
            _power.Changed -= OnPowerChanged;
            _client?.Dispose();
            _enumerator?.Dispose();
        }

        /// <summary>Asks the observers to read the devices again after a sleep.</summary>
        /// <param name="change">The power change.</param>
        private void OnPowerChanged(SystemPowerEvent change)
        {
            if (change != SystemPowerEvent.Suspending) Changed?.Invoke();
        }
    }
}
