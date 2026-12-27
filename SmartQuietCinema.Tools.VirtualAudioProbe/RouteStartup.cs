using System.Diagnostics;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Tools.VirtualAudioProbe;

/// <summary>Runs the timed startup phases of <c>route-run</c>: session start, optional render warm-up, lead-in, stimulus start, and settling.</summary>
/// <remarks>
/// The warm-up only delays the original sequence. The session starts playback before capture and submits silence until the FIFO is primed, and
/// loopback of the virtual endpoint delivers no packets until a stream renders into it. The same playback client therefore renders silence for the
/// whole warm-up, and no captured audio accumulates. The report states the captured frames, so a run in which other audio reached the endpoint is visible.
/// </remarks>
internal static class RouteStartup
{
    internal const int LeadInMilliseconds = 250;
    // Time for priming and stream startup after the stimulus starts; counters from this interval are excluded from acceptance.
    internal const int SettleMilliseconds = 500;

    /// <summary>Starts the session and the stimulus in the original order, optionally preceded by a playback-only warm-up.</summary>
    /// <param name="session">The created session; its playback stream stays open through all phases.</param>
    /// <param name="warmupMilliseconds">Warm-up duration, or zero for the unchanged startup sequence.</param>
    /// <param name="startStimulus">Starts the stimulus stream.</param>
    /// <param name="auxiliaryFailure">Completes with a stimulus or verification stream failure.</param>
    /// <param name="log">Receives the warm-up metrics as soon as the warm-up ends, so a later startup failure cannot lose them.</param>
    /// <param name="delay">Test replacement for <see cref="Task.Delay(int)"/>, or null.</param>
    /// <returns>The stimulus start in Stopwatch ticks and the counters at the end of the warm-up (all zero without a warm-up).</returns>
    /// <exception cref="InvalidOperationException">Thrown when a stream stopped during a phase; the cause is the inner exception.</exception>
    internal static async Task<(long StimulusStart, AudioRouteStatistics Warmup)> RunAsync(AudioRouteSession session, int warmupMilliseconds, Action startStimulus, Task<Exception> auxiliaryFailure, TextWriter log, Func<int, Task>? delay = null)
    {
        await session.StartAsync();
        Task terminated = Task.WhenAny(session.Completion, auxiliaryFailure);
        AudioRouteStatistics warmup = default;
        if (warmupMilliseconds > 0)
        {
            long warmupStart = Stopwatch.GetTimestamp();
            await RunPhaseAsync(warmupMilliseconds, "render warm-up");
            warmup = session.GetStatistics();
            log.WriteLine(FormattableString.Invariant($"RenderWarmup: requested_ms={warmupMilliseconds}, start_ticks={warmupStart}, end_ticks={Stopwatch.GetTimestamp()}, silence={warmup.PrimingSilenceFrames}, captured={warmup.CapturedFrames}, rendered={warmup.RenderedFrames}, underflows={warmup.UnderflowEvents}, capture_idle={warmup.CapturedFrames == 0}"));
        }
        await RunPhaseAsync(LeadInMilliseconds, "startup");
        long stimulusStart = Stopwatch.GetTimestamp();
        startStimulus();
        await RunPhaseAsync(SettleMilliseconds, "priming");
        return (stimulusStart, warmup);

        // Waits for one phase and reports the stream failure that ended it early.
        async Task RunPhaseAsync(int milliseconds, string phase)
        {
            if (await WaitPhaseAsync(milliseconds, terminated, delay)) return;
            throw new InvalidOperationException($"Route or an auxiliary stream stopped during {phase}.", session.Fault ?? (auxiliaryFailure.IsCompletedSuccessfully ? auxiliaryFailure.Result : null));
        }
    }

    /// <summary>Waits for a timed phase and returns false if any stream has already ended.</summary>
    /// <param name="milliseconds">Phase duration.</param>
    /// <param name="terminated">Completes when the session or an auxiliary stream ended.</param>
    /// <param name="delay">Test replacement for <see cref="Task.Delay(int)"/>, or null.</param>
    /// <returns>Whether the whole phase elapsed with every stream running.</returns>
    internal static async Task<bool> WaitPhaseAsync(int milliseconds, Task terminated, Func<int, Task>? delay = null)
    {
        Task elapsed = delay is null ? Task.Delay(milliseconds) : delay(milliseconds);
        return await Task.WhenAny(elapsed, terminated) == elapsed && !terminated.IsCompleted;
    }

    /// <summary>Describes the interval between the warm-up and the acceptance window, which acceptance excludes, so its failures stay visible.</summary>
    /// <param name="warmup">Counters at the end of the warm-up.</param>
    /// <param name="steadyStart">Counters at the start of the acceptance window.</param>
    /// <returns>One report line with counter differences.</returns>
    internal static string FormatStartup(AudioRouteStatistics warmup, AudioRouteStatistics steadyStart)
        => FormattableString.Invariant($"RouteStartup: captured={steadyStart.CapturedFrames - warmup.CapturedFrames}, rendered={steadyStart.RenderedFrames - warmup.RenderedFrames}, silence={steadyStart.PrimingSilenceFrames - warmup.PrimingSilenceFrames}, underflows={steadyStart.UnderflowEvents - warmup.UnderflowEvents}, capture_discontinuities={steadyStart.CaptureDiscontinuities - warmup.CaptureDiscontinuities}");
}
