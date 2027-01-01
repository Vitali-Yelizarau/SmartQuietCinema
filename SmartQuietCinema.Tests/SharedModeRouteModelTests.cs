using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Diagnostic tests for hypothesis H1 from the December 9, 2026 VMware route run: that the 1,440-frame prefill, smaller than the
/// 40 ms shared-mode render buffer, causes repeated underflows and low FIFO occupancy. Each test drives the production
/// <see cref="AudioRouteSession"/> through <see cref="SharedModeRouteSimulation"/>, which models NAudio 3.3.0 shared event rendering.
/// The assertions record what the model shows for the listed schedules. They establish neither a universal capture-delay threshold
/// nor the cause of the underflows in the VMware guest, and they do not change production behavior.
/// </summary>
public sealed class SharedModeRouteModelTests
{
    private const int CapacityFrames = 5760;
    private const int CurrentPrefillFrames = 1440;
    private const int ProcessingChunkFrames = 960;
    private const int PeriodFrames = 480;
    private const int RequestedBufferFrames = 1920;
    private const int LargerBufferFrames = 2880;

    /// <summary>
    /// With capture packets and render wakes on matching 10 ms grids, in either order, any phase, either buffer size, and with
    /// ±2 ms jitter, the current configuration never underflows after priming. The FIFO holds exactly prefill minus one period
    /// after each read. Refutes H1 under regular scheduling: the prefill/buffer relation alone does not produce underflows.
    /// </summary>
    [Theory]
    [InlineData(RequestedBufferFrames, 3.0, true, 0.0)]
    [InlineData(RequestedBufferFrames, 0.0, false, 0.0)]
    [InlineData(RequestedBufferFrames, 9.0, true, 0.0)]
    [InlineData(LargerBufferFrames, 3.0, true, 0.0)]
    [InlineData(RequestedBufferFrames, 3.0, true, 2.0)]
    [InlineData(LargerBufferFrames, 3.0, true, 2.0)]
    public void RegularSchedulingDoesNotUnderflowWithCurrentPrefill(int bufferFrames, double capturePhase, bool captureFirst, double jitter)
    {
        var scenario = new SharedModeScenario("regular", bufferFrames, CapturePhaseMilliseconds: capturePhase, CaptureFirstOnTie: captureFirst, CaptureJitterMilliseconds: jitter, RenderWakeJitterMilliseconds: jitter);
        SharedModeResult result = SharedModeRouteSimulation.Run(scenario, CurrentOptions());
        Assert.Equal(0, result.Statistics.UnderflowEvents);
        Assert.Equal(0, result.SteadyReprimeSilenceFrames);
        Assert.Equal(CurrentPrefillFrames - PeriodFrames, result.MinimumOccupancyAfterRead);
        Assert.Equal(PeriodFrames, result.MaximumRenderRequestFrames);
        Assert.Empty(result.OutputGapsFrames);
    }

    /// <summary>
    /// The full-buffer fill that NAudio performs before starting the client happens while the session is still priming, so it is
    /// served as silence and does not drain the FIFO. Prevents attributing startup underflows to the initial render fill.
    /// </summary>
    [Fact]
    public void InitialFullBufferFillIsServedDuringPriming()
    {
        SharedModeResult result = SharedModeRouteSimulation.Run(new SharedModeScenario("regular"), CurrentOptions());
        Assert.True(result.Statistics.PrimingSilenceFrames >= RequestedBufferFrames);
        Assert.Equal(0, result.Statistics.UnderflowEvents);
    }

    /// <summary>
    /// Render wakes delayed by 25-28 ms make the client request up to three periods at once, but capture keeps filling the FIFO
    /// meanwhile, so no underflow occurs. Late render scheduling alone does not explain the observed underflows.
    /// </summary>
    [Fact]
    public void LateRenderWakesRequestMoreWithoutUnderflow()
    {
        var scenario = new SharedModeScenario("late render", CaptureJitterMilliseconds: 2, RenderWakeJitterMilliseconds: 2,
            LateWakes: [new(2000, 25), new(5000, 25), new(8000, 28), new(11000, 25), new(14000, 25)]);
        SharedModeResult result = SharedModeRouteSimulation.Run(scenario, CurrentOptions());
        Assert.Equal(3 * PeriodFrames, result.MaximumRenderRequestFrames);
        Assert.Equal(0, result.Statistics.UnderflowEvents);
    }

    /// <summary>
    /// Three capture losses of 30 ms (packets never delivered, as with a data discontinuity) each produce one underflow and an
    /// output gap of exactly 1,440 frames with the current prefill: one silent request plus re-priming until three packets
    /// arrive. This matches the shape of the six 30 ms gaps in the laboratory HDA loopback, without establishing their cause.
    /// </summary>
    [Fact]
    public void CaptureLossesReproduceThirtyMillisecondGaps()
    {
        var scenario = new SharedModeScenario("loss 30", CaptureJitterMilliseconds: 2, RenderWakeJitterMilliseconds: 2, Stalls: [new(2000, 30, false), new(8000, 30, false), new(14000, 30, false)]);
        SharedModeResult result = SharedModeRouteSimulation.Run(scenario, CurrentOptions());
        Assert.Equal(3, result.SteadyUnderflowEvents);
        Assert.Equal([CurrentPrefillFrames, CurrentPrefillFrames, CurrentPrefillFrames], result.OutputGapsFrames);
    }

