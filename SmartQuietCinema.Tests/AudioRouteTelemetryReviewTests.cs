using System.Reflection;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Regression tests for the independent review findings on telemetry: render callback association (P2-01), the export lifecycle
/// race (P2-02), diagnostic clock failures during shutdown (P2-03), and the provenance of derived render metrics (P3-01).
/// </summary>
public sealed class AudioRouteTelemetryReviewTests
{
    private const long Frequency = AudioRouteTelemetry.TestFrequency;
    private static readonly AudioRouteBufferOptions Options = new(32, 8, 5);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The exact review scenario: an underflow and a render entry of the next callback share a timestamp. The underflow belongs to the
    /// callback that started at 40 ms, so the previous-render interval is 30 ms (not 10 ms), and the capture packet with the same
    /// timestamp as the FIFO read is reported as ambiguous instead of before or after it.
    /// </summary>
    [Fact]
    public void UnderflowBelongsToItsOwnCallbackWhenTimestampsTie()
    {
        var records = new List<AudioRouteTelemetryRecord>
        {
            Record(100_000, 0, AudioRouteTelemetryEvent.RenderEnter, 480),
            Record(400_000, 1, AudioRouteTelemetryEvent.RenderEnter, 480),
            new(500_000, 2, -1, -1, AudioRouteTelemetryEvent.FifoRead, 480, 0, 0, 0, 0),
            new(500_000, 3, -1, -1, AudioRouteTelemetryEvent.Underflow, 480, 0, 0, -1, 0),
            new(500_000, 4, 0, 4_999_000, AudioRouteTelemetryEvent.CaptureEnter, 480, 0, -1, -1, 0),
            Record(500_000, 5, AudioRouteTelemetryEvent.RenderEnter, 960),
            Record(600_000, 6, AudioRouteTelemetryEvent.Primed, 0),
        };
        UnderflowTimeline underflow = Assert.Single(AudioRouteTelemetryAnalysis.Analyze(new(records, 16, 0, Frequency, 0)).Underflows);
        Assert.Equal(30.0, underflow.SincePreviousRenderMilliseconds!.Value, 9);
        Assert.Equal(480, underflow.RequestedFrames);
        Assert.Equal(0, underflow.DeliveredFrames);
        Assert.Equal(0, underflow.OccupancyBeforeFrames);
        Assert.True(underflow.CaptureOrderAmbiguous);
        Assert.Null(underflow.SinceLastCaptureMilliseconds);
        Assert.Null(underflow.UntilNextCaptureMilliseconds);
        Assert.False(underflow.Indicators.HasFlag(UnderflowIndicators.CaptureGap));
        Assert.Equal(10.0, underflow.TimeToReprimedMilliseconds!.Value, 9);
        Assert.Contains("AMBIGUOUS", AudioRouteTelemetryAnalysis.Format(AudioRouteTelemetryAnalysis.Analyze(new(records, 16, 0, Frequency, 0))));
    }

    /// <summary>
    /// When the entry of the underflowing callback is missing, the timeline reports it instead of borrowing the entry of the previous
    /// callback. The earlier callback is recognized by its exit, or by its own FIFO read or priming silence when the exit is missing too.
    /// </summary>
    [Theory]
    [InlineData(AudioRouteTelemetryEvent.RenderExit)]
    [InlineData(AudioRouteTelemetryEvent.FifoRead)]
    [InlineData(AudioRouteTelemetryEvent.PrimingSilence)]
    public void MissingCallbackBoundaryIsReported(AudioRouteTelemetryEvent lastEventOfPreviousCallback)
    {
        var records = new List<AudioRouteTelemetryRecord>
        {
            Record(100_000, 0, AudioRouteTelemetryEvent.RenderEnter, 480),
            Record(110_000, 1, lastEventOfPreviousCallback, 480),
            new(200_000, 2, -1, -1, AudioRouteTelemetryEvent.FifoRead, 480, 0, 0, 0, 0),
            new(200_000, 3, -1, -1, AudioRouteTelemetryEvent.Underflow, 480, 0, 0, -1, 0),
            Record(300_000, 4, AudioRouteTelemetryEvent.Primed, 0),
        };
        UnderflowTimeline underflow = Assert.Single(AudioRouteTelemetryAnalysis.Analyze(new(records, 16, 0, Frequency, 0)).Underflows);
        Assert.Contains(underflow.Missing, m => m.Contains("render callback entry"));
        Assert.Null(underflow.SincePreviousRenderMilliseconds);
        Assert.Equal(480, underflow.RequestedFrames);
    }

