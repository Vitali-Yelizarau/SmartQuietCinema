using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Tests;

/// <summary>A capture callback that is delayed; packets that would have arrived meanwhile are delivered or lost when it ends.</summary>
/// <param name="AtMilliseconds">Stream time at which capture stops delivering.</param>
/// <param name="DurationMilliseconds">How long no packet is delivered.</param>
/// <param name="Backlog">True when WASAPI keeps the packets and delivers them in a burst afterwards; false when they are lost.</param>
internal readonly record struct CaptureStall(double AtMilliseconds, double DurationMilliseconds, bool Backlog);

/// <summary>A render thread wake that is delayed after one engine period, as when the playback thread is not scheduled in time.</summary>
/// <param name="AtMilliseconds">Stream time of the engine period whose wake is delayed.</param>
/// <param name="DelayMilliseconds">Additional delay of that wake.</param>
internal readonly record struct LateRenderWake(double AtMilliseconds, double DelayMilliseconds);

/// <summary>A DSP call that takes longer than usual, delaying the FIFO write of the packet being processed.</summary>
/// <param name="AtMilliseconds">Stream time of the capture packet whose processing is slow.</param>
/// <param name="DurationMilliseconds">Processing time of that packet.</param>
internal readonly record struct SlowProcessing(double AtMilliseconds, double DurationMilliseconds);

/// <summary>Timing conditions for one deterministic route simulation.</summary>
/// <param name="Name">Scenario label for reports.</param>
/// <param name="BufferFrames">Shared-mode render buffer size reported by the engine (40 ms requested is 1,920 frames; the engine may allocate more).</param>
/// <param name="Seed">Seed for the deterministic jitter sequence.</param>
/// <param name="CaptureJitterMilliseconds">Uniform ± jitter of each capture packet arrival around its 10 ms grid point.</param>
/// <param name="RenderWakeJitterMilliseconds">Uniform 0..value delay of each render wake after its engine period.</param>
/// <param name="CapturePhaseMilliseconds">Offset of the capture grid relative to the render engine grid.</param>
/// <param name="CaptureFirstOnTie">Whether a capture packet is processed before a render wake scheduled at the same instant.</param>
/// <param name="BurstPackets">Capture packets delivered together; 1 means one packet per period.</param>
/// <param name="Stalls">Delayed capture callbacks.</param>
/// <param name="LateWakes">Delayed render wakes.</param>
/// <param name="SlowProcessing">DSP calls that take longer than usual.</param>
internal sealed record SharedModeScenario(string Name, int BufferFrames = 1920, int Seed = 1, double CaptureJitterMilliseconds = 0, double RenderWakeJitterMilliseconds = 0,
    double CapturePhaseMilliseconds = 3, bool CaptureFirstOnTie = true, int BurstPackets = 1, IReadOnlyList<CaptureStall>? Stalls = null, IReadOnlyList<LateRenderWake>? LateWakes = null,
    IReadOnlyList<SlowProcessing>? SlowProcessing = null);

/// <summary>Metrics of one simulation, taken from the production session counters and from the simulated playback output.</summary>
/// <param name="Statistics">Final production session counters.</param>
/// <param name="SteadyUnderflowEvents">Underflow events after the settle point, as the laboratory acceptance counts them.</param>
/// <param name="SteadyReprimeSilenceFrames">Priming silence frames after the settle point.</param>
/// <param name="MinimumOccupancyAfterRead">Lowest FIFO occupancy right after a render read once audio had started.</param>
/// <param name="MeanOccupancyAfterRead">Mean FIFO occupancy right after a render read once audio had started.</param>
/// <param name="MaximumRenderRequestFrames">Largest single render request.</param>
/// <param name="DeviceStarvations">Engine periods in which the endpoint buffer held less than one period, an endpoint-side glitch.</param>
/// <param name="OutputGapsFrames">Silent runs inserted into the output after audio first appeared, in frames.</param>
/// <param name="Telemetry">Exported telemetry recorded on the simulated clock, or null when telemetry was not requested.</param>
internal sealed record SharedModeResult(AudioRouteStatistics Statistics, long SteadyUnderflowEvents, long SteadyReprimeSilenceFrames, int MinimumOccupancyAfterRead, double MeanOccupancyAfterRead,
    int MaximumRenderRequestFrames, int DeviceStarvations, IReadOnlyList<int> OutputGapsFrames, AudioRouteTelemetrySnapshot? Telemetry = null);

