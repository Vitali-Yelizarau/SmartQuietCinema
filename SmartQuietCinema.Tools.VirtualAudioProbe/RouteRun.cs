using NAudio.CoreAudioApi;
using NAudio.Wave;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Platform.Windows.Routing;

namespace SmartQuietCinema.Tools.VirtualAudioProbe;

/// <summary>
/// Laboratory entry point for one bounded end-to-end route: virtual render endpoint → WASAPI loopback → existing DSP →
/// FIFO → HDA playback, using the production <see cref="WindowsAudioRouteFactory"/> and <see cref="AudioRouteSession"/>.
/// </summary>
/// <remarks>
/// The run never changes default roles, volumes, or routing; it compares the default render roles before and after.
/// With <c>--stimulus</c> it renders the probe's two aperiodic voices into the virtual endpoint, so audio enters the route
/// without another application. With <c>--verify-output</c> it captures the HDA endpoint's own loopback mix, which shows that
/// processed audio reached the HDA engine mix. Neither option verifies audible presentation by the device.
/// </remarks>
internal static class RouteRun
{
    private const int MinimumSeconds = 1;
    private const int MaximumSeconds = 60;
    private const int StimulusRateHz = 48000;
    // Time for priming and stream startup after the stimulus starts; counters from this interval are excluded from acceptance.
    private const int SettleMilliseconds = 500;
    private const int LeadInMilliseconds = 250;
    private const int ReportIntervalMilliseconds = 1000;
    private const int StimulusLatencyMilliseconds = 200;
    private const int VerificationBufferMilliseconds = 100;
    // Extra verification storage beyond the run length for startup and shutdown.
    private const int VerificationMarginSeconds = 3;

