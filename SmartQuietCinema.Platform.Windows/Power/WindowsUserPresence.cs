using System.Runtime.InteropServices;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Platform.Windows.Power
{
    /// <summary>
    /// Recognizes whether a user can answer a question: somebody operates the computer after a sleep, and the Windows session is active and not locked.
    /// </summary>
    /// <remarks>
    /// Three signs show a user after a sleep: the resume notification for a user, an unlocked session, and an activated main window. The first one
    /// alone is not enough, because Windows normally asks for the password after a sleep. Whether the session is locked is read from Windows when it
    /// matters, so a missed message cannot block a question. The messages only tell when to look again.
    /// </remarks>
    public sealed class WindowsUserPresence : IUserPresence, IDisposable
    {
        /// <summary>Win32 message WM_WTSSESSION_CHANGE. Only a registered window receives it.</summary>
        private const uint SessionChangeMessage = 0x02B1;

        /// <summary>Win32 reason WTS_SESSION_UNLOCK of that message. The user has just entered the password.</summary>
        private const nint SessionUnlocked = 0x8;

        /// <summary>Win32 flag NOTIFY_FOR_THIS_SESSION.</summary>
        private const uint ThisSessionOnly = 0;

        /// <summary>Win32 value WTS_CURRENT_SESSION.</summary>
        private const int CurrentSession = -1;

        /// <summary>Win32 information class WTSSessionInfoEx.</summary>
        private const int ExtendedSessionInformation = 25;

        /// <summary>Win32 state WTSActive: the user is signed in and connected. Another user can be active instead after a user switch.</summary>
        private const int ActiveSession = 0;

        /// <summary>Win32 flag WTS_SESSIONSTATE_LOCK.</summary>
        private const int LockedSession = 0;

        private readonly ISystemPowerMonitor _power;
        private readonly IDiagnosticLog _log;
        private bool _isUserPresent = true;
        private nint _window;

        /// <summary>Starts observing sleep and resume. The application was just started, so a user is present.</summary>
        /// <param name="power">Reports sleep and resume.</param>
        /// <param name="log">Receives technical errors.</param>
        public WindowsUserPresence(ISystemPowerMonitor power, IDiagnosticLog log)
        {
            (_power, _log) = (power, log);
            _power.Changed += OnPowerChanged;
        }

        /// <inheritdoc />
        public event Action? Changed;

        /// <inheritdoc />
        public bool CanInteract => Volatile.Read(ref _isUserPresent) && IsSessionOpen();

        /// <summary>Asks Windows to report changes of the session to the main window. Must be called on the thread of the window.</summary>
        /// <param name="window">The native window. Its messages must be passed to <see cref="OnWindowMessage"/>.</param>
        public void Attach(nint window)
        {
            if (_window != 0) return;
            if (RegisterSession(window, ThisSessionOnly)) _window = window;
            else _log.Write($"Windows does not report whether the session is locked: error {Marshal.GetLastPInvokeError()}.");
        }

        /// <summary>Handles a message of the main window. Every change of the session is a reason to look again; unlocking also shows a user.</summary>
        /// <param name="message">The message number.</param>
        /// <param name="reason">The first message parameter.</param>
        public void OnWindowMessage(uint message, nint reason)
        {
            if (message != SessionChangeMessage) return;
            if (reason == SessionUnlocked) Volatile.Write(ref _isUserPresent, true);
            Changed?.Invoke();
        }

        /// <summary>Records that the user opened the main window. Covers a resume that Windows does not attribute to a user.</summary>
        public void OnWindowActivated()
        {
            if (Volatile.Read(ref _isUserPresent)) return;
            Volatile.Write(ref _isUserPresent, true);
            Changed?.Invoke();
        }

        /// <summary>Ends the observation. Must be called on the thread of the window before the window closes.</summary>
        public void Dispose()
        {
            _power.Changed -= OnPowerChanged;
            if (_window != 0) UnregisterSession(_window);
            _window = 0;
        }

        /// <summary>Forgets the user when the computer goes to sleep, until there is a new sign. Runs on a system thread.</summary>
        /// <param name="change">The power change.</param>
        private void OnPowerChanged(SystemPowerEvent change)
        {
            if (change == SystemPowerEvent.Resumed) return; // Can be a timer or the network.
            Volatile.Write(ref _isUserPresent, change == SystemPowerEvent.ResumedByUser);
            Changed?.Invoke();
        }

        /// <summary>Reads whether the session is active and not locked.</summary>
        /// <returns>The state. True when Windows does not tell, because a question that never appears is worse than one behind the lock screen.</returns>
        private bool IsSessionOpen()
        {
            if (!QuerySession(0, CurrentSession, ExtendedSessionInformation, out nint buffer, out int length))
            {
                _log.Write($"The state of the Windows session could not be read: error {Marshal.GetLastPInvokeError()}.");
                return true;
            }

            try
            {
                if (length < Marshal.SizeOf<SessionInformation>()) return true;
                SessionInformation session = Marshal.PtrToStructure<SessionInformation>(buffer);
                return session.State == ActiveSession && session.Flags != LockedSession;
            }
            finally
            {
                FreeMemory(buffer);
            }
        }

        /// <summary>
        /// The beginning of the Win32 structure WTSINFOEX with its first level. The level is followed by four unused bytes, because the second part contains
        /// 64-bit values.
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct SessionInformation
        {
            /// <summary>The level of the information, always 1.</summary>
            public int Level;

            /// <summary>Unused bytes.</summary>
            public int Padding;

            /// <summary>The session number.</summary>
            public int SessionId;

            /// <summary>The connection state.</summary>
            public int State;

            /// <summary>Whether the session is locked. Windows 7 had the values reversed; the application does not support it.</summary>
            public int Flags;
        }

        /// <summary>Lets a window receive <see cref="SessionChangeMessage"/>.</summary>
        /// <param name="window">The window.</param>
        /// <param name="flags">Which sessions to report.</param>
        /// <returns>Whether it succeeded.</returns>
        [DllImport("wtsapi32.dll", EntryPoint = "WTSRegisterSessionNotification", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterSession(nint window, uint flags);

        /// <summary>Ends <see cref="RegisterSession"/>.</summary>
        /// <param name="window">The window.</param>
        /// <returns>Whether it succeeded.</returns>
        [DllImport("wtsapi32.dll", EntryPoint = "WTSUnRegisterSessionNotification", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterSession(nint window);

        /// <summary>Reads information about a session.</summary>
        /// <param name="server">Zero for this computer.</param>
        /// <param name="session">The session.</param>
        /// <param name="information">The kind of information.</param>
        /// <param name="buffer">The information, which must be released with <see cref="FreeMemory"/>.</param>
        /// <param name="length">Its size in bytes.</param>
        /// <returns>Whether it succeeded.</returns>
        [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QuerySession(nint server, int session, int information, out nint buffer, out int length);

        /// <summary>Releases memory of the session functions.</summary>
        /// <param name="buffer">The memory.</param>
        [DllImport("wtsapi32.dll", EntryPoint = "WTSFreeMemory", ExactSpelling = true)]
        private static extern void FreeMemory(nint buffer);
    }
}
