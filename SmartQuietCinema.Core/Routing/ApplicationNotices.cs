using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Decides which newly found applications one notification names while processing is active. It knows no window and no timer, and it is asked only when an
    /// audio session or the fullscreen state changes. Nothing is stored: everything is forgotten when processing ends. Not thread-safe.
    /// </summary>
    public sealed class ApplicationNotices
    {
        private readonly HashSet<ApplicationIdentity> _known = [];
        private bool _isActive;

        /// <summary>Gets the applications that the notification should name now. Empty means that no notification should be visible.</summary>
        public IReadOnlyList<ApplicationRoute> Current { get; private set; } = [];

        /// <summary>Starts a new processing session.</summary>
        /// <param name="offered">The applications that the dialog listed. The user has decided about them already, whether they were selected or not.</param>
        public void Begin(IEnumerable<ApplicationRoute> offered)
        {
            ArgumentNullException.ThrowIfNull(offered);
            End();
            _isActive = true;
            _known.UnionWith(offered.Select(route => route.Identity));
        }

        /// <summary>Ends the processing session and withdraws the notification.</summary>
        public void End()
        {
            _isActive = false;
            _known.Clear();
            Current = [];
        }

        /// <summary>Evaluates the current applications. Applications that ended or do not bypass processing anymore disappear from the notification.</summary>
        /// <param name="routes">All applications that bypass processing now.</param>
        /// <param name="isFullscreen">Whether a video or a game fills the screen. The notification then waits, also one that was visible.</param>
        /// <returns>Whether <see cref="Current"/> changed.</returns>
        public bool Update(IReadOnlyList<ApplicationRoute> routes, bool isFullscreen)
        {
            ArgumentNullException.ThrowIfNull(routes);
            ApplicationRoute[] next = _isActive && !isFullscreen ? [.. routes.Where(route => !_known.Contains(route.Identity))] : [];
            bool isChanged = !next.Select(route => route.Identity).ToHashSet().SetEquals(Current.Select(route => route.Identity));
            Current = next;
            return isChanged;
        }

        /// <summary>Withdraws the notification because the user closed it or opened the dialog from it. Its applications are not named again in this session.</summary>
        public void Acknowledge()
        {
            _known.UnionWith(Current.Select(route => route.Identity));
            Current = [];
        }
    }

    /// <summary>
    /// Decides when to point out that Windows plays to the virtual device although processing is off. This can be intended, so the hint is neutral, appears once,
    /// and nothing is changed. Not thread-safe.
    /// </summary>
    public sealed class VirtualOutputReminder
    {
        private bool _isHandled;

        /// <summary>Evaluates the situation after a change of the processing state or of the default outputs.</summary>
        /// <param name="status">The processing state.</param>
        /// <param name="isVirtualDefault">Whether the console or multimedia default output is a virtual endpoint that processing can use.</param>
        /// <returns>
        /// Whether the hint should appear now. It appears again only after another default output was seen while processing was off. Somebody who uses the
        /// virtual device on purpose therefore sees it once per start of the application, regardless of how often processing is used.
        /// </returns>
        public bool Update(AudioProcessingStatus status, bool isVirtualDefault)
        {
            ArgumentNullException.ThrowIfNull(status);
            // In every other state the virtual endpoint is expected, or the outputs are just changing.
            if (status.State != AudioProcessingState.Off) return false;
            if (!isVirtualDefault)
            {
                _isHandled = false;
                return false;
            }

            // A waiting restoration and a failure have their own message, which already explains the silence.
            bool isExplained = status.Restoration is not null || status.Failure is not null;
            bool isShown = !_isHandled && !isExplained;
            _isHandled = true;
            return isShown;
        }
    }
}
