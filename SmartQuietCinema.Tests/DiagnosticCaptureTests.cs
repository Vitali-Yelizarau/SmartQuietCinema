using System.Globalization;
using SmartQuietCinema.Core.DSP;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Resources.Localization;
using SmartQuietCinema.Maui.Services;
using SmartQuietCinema.Maui.ViewModels;

namespace SmartQuietCinema.Tests
{
    /// <summary>
    /// Tests the diagnostic mode together with the real view model of the main page and the real processing controller, with simulated audio. The view model runs on
    /// one simulated thread of the user interface, as in the application.
    /// </summary>
    [Collection(nameof(PageScenario))]
    public sealed class DiagnosticCaptureTests
    {
        private static readonly AudioOutputDevice Second = PageScenario.Second;

        /// <summary>Hides the controls during a capture. The capture must be released before they disappear, and its result must stay readable.</summary>
        [Fact]
        public void ActiveCaptureEndsBeforeTheControlsDisappear() => Run(isDiagnosticMode: true, async page =>
        {
            await page.Model.StartCaptureAsync();
            CaptureSession session = Assert.Single(page.Sessions);
            session.Release = new TaskCompletionSource();

            Task request = page.Mode.RequestAsync(DiagnosticModeCommand.Hide);
            Assert.True(page.Mode.IsEnabled);
            Assert.Equal(page.Text(nameof(AppResources.CaptureStopping)), page.Model.CaptureStatus);

            session.Release.SetResult();
            await request;
            Assert.False(page.Mode.IsEnabled);
            Assert.Equal(1, session.Disposals);
            Assert.False(page.Model.HasActiveCaptureSource);
            Assert.Equal(page.Text(nameof(AppResources.CaptureStopped)), page.Model.CaptureStatus);
            Assert.Equal(CaptureSession.FinalBytes, page.Model.CapturedBytes);
        });

        /// <summary>
        /// The capture cannot be released. The controls must stay with the localized error, also after further requests, because the capture could still record. The
        /// technical details belong to the log.
        /// </summary>
        [Fact]
        public void FailedReleaseKeepsTheControlsAndTheError() => Run(isDiagnosticMode: true, async page =>
        {
            await page.Model.StartCaptureAsync();
            page.Sessions[0].Error = new IOException("simulated");

            await page.Mode.RequestAsync(DiagnosticModeCommand.Hide);
            await page.Mode.RequestAsync(DiagnosticModeCommand.Hide);
            await page.Mode.RequestAsync(DiagnosticModeCommand.Toggle);

            Assert.True(page.Mode.IsEnabled);
            Assert.Equal(1, page.Sessions[0].Disposals);
            Assert.Equal(page.Text(nameof(AppResources.CaptureStopError)), page.Model.CaptureStatus);
            Assert.Contains(page.Audio.Log.Entries, entry => entry.Error is IOException);
        });

        /// <summary>
        /// A second capture ends normally after a first one that could not be released. The controls must still stay with the error. Prevents that a later success hides
        /// a capture whose state is unknown.
        /// </summary>
        [Fact]
        public void LaterCaptureDoesNotHideAnUnreleasedOne() => Run(isDiagnosticMode: true, async page =>
        {
            await page.Model.StartCaptureAsync();
            page.Sessions[0].Error = new IOException("simulated");
            await page.Model.StopCaptureAsync();
            await page.Model.StartCaptureAsync();
            Assert.Equal(2, page.Sessions.Count);

            await page.Mode.RequestAsync(DiagnosticModeCommand.Hide);

            Assert.True(page.Mode.IsEnabled);
            Assert.Equal(1, page.Sessions[1].Disposals);
            Assert.Equal(page.Text(nameof(AppResources.CaptureStopError)), page.Model.CaptureStatus);
        });

        /// <summary>The user stops the capture and hides the controls at once. The running stop must be used. Prevents controls that disappear too early.</summary>
        [Fact]
        public void HidingWaitsForAStopOfTheUser() => Run(isDiagnosticMode: true, async page =>
        {
            await page.Model.StartCaptureAsync();
            page.Sessions[0].Release = new TaskCompletionSource();

            Task stop = page.Model.StopCaptureAsync();
            Task request = page.Mode.RequestAsync(DiagnosticModeCommand.Hide);
            Assert.True(page.Mode.IsEnabled);

            page.Sessions[0].Release!.SetResult();
            await Task.WhenAll(stop, request);
            Assert.False(page.Mode.IsEnabled);
            Assert.Equal(1, page.Sessions[0].Disposals);
        });

        /// <summary>
        /// Shows the controls. No capture may start by itself, and the start must work afterwards. Without the controls the command must do nothing, so an invisible
        /// capture cannot begin.
        /// </summary>
        [Fact]
        public void CaptureNeedsTheControlsAndTheUser() => Run(isDiagnosticMode: false, async page =>
        {
            await page.Model.StartCaptureAsync();
            Assert.Empty(page.Sessions);

            await page.Mode.RequestAsync(DiagnosticModeCommand.Show);
            Assert.Empty(page.Sessions);
            Assert.True(page.Model.StartCaptureCommand.CanExecute(null));

            await page.Model.StartCaptureAsync();
            Assert.Single(page.Sessions);
            await page.Model.StopCaptureAsync();
        });

        /// <summary>
        /// Changes the mode repeatedly during active processing. The route, the default outputs, the selected device, the intensity and the language must stay as they
        /// are. Prevents an interruption of the sound by a change that only concerns the page.
        /// </summary>
        [Fact]
        public void ProcessingAndSettingsAreNotTouched() => Run(isDiagnosticMode: false, async page =>
        {
            page.Model.SelectedOutputDevice = page.Model.OutputDevices.Single(device => device.Id == Second.Id);
            page.Intensity.Select(74);
            page.Model.IsProcessingEnabled = true;
            await page.UntilAsync(() => page.Audio.Controller.Status.State == AudioProcessingState.Running && page.Model.CanToggleProcessing);
            Assert.Equal(Second.Id, Assert.Single(page.Audio.Routes).PlaybackId);
            AudioProcessingState[] states = [.. page.Audio.States];

            for (int change = 0; change < 6; change++) await page.Mode.RequestAsync(DiagnosticModeCommand.Toggle);
            await page.Mode.RequestAsync(DiagnosticModeCommand.Show);
            await page.Mode.RequestAsync(DiagnosticModeCommand.Hide);

            Assert.False(Assert.Single(page.Audio.Routes).IsReleased);
            Assert.Equal(states, page.Audio.States);
            Assert.True(page.Model.IsProcessingEnabled);
            Assert.Equal((Second.Id, 74, "en"), (page.Model.SelectedOutputDevice?.Id, page.Intensity.Percent, page.Localization.Culture.Name));
            await page.Audio.Controller.DisposeAsync();
        });

        /// <summary>Runs a scenario with a loaded page on the simulated thread of the user interface.</summary>
        /// <param name="isDiagnosticMode">The mode of the start.</param>
        /// <param name="scenario">The scenario.</param>
        private static void Run(bool isDiagnosticMode, Func<PageScenario, Task> scenario) => PageScenario.Run(scenario, isDiagnosticMode);
    }
}