/// <summary>
/// Discrete-event model of the laboratory route around the production <see cref="AudioRouteSession"/> and its FIFO.
/// </summary>
/// <remarks>
/// <para>
/// The playback side follows NAudio 3.3.0 <c>WasapiPlayer</c> in shared event mode (source of tag v3.3.0, <c>PlayThread</c> and
/// <c>FillBuffer</c>): the whole engine buffer is filled before start, the engine consumes one period per 10 ms, the auto-reset event
/// wakes the client once even if several periods elapsed, and each wake requests <c>buffer − padding</c> frames when more than 10
/// are writable. The session always returns full buffers, so padding never drains because of FIFO underflow.
/// </para>
/// <para>
/// The capture side follows NAudio <c>WasapiRecorder</c>: one callback per 480-frame packet. Arrival times come from a 10 ms grid with
/// deterministic jitter, optional bursts, delayed callbacks with or without backlog, matching the forms observed in the VMware evidence.
/// Capture starts with the stimulus, 250 ms after the session started, as the laboratory run did. Settling ends 500 ms later.
/// </para>
/// <para>
/// The DSP is replaced by <see cref="DoublingProcessor"/> because timing, not signal processing, is under test. All buffering,
/// priming, re-priming, and counters are the production code.
/// </para>
/// </remarks>
internal static class SharedModeRouteSimulation
{
    private const int MicrosecondsPerMillisecond = 1000;
    private const int PeriodFrames = 480;
    private const int PeriodMicroseconds = 10 * MicrosecondsPerMillisecond;
    private const int MinimumWritableFrames = 10;
    private const int CaptureStartMicroseconds = 250 * MicrosecondsPerMillisecond;
    private const int SettleEndMicroseconds = CaptureStartMicroseconds + 500 * MicrosecondsPerMillisecond;
    private const int SilentRunMinimumFrames = 96;
    private const int Channels = 2;
    private const int MillisecondsPerSecond = 1000;
    private const float CapturedValue = 1f;
    // Simulated microseconds to telemetry ticks at AudioRouteTelemetry.TestFrequency (10 MHz) and to WASAPI 100 ns QPC units.
    private const long TicksPerMicrosecond = AudioRouteTelemetry.TestFrequency / 1_000_000;

