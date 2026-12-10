using System.Diagnostics;
using System.Runtime.CompilerServices;
using SmartQuietCinema.Core.Routing;
using Xunit.Abstractions;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Tests the opt-in route telemetry recorder, its integration with the production session, and the underflow timeline analysis.
/// Simulated scenarios use <see cref="SharedModeRouteSimulation"/> on a deterministic clock.
/// </summary>
public sealed class AudioRouteTelemetryTests(ITestOutputHelper output)
{
    private const int CapacityFrames = 5760;
    private const int PrefillFrames = 1440;
    private const int ChunkFrames = 960;
    private const double PeriodMilliseconds = 10.0;
    private static readonly AudioRouteBufferOptions Options = new(CapacityFrames, PrefillFrames, ChunkFrames);

    /// <summary>The record is a fixed 56-byte value type, so the documented memory requirement (capacity × 56 bytes) holds.</summary>
    [Fact]
    public void RecordIsFixedSizeValueType()
    {
        const int ExpectedRecordBytes = 56;
        Assert.True(typeof(AudioRouteTelemetryRecord).IsValueType);
        Assert.Equal(ExpectedRecordBytes, Unsafe.SizeOf<AudioRouteTelemetryRecord>());
    }

    /// <summary>A session constructed without a recorder has telemetry disabled. Prevents telemetry from becoming implicit.</summary>
    [Fact]
    public void TelemetryIsDisabledByDefault()
    {
        var session = new AudioRouteSession(new ManualCapture(), new ManualPlayback(), new DoublingProcessor(), Options);
        Assert.Null(session.ExportTelemetry());
    }

    /// <summary>
    /// Enabling telemetry must not change routing: for several scenarios, production counters and inserted output gaps are
    /// identical with and without a recorder. Prevents instrumentation from altering buffering behavior.
    /// </summary>
    [Theory]
    [InlineData("regular")]
    [InlineData("loss")]
    [InlineData("backlog")]
    [InlineData("late render")]
    public void TelemetryPreservesRoutingBehavior(string name)
    {
        SharedModeScenario scenario = Scenario(name);
        SharedModeResult without = SharedModeRouteSimulation.Run(scenario, Options);
        SharedModeResult with = SharedModeRouteSimulation.Run(scenario, Options, recordTelemetry: true);
        Assert.Equal(without.Statistics with { }, with.Statistics);
        Assert.Equal(without.OutputGapsFrames, with.OutputGapsFrames);
        Assert.Null(without.Telemetry);
        Assert.True(with.Telemetry!.IsComplete);
    }

    /// <summary>Records are exported in timestamp order with unique reservation sequence numbers; equal timestamps keep reservation order.</summary>
    [Fact]
    public void ExportOrdersByTimestampThenSequence()
    {
        long[] times = [30, 10, 10, 20];
        int next = 0;
        var telemetry = new AudioRouteTelemetry(16, () => times[Math.Min(next++, times.Length - 1)]);
        next = 0;
        for (int i = 0; i < times.Length; i++) telemetry.Record(AudioRouteTelemetryEvent.FifoWrite, frames: i);
        var records = telemetry.Export().Records;
        Assert.Equal([1, 2, 3, 0], records.Select(r => r.Frames));
        Assert.Equal(records.Count, records.Select(r => r.Sequence).Distinct().Count());
    }

