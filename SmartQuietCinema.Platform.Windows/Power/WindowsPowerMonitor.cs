using System.Runtime.InteropServices;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Platform.Windows.Power
{
    /// <summary>
    /// Forwards the suspend and resume notifications of Windows, and measures how long the computer has slept. It never delays or prevents a sleep.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The application registers a callback with <c>PowerRegisterSuspendResumeNotification</c> instead of waiting for the window message
    /// WM_POWERBROADCAST. The callback needs no window, does not depend on a UI thread that is busy or waiting, and tells a resume by a user from an
    /// automatic one, which <c>SystemEvents.PowerModeChanged</c> does not. Microsoft also names it for computers with connected standby, where desktop
    /// programs are paused instead of the whole computer. That variant could not be tested.
    /// </para>
    /// <para>
    /// Windows sends PBT_APMRESUMEAUTOMATIC after every sleep and PBT_APMRESUMESUSPEND afterwards when a user operates the computer. It allows about two
    /// seconds for PBT_APMSUSPEND, and sends no warning at all when the battery fails. Sleep and hibernation cause the same notifications.
    /// </para>
    /// <para>
    /// If Windows rejects the registration, <see cref="SleepTime"/> still prevents old sound: the route ends after a sleep, and processing asks the user.
    /// </para>
    /// </remarks>
    public sealed class WindowsPowerMonitor : ISystemPowerMonitor
    {
        /// <summary>Win32 flag DEVICE_NOTIFY_CALLBACK: the recipient is a callback and not a window.</summary>
        private const uint CallbackRecipient = 2;

        /// <summary>Win32 event PBT_APMSUSPEND.</summary>
        private const uint SuspendEvent = 0x0004;

        /// <summary>Win32 event PBT_APMRESUMESUSPEND: resumed with a user.</summary>
        private const uint ResumeByUserEvent = 0x0007;

        /// <summary>Win32 event PBT_APMRESUMEAUTOMATIC: resumed, sent every time.</summary>
        private const uint ResumeEvent = 0x0012;

        private readonly IDiagnosticLog _log;
        // Windows keeps only a pointer to the callback, so the delegate must live as long as the registration.
        private readonly NotificationCallback _callback;
        // The documentation does not say whether Windows copies the parameters, so they stay valid until the registration ends.
        private readonly nint _parameters;
        private readonly nint _registration;
        private int _isDisposed;

        /// <summary>Registers for notifications. They continue until <see cref="Dispose"/>.</summary>
        /// <param name="log">Receives every notification, which shows afterwards what Windows has sent, and a rejected registration.</param>
        public WindowsPowerMonitor(IDiagnosticLog log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _callback = OnNotification;
            _parameters = Marshal.AllocHGlobal(Marshal.SizeOf<SubscribeParameters>());
            Marshal.StructureToPtr(new SubscribeParameters { Callback = Marshal.GetFunctionPointerForDelegate(_callback) }, _parameters, fDeleteOld: false);
            uint error = Register(CallbackRecipient, _parameters, out _registration);
            if (error != 0) log.Write($"Windows reports no sleep and resume: error {error}.");
        }

        /// <inheritdoc />
        public event Action<SystemPowerEvent>? Changed;

        /// <inheritdoc />
        /// <remarks>
        /// Windows counts the time since its start twice: with the time spent in sleep and hibernation, and without it. The difference is the sleep time. Both
        /// counters advance with the same timer tick, so they do not drift apart. They are read one after another, which causes the jitter of one tick.
        /// </remarks>
        public TimeSpan SleepTime
        {
            get
            {
                long sinceStart = (long)GetTickCount64() * TimeSpan.TicksPerMillisecond;
                QueryUnbiasedInterruptTime(out ulong awake); // In units of 100 ns, like the ticks of TimeSpan.
                return TimeSpan.FromTicks(sinceStart - (long)awake);
            }
        }

        /// <summary>Ends the registration. Must not be called from a notification. Can be called repeatedly.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) != 0) return;
            if (_registration != 0) Unregister(_registration);
            Marshal.FreeHGlobal(_parameters);
        }

        /// <summary>Handles a notification of Windows on a system thread. An exception must not reach the native caller.</summary>
        /// <param name="context">Unused.</param>
        /// <param name="type">The PBT event.</param>
        /// <param name="setting">Unused.</param>
        /// <returns>ERROR_SUCCESS.</returns>
        private uint OnNotification(nint context, uint type, nint setting)
        {
            SystemPowerEvent? change = type switch
            {
                SuspendEvent => SystemPowerEvent.Suspending,
                ResumeEvent => SystemPowerEvent.Resumed,
                ResumeByUserEvent => SystemPowerEvent.ResumedByUser,
                _ => null,
            };

            try
            {
                if (change is SystemPowerEvent known) Changed?.Invoke(known);
            }
            catch (Exception exception)
            {
                _ = Task.Run(() => _log.Write("Handling a power notification failed.", exception));
            }

            // Writing a file could take time, and Windows waits for this method. The time of the notification is part of the text for that reason.
            DateTimeOffset now = DateTimeOffset.Now;
            _ = Task.Run(() => _log.Write($"Windows power notification at {now:HH:mm:ss.fff}: {change?.ToString() ?? $"0x{type:X}"}. Slept since the start of Windows: {SleepTime.TotalSeconds:F1} s."));
            return 0;
        }

        /// <summary>Win32 callback DEVICE_NOTIFY_CALLBACK_ROUTINE.</summary>
        /// <param name="context">The context of the registration.</param>
        /// <param name="type">The PBT event.</param>
        /// <param name="setting">Not used for suspend and resume.</param>
        /// <returns>A Win32 error code.</returns>
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint NotificationCallback(nint context, uint type, nint setting);

        /// <summary>Win32 structure DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct SubscribeParameters
        {
            /// <summary>The callback.</summary>
            public nint Callback;

            /// <summary>A value for the callback.</summary>
            public nint Context;
        }

        /// <summary>Registers for suspend and resume notifications.</summary>
        /// <param name="flags">Must be <see cref="CallbackRecipient"/>.</param>
        /// <param name="recipient">Points to <see cref="SubscribeParameters"/>.</param>
        /// <param name="registration">The registration.</param>
        /// <returns>ERROR_SUCCESS or a Win32 error code.</returns>
        [DllImport("powrprof.dll", EntryPoint = "PowerRegisterSuspendResumeNotification", ExactSpelling = true)]
        private static extern uint Register(uint flags, nint recipient, out nint registration);

        /// <summary>Ends a registration.</summary>
        /// <param name="registration">The registration.</param>
        /// <returns>ERROR_SUCCESS or a Win32 error code.</returns>
        [DllImport("powrprof.dll", EntryPoint = "PowerUnregisterSuspendResumeNotification", ExactSpelling = true)]
        private static extern uint Unregister(nint registration);

        /// <summary>Gets the milliseconds since the start of Windows, including sleep and hibernation.</summary>
        /// <returns>The time in milliseconds.</returns>
        [DllImport("kernel32.dll", ExactSpelling = true), SuppressGCTransition]
        private static extern ulong GetTickCount64();

        /// <summary>Gets the time since the start of Windows without sleep and hibernation.</summary>
        /// <param name="time">The time in units of 100 ns.</param>
        /// <returns>Nonzero after a success. The call only fails without a result address.</returns>
        [DllImport("kernel32.dll", ExactSpelling = true), SuppressGCTransition]
        private static extern int QueryUnbiasedInterruptTime(out ulong time);
    }
}