    /// <summary>
    /// With the current prefill only prefill minus one period (960 frames, 20 ms) remains after each read. One 20 ms loss
    /// consumes that margin completely without an underflow, and because nothing restores it, a later 20 ms loss underflows.
    /// Documents the actual tolerance of the current configuration and the cumulative effect of lost packets.
    /// </summary>
    [Fact]
    public void TwentyMillisecondLossesConsumeCurrentMargin()
    {
        var single = new SharedModeScenario("loss 20 once", CaptureJitterMilliseconds: 2, RenderWakeJitterMilliseconds: 2, Stalls: [new(2000, 20, false)]);
        SharedModeResult once = SharedModeRouteSimulation.Run(single, CurrentOptions());
        Assert.Equal(0, once.SteadyUnderflowEvents);
        Assert.Equal(0, once.MinimumOccupancyAfterRead);

        var repeated = single with { Name = "loss 20 three times", Stalls = [new(2000, 20, false), new(8000, 20, false), new(14000, 20, false)] };
        Assert.Equal(1, SharedModeRouteSimulation.Run(repeated, CurrentOptions()).SteadyUnderflowEvents);
    }

    /// <summary>
    /// With prefills of 1,920, 2,400, and 2,880 frames, three 30 ms losses still cause an underflow, because every lost packet
    /// permanently lowers occupancy when capture and render rates are equal and only re-priming restores it. A larger prefill
    /// alone reduces, but does not remove, sensitivity to repeated capture loss.
    /// </summary>
    [Theory]
    [InlineData(1920)]
    [InlineData(2400)]
    [InlineData(2880)]
    public void LargerPrefillStillUnderflowsAfterRepeatedLoss(int prefillFrames)
    {
        var scenario = new SharedModeScenario("loss 30", CaptureJitterMilliseconds: 2, RenderWakeJitterMilliseconds: 2, Stalls: [new(2000, 30, false), new(8000, 30, false), new(14000, 30, false)]);
        SharedModeResult result = SharedModeRouteSimulation.Run(scenario, new AudioRouteBufferOptions(CapacityFrames, prefillFrames, ProcessingChunkFrames));
        Assert.Equal(1, result.SteadyUnderflowEvents);
    }

    /// <summary>
    /// A delayed capture callback whose packets arrive later as a burst (no data loss) underflows only when the delay exceeds the
    /// margin plus the backlog effect: in these schedules 30 ms is tolerated with the current prefill, 45 ms underflows once with a
    /// short 960-frame gap, and a 2,400-frame prefill tolerates 45 ms. The limit depends on phase, jitter, and occupancy. Short 480/960-frame gaps like those at 2.741 s and 14.471 s in the
    /// laboratory output fit this form.
    /// </summary>
    [Theory]
    [InlineData(30.0, CurrentPrefillFrames, 0)]
    [InlineData(45.0, CurrentPrefillFrames, 1)]
    [InlineData(45.0, 2400, 0)]
    public void DelayedCaptureWithBacklogUnderflowsOnlyBeyondMargin(double delayMilliseconds, int prefillFrames, int expectedUnderflows)
    {
        var scenario = new SharedModeScenario("backlog", CaptureJitterMilliseconds: 2, RenderWakeJitterMilliseconds: 2,
            Stalls: [new(2000, delayMilliseconds, true), new(8000, delayMilliseconds, true), new(14000, delayMilliseconds, true)]);
        SharedModeResult result = SharedModeRouteSimulation.Run(scenario, new AudioRouteBufferOptions(CapacityFrames, prefillFrames, ProcessingChunkFrames));
        Assert.Equal(expectedUnderflows, result.SteadyUnderflowEvents);
    }

    /// <summary>
    /// A render wake, a capture backlog, and a slow DSP call that would complete after the configured end are not simulated: no
    /// telemetry record and no render request lies beyond the observation window. Prevents counters from including later events.
    /// </summary>
    [Fact]
    public void EventsBeyondTheEndAreNotSimulated()
    {
        const int DurationMilliseconds = 3000;
        long endTicks = DurationMilliseconds * AudioRouteTelemetry.TestFrequency / 1000;
        SharedModeScenario[] scenarios =
        [
            new("late wake at end", LateWakes: [new(2980, 50)]),
            new("capture backlog at end", Stalls: [new(2960, 100, true)]),
            new("slow processing at end", SlowProcessing: [new(2980, 60)]),
        ];
        foreach (SharedModeScenario scenario in scenarios)
        {
            SharedModeResult result = SharedModeRouteSimulation.Run(scenario, CurrentOptions(), DurationMilliseconds, recordTelemetry: true);
            Assert.All(result.Telemetry!.Records, record => Assert.True(record.Ticks < endTicks, $"{scenario.Name}: {record.Event} at {record.Ticks}"));
            Assert.Equal(PeriodFrames, result.MaximumRenderRequestFrames);
        }
    }

    /// <summary>
    /// Output silence that is still running when the simulation ends is reported as a gap with exactly the silent frames delivered
    /// inside the observation window. Prevents a capture stall near the end from looking like uninterrupted output.
    /// </summary>
    [Fact]
    public void UnfinishedSilenceAtTheEndIsReported()
    {
        SharedModeResult result = SharedModeRouteSimulation.Run(new SharedModeScenario("loss at end", Stalls: [new(2900, 200, false)]), CurrentOptions(), 3000);
        Assert.Equal(1, result.SteadyUnderflowEvents);
        int gap = Assert.Single(result.OutputGapsFrames);
        Assert.Equal(result.Statistics.UnderflowSilenceFrames + result.SteadyReprimeSilenceFrames, gap);
        Assert.True(gap > CurrentPrefillFrames);
    }

    /// <summary>Returns the production default sizes used in the laboratory run.</summary>
    private static AudioRouteBufferOptions CurrentOptions()
    {
        AudioRouteBufferOptions options = AudioRouteBufferOptions.ForSampleRate(AudioStreamFormat.RouteFormat.SampleRate);
        Assert.Equal(new AudioRouteBufferOptions(CapacityFrames, CurrentPrefillFrames, ProcessingChunkFrames), options);
        return options;
    }
}
