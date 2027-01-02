using Microsoft.Maui.Platform;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using SmartQuietCinema.Maui.Services;
using Windows.Graphics;

namespace SmartQuietCinema.Maui.WinUI
{
    /// <summary>
    /// Keeps the main window as high as its content needs and within the monitor. It reacts to everything that changes the content or the available space:
    /// notifications, dialogs, the language, the text size of Windows, the diagnostic controls, another monitor and another display scaling.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It does not observe these causes one by one. WinUI reports every finished layout, and the needed height is read from it. The window is only touched
    /// if the plan differs from it, so a countdown or a moving slider, which also cause layouts, change nothing.
    /// </para>
    /// <para>
    /// <see cref="MainWindowProcedure"/> enforces the limits while the user resizes the window. This class only supplies the values. All members must be used on the thread of the window.
    /// </para>
    /// </remarks>
    internal sealed class WindowSizer
    {
        /// <summary>
        /// Smallest width in device-independent pixels. The longest button captions and the dialogs, which are up to 700 wide, need it. A narrower
        /// monitor reduces it.
        /// </summary>
        public const double MinimumWidth = 760;

        /// <summary>Largest width in device-independent pixels. A wider window would only separate the captions from their controls.</summary>
        public const double MaximumWidth = 1200;

        /// <summary>Width at the start in device-independent pixels.</summary>
        public const double InitialWidth = 800;

        /// <summary>
        /// Height at the start in device-independent pixels. It is close to the result of the first layout, which replaces it, so the window does not
        /// visibly change its size when it appears.
        /// </summary>
        public const double InitialHeight = 420, InitialDiagnosticHeight = 560;

        /// <summary>Largest height in device-independent pixels, as long as the content does not need more. More would only be empty space.</summary>
        public const double MaximumHeight = 650, MaximumDiagnosticHeight = 750;

        /// <summary>
        /// Free space above and below a dialog together in device-independent pixels, so its frame and its shadow stay visible inside the window.
        /// </summary>
        private const double DialogMargin = 24;

        private readonly Microsoft.Maui.Controls.Window _window;
        private readonly Microsoft.UI.Xaml.Window _nativeWindow;
        private readonly DiagnosticMode _diagnosticMode;
        private readonly WindowSizePlanner _planner;
        private bool _isScheduled;

        /// <summary>Starts to fit the window. The object lives as long as the window, so it never unsubscribes.</summary>
        /// <param name="window">The MAUI window, which contains the page.</param>
        /// <param name="nativeWindow">The native window, which is moved and resized.</param>
        /// <param name="diagnosticMode">Whether the diagnostic controls are visible, which allows a higher window.</param>
        public WindowSizer(Microsoft.Maui.Controls.Window window, Microsoft.UI.Xaml.Window nativeWindow, DiagnosticMode diagnosticMode)
        {
            (_window, _nativeWindow, _diagnosticMode) = (window, nativeWindow, diagnosticMode);
            _planner = new WindowSizePlanner(diagnosticMode.IsEnabled, GetMaximumHeight(diagnosticMode));

            // The content does not change when only the monitor or the state of the window does.
            nativeWindow.AppWindow.Changed += (_, args) =>
            {
                if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange) Schedule();
            };
            if (nativeWindow.Content is FrameworkElement root) root.LayoutUpdated += (_, _) => Schedule();
        }

        /// <summary>Gets the limits until the first layout. The smallest height is not known before.</summary>
        /// <param name="mode">Whether the diagnostic controls are visible.</param>
        /// <returns>The limits in device-independent pixels.</returns>
        public static WindowLimits GetInitialLimits(DiagnosticMode mode) => new(MinimumWidth, 0, MaximumWidth, GetMaximumHeight(mode));

        /// <summary>Gets the largest height of the window for its mode.</summary>
        /// <param name="mode">Whether the diagnostic controls are visible.</param>
        /// <returns>The height in device-independent pixels.</returns>
        private static double GetMaximumHeight(DiagnosticMode mode) => mode.IsEnabled ? MaximumDiagnosticHeight : MaximumHeight;

