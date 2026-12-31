
using Microsoft.Maui.Dispatching;
using SmartQuietCinema.Maui.ViewModels;

namespace SmartQuietCinema.Maui
{
    /// <summary>
    /// Represents the main application page.
    /// </summary>
    public partial class MainPage : ContentPage
    {
        /// <summary>
        /// Interval between capture statistics updates, in milliseconds. This affects UI refresh, including the visible reconnection
        /// countdown, and the storing of a changed correction intensity, not audio capture timing.
        /// </summary>
        private const int StatisticsRefreshIntervalMs = 250;

        private readonly MainPageViewModel _viewModel;
        private readonly IDispatcherTimer _statisticsTimer;

        /// <summary>
        /// Initializes the main page and its capture statistics timer.
        /// </summary>
        /// <param name="viewModel">
        /// ViewModel used for audio device and capture management.
        /// </param>
        public MainPage(MainPageViewModel viewModel)
        {
            InitializeComponent();

            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

            BindingContext = _viewModel;
            _viewModel.OutputDevicesChanging += CloseDeviceList;

            _statisticsTimer = Dispatcher.CreateTimer();

            _statisticsTimer.Interval = TimeSpan.FromMilliseconds(StatisticsRefreshIntervalMs);

            _statisticsTimer.IsRepeating = true;

            _statisticsTimer.Tick += OnStatisticsTimerTick;
        }

        /// <summary>
        /// Gets the height at which the whole page is visible without scrolling, in device-independent pixels, or null before the first layout.
        /// </summary>
        /// <remarks>
        /// The sum of the three rows as measured by the last layout. The middle row is measured without a height limit, because it can scroll, so the sum does
        /// not depend on the current window. A hidden notification still has its old size and must not be counted.
        /// </remarks>
        public double? RequiredHeight => ScrollingContent.DesiredSize.Height > 0 && LanguageRow.DesiredSize.Height > 0
            ? (NoticeArea.IsVisible ? NoticeArea.DesiredSize.Height : 0) + ScrollingContent.DesiredSize.Height + LanguageRow.DesiredSize.Height
            : null;

        /// <summary>Closes the list of the output devices, if it is open, before its items are replaced.</summary>
        /// <remarks>
        /// The list of WinUI remembers the index of the selected item when it opens and restores it when it closes. If the items were replaced meanwhile,
        /// the index can be invalid, and WinUI ends the application with an error that cannot be handled, or it can belong to another device.
        /// </remarks>
        private void CloseDeviceList()
        {
#if WINDOWS
            if (OutputDevicePicker.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.ComboBox list) list.IsDropDownOpen = false;
#endif
        }

        /// <summary>
        /// Loads output devices and starts refreshing capture statistics.
        /// </summary>
        protected override async void OnAppearing()
        {
            base.OnAppearing();

            _viewModel.SubscribeToLanguageChanges();
            _statisticsTimer.Start();
            await _viewModel.LoadOutputDevicesAsync();
        }

        /// <summary>
        /// Stops the statistics timer and the active capture session
        /// when the page disappears.
        /// </summary>
        /// <remarks>
        /// Nothing awaits this handler, so application shutdown does not rely on it:
        /// closing the window awaits <see cref="MainPageViewModel.ShutdownAsync"/>.
        /// </remarks>
        protected override async void OnDisappearing()
        {
            _viewModel.UnsubscribeFromLanguageChanges();
            _statisticsTimer.Stop();

            base.OnDisappearing();
            await _viewModel.StopCaptureAsync();
        }

        /// <summary>
        /// Refreshes audio capture statistics and the reconnection countdown on the UI thread and stores a correction intensity that no longer changes.
        /// </summary>
        /// <param name="sender">
        /// Timer that raised the event.
        /// </param>
        /// <param name="e">
        /// Event arguments.
        /// </param>
        private void OnStatisticsTimerTick(object? sender, EventArgs e)
        {
            _viewModel.RefreshCaptureStatistics();
            _viewModel.RefreshReconnectionCountdown();
            _viewModel.SaveSettledCorrectionIntensity();
        }


        /// <summary>
        /// Stops the current audio capture session when the
        /// selected audio output device changes.
        /// </summary>
        /// <param name="sender">
        /// The picker that raised the event.
        /// </param>
        /// <param name="e">
        /// The event arguments.
        /// </param>
        private async void OnAudioOutputDeviceChanged(object? sender, EventArgs e)
        {
            if (BindingContext is not MainPageViewModel viewModel) return;

            await viewModel.StopCaptureOnDeviceChangeAsync();
        }
    }
}