    /// <summary>
    /// A capture packet that arrives after the FIFO read decision but before the underflow record is not counted as preceding the
    /// decision: the time since the last capture comes from the earlier packet and the late packet is the next arrival.
    /// </summary>
    [Fact]
    public void CaptureBetweenReadDecisionAndUnderflowRecordFollowsTheDecision()
    {
        var records = new List<AudioRouteTelemetryRecord>
        {
            Record(100_000, 0, AudioRouteTelemetryEvent.RenderEnter, 480),
            new(140_000, 1, 0, 1_390_000, AudioRouteTelemetryEvent.CaptureEnter, 480, 0, -1, -1, 0),
            Record(200_000, 2, AudioRouteTelemetryEvent.RenderEnter, 480),
            new(300_000, 3, -1, -1, AudioRouteTelemetryEvent.FifoRead, 480, 0, 0, 0, 0),
            new(300_500, 4, 480, 2_990_000, AudioRouteTelemetryEvent.CaptureEnter, 480, 0, -1, -1, 0),
            new(301_000, 5, -1, -1, AudioRouteTelemetryEvent.Underflow, 480, 0, 0, -1, 0),
            Record(400_000, 6, AudioRouteTelemetryEvent.Primed, 0),
        };
        UnderflowTimeline underflow = Assert.Single(AudioRouteTelemetryAnalysis.Analyze(new(records, 16, 0, Frequency, 0)).Underflows);
        Assert.False(underflow.CaptureOrderAmbiguous);
        Assert.Equal(16.0, underflow.SinceLastCaptureMilliseconds!.Value, 9);
        Assert.Equal(0.05, underflow.UntilNextCaptureMilliseconds!.Value, 9);
        Assert.Equal(0L, underflow.LastPacketPosition);
        Assert.True(underflow.Indicators.HasFlag(UnderflowIndicators.CaptureGap));
        Assert.True(underflow.IsComplete);
    }