    /// <summary>Runs one scenario for the given simulated duration with the given FIFO sizes.</summary>
    /// <param name="scenario">Timing conditions.</param>
    /// <param name="options">Production FIFO sizes to evaluate.</param>
    /// <param name="durationMilliseconds">Simulated time after session start.</param>
    /// <param name="recordTelemetry">Whether to record production and emulated platform telemetry on the simulated clock.</param>
    /// <returns>Production counters and model observations.</returns>
    internal static SharedModeResult Run(SharedModeScenario scenario, AudioRouteBufferOptions options, int durationMilliseconds = 20_750, bool recordTelemetry = false)
    {
        long end = (long)durationMilliseconds * MicrosecondsPerMillisecond;
        long now = 0, pendingProcessingDelay = 0;
        AudioRouteTelemetry? telemetry = recordTelemetry ? new AudioRouteTelemetry(AudioRouteTelemetry.DefaultCapacity, () => now * TicksPerMicrosecond) : null;
        var capture = new ManualCapture();
        var playback = new ModelPlayback(scenario.BufferFrames, telemetry);
        // A slow DSP call advances the simulated clock inside processing, so the FIFO write happens after it.
        var processor = new DoublingProcessor { DuringProcess = () => { now += pendingProcessingDelay; pendingProcessingDelay = 0; } };
        var session = new AudioRouteSession(capture, playback, processor, options, telemetry);
        session.StartAsync().GetAwaiter().GetResult();

        var events = new PriorityQueue<(long Time, int Kind, int Index), (long, int, int)>();
        int captureKind = scenario.CaptureFirstOnTie ? 0 : 2, wakeKind = scenario.CaptureFirstOnTie ? 2 : 0;
        const int TickKind = 1;
        var packets = CaptureArrivals(scenario, end).ToList();
        // One capture thread processes packets in order: a callback starts when its packet arrived and the previous one ended.
        var callbackStarts = new long[packets.Count];
        long previousEnd = 0;
        for (int i = 0; i < packets.Count; i++)
        {
            callbackStarts[i] = Math.Max(packets[i].Time, previousEnd);
            previousEnd = callbackStarts[i] + ProcessingDelay(scenario, packets[i].Time);
            events.Enqueue((previousEnd, captureKind, i), (previousEnd, captureKind, i));
        }
        for (long tick = PeriodMicroseconds, k = 0; tick < end; tick += PeriodMicroseconds, k++) events.Enqueue((tick, TickKind, (int)k), (tick, TickKind, (int)k));

        var random = new Random(scenario.Seed + 1);
        bool wakePending = false;
        long startUnderflows = 0, startPriming = 0;
        bool settled = false, audioStarted = false;
        int minimumOccupancy = int.MaxValue, maximumRequest = 0, starvations = 0, reads = 0;
        double occupancySum = 0;
        var gaps = new List<int>();
        int silentRun = 0;
        var packet = Enumerable.Repeat(CapturedValue, PeriodFrames * Channels).ToArray();

        while (events.TryDequeue(out var item, out _))
        {
            // Events are dequeued in time order; wakes or capture callbacks that would complete after the observation window are not simulated.
            if (item.Time >= end) break;
            if (!settled && item.Time >= SettleEndMicroseconds)
            {
                var stats = session.GetStatistics();
                (startUnderflows, startPriming, settled) = (stats.UnderflowEvents, stats.PrimingSilenceFrames, true);
            }
            now = item.Time;
            if (item.Kind == TickKind)
            {
                if (playback.Padding < PeriodFrames) starvations++;
                playback.Padding -= Math.Min(PeriodFrames, playback.Padding);
                if (wakePending) continue;
                // The auto-reset event coalesces periods that elapse before the client wakes.
                wakePending = true;
                double delay = random.NextDouble() * scenario.RenderWakeJitterMilliseconds;
                foreach (var late in scenario.LateWakes ?? []) if (Math.Abs(item.Time - late.AtMilliseconds * MicrosecondsPerMillisecond) < PeriodMicroseconds / 2) delay += late.DelayMilliseconds;
                long wake = item.Time + (long)(delay * MicrosecondsPerMillisecond);
                events.Enqueue((wake, wakeKind, -1), (wake, wakeKind, -1));
            }
            else if (item.Kind == wakeKind && item.Index == -1)
            {
                wakePending = false;
                int writable = scenario.BufferFrames - playback.Padding;
                if (writable <= MinimumWritableFrames) continue;
                float[] output = playback.Fill(writable);
                maximumRequest = Math.Max(maximumRequest, writable);
                for (int frame = 0; frame < writable; frame++)
                {
                    bool silent = output[frame * Channels] == 0f && output[frame * Channels + 1] == 0f;
                    if (!silent) audioStarted = true;
                    if (silent && audioStarted) silentRun++;
                    else
                    {
                        if (silentRun >= SilentRunMinimumFrames) gaps.Add(silentRun);
                        silentRun = 0;
                    }
                }
                if (audioStarted)
                {
                    int occupancy = session.GetStatistics().OccupancyFrames;
                    minimumOccupancy = Math.Min(minimumOccupancy, occupancy);
                    occupancySum += occupancy;
                    reads++;
                }
            }
            else
            {
                // Emulate WasapiRouteCapture: the callback is recorded when it starts; the QPC is the engine capture time of the packet.
                var (_, index, captured) = packets[item.Index];
                now = callbackStarts[item.Index];
                pendingProcessingDelay = item.Time - now;
                var flags = index < 0 ? AudioCaptureFlags.Discontinuity : AudioCaptureFlags.None;
                long position = (long)(index < 0 ? -1 - index : index) * PeriodFrames;
                telemetry?.Record(AudioRouteTelemetryEvent.CaptureEnter, PeriodFrames, flags: (int)flags, position: position, qpc: captured * TicksPerMicrosecond);
                capture.Push(packet, flags);
                now = Math.Max(now, item.Time);
                telemetry?.Record(AudioRouteTelemetryEvent.CaptureExit, PeriodFrames);
            }
        }

        // A silent run still open at the end of the observation window is an output gap as well.
        if (silentRun >= SilentRunMinimumFrames) gaps.Add(silentRun);
        AudioRouteStatistics final = session.GetStatistics();
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        return new(final, final.UnderflowEvents - startUnderflows, final.PrimingSilenceFrames - startPriming, minimumOccupancy == int.MaxValue ? 0 : minimumOccupancy,
            reads == 0 ? 0 : occupancySum / reads, maximumRequest, starvations, gaps, telemetry?.Export());
    }

    /// <summary>Returns the extra processing time in microseconds for a packet arriving at a given time.</summary>
    /// <param name="scenario">Timing conditions.</param>
    /// <param name="arrival">Packet arrival in microseconds.</param>
    /// <returns>Zero, or the configured slow-processing duration.</returns>
    private static long ProcessingDelay(SharedModeScenario scenario, long arrival)
    {
        foreach (var slow in scenario.SlowProcessing ?? [])
        {
            long from = (long)(slow.AtMilliseconds * MicrosecondsPerMillisecond);
            if (arrival >= from && arrival < from + PeriodMicroseconds) return (long)(slow.DurationMilliseconds * MicrosecondsPerMillisecond);
        }
        return 0;
    }