    /// <summary>
    /// When the buffer is full, further records are rejected and counted, the first records are kept, and the snapshot is marked
    /// incomplete. Prevents silent truncation of diagnostic evidence.
    /// </summary>
    [Fact]
    public void ExhaustionKeepsFirstRecordsAndCountsDrops()
    {
        var telemetry = new AudioRouteTelemetry(5);
        for (int i = 0; i < 8; i++) telemetry.Record(AudioRouteTelemetryEvent.FifoRead, frames: i);
        AudioRouteTelemetrySnapshot snapshot = telemetry.Export();
        Assert.Equal([0, 1, 2, 3, 4], snapshot.Records.Select(r => r.Frames));
        Assert.Equal(3, snapshot.DroppedRecords);
        Assert.False(snapshot.IsComplete);
        Assert.Contains("truncated", AudioRouteTelemetryAnalysis.Format(AudioRouteTelemetryAnalysis.Analyze(snapshot)), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Four concurrent writers record 10,000 events each. With enough capacity every record is kept exactly once and intact; with
    /// less capacity the drop count equals the excess. Prevents slot sharing between audio threads.
    /// </summary>
    [Theory]
    [InlineData(40_000, 0)]
    [InlineData(30_000, 10_000)]
    public async Task ConcurrentWritersNeverShareSlots(int capacity, int expectedDropped)
    {
        const int Writers = 4, PerWriter = 10_000;
        var telemetry = new AudioRouteTelemetry(capacity);
        using var start = new Barrier(Writers);
        await Task.WhenAll(Enumerable.Range(0, Writers).Select(writer => Task.Run(() =>
        {
            start.SignalAndWait();
            for (int i = 0; i < PerWriter; i++) telemetry.Record(AudioRouteTelemetryEvent.CaptureEnter, writer, i, writer, i, position: writer * (long)PerWriter + i);
        })));
        AudioRouteTelemetrySnapshot snapshot = telemetry.Export();
        Assert.Equal(expectedDropped, snapshot.DroppedRecords);
        Assert.Equal(capacity - (expectedDropped == 0 ? capacity - Writers * PerWriter : 0), snapshot.Records.Count);
        Assert.All(snapshot.Records, r => Assert.True(r.Frames == r.OccupancyBefore && r.Value == r.OccupancyAfter && r.Position == r.Frames * (long)PerWriter + r.Value));
        Assert.Equal(snapshot.Records.Count, snapshot.Records.Select(r => r.Position).Distinct().Count());
    }

    /// <summary>
    /// Three 30 ms capture losses: each underflow timeline shows the request, occupancy below the request, 1,440 inserted silence
    /// frames and the completed re-priming. Each is marked by a capture gap or by the discontinuity flag of the packet after the
    /// loss, and never by render or processing indicators.
    /// </summary>
    [Fact]
    public void ReconstructsUnderflowAndReprimingAfterCaptureLoss()
    {
        AudioRouteTelemetryReport report = Analyze(Scenario("loss"));
        Assert.Equal(3, report.Underflows.Count);
        Assert.All(report.Underflows, u =>
        {
            Assert.Equal(PrefillFrames, u.InsertedSilenceFrames);
            Assert.True(u.OccupancyBeforeFrames < u.RequestedFrames);
            Assert.NotNull(u.TimeToReprimedMilliseconds);
            Assert.True(u.Indicators.HasFlag(UnderflowIndicators.CaptureGap) || u.Indicators.HasFlag(UnderflowIndicators.CaptureFlagged));
            Assert.False(u.Indicators.HasFlag(UnderflowIndicators.DelayedDelivery));
            Assert.False(u.Indicators.HasFlag(UnderflowIndicators.RenderGap));
            Assert.False(u.Indicators.HasFlag(UnderflowIndicators.SlowProcessing));
        });
        Assert.True(report.CaptureDelivery.Maximum < PeriodMilliseconds);
    }

    /// <summary>
    /// A 45 ms delayed capture callback whose packets are delivered afterwards as a burst produces one underflow with a long time
    /// since the last packet. Delivery delay (arrival minus packet QPC) exposes the backlog, which separates delayed delivery from
    /// lost packets. Render timing stays regular.
    /// </summary>
    [Fact]
    public void DelayedCaptureDeliveryIsVisibleAroundUnderflow()
    {
        AudioRouteTelemetryReport report = Analyze(Scenario("backlog"));
        UnderflowTimeline underflow = Assert.Single(report.Underflows);
        Assert.True(underflow.SinceLastCaptureMilliseconds >= 30);
        Assert.True(underflow.UntilNextCaptureMilliseconds < underflow.SinceLastCaptureMilliseconds);
        Assert.True(underflow.Indicators.HasFlag(UnderflowIndicators.CaptureGap));
        Assert.True(report.CaptureDelivery.Maximum >= 30);
        Assert.True(report.RenderIntervals.Maximum < 2 * PeriodMilliseconds);
    }

    /// <summary>
    /// Late render wakes appear as long render intervals and larger requests with the derived buffer capacity and padding, and they
    /// produce no underflow. Distinguishes render scheduling delays from FIFO starvation.
    /// </summary>
    [Fact]
    public void DelayedRenderCallbacksAreMeasuredWithoutUnderflow()
    {
        AudioRouteTelemetryReport report = Analyze(Scenario("late render"));
        Assert.Empty(report.Underflows);
        Assert.True(report.RenderIntervals.Maximum >= 25);
        Assert.Equal(1920, report.RenderBufferFrames);
        Assert.True(report.MinimumPaddingFrames <= 1920 - 3 * 480);
    }

    /// <summary>
    /// A 45 ms DSP call delays the FIFO write while the packet arrived on time. The underflow timeline shows the slow slice and the
    /// slow-processing indicator, which separates processing delays from delayed capture delivery.
    /// </summary>
    [Fact]
    public void SlowProcessingIsVisibleAroundUnderflow()
    {
        var scenario = new SharedModeScenario("slow dsp", CaptureJitterMilliseconds: 2, RenderWakeJitterMilliseconds: 2, SlowProcessing: [new(2000, 45)]);
        AudioRouteTelemetryReport report = Analyze(scenario);
        UnderflowTimeline underflow = Assert.Single(report.Underflows);
        Assert.True(underflow.MaximumProcessingMilliseconds >= 40);
        Assert.True(underflow.Indicators.HasFlag(UnderflowIndicators.SlowProcessing));
        Assert.True(report.Processing.Maximum >= 45);
    }

    /// <summary>
    /// Hand-built records: an underflow inside a render callback that started 40 ms after the previous one, with recent capture,
    /// is reported with the render-gap indicator only, and its re-priming silence and duration are reconstructed.
    /// </summary>
    [Fact]
    public void RenderGapIndicatorFromRecordedTimeline()
    {
        long clock = 0;
        var telemetry = new AudioRouteTelemetry(64, () => clock);
        void At(double ms, AudioRouteTelemetryEvent kind, int frames = 0, int value = 0, int before = -1, int after = -1)
        {
            clock = (long)(ms * AudioRouteTelemetry.TestFrequency / 1000);
            telemetry.Record(kind, frames, value, before, after);
        }
        At(0, AudioRouteTelemetryEvent.RenderEnter, 480, 1440, -1);
        At(5, AudioRouteTelemetryEvent.FifoWrite, 480, 480, 0, 480);
        At(38, AudioRouteTelemetryEvent.FifoWrite, 480, 480, 480, 960);
        At(40, AudioRouteTelemetryEvent.RenderEnter, 1920, 0);
        At(40, AudioRouteTelemetryEvent.FifoRead, 1920, 960, 960, 0);
        At(40, AudioRouteTelemetryEvent.Underflow, 960, 0, 960);
        At(50, AudioRouteTelemetryEvent.PrimingSilence, 480, 0, 480);
        At(60, AudioRouteTelemetryEvent.Primed, 0, 0, 1440);
        UnderflowTimeline underflow = Assert.Single(AudioRouteTelemetryAnalysis.Analyze(telemetry.Export()).Underflows);
        Assert.Equal(UnderflowIndicators.RenderGap, underflow.Indicators);
        Assert.Equal(40, underflow.SincePreviousRenderMilliseconds!.Value, 3);
        Assert.Equal(960 + 480, underflow.InsertedSilenceFrames);
        Assert.Equal(20, underflow.TimeToReprimedMilliseconds!.Value, 3);
        Assert.Equal(960, underflow.OccupancyBeforeFrames);
    }

    /// <summary>
    /// Measures, without asserting any timing, the host-side cost of telemetry: a single-writer recorded event, the disabled
    /// null-check call site against an empty loop, four contending writers, and a simulated 20 s route with and without telemetry.
    /// Each figure is the median of repeated runs with minimum and maximum, written to the test output. These are host measurements,
    /// not real-time audio performance in the VMware guest.
    /// </summary>
    [Fact]
    public void MeasuresTelemetryOverheadOnThisMachine()
    {
        const int Repetitions = 9, Events = 1_000_000, Writers = 4, RouteRepetitions = 7;
        var recorded = new List<double>();
        var disabled = new List<double>();
        var baseline = new List<double>();
        var contended = new List<double>();
        AudioRouteTelemetry? none = null;
        for (int repetition = 0; repetition < Repetitions; repetition++)
        {
            var telemetry = new AudioRouteTelemetry(Events);
            recorded.Add(NanosecondsPerEvent(Events, i => telemetry.Record(AudioRouteTelemetryEvent.FifoWrite, i, i, i, i)));
            disabled.Add(NanosecondsPerEvent(Events, i => none?.Record(AudioRouteTelemetryEvent.FifoWrite, i, i, i, i)));
            baseline.Add(NanosecondsPerEvent(Events, _ => { }));
            var shared = new AudioRouteTelemetry(Events);
            var timer = Stopwatch.StartNew();
            Parallel.For(0, Writers, _ => { for (int i = 0; i < Events / Writers; i++) shared.Record(AudioRouteTelemetryEvent.FifoRead, i); });
            contended.Add(timer.Elapsed.TotalMilliseconds * 1_000_000 / Events);
        }
        var plain = new List<double>();
        var traced = new List<double>();
        for (int repetition = 0; repetition < RouteRepetitions; repetition++)
        {
            // Alternate the order so warm-up and cache effects do not favor one variant.
            bool tracedFirst = repetition % 2 == 1;
            if (tracedFirst) traced.Add(RouteMilliseconds(true));
            plain.Add(RouteMilliseconds(false));
            if (!tracedFirst) traced.Add(RouteMilliseconds(true));
        }
        output.WriteLine($"Recorded event, 1 writer: {Describe(recorded)} ns/event");
        output.WriteLine($"Disabled call site: {Describe(disabled)} ns/event; empty loop baseline: {Describe(baseline)} ns/iteration");
        output.WriteLine($"Recorded event, {Writers} contending writers (wall time / total events): {Describe(contended)} ns/event");
        output.WriteLine($"Simulated 20.75 s route: without {Describe(plain)} ms, with {Describe(traced)} ms, median relative overhead {(Median(traced) / Median(plain) - 1) * 100:F1} %");
        Assert.Equal(Repetitions, recorded.Count);
    }

    /// <summary>Times an action per iteration in nanoseconds.</summary>
    private static double NanosecondsPerEvent(int events, Action<int> action)
    {
        var timer = Stopwatch.StartNew();
        for (int i = 0; i < events; i++) action(i);
        return timer.Elapsed.TotalMilliseconds * 1_000_000 / events;
    }

    /// <summary>Times one simulated 20.75 s route in milliseconds.</summary>
    private static double RouteMilliseconds(bool telemetry)
    {
        var timer = Stopwatch.StartNew();
        SharedModeRouteSimulation.Run(Scenario("regular"), Options, recordTelemetry: telemetry);
        return timer.Elapsed.TotalMilliseconds;
    }

    /// <summary>Formats median with minimum and maximum.</summary>
    private static string Describe(List<double> values) => FormattableString.Invariant($"median {Median(values):F2} (min {values.Min():F2}, max {values.Max():F2}, n={values.Count})");

    /// <summary>Returns the median of a series.</summary>
    private static double Median(List<double> values) => values.Order().ElementAt(values.Count / 2);

    /// <summary>
    /// The evidence export writes the records CSV (one row per record plus a header), the schema with timebase and completeness,
    /// and the underflow summary, all as new files. A truncated snapshot is flagged in the summary. Prevents incomplete or
    /// unlabeled telemetry in evidence archives.
    /// </summary>
    [Fact]
    public void EvidenceExportWritesRecordsSchemaAndSummary()
    {
        SharedModeResult result = SharedModeRouteSimulation.Run(Scenario("loss"), Options, recordTelemetry: true);
        string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sqc-telemetry-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            SmartQuietCinema.Tools.VirtualAudioProbe.RouteTelemetryExport.Write(result.Telemetry!, directory, 10, 20);
            Assert.Equal(result.Telemetry!.Records.Count + 1, File.ReadAllLines(Path.Combine(directory, "route-telemetry.csv")).Length);
            Assert.Contains("frequency 10000000 Hz", File.ReadAllText(Path.Combine(directory, "route-telemetry-schema.txt")));
            string summary = File.ReadAllText(Path.Combine(directory, "route-telemetry-summary.txt"));
            Assert.Contains("Underflows: 3", summary);
            Assert.Contains("complete=True", summary);
            Assert.Throws<IOException>(() => SmartQuietCinema.Tools.VirtualAudioProbe.RouteTelemetryExport.Write(result.Telemetry!, directory, 10, 20));

            var truncated = result.Telemetry! with { DroppedRecords = 7 };
            string second = Directory.CreateDirectory(Path.Combine(directory, "truncated")).FullName;
            SmartQuietCinema.Tools.VirtualAudioProbe.RouteTelemetryExport.Write(truncated, second, 10, 20);
            Assert.Contains("WARNING: telemetry is truncated", File.ReadAllText(Path.Combine(second, "route-telemetry-summary.txt")));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>
    /// The console status line matches the exact pattern parsed by <c>Invoke-VMwareRouteValidation.ps1</c>, so a format change cannot
    /// silently turn complete telemetry into a "missing" status in the evidence summary.
    /// </summary>
    [Fact]
    public void StatusLineMatchesRunnerPattern()
    {
        const string RunnerPattern = @"^RouteTelemetry: records=(\d+), capacity=(\d+), dropped=(\d+), complete=(True|False), underflows=(\d+), unpublished=(\d+), complete_timelines=(\d+), failed=(\d+)$";
        string script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "SmartQuietCinema.Tools.VirtualAudioProbe", "Invoke-VMwareRouteValidation.ps1"));
        Assert.Contains(RunnerPattern, script);
        SharedModeResult result = SharedModeRouteSimulation.Run(Scenario("loss"), Options, recordTelemetry: true);
        string line = SmartQuietCinema.Tools.VirtualAudioProbe.RouteTelemetryExport.FormatStatusLine(AudioRouteTelemetryAnalysis.Analyze(result.Telemetry!));
        Assert.Matches(RunnerPattern, line);
    }

    /// <summary>Builds the named scenario used by several tests.</summary>
    private static SharedModeScenario Scenario(string name) => name switch
    {
        "regular" => new("regular", CaptureJitterMilliseconds: 2, RenderWakeJitterMilliseconds: 2),
        "loss" => new("loss", CaptureJitterMilliseconds: 2, RenderWakeJitterMilliseconds: 2, Stalls: [new(2000, 30, false), new(8000, 30, false), new(14000, 30, false)]),
        "backlog" => new("backlog", CaptureJitterMilliseconds: 2, RenderWakeJitterMilliseconds: 2, Stalls: [new(8000, 45, true)]),
        "late render" => new("late render", CaptureJitterMilliseconds: 2, RenderWakeJitterMilliseconds: 2, LateWakes: [new(2000, 25), new(8000, 28)]),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    /// <summary>Runs a scenario with telemetry and analyzes it with a 10 ms engine period.</summary>
    private AudioRouteTelemetryReport Analyze(SharedModeScenario scenario)
    {
        SharedModeResult result = SharedModeRouteSimulation.Run(scenario, Options, recordTelemetry: true);
        Assert.True(result.Telemetry!.IsComplete);
        AudioRouteTelemetryReport report = AudioRouteTelemetryAnalysis.Analyze(result.Telemetry, PeriodMilliseconds);
        output.WriteLine(AudioRouteTelemetryAnalysis.Format(report));
        return report;
    }
}