    /// <summary>
    /// Export racing a start that is still inside the lifecycle operation is refused instead of copying records while the start
    /// transitions and endpoints may record; after the start and a stop, export succeeds.
    /// </summary>
    [Fact]
    public async Task ExportRacingStartIsRefused()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var telemetry = new AudioRouteTelemetry(64);
        var playback = new ManualPlayback { OnStart = () => { entered.Set(); release.Wait(Timeout); } };
        await using var session = new AudioRouteSession(new ManualCapture(), playback, new DoublingProcessor(), Options, telemetry);
        Task start = Task.Run(() => session.StartAsync());
        Assert.True(entered.Wait(Timeout));
        var refused = Assert.Throws<InvalidOperationException>(() => session.ExportTelemetry());
        Assert.Contains("in progress", refused.Message);
        release.Set();
        await start.WaitAsync(Timeout);
        await session.StopAsync();
        Assert.True(session.ExportTelemetry()!.IsComplete);
    }

    /// <summary>
    /// Export racing a disposal is refused while disposal holds the lifecycle operation (the state is still Stopped but the Disposed
    /// transition has not been recorded yet); after disposal the snapshot ends with the Disposed transition.
    /// </summary>
    [Fact]
    public async Task ExportRacingDisposeIsRefused()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var telemetry = new AudioRouteTelemetry(64);
        var capture = new ManualCapture { DisposeHook = () => { entered.SetResult(); return release.Task; } };
        var session = new AudioRouteSession(capture, new ManualPlayback(), new DoublingProcessor(), Options, telemetry);
        await session.StartAsync();
        await session.StopAsync();
        Task dispose = session.DisposeAsync().AsTask();
        await entered.Task.WaitAsync(Timeout);
        Assert.Equal(AudioRouteState.Stopped, session.State);
        Assert.Throws<InvalidOperationException>(() => session.ExportTelemetry());
        release.SetResult();
        await dispose.WaitAsync(Timeout);
        Assert.Equal((int)AudioRouteState.Disposed, States(session.ExportTelemetry()!)[^1]);
    }

    /// <summary>
    /// The review scenario: the injected clock starts throwing "clock failed" immediately before StopAsync. The stop still completes,
    /// both endpoints stop, the state reaches Stopped, Completion succeeds, and the snapshot reports the failed records as incomplete.
    /// </summary>
    [Fact]
    public async Task ClockFailureBeforeStopDoesNotInterruptShutdown()
    {
        bool fail = false;
        long now = 0;
        var telemetry = new AudioRouteTelemetry(64, () => fail ? throw new InvalidOperationException("clock failed") : ++now);
        var capture = new ManualCapture();
        var playback = new ManualPlayback();
        await using var session = new AudioRouteSession(capture, playback, new DoublingProcessor(), Options, telemetry);
        await session.StartAsync();
        capture.Push(InterleavedFrameFifoTests.Frames(1, 10));
        playback.Pull(4);
        fail = true;
        await session.StopAsync().WaitAsync(Timeout);
        Assert.Equal(AudioRouteState.Stopped, session.State);
        await session.Completion.WaitAsync(Timeout);
        Assert.Equal(1, capture.StopCalls);
        Assert.Equal(1, playback.StopCalls);
        AudioRouteTelemetrySnapshot snapshot = session.ExportTelemetry()!;
        Assert.Equal(2, snapshot.FailedRecords);
        Assert.False(snapshot.IsComplete);
        Assert.Contains("failed=2", AudioRouteTelemetryAnalysis.Format(AudioRouteTelemetryAnalysis.Analyze(snapshot)));
    }

    /// <summary>
    /// A failing clock during capture and render callbacks (session records at callback entry and exit) neither faults the session nor
    /// loses audio, and a failing clock during disposal still reaches the Disposed state.
    /// </summary>
    [Fact]
    public async Task ClockFailureInCallbacksAndDisposalIsContained()
    {
        bool fail = true;
        var telemetry = new AudioRouteTelemetry(64, () => fail ? throw new InvalidOperationException("clock failed") : 1);
        var capture = new ManualCapture();
        var playback = new ManualPlayback();
        var session = new AudioRouteSession(capture, playback, new DoublingProcessor(), Options, telemetry);
        fail = false;
        await session.StartAsync();
        fail = true;
        capture.Push(InterleavedFrameFifoTests.Frames(1, 10));
        float[] output = playback.Pull(4);
        Assert.Null(session.Fault);
        Assert.Equal(AudioRouteState.Running, session.State);
        Assert.Equal(10, session.GetStatistics().CapturedFrames);
        Assert.Contains(output, sample => sample != 0f);
        await session.DisposeAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(AudioRouteState.Disposed, session.State);
        Assert.True(capture.Disposed && playback.Disposed);
        Assert.True(session.ExportTelemetry()!.FailedRecords > 0);
    }

    /// <summary>A clock that fails while the origin is read does not throw from the constructor; the failure is counted.</summary>
    [Fact]
    public void ClockFailureAtConstructionIsCounted()
    {
        var telemetry = new AudioRouteTelemetry(4, () => throw new InvalidOperationException("clock failed"));
        telemetry.Record(AudioRouteTelemetryEvent.FifoRead, 1);
        AudioRouteTelemetrySnapshot snapshot = telemetry.Export();
        Assert.Equal(2, snapshot.FailedRecords);
        Assert.Empty(snapshot.Records);
    }

    /// <summary>The injectable clock is test infrastructure only: no public constructor accepts a clock.</summary>
    [Fact]
    public void ClockInjectionIsNotPublic()
    {
        foreach (ConstructorInfo constructor in typeof(AudioRouteTelemetry).GetConstructors(BindingFlags.Public | BindingFlags.Instance))
            Assert.DoesNotContain(constructor.GetParameters(), parameter => parameter.ParameterType == typeof(Func<long>));
    }

    /// <summary>
    /// The initial full-buffer fill has no observed padding: even a record carrying a zero value with the initial-fill flag never
    /// becomes the minimum padding, so the minimum comes from later requests only.
    /// </summary>
    [Fact]
    public void InitialFillPaddingIsUnavailable()
    {
        var records = RenderRecords();
        records[2] = records[2] with { Value = 0, Flags = AudioRouteTelemetry.InitialFillFlag | AudioRouteTelemetry.DerivedFlag };
        AudioRouteTelemetryReport report = AudioRouteTelemetryAnalysis.Analyze(new(records, 8, 0, Frequency, 0));
        Assert.Equal(1440, report.MinimumPaddingFrames);
    }

    /// <summary>
    /// Derived capacity requires explicit provenance and a recorded shared-mode configuration: a capacity record without the derived
    /// flag, or a missing configuration record (unknown low-latency state), makes both derived metrics unavailable.
    /// </summary>
    [Theory]
    [InlineData("no-provenance", "provenance")]
    [InlineData("no-configuration", "low-latency state is unknown")]
    public void DerivedMetricsRequireProvenanceAndConfiguration(string variant, string reason)
    {
        var records = RenderRecords();
        if (variant == "no-provenance") records[1] = records[1] with { Flags = 0 };
        else records.RemoveAt(0);
        AudioRouteTelemetryReport report = AudioRouteTelemetryAnalysis.Analyze(new(records, 8, 0, Frequency, 0));
        Assert.Null(report.RenderBufferFrames);
        Assert.Null(report.MinimumPaddingFrames);
        Assert.Contains(reason, report.DerivedRenderMetricsNote);
    }

    /// <summary>For truncated telemetry, derived estimates are qualified as covering only the retained event prefix.</summary>
    [Fact]
    public void TruncatedTelemetryQualifiesDerivedEstimates()
    {
        AudioRouteTelemetryReport report = AudioRouteTelemetryAnalysis.Analyze(new(RenderRecords(), 4, 3, Frequency, 0));
        Assert.Equal(1920, report.RenderBufferFrames);
        Assert.Contains("retained event prefix", report.DerivedRenderMetricsNote);
    }

    /// <summary>Builds a render configuration, a derived capacity, the initial fill, and one later request with 1440 frames padding.</summary>
    private static List<AudioRouteTelemetryRecord> RenderRecords() =>
    [
        new(0, 0, -1, -1, AudioRouteTelemetryEvent.RenderConfiguration, 40, 0, -1, -1, 0),
        new(1, 1, -1, -1, AudioRouteTelemetryEvent.RenderBufferCapacity, 1920, 0, -1, -1, AudioRouteTelemetry.DerivedFlag),
        new(1, 2, -1, -1, AudioRouteTelemetryEvent.RenderEnter, 1920, -1, -1, -1, AudioRouteTelemetry.InitialFillFlag),
        new(2, 3, 1920, -1, AudioRouteTelemetryEvent.RenderEnter, 480, 1440, -1, -1, AudioRouteTelemetry.DerivedFlag),
    ];

    /// <summary>Builds a record with only a timestamp, sequence, kind and frame count.</summary>
    private static AudioRouteTelemetryRecord Record(long ticks, long sequence, AudioRouteTelemetryEvent kind, int frames) => new(ticks, sequence, -1, -1, kind, frames, 0, -1, -1, 0);

    /// <summary>Returns the recorded session state values in time order.</summary>
    private static int[] States(AudioRouteTelemetrySnapshot snapshot) => snapshot.Records.Where(r => r.Event == AudioRouteTelemetryEvent.SessionState).Select(r => r.Value).ToArray();
}
