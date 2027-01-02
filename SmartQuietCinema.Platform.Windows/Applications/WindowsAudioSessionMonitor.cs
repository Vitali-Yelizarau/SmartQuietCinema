using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Platform.Windows.Applications
{
    /// <summary>Reports new playback sessions through the documented session API. It opens no stream and changes nothing.</summary>
    /// <remarks>
    /// Windows reports sessions per output, only after the existing ones were read once, and only to a thread of the multithreaded apartment. <see cref="Watch"/>
    /// must therefore be called on a thread-pool thread. New outputs are not added by themselves: the caller registers again after a change of the devices.
    /// </remarks>
    /// <param name="log">Receives outputs that cannot be observed.</param>
    public sealed class WindowsAudioSessionMonitor(IDiagnosticLog log) : IAudioSessionMonitor
    {
        /// <inheritdoc />
        public IDisposable Watch(Action onSessionCreated)
        {
            ArgumentNullException.ThrowIfNull(onSessionCreated);
            var registration = new Registration();
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                for (int i = 0; i < endpoints.Count; i++)
                {
                    MMDevice device = endpoints[i];
                    // One unusable output must not prevent the observation of the others.
                    try { registration.Add(device, onSessionCreated); }
                    catch (Exception exception) when (exception is CoreAudioException or COMException)
                    {
                        device.Dispose();
                        log.Write(LogEvents.ApplicationsNotObserved, LogEvents.Describe(exception));
                    }
                }

                return registration;
            }
            catch
            {
                registration.Dispose();
                throw;
            }
        }

        /// <summary>The registrations of all outputs. The device, its session manager and the handler live equally long.</summary>
        private sealed class Registration : IDisposable
        {
            private readonly List<(MMDevice Device, AudioSessionManager Manager)> _outputs = [];

            /// <summary>Registers for one output.</summary>
            /// <param name="device">The output. It is owned after a success.</param>
            /// <param name="onSessionCreated">The handler.</param>
            public void Add(MMDevice device, Action onSessionCreated)
            {
                AudioSessionManager manager = device.AudioSessionManager;
                // The session object is not needed. Windows forbids releasing it inside the notification, so that happens on another thread.
                manager.OnSessionCreated += (_, session) =>
                {
                    onSessionCreated();
                    ThreadPool.QueueUserWorkItem(static state => ((AudioSessionControl)state!).Dispose(), session);
                };
                // Windows reports nothing before the existing sessions were read once.
                _ = manager.Sessions.Count;
                _outputs.Add((device, manager));
            }

            /// <summary>Ends all registrations.</summary>
            public void Dispose()
            {
                foreach ((MMDevice device, AudioSessionManager manager) in _outputs)
                {
                    manager.Dispose();
                    device.Dispose();
                }

                _outputs.Clear();
            }
        }
    }
}