    /// <summary>
    /// Produces capture packet arrival times in microseconds. A negative index marks the first packet after lost packets.
    /// </summary>
    /// <param name="scenario">Timing conditions.</param>
    /// <param name="end">Simulation end in microseconds.</param>
    /// <returns>Delivery time, index, and engine capture time (the packet's QPC) of each delivered packet, in delivery order.</returns>
    private static IEnumerable<(long Time, int Index, long Captured)> CaptureArrivals(SharedModeScenario scenario, long end)
    {
        var random = new Random(scenario.Seed);
        long phase = (long)(scenario.CapturePhaseMilliseconds * MicrosecondsPerMillisecond);
        var arrivals = new List<(long Time, int Index, long Captured)>();
        long last = 0;
        bool lostBefore = false;
        for (int n = 0; ; n++)
        {
            long nominal = CaptureStartMicroseconds + phase + (long)n * PeriodMicroseconds;
            if (nominal >= end) break;
            // A burst delivers a packet only when the last packet of its group is available.
            long grouped = CaptureStartMicroseconds + phase + ((long)(n / scenario.BurstPackets) * scenario.BurstPackets + scenario.BurstPackets - 1) * PeriodMicroseconds;
            long time = grouped + (long)((random.NextDouble() * 2 - 1) * scenario.CaptureJitterMilliseconds * MicrosecondsPerMillisecond);
            bool lost = false;
            foreach (var stall in scenario.Stalls ?? [])
            {
                long from = (long)(stall.AtMilliseconds * MicrosecondsPerMillisecond), until = from + (long)(stall.DurationMilliseconds * MicrosecondsPerMillisecond);
                if (nominal < from || nominal >= until) continue;
                if (stall.Backlog) time = Math.Max(time, until);
                else lost = true;
            }
            if (lost)
            {
                lostBefore = true;
                continue;
            }
            // WASAPI delivers packets in order; a late packet holds back the ones behind it.
            time = Math.Max(time, last);
            last = time;
            // The engine stamps a packet when it is captured, never after it is delivered.
            arrivals.Add((time, lostBefore ? -1 - n : n, Math.Min(nominal, time)));
            lostBefore = false;
        }
        return arrivals;
    }

    /// <summary>A playback stream whose buffers are requested by the simulation loop instead of a platform thread.</summary>
    /// <param name="bufferFrames">Shared-mode engine buffer size in frames.</param>
    /// <param name="telemetry">Recorder for emulated render events, or null.</param>
    private sealed class ModelPlayback(int bufferFrames, AudioRouteTelemetry? telemetry) : IAudioRoutePlayback
    {
        private AudioRenderCallback? _fill;
        private bool _capacityRecorded;

        public AudioStreamFormat Format => AudioStreamFormat.RouteFormat;
        public int Padding { get; set; }

        /// <summary>Performs the full-buffer fill that NAudio performs before starting the client.</summary>
        public void Start(AudioRenderCallback fill, Action<Exception> onFailure)
        {
            _fill = fill;
            // Emulate WasapiRoutePlayback: the configuration is recorded after Init (shared mode, no low-latency path).
            telemetry?.Record(AudioRouteTelemetryEvent.RenderConfiguration, bufferFrames * MillisecondsPerSecond / AudioStreamFormat.RouteFormat.SampleRate, 0);
            Fill(bufferFrames);
        }

        /// <summary>Requests one buffer from the session and adds it to the endpoint padding.</summary>
        public float[] Fill(int frames)
        {
            // Emulate WasapiRoutePlayback telemetry: the first request reveals the capacity and has no observed padding, later ones the padding.
            if (telemetry is not null && !_capacityRecorded)
            {
                telemetry.Record(AudioRouteTelemetryEvent.RenderBufferCapacity, frames, flags: AudioRouteTelemetry.DerivedFlag);
                telemetry.Record(AudioRouteTelemetryEvent.RenderEnter, frames, -1, flags: AudioRouteTelemetry.InitialFillFlag);
                _capacityRecorded = true;
            }
            else telemetry?.Record(AudioRouteTelemetryEvent.RenderEnter, frames, bufferFrames - frames, flags: AudioRouteTelemetry.DerivedFlag, position: bufferFrames);
            var buffer = new float[frames * Channels];
            _fill!(buffer);
            telemetry?.Record(AudioRouteTelemetryEvent.RenderExit, frames);
            Padding += frames;
            return buffer;
        }

        /// <summary>No platform thread to stop.</summary>
        public Task StopAsync() => Task.CompletedTask;

        /// <summary>No native resources.</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