    /// <summary>Parses the route-run options and runs the route.</summary>
    /// <param name="args">The complete command line starting with <c>route-run</c>.</param>
    /// <returns>Zero when acceptance passed, one when it failed, or two for incorrect usage.</returns>
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 4 || !int.TryParse(args[3], out int seconds) || seconds is < MinimumSeconds or > MaximumSeconds || args.Skip(4).Any(option => option is not ("--stimulus" or "--verify-output")))
        {
            Console.Error.WriteLine($"Usage: VirtualAudioProbe route-run <virtual-render-id> <HDA-render-id> <{MinimumSeconds}-{MaximumSeconds} seconds> [--stimulus] [--verify-output]");
            return 2;
        }
        return await RunAsync(args[1], args[2], seconds, args.Contains("--stimulus"), args.Contains("--verify-output"));
    }

    /// <summary>
    /// Creates the session with laboratory HDA enforcement, runs it for the requested time, and evaluates the steady-state window.
    /// </summary>
    /// <param name="captureId">The verified SmartQuietCinema virtual render endpoint ID.</param>
    /// <param name="playbackId">The HDA render endpoint ID.</param>
    /// <param name="seconds">Steady-state duration after settling.</param>
    /// <param name="stimulus">Whether to render the aperiodic voices into the virtual endpoint.</param>
    /// <param name="verifyOutput">Whether to capture the HDA endpoint loopback during the run.</param>
    /// <returns>The acceptance exit code.</returns>
    private static async Task<int> RunAsync(string captureId, string playbackId, int seconds, bool stimulus, bool verifyOutput)
    {
        string defaultsBefore = Program.SnapshotDefaultEndpoints();
        await using AudioRouteSession session = WindowsAudioRouteFactory.CreateSession(captureId, playbackId, WindowsRoutePlaybackPolicy.RequireHdaCodec);
        Console.WriteLine($"Route: capture {captureId} -> playback {playbackId}");
        Console.WriteLine($"Format: {AudioStreamFormat.RouteFormat}; FIFO capacity={session.Options.CapacityFrames} frames, prefill={session.Options.PrefillFrames} frames, processing chunk={session.Options.ProcessingChunkFrames} frames");

        using var enumerator = new MMDeviceEnumerator();
        using MMDevice? verificationDevice = verifyOutput ? enumerator.GetDevice(playbackId) : null;
        await using WasapiRecorder? verifier = verificationDevice is null ? null : new WasapiRecorderBuilder().WithDevice(verificationDevice).WithLoopbackCapture().WithSharedMode().WithEventSync().WithBufferLength(VerificationBufferMilliseconds).Build();
        CaptureBuffer? output = verifier is null ? null : new CaptureBuffer(verifier.WaveFormat, seconds + VerificationMarginSeconds + SettleMilliseconds / ReportIntervalMilliseconds + 1);
        if (verifier is not null) verifier.DataAvailable += output!.Append;

        using MMDevice? stimulusDevice = stimulus ? enumerator.GetDevice(captureId) : null;
        await using WasapiPlayer? left = stimulusDevice is null ? null : new WasapiPlayerBuilder().WithDevice(stimulusDevice).WithSharedMode().WithEventSync().WithLatency(StimulusLatencyMilliseconds).Build();
        await using WasapiPlayer? right = stimulusDevice is null ? null : new WasapiPlayerBuilder().WithDevice(stimulusDevice).WithSharedMode().WithEventSync().WithLatency(StimulusLatencyMilliseconds).Build();
        left?.Init(new SequenceEvidence.Source(0, StimulusRateHz));
        right?.Init(new SequenceEvidence.Source(1, StimulusRateHz));

        verifier?.StartRecording();
        await session.StartAsync();
        await Task.WhenAny(Task.Delay(LeadInMilliseconds), session.Completion);
        left?.Play();
        right?.Play();
        await Task.WhenAny(Task.Delay(SettleMilliseconds), session.Completion);

        AudioRouteStatistics start = session.GetStatistics();
        for (int elapsed = 0; elapsed < seconds && !session.Completion.IsCompleted; elapsed++)
        {
            await Task.WhenAny(Task.Delay(ReportIntervalMilliseconds), session.Completion);
            Report($"t={elapsed + 1}s", session.GetStatistics());
        }
        AudioRouteStatistics end = session.GetStatistics();

        left?.Stop();
        right?.Stop();
        Exception? stopFailure = null;
        try
        {
            await session.StopAsync();
        }
        catch (Exception exception)
        {
            stopFailure = exception;
        }
        verifier?.StopRecording();
        string defaultsAfter = Program.SnapshotDefaultEndpoints();

        Report("final", session.GetStatistics());
        long captured = end.CapturedFrames - start.CapturedFrames;
        long rendered = end.RenderedFrames - start.RenderedFrames;
        long underflows = end.UnderflowEvents - start.UnderflowEvents;
        long overflowDrops = end.OverflowDroppedFrames - start.OverflowDroppedFrames;
        long discontinuities = end.CaptureDiscontinuities - start.CaptureDiscontinuities;
        Console.WriteLine($"Steady-state window: captured={captured}, rendered={rendered}, underflow events={underflows}, overflow drops={overflowDrops}, capture discontinuities={discontinuities}");
        Console.WriteLine("Rendered frames were submitted to the WASAPI playback API; submission is not proof of audible presentation.");

        bool outputPassed = true;
        if (output is not null)
        {
            float[] samples = output.Decode(out int invalidSamples);
            float peak = samples.Length == 0 ? 0f : samples.Max(sample => Math.Abs(sample));
            Console.WriteLine($"HDA engine loopback: frames={output.Frames}, silent frames={output.SilentFrames}, peak={peak:F6}, discontinuities={output.Discontinuities}, invalid samples={invalidSamples}, overflow={output.Overflow}");
            Console.WriteLine("The HDA loopback contains the endpoint's whole mix, including any other audio played to it during the run.");
            outputPassed = output.Frames > output.SilentFrames && peak > 0f && output.Discontinuities == 0 && invalidSamples == 0 && !output.Overflow;
        }

        bool defaultsUnchanged = string.Equals(defaultsBefore, defaultsAfter, StringComparison.Ordinal);
        Console.WriteLine(defaultsUnchanged ? "Default render roles unchanged." : $"Default render roles changed.\nBefore:\n{defaultsBefore}\nAfter:\n{defaultsAfter}");
        if (session.Fault is not null) Console.WriteLine($"Session fault (0x{session.Fault.HResult:X8}): {session.Fault.Message}");
        if (stopFailure is not null) Console.WriteLine($"Stop failure (0x{stopFailure.HResult:X8}): {stopFailure.Message}");

        bool passed = session.Fault is null && stopFailure is null && captured > 0 && rendered > 0 && underflows == 0 && overflowDrops == 0 && discontinuities == 0 && outputPassed && defaultsUnchanged;
        Console.WriteLine(passed ? "PASS: route session acceptance." : "FAIL: see route counters, output verification, and session state.");
        return passed ? 0 : 1;
    }

    /// <summary>Prints one line of routing counters from the main thread, never from an audio callback.</summary>
    /// <param name="label">The report label.</param>
    /// <param name="stats">The counters.</param>
    private static void Report(string label, AudioRouteStatistics stats)
        => Console.WriteLine($"{label}: state={stats.State}, captured={stats.CapturedFrames}, processed={stats.ProcessedFrames}, rendered={stats.RenderedFrames}, occupancy={stats.OccupancyFrames}/{stats.CapacityFrames} (max {stats.MaximumOccupancyFrames}), " +
            $"priming silence={stats.PrimingSilenceFrames}, underflows={stats.UnderflowEvents} ({stats.UnderflowSilenceFrames} frames), overflow drops={stats.OverflowDroppedFrames} ({stats.OverflowEvents} events), " +
            $"capture discontinuities={stats.CaptureDiscontinuities}, silent packets={stats.SilentCapturePackets}");
}
