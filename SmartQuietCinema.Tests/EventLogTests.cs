using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Maui.Services;

namespace SmartQuietCinema.Tests;

/// <summary>Checks which events the real application objects record during typical use. All devices are simulated.</summary>
[Collection(nameof(PageScenario))]
public sealed class EventLogTests
{
    /// <summary>
    /// One activation and one deactivation must leave a complete and short history in the right order: the request, the recorded and changed outputs, the verification, the start, and the
    /// restoration. Nothing may be recorded while the audio plays. Prevents gaps in the history and a log that grows during a film.
    /// </summary>
    [Fact]
    public void ProcessingLeavesACompleteHistory() => PageScenario.Run(async page =>
    {
        int start = page.Audio.Log.Entries.Count;
        page.Model.IsProcessingEnabled = true;
        await page.UntilAsync(() => page.Audio.Controller.Status.State == AudioProcessingState.Running && page.Model.CanToggleProcessing);
        int running = page.Audio.Log.Entries.Count;
        for (int i = 0; i < 1000; i++) page.Audio.Routes[0].Capture.Push(new float[960]);
        Assert.Equal(running, page.Audio.Log.Entries.Count);
        page.Model.IsProcessingEnabled = false;
        await page.Audio.WaitForStateAsync(AudioProcessingState.Off);
        await page.UntilAsync(() => page.Audio.Log.Find(LogEvents.ProcessingStopped).Count > 0);

        LogEvent[] events = [.. page.Audio.Log.Entries.Skip(start).Select(entry => entry.Event)];
        Assert.Equal(
        [
            LogEvents.ProcessingRequested, LogEvents.OriginalOutputsRecorded, LogEvents.DefaultOutputChanged, LogEvents.DefaultOutputChanged, LogEvents.DefaultOutputsVerified, LogEvents.ProcessingStarted,
            LogEvents.DefaultOutputRestored, LogEvents.DefaultOutputRestored, LogEvents.ProcessingStopped,
        ], events);
        Assert.Contains(AudioProcessingFixture.Output.Name, Assert.Single(page.Audio.Log.Find(LogEvents.ProcessingStarted)).Message);
        Assert.Empty(page.Audio.Log.Problems);
    });

    /// <summary>
    /// A new language must be recorded once in itself, and a repeated selection of the same one not at all. Prevents entries without information.
    /// </summary>
    [Fact]
    public void LanguageChangeIsRecordedOnce() => PageScenario.Run(page =>
    {
        foreach (string code in (string[])["de", "de", "be-Latn"]) page.Model.ChangeLanguageCommand.Execute(code);
        Assert.Equal(["Deutsch/de", "Biełaruskaja łacinka/be-Latn"], page.Audio.Log.Find(LogEvents.LanguageChanged).Select(entry => string.Join('/', entry.Arguments)));
        return Task.CompletedTask;
    });

    /// <summary>Movements of the slider must not be recorded, only the value that is stored when it has come to rest. Prevents hundreds of entries for one gesture.</summary>
    [Fact]
    public void SliderIsRecordedWhenItRests() => PageScenario.Run(page =>
    {
        for (int percent = 50; percent <= 90; percent++) page.Intensity.Select(percent);
        Assert.Empty(page.Audio.Log.Find(LogEvents.IntensityChanged));
        page.Intensity.Save();
        page.Intensity.Save();
        Assert.Equal("Correction intensity: 90%.", Assert.Single(page.Audio.Log.Find(LogEvents.IntensityChanged)).Message);
        return Task.CompletedTask;
    });

    /// <summary>
    /// Refreshing the devices many times must record the virtual device only when its state changes. Prevents an entry for every notification of Windows.
    /// </summary>
    [Fact]
    public void VirtualDeviceIsRecordedOnChange() => PageScenario.Run(async page =>
    {
        for (int i = 0; i < 5; i++) await page.Model.LoadOutputDevicesAsync();
        Assert.Single(page.Audio.Log.Find(LogEvents.VirtualDeviceFound));
        page.Audio.Endpoints = AudioProcessingFixture.Snapshot(0, AudioProcessingFixture.Output);
        for (int i = 0; i < 5; i++) await page.Model.LoadOutputDevicesAsync();
        Assert.Contains(nameof(AudioProcessingFailure.VirtualEndpointMissing), Assert.Single(page.Audio.Log.Find(LogEvents.VirtualDeviceUnusable)).Message);
    });

    /// <summary>The diagnostic mode and a capture must be recorded with their beginning and end.</summary>
    [Fact]
    public void DiagnosticCaptureIsRecorded() => PageScenario.Run(async page =>
    {
        await page.Mode.RequestAsync(DiagnosticModeCommand.Show);
        await page.Model.StartCaptureAsync();
        await page.Mode.RequestAsync(DiagnosticModeCommand.Hide);
        LogEvent[] expected = [LogEvents.DiagnosticModeEnabled, LogEvents.CaptureStarted, LogEvents.CaptureStopped, LogEvents.DiagnosticModeDisabled];
        Assert.Equal(expected, page.Audio.Log.Entries.Select(entry => entry.Event).Where(expected.Contains));
    });
}
