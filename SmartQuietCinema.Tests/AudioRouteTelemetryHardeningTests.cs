using System.Numerics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Hardening tests for telemetry export on abnormal termination, record publication, timestamp conversion, derived render metrics,
/// and incomplete telemetry. They prevent inconsistent snapshots, invented timestamps, and timelines presented as complete when
/// essential records are missing.
/// </summary>
public sealed class AudioRouteTelemetryHardeningTests
{
    private const long Frequency = AudioRouteTelemetry.TestFrequency;
    private static readonly AudioRouteBufferOptions Options = new(32, 8, 5);

    /// <summary>Export is refused while the session runs, because callbacks may still record, and allowed before start.</summary>
    [Fact]
    public async Task ExportIsRefusedWhileWritersMayRecord()
    {
        var telemetry = new AudioRouteTelemetry(64);
        await using var session = new AudioRouteSession(new ManualCapture(), new ManualPlayback(), new DoublingProcessor(), Options, telemetry);
        Assert.NotNull(session.ExportTelemetry());
        await session.StartAsync();
        Assert.Throws<InvalidOperationException>(() => session.ExportTelemetry());
        await session.StopAsync();
        Assert.True(session.ExportTelemetry()!.IsComplete);
    }

    /// <summary>
    /// A capture start failure after playback started (partial initialization) leaves a consistent snapshot: playback stopped, the
    /// state transitions Starting and Faulted are recorded, and the original exception is still the session fault.
    /// </summary>
    [Fact]
    public async Task PartialInitializationFailureCanExport()
    {
        var failure = new InvalidOperationException("capture start");
        var telemetry = new AudioRouteTelemetry(64);
        var playback = new ManualPlayback();
        await using var session = new AudioRouteSession(new ManualCapture { StartException = failure }, playback, new DoublingProcessor(), Options, telemetry);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => session.StartAsync()));
        AudioRouteTelemetrySnapshot snapshot = session.ExportTelemetry()!;
        Assert.Equal(1, playback.StopCalls);
        Assert.Equal([(int)AudioRouteState.Starting, (int)AudioRouteState.Faulted], States(snapshot));
        Assert.Same(failure, session.Fault);
    }

    /// <summary>A canceled start exports a snapshot ending in Stopped; cancellation does not block diagnostics.</summary>
    [Fact]
    public async Task CanceledStartCanExport()
    {
        using var cancellation = new CancellationTokenSource();
        var telemetry = new AudioRouteTelemetry(64);
        await using var session = new AudioRouteSession(new ManualCapture(), new ManualPlayback { OnStart = cancellation.Cancel }, new DoublingProcessor(), Options, telemetry);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.StartAsync(cancellation.Token));
        Assert.Equal((int)AudioRouteState.Stopped, States(session.ExportTelemetry()!)[^1]);
    }

    /// <summary>
    /// After a playback failure (device loss) the failure path stops both streams; once Completion reports the failure, the snapshot
    /// is consistent and ends in Faulted, and the original exception is preserved.
    /// </summary>
    [Fact]
    public async Task EndpointFailureCanExportAfterCompletion()
    {
        var telemetry = new AudioRouteTelemetry(256);
        var capture = new ManualCapture();
        var playback = new ManualPlayback();
        await using var session = new AudioRouteSession(capture, playback, new DoublingProcessor(), Options, telemetry);
        await session.StartAsync();
        capture.Push(InterleavedFrameFifoTests.Frames(1, 10));
        playback.Pull(4);
        var lost = new IOException("device invalidated");
        playback.Fail(lost);
        Assert.Same(lost, await Assert.ThrowsAsync<IOException>(() => session.Completion.WaitAsync(TimeSpan.FromSeconds(10))));
        AudioRouteTelemetrySnapshot snapshot = session.ExportTelemetry()!;
        Assert.True(snapshot.IsComplete);
        Assert.Equal((int)AudioRouteState.Faulted, States(snapshot)[^1]);
        Assert.Contains(snapshot.Records, r => r.Event == AudioRouteTelemetryEvent.FifoWrite);
    }

    /// <summary>
    /// When an endpoint stop throws, its callbacks may not have ended; export reports that a consistent snapshot cannot be obtained
    /// instead of returning possibly torn data, while the stop error itself still propagates.
    /// </summary>
    [Fact]
    public async Task FailedEndpointStopRefusesSnapshot()
    {
        var telemetry = new AudioRouteTelemetry(64);
        await using var session = new AudioRouteSession(new FailingStopCapture(), new ManualPlayback(), new DoublingProcessor(), Options, telemetry);
        await session.StartAsync();
        await Assert.ThrowsAsync<IOException>(() => session.StopAsync());
        var refusal = Assert.Throws<InvalidOperationException>(() => session.ExportTelemetry());
        Assert.Contains("consistent telemetry snapshot cannot be obtained", refusal.Message);
    }

    /// <summary>
    /// A reserved but unpublished slot (a writer still running during export) is excluded and counted, so no partially initialized
    /// record is exported and the snapshot is marked incomplete.
    /// </summary>
    [Fact]
    public void UnpublishedSlotIsExcludedAndCounted()
    {
        var telemetry = new AudioRouteTelemetry(8);
        telemetry.Record(AudioRouteTelemetryEvent.FifoWrite, 1);
        long pending = telemetry.Reserve();
        telemetry.Record(AudioRouteTelemetryEvent.FifoWrite, 2);
        AudioRouteTelemetrySnapshot snapshot = telemetry.Export();
        Assert.Equal([1, 2], snapshot.Records.Select(r => r.Frames));
        Assert.Equal(1, snapshot.UnpublishedRecords);
        Assert.False(snapshot.IsComplete);

        telemetry.Publish(pending, new AudioRouteTelemetryRecord(0, pending, -1, -1, AudioRouteTelemetryEvent.FifoRead, 3, 0, -1, -1, 0));
        Assert.True(telemetry.Export().IsComplete);
    }

    /// <summary>
    /// Records with equal timestamps from different threads are exported in a deterministic order (reservation order) and analysis
    /// uses timestamps, so the result does not depend on which thread reserved first.
    /// </summary>
    [Fact]
    public void EqualTimestampsAreDeterministicAndAnalysisUsesTime()
    {
        long clock = 0;
        var telemetry = new AudioRouteTelemetry(16, () => clock);
        clock = 100;
        telemetry.Record(AudioRouteTelemetryEvent.FifoRead, 480, 0, 0, 0);
        telemetry.Record(AudioRouteTelemetryEvent.Underflow, 480, occupancyBefore: 0);
        clock = 50;
        telemetry.Record(AudioRouteTelemetryEvent.FifoWrite, 480, 480, 0, 480);
        var records = telemetry.Export().Records;
        Assert.Equal([AudioRouteTelemetryEvent.FifoWrite, AudioRouteTelemetryEvent.FifoRead, AudioRouteTelemetryEvent.Underflow], records.Select(r => r.Event));
        UnderflowTimeline underflow = Assert.Single(AudioRouteTelemetryAnalysis.Analyze(new(records, 16, 0, Frequency, 0)).Underflows);
        Assert.Equal(0.005, underflow.SinceLastCaptureMilliseconds!.Value, 9);
    }

    /// <summary>
    /// Tick-to-100 ns conversion is exact at 10 MHz and for a non-decimal frequency with large counts, where a double intermediate
    /// would lose precision. Prevents millisecond-scale delivery errors after long uptimes.
    /// </summary>
    [Theory]
    [InlineData(123_456_789_012_345L, 10_000_000L)]
    [InlineData(987_654_321_987_654L, 3_579_545L)]
    [InlineData(long.MaxValue / 8, 2_441_406L)]
    public void TickConversionIsExact(long ticks, long frequency)
    {
        long expected = (long)(new BigInteger(ticks) * 10_000_000 / frequency);
        Assert.Equal(expected, AudioRouteTelemetryAnalysis.TicksToHundredNanoseconds(ticks, frequency));
    }

    /// <summary>A result outside the 64-bit range is reported as an overflow instead of wrapping silently.</summary>
    [Fact]
    public void TickConversionOverflowIsReported() => Assert.Throws<OverflowException>(() => AudioRouteTelemetryAnalysis.TicksToHundredNanoseconds(long.MaxValue / 2, 2_441_406L));

    /// <summary>
    /// Delivery delays are classified without clamping: missing QPC is unavailable, a timestamp-error packet (with or without a QPC), a
    /// negative delay, and a delay above the plausibility limit are reported as such, and only plausible delays are valid. Extreme tick
    /// and QPC values neither overflow nor produce a non-finite delay.
    /// </summary>
    [Theory]
    [InlineData(1_000_000L, -1L, 0, "Unavailable")]
    [InlineData(1_000_000L, 0L, 0, "Unavailable")]
    [InlineData(1_000_000L, 950_000L, 4, "TimestampError")]
    [InlineData(1_000_000L, 0L, 4, "TimestampError")]
    [InlineData(long.MaxValue, 1L, 0, "Implausible")]
    [InlineData(0L, long.MaxValue, 0, "Negative")]
    [InlineData(1_000_000L, 1_000_100L, 0, "Negative")]
    [InlineData(200_000_000L, 1_000L, 0, "Implausible")]
    [InlineData(1_000_000L, 950_000L, 0, "Valid")]
    public void DeliveryIsClassifiedWithoutClamping(long ticks, long qpc, int flags, string expected)
    {
        var packet = new AudioRouteTelemetryRecord(ticks, 0, 0, qpc, AudioRouteTelemetryEvent.CaptureEnter, 480, 0, -1, -1, flags);
        DeliveryStatus status = AudioRouteTelemetryAnalysis.GetDelivery(packet, Frequency, out double milliseconds);
        Assert.Equal(Enum.Parse<DeliveryStatus>(expected), status);
        if (status == DeliveryStatus.Valid) Assert.Equal(5.0, milliseconds, 9);
        if (status == DeliveryStatus.Negative) Assert.True(milliseconds < 0);
        if (qpc > 0) Assert.True(double.IsFinite(milliseconds));
    }

    /// <summary>A packet flagged with TimestampError never contributes a delivery delay or the delayed-delivery indicator.</summary>
    [Fact]
    public void TimestampErrorPacketsAreExcludedFromDelivery()
    {
        var records = new List<AudioRouteTelemetryRecord>
        {
            new(0, 0, 0, -1, AudioRouteTelemetryEvent.CaptureEnter, 480, 0, -1, -1, (int)AudioCaptureFlags.TimestampError),
            new(10, 1, 0, -1, AudioRouteTelemetryEvent.FifoRead, 480, 0, 0, 0, 0),
            new(10, 2, 0, -1, AudioRouteTelemetryEvent.Underflow, 480, 0, 0, -1, 0),
        };
        records[0] = records[0] with { Qpc = 1 };
        AudioRouteTelemetryReport report = AudioRouteTelemetryAnalysis.Analyze(new(records, 8, 0, Frequency, 0));
        Assert.Equal(1, report.DeliveryStatusCounts[DeliveryStatus.TimestampError]);
        Assert.Equal(0, report.CaptureDelivery.Count);
        UnderflowTimeline underflow = Assert.Single(report.Underflows);
        Assert.Null(underflow.LastPacketDeliveryMilliseconds);
        Assert.Equal(DeliveryStatus.TimestampError, underflow.LastPacketDeliveryStatus);
        Assert.True(underflow.Indicators.HasFlag(UnderflowIndicators.CaptureFlagged));
        Assert.False(underflow.Indicators.HasFlag(UnderflowIndicators.DelayedDelivery));
    }

    /// <summary>
    /// Derived render capacity and padding are reported only when their assumptions held; a request larger than the first one or an
    /// active low-latency path makes them unavailable instead of wrong.
    /// </summary>
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void DerivedRenderMetricsRequireTheirAssumptions(bool unavailableRequest, bool lowLatency, bool expectAvailable)
    {
        var records = new List<AudioRouteTelemetryRecord>
        {
            new(0, 0, -1, -1, AudioRouteTelemetryEvent.RenderConfiguration, 40, lowLatency ? 1 : 0, -1, -1, 0),
            new(1, 1, -1, -1, AudioRouteTelemetryEvent.RenderBufferCapacity, 1920, 0, -1, -1, AudioRouteTelemetry.DerivedFlag),
            new(1, 2, -1, -1, AudioRouteTelemetryEvent.RenderEnter, 1920, -1, -1, -1, AudioRouteTelemetry.InitialFillFlag),
            new(2, 3, 1920, -1, AudioRouteTelemetryEvent.RenderEnter, 480, 1440, -1, -1, AudioRouteTelemetry.DerivedFlag),
        };
        if (unavailableRequest) records.Add(new(3, 4, -1, -1, AudioRouteTelemetryEvent.RenderEnter, 2400, -1, -1, -1, AudioRouteTelemetry.DerivationUnavailableFlag));
        AudioRouteTelemetryReport report = AudioRouteTelemetryAnalysis.Analyze(new(records, 8, 0, Frequency, 0));
        Assert.Equal(expectAvailable ? 1920 : null, report.RenderBufferFrames);
        Assert.Equal(expectAvailable ? 1440 : null, report.MinimumPaddingFrames);
        Assert.Contains(expectAvailable ? "derived" : "unavailable", AudioRouteTelemetryAnalysis.Format(report));
    }

    /// <summary>
    /// A truncated snapshot, a missing FIFO read, and a missing re-priming completion each make the timeline incomplete, list what is
    /// missing, leave the unobserved fields null, and mark inserted silence as a lower bound.
    /// </summary>
    [Fact]
    public void MissingRecordsMakeTimelinesIncomplete()
    {
        var records = new List<AudioRouteTelemetryRecord>
        {
            new(0, 0, -1, -1, AudioRouteTelemetryEvent.FifoWrite, 480, 480, 0, 480, 0),
            new(100_000, 1, -1, -1, AudioRouteTelemetryEvent.Underflow, 480, 0, 0, -1, 0),
            new(200_000, 2, -1, -1, AudioRouteTelemetryEvent.PrimingSilence, 480, 0, 0, -1, 0),
        };
        AudioRouteTelemetryReport report = AudioRouteTelemetryAnalysis.Analyze(new(records, 8, 5, Frequency, 0));
        UnderflowTimeline underflow = Assert.Single(report.Underflows);
        Assert.False(underflow.IsComplete);
        Assert.Contains(underflow.Missing, m => m.Contains("snapshot incomplete"));
        Assert.Contains(underflow.Missing, m => m.Contains("FIFO read"));
        Assert.Contains(underflow.Missing, m => m.Contains("re-priming"));
        Assert.Null(underflow.RequestedFrames);
        Assert.Null(underflow.TimeToReprimedMilliseconds);
        string summary = AudioRouteTelemetryAnalysis.Format(report);
        Assert.Contains("INCOMPLETE", summary);
        Assert.Contains("(lower bound)", summary);
        Assert.Contains("Capture packet events: unavailable", summary);
    }

    /// <summary>Returns the recorded session state values in time order.</summary>
    private static int[] States(AudioRouteTelemetrySnapshot snapshot) => snapshot.Records.Where(r => r.Event == AudioRouteTelemetryEvent.SessionState).Select(r => r.Value).ToArray();

    /// <summary>A capture stream whose stop fails, as a native stream might when the device is in an unknown state.</summary>
    private sealed class FailingStopCapture : IAudioRouteCapture
    {
        public AudioStreamFormat Format => AudioStreamFormat.RouteFormat;

        /// <summary>Starts without delivering packets.</summary>
        public void Start(AudioCaptureCallback onSamples, Action<Exception> onFailure) { }

        /// <summary>Fails to stop.</summary>
        public Task StopAsync() => Task.FromException(new IOException("stop failed"));

        /// <summary>No resources.</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
