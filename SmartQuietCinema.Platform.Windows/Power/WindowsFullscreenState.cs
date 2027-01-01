using System.Runtime.InteropServices;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Platform.Windows.Power
{
    /// <summary>Asks Windows whether another program fills the screen. This is the documented question that programs ask before they show a notification.</summary>
    public sealed class WindowsFullscreenState : IFullscreenState
    {
        /// <summary>Shell state QUNS_BUSY: a program in full screen or the presentation settings are active.</summary>
        private const int Busy = 2;

        /// <summary>Shell state QUNS_RUNNING_D3D_FULL_SCREEN: a game with exclusive use of the screen.</summary>
        private const int ExclusiveFullscreen = 3;

        /// <summary>Shell state QUNS_PRESENTATION_MODE.</summary>
        private const int Presentation = 4;

        /// <inheritdoc />
        public bool IsFullscreen => QueryNotificationState(out int state) == 0 && state is (Busy or ExclusiveFullscreen or Presentation);

        /// <summary>Reads the state for notifications.</summary>
        /// <param name="state">The state.</param>
        /// <returns>Zero on success.</returns>
        [DllImport("shell32.dll", EntryPoint = "SHQueryUserNotificationState", ExactSpelling = true)]
        private static extern int QueryNotificationState(out int state);
    }
}