        /// <summary>
        /// Schedules one update after the current event. A window must not be resized while WinUI arranges it, and several layouts in a row need only one
        /// update.
        /// </summary>
        private void Schedule()
        {
            if (_isScheduled) return;
            _isScheduled = _nativeWindow.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, UserInterfaceCallback.Observe(() =>
            {
                _isScheduled = false;
                Update();
            }).Invoke);
        }

        /// <summary>
        /// Reads the current state, plans the window and applies the plan. Does nothing while the window is minimized, because its size is meaningless then;
        /// restoring it changes the presenter and schedules the next update.
        /// </summary>
        /// <remarks>
        /// Window and monitor are measured in physical pixels, the layout in device-independent ones. The height is rounded up, because one missing pixel
        /// would already cut off the content. The width only changes if the monitor is narrower than the window.
        /// </remarks>
        private void Update()
        {
            AppWindow appWindow = _nativeWindow.AppWindow;
            if (appWindow is not { IsVisible: true, Presenter: OverlappedPresenter presenter } || presenter.State == OverlappedPresenterState.Minimized) return;
            if (presenter.State == OverlappedPresenterState.Maximized)
            {
                // Another program or a shortcut can still maximize the window. Restoring it schedules the next update.
                presenter.Restore();
                return;
            }

            if (GetRequiredHeight(appWindow, out double scale) is not double required) return;

            RectInt32 workArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            (PointInt32 position, SizeInt32 size) = (appWindow.Position, appWindow.Size);

            _planner.SelectMode(_diagnosticMode.IsEnabled, GetMaximumHeight(_diagnosticMode));
            WindowPlan plan = _planner.Plan(new WindowArea((position.Y - workArea.Y) / scale, size.Height / scale, workArea.Height / scale), required);

            MainWindowProcedure.SetLimits(new WindowLimits(Math.Min(MinimumWidth, workArea.Width / scale), plan.MinimumHeight, MaximumWidth, plan.MaximumHeight));
            int width = Math.Min(size.Width, workArea.Width);
            if (!plan.IsChanged && width == size.Width) return;

            int top = plan.IsChanged ? workArea.Y + (int)Math.Round(plan.Top * scale) : position.Y;
            int height = plan.IsChanged ? (int)Math.Ceiling(plan.Height * scale) : size.Height;
            appWindow.MoveAndResize(new RectInt32(width == size.Width ? position.X : workArea.X, top, width, Math.Min(height, workArea.Height)));
        }

        /// <summary>Calculates the height the window needs for the page and for an open dialog.</summary>
        /// <param name="appWindow">The native window.</param>
        /// <param name="scale">The physical pixels per device-independent pixel on the current monitor.</param>
        /// <returns>The height in device-independent pixels, or null before the first layout.</returns>
        /// <remarks>
        /// The sum of the frame outside the client area, the title bar above the page, and the higher one of page and dialog. The position of the page gives the
        /// height of the title bar and does not depend on the size of the window, so the result is the same before and after resizing.
        /// </remarks>
        private double? GetRequiredHeight(AppWindow appWindow, out double scale)
        {
            scale = _nativeWindow.GetDisplayDensity();
            if ((_window.Page as Shell)?.CurrentPage is not MainPage { RequiredHeight: double page } mainPage) return null;
            if (mainPage.Content?.Handler?.PlatformView is not UIElement { XamlRoot: not null } element) return null;

            double frame = (appWindow.Size.Height - appWindow.ClientSize.Height) / scale;
            double titleBar = element.TransformToVisual(null).TransformPoint(default).Y;
            double dialog = AppDialog.RequiredHeight is double height ? height + DialogMargin : 0;
            return Math.Ceiling(frame + titleBar + Math.Max(page, dialog));
        }
    }
}
