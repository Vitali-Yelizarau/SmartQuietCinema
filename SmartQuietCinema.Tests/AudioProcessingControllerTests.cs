using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.AudioProcessingFixture;
using Fixture = SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Exercises the processing toggle lifecycle over real <see cref="AudioRouteSession"/> instances with manual test streams.
/// None of these tests opens an audio device or requires the experimental driver.
/// </summary>
public sealed class AudioProcessingControllerTests
{
    private static readonly TimeSpan Timeout = Fixture.Timeout;

    /// <summary>
    /// Without a virtual endpoint, or with several, activation must end in Off with the specific reason and must not create a session.
    /// Prevents capturing from an arbitrary device and a crash on computers without the driver.
    /// </summary>
    [Theory]
    [InlineData(0, AudioProcessingFailure.VirtualEndpointMissing)]
    [InlineData(2, AudioProcessingFailure.MultipleVirtualEndpoints)]
    public async Task RejectsMissingOrAmbiguousVirtualEndpoint(int virtualEndpoints, AudioProcessingFailure expected)
    {
        var fixture = new Fixture { Endpoints = Snapshot(virtualEndpoints, Output) };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off, expected), fixture.Controller.Status);
        Assert.Empty(fixture.Routes);
    }

    /// <summary>
    /// A missing selection, an unknown device, an output that is not verified hardware, and the virtual endpoint itself are
    /// rejected before a session exists. Prevents a feedback route and late, unclear audio errors.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("removed")]
    [InlineData("unverified")]
    [InlineData(VirtualId)]
    public async Task RejectsInvalidOutput(string? outputId)
    {
        var fixture = new Fixture { Endpoints = Snapshot(1, Output, new AudioOutputDevice("unverified", "Network")) };
        await fixture.Controller.StartAsync(outputId).WaitAsync(Timeout);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off, AudioProcessingFailure.InvalidOutput), fixture.Controller.Status);
        Assert.Empty(fixture.Routes);
    }

    /// <summary>
    /// Every activation must start a new session on the discovered endpoint pair, and every stop must release both streams and report
    /// the full state sequence. Prevents reusing a one-shot session, which would fail on the second activation.
    /// </summary>
    [Fact]
    public async Task StartsAndStopsRepeatedlyWithANewSessionEachTime()
    {
        const int Activations = 3;
        var fixture = new Fixture();
        for (int i = 0; i < Activations; i++)
        {
            await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
            Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Running), fixture.Controller.Status);
            Assert.Equal(i + 1, fixture.Routes.Count);
            Assert.True(fixture.Routes[i].Capture.Started && fixture.Routes[i].Playback.Started);

            await fixture.Controller.StopAsync().WaitAsync(Timeout);
            Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off), fixture.Controller.Status);
            Assert.True(fixture.Routes[i].IsReleased);
        }

        Assert.All(fixture.Routes, route => Assert.Equal((VirtualId, OutputId), (route.CaptureId, route.PlaybackId)));
        AudioProcessingState[] cycle = [AudioProcessingState.Starting, AudioProcessingState.Running, AudioProcessingState.Stopping, AudioProcessingState.Off];
        Assert.Equal(Enumerable.Repeat(cycle, Activations).SelectMany(states => states), fixture.States);
    }

    /// <summary>
    /// Overlapping start requests must share one session, and a stop requested during the start must win afterwards.
    /// Prevents rapid clicks from opening several routes on the same devices or leaving one running.
    /// </summary>
    [Fact]
    public async Task OverlappingRequestsNeverCreateTwoSessions()
    {
        using var release = new ManualResetEventSlim();
        var fixture = new Fixture { OnPlaybackStart = () => Assert.True(release.Wait(Timeout)) };
        Task[] starts = [.. Enumerable.Range(0, 5).Select(_ => fixture.Controller.StartAsync(OutputId))];
        Task stop = fixture.Controller.StopAsync();
        Assert.False(stop.IsCompleted);
        release.Set();
        await Task.WhenAll([.. starts, stop]).WaitAsync(Timeout);

        Assert.True(Assert.Single(fixture.Routes).IsReleased);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off), fixture.Controller.Status);
    }

    /// <summary>
    /// When the capture stream cannot start, the already started playback must be released, the original error reported, and a later
    /// activation must work. Prevents leaked devices and a toggle that stays unusable after one failure.
    /// </summary>
    [Fact]
    public async Task StartupFailureReleasesStreamsAndAllowsRetry()
    {
        var error = new InvalidOperationException("Capture is unavailable.");
        var fixture = new Fixture { CaptureStartException = error };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off, AudioProcessingFailure.StartFailed, error), fixture.Controller.Status);
        Assert.True(Assert.Single(fixture.Routes).IsReleased);

        fixture.CaptureStartException = null;
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(AudioProcessingState.Running, fixture.Controller.Status.State);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// An output that refuses the stream must be reported as an output failure with the platform message and HRESULT, both streams must be
    /// released before capture starts, and another activation must work. Prevents an unclear generic error and leaked devices when an
    /// enumerated device cannot play.
    /// </summary>
    [Fact]
    public async Task OutputInitializationFailureIsReportedSeparatelyAndReleasesStreams()
    {
        const int UnsupportedFormatResult = unchecked((int)0x88890008); // AUDCLNT_E_UNSUPPORTED_FORMAT
        var error = new AudioRoutePlaybackException(new System.Runtime.InteropServices.COMException("Unsupported format.", UnsupportedFormatResult));
        Assert.Equal(("Unsupported format.", UnsupportedFormatResult), (error.Message, error.HResult));

        var fixture = new Fixture { PlaybackStartException = error };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off, AudioProcessingFailure.OutputFailed, error), fixture.Controller.Status);
        Assert.True(Assert.Single(fixture.Routes).IsReleased);
        Assert.False(fixture.Routes[0].Capture.Started);

        fixture.PlaybackStartException = null;
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(AudioProcessingState.Running, fixture.Controller.Status.State);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// Errors thrown by device discovery or session creation must be reported like any start failure instead of escaping to the UI.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DiscoveryAndCreationErrorsAreReported(bool duringDiscovery)
    {
        var error = new InvalidOperationException("Core Audio is unavailable.");
        var fixture = new Fixture { DiscoveryException = duringDiscovery ? error : null, CreateException = duringDiscovery ? null : error };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off, AudioProcessingFailure.StartFailed, error), fixture.Controller.Status);
    }

    /// <summary>
    /// A failure of the virtual device or the processor while running must turn processing off, report the cause, release both streams, and
    /// allow a new activation. Waiting would not help here, unlike after the loss of the output. Prevents a toggle that shows ON without audio.
    /// </summary>
    [Fact]
    public async Task RuntimeFailureTurnsProcessingOffAndAllowsRestart()
    {
        var error = new IOException("The virtual device was removed.");
        var fixture = new Fixture();
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Task off = fixture.WaitForOffAsync();
        fixture.Routes[0].Capture.Fail(error);
        await off.WaitAsync(Timeout);

        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off, AudioProcessingFailure.RouteFailed, error), fixture.Controller.Status);
        Assert.True(fixture.Routes[0].IsReleased);

        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Running), fixture.Controller.Status);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// An error while releasing a stream must be visible, but processing must still end in Off and the other stream must be released.
    /// </summary>
    [Fact]
    public async Task ReleaseErrorIsReportedAndStillEndsInOff()
    {
        var error = new InvalidOperationException("Release failed.");
        var fixture = new Fixture { CaptureDisposeHook = () => Task.FromException(error) };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off, AudioProcessingFailure.StopFailed, error), fixture.Controller.Status);
        Assert.True(fixture.Routes[0].Playback.Disposed);
    }

    /// <summary>
    /// Shutdown must release a running route, can be repeated, and must reject later activations.
    /// Prevents audio streams that outlive the window.
    /// </summary>
    [Fact]
    public async Task ShutdownReleasesTheRouteAndRejectsLaterStarts()
    {
        var fixture = new Fixture();
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.True(Assert.Single(fixture.Routes).IsReleased);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off), fixture.Controller.Status);
    }

    /// <summary>
    /// Shutdown during a start must cancel it, release the streams that already started, and not report the cancellation as an error.
    /// </summary>
    [Fact]
    public async Task ShutdownDuringStartCancelsAndReleases()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var fixture = new Fixture { OnPlaybackStart = () => { started.Set(); Assert.True(release.Wait(Timeout)); } };
        Task start = fixture.Controller.StartAsync(OutputId);
        Assert.True(started.Wait(Timeout));
        Task shutdown = fixture.Controller.DisposeAsync().AsTask();
        release.Set();
        await Task.WhenAll(start, shutdown).WaitAsync(Timeout);

        Assert.True(Assert.Single(fixture.Routes).IsReleased);
        Assert.False(fixture.Routes[0].Capture.Started);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off), fixture.Controller.Status);
    }

    /// <summary>
    /// The preselected output is the Windows default when it is compatible, otherwise the only compatible output. When Windows already
    /// plays to the virtual endpoint and several outputs qualify, nothing is guessed.
    /// </summary>
    [Fact]
    public void PreselectsTheDefaultOrTheOnlyCompatibleOutput()
    {
        var second = new AudioOutputDevice("second", "Headphones", IsRouteTarget: true);
        var incompatible = new AudioOutputDevice("incompatible", "Surround");
        Assert.Equal(second, new AudioEndpointSnapshot([VirtualId], [Output, second], "SECOND").FindPreferredOutput());
        Assert.Equal(Output, new AudioEndpointSnapshot([VirtualId], [incompatible, Output], VirtualId).FindPreferredOutput());
        Assert.Equal(Output, new AudioEndpointSnapshot([], [incompatible, Output], "incompatible").FindPreferredOutput());
        Assert.Null(new AudioEndpointSnapshot([VirtualId], [Output, second], VirtualId).FindPreferredOutput());
        Assert.Null(new AudioEndpointSnapshot([VirtualId], [incompatible], null).FindPreferredOutput());
    }
}
