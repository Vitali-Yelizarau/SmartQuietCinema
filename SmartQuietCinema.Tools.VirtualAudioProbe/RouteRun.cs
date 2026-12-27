using System.Collections.Concurrent;
using System.Diagnostics;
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
/// With <c>--stimulus</c> it renders an interleaved aperiodic signal into the virtual endpoint. With <c>--verify-output</c>
/// it captures HDA loopback and compares both channels with processed reference content in the steady window.
/// With <c>--render-warmup-ms</c> the playback stream renders silence for that time before the unchanged startup sequence.
/// </remarks>
internal static class RouteRun
{
    private const int ReportIntervalMilliseconds = 1000;
    private const int StimulusLatencyMilliseconds = 200;
    private const int VerificationBufferMilliseconds = 100;
    // Extra verification storage beyond the run length for startup and shutdown.
    private const int VerificationMarginSeconds = 3;
    private const double FrameRateTolerance = 0.05;

    /// <summary>Parses the route-run options and runs the route.</summary>
    /// <param name="args">The complete command line starting with <c>route-run</c>.</param>
    /// <returns>Zero when acceptance passed, one when it failed, or two for incorrect usage.</returns>
    internal static async Task<int> RunAsync(string[] args)
    {
        if (RouteRunOptions.Parse(args) is RouteRunOptions options) return await RunAsync(options);
        Console.Error.WriteLine(RouteRunOptions.Usage);
        return 2;
    }

    /// <summary>
    /// Creates the session with laboratory HDA enforcement, runs it for the requested time, and evaluates the steady-state window.
    /// </summary>
    /// <param name="options">The validated endpoints, duration, and diagnostic options.</param>
    /// <returns>The acceptance exit code; telemetry never changes it.</returns>
    /// <exception cref="Exception">Rethrows the original route failure with its stack trace after all cleanup steps; cleanup failures are reported separately.</exception>
    private static async Task<int> RunAsync(RouteRunOptions options)
    {
        (string captureId, string playbackId, int seconds, bool stimulus, bool verifyOutput, bool recordTelemetry, int warmupMilliseconds, string? evidenceDirectory) = options;
        string defaultsBefore = Program.SnapshotDefaultEndpoints();
        var telemetry = recordTelemetry ? new AudioRouteTelemetry() : null;
        AudioRouteSession session;
        try
        {
            session = WindowsAudioRouteFactory.CreateSession(captureId, playbackId, WindowsRoutePlaybackPolicy.RequireHdaCodec, telemetry: telemetry);
        }
        catch when (telemetry is not null)
        {
            Console.WriteLine("RouteTelemetry: not exported; the route session could not be created, so no stream recorded.");
            throw;
        }
        Console.WriteLine($"Route: capture {captureId} -> playback {playbackId}");
        Console.WriteLine($"Format: {AudioStreamFormat.RouteFormat}; FIFO capacity={session.Options.CapacityFrames} frames, prefill={session.Options.PrefillFrames} frames, processing chunk={session.Options.ProcessingChunkFrames} frames");

        long origin = Stopwatch.GetTimestamp(), stimulusStart = 0, steadyStart = 0, steadyEnd = 0;
        AudioRouteStatistics warmup = default, start = default, end = default;
        CaptureBuffer? output = null;
        bool completed = false;
        // The first auxiliary failure ends the run; every failure reported before the requested stop is kept for the report.
        var auxiliaryFailure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var auxiliaryFailures = new ConcurrentQueue<(string Worker, Exception Failure)>();
        int stopping = 0;
        void OnAuxiliaryStopped(string worker, Exception? exception)
        {
            if (Volatile.Read(ref stopping) != 0) return;
            Exception failure = exception ?? new InvalidOperationException($"The {worker} stopped early.");
            auxiliaryFailures.Enqueue((worker, failure));
            auxiliaryFailure.TrySetResult(failure);
        }
        var cleanup = new RouteCleanup(Console.Out);
        MMDeviceEnumerator? enumerator = null;
        MMDevice? verificationDevice = null, stimulusDevice = null;
        WasapiPlayer? player = null;
        WasapiRecorder? verifier = null;
        try
        {
            enumerator = new MMDeviceEnumerator();
            verificationDevice = verifyOutput ? enumerator.GetDevice(playbackId) : null;
            stimulusDevice = stimulus ? enumerator.GetDevice(captureId) : null;
            player = stimulusDevice is null ? null : new WasapiPlayerBuilder().WithDevice(stimulusDevice).WithSharedMode().WithEventSync().WithLatency(StimulusLatencyMilliseconds).Build();
            player?.Init(new StereoStimulus());
            if (player is not null) player.PlaybackStopped += (_, args) => OnAuxiliaryStopped("stimulus", args.Exception);
            verifier = verificationDevice is null ? null : new WasapiRecorderBuilder().WithDevice(verificationDevice).WithLoopbackCapture().WithSharedMode().WithEventSync().WithBufferLength(VerificationBufferMilliseconds).Build();
            if (verifier is not null)
            {
                var format = verifier.WaveFormat;
                AudioRouteRequirements.EnsureSupportedFormats(AudioStreamFormat.RouteFormat, WasapiStreamFormat.ToRouteFormat(format));
                // The loopback also records the warm-up, so its storage grows by the warm-up length.
                int warmupSeconds = (int)Math.Ceiling(TimeSpan.FromMilliseconds(warmupMilliseconds).TotalSeconds);
                output = new CaptureBuffer(format, seconds + VerificationMarginSeconds + warmupSeconds, origin);
                verifier.DataAvailable += output.Append;
                verifier.RecordingStopped += (_, args) => OnAuxiliaryStopped("HDA loopback", args.Exception);
                verifier.StartRecording();
            }

            (stimulusStart, warmup) = await RouteStartup.RunAsync(session, warmupMilliseconds, () => player?.Play(), auxiliaryFailure.Task, Console.Out);
            Task terminated = Task.WhenAny(session.Completion, auxiliaryFailure.Task);

            start = session.GetStatistics();
            steadyStart = Stopwatch.GetTimestamp();
            for (int elapsed = 0; elapsed < seconds; elapsed++)
            {
                if (!await RouteStartup.WaitPhaseAsync(ReportIntervalMilliseconds, terminated)) break;
                Report($"t={elapsed + 1}s", session.GetStatistics());
                completed = elapsed == seconds - 1 && !terminated.IsCompleted;
            }
            steadyEnd = Stopwatch.GetTimestamp();
            end = session.GetStatistics();
        }
        catch (Exception exception)
        {
            cleanup.Fail(exception);
        }

        // Cleanup runs on every path in dependency order. Each step is attempted even if an earlier one failed, and no cleanup or
        // telemetry failure replaces the original route failure, which is rethrown with its stack trace afterwards.
        Interlocked.Exchange(ref stopping, 1);
        await cleanup.RunAsync("route stop", session.StopAsync);
        cleanup.Run("stimulus stop", () => player?.Stop());
        if (verifier is not null) await cleanup.RunAsync("HDA loopback disposal", () => verifier.DisposeAsync().AsTask());
        if (player is not null) await cleanup.RunAsync("stimulus disposal", () => player.DisposeAsync().AsTask());
        cleanup.Run("stimulus device release", () => stimulusDevice?.Dispose());
        cleanup.Run("HDA device release", () => verificationDevice?.Dispose());
        cleanup.Run("device enumerator release", () => enumerator?.Dispose());
        Console.WriteLine($"RouteTiming: frequency_hz={Stopwatch.Frequency}, steady_start_ticks={steadyStart}, steady_end_ticks={steadyEnd}");
        if (telemetry is not null) cleanup.Run("telemetry export", () => ExportTelemetry(session, evidenceDirectory!, steadyStart, steadyEnd));
        foreach ((string worker, Exception failure) in auxiliaryFailures) cleanup.ReportAuxiliary(worker, failure);
        await cleanup.RunAsync("route session disposal", () => session.DisposeAsync().AsTask());
        cleanup.ThrowIfFailed();

        string defaultsAfter = Program.SnapshotDefaultEndpoints();

        Report("final", session.GetStatistics());
        long captured = end.CapturedFrames - start.CapturedFrames;
        long rendered = end.RenderedFrames - start.RenderedFrames;
        long underflows = end.UnderflowEvents - start.UnderflowEvents;
        long reprime = end.PrimingSilenceFrames - start.PrimingSilenceFrames;
        long overflowDrops = end.OverflowDroppedFrames - start.OverflowDroppedFrames;
        long discontinuities = end.CaptureDiscontinuities - start.CaptureDiscontinuities;
        long timestampErrors = end.CaptureTimestampErrors - start.CaptureTimestampErrors;
        if (warmupMilliseconds > 0) Console.WriteLine(RouteStartup.FormatStartup(warmup, start));
        Console.WriteLine($"Startup priming silence={start.PrimingSilenceFrames - warmup.PrimingSilenceFrames}; steady: captured={captured}, rendered={rendered}, underflow events={underflows}, re-prime silence={reprime}, overflow drops={overflowDrops}, capture discontinuities={discontinuities}, timestamp errors={timestampErrors}");
        Console.WriteLine("Rendered frames were submitted to the WASAPI playback API; submission is not proof of audible presentation.");

        int sampleRate = AudioStreamFormat.RouteFormat.SampleRate;
        double expectedFrames = (steadyEnd - steadyStart) * (double)sampleRate / Stopwatch.Frequency;
        bool outputPassed = output is null || VerifyOutput(output, steadyStart - origin, steadyEnd - origin, expectedFrames, (int)((steadyStart - stimulusStart) * (double)sampleRate / Stopwatch.Frequency), seconds, evidenceDirectory);

        bool defaultsUnchanged = string.Equals(defaultsBefore, defaultsAfter, StringComparison.Ordinal);
        Console.WriteLine(defaultsUnchanged ? "Default render roles unchanged." : $"Default render roles changed.\nBefore:\n{defaultsBefore}\nAfter:\n{defaultsAfter}");
        if (session.Fault is not null) Console.WriteLine($"Session fault (0x{session.Fault.HResult:X8}): {session.Fault.Message}");

        bool passed = completed && session.Fault is null && !auxiliaryFailure.Task.IsCompleted && HasExpectedFrames(captured, expectedFrames) && HasExpectedFrames(rendered, expectedFrames) &&
            underflows == 0 && reprime == 0 && overflowDrops == 0 && discontinuities == 0 && timestampErrors == 0 && outputPassed && defaultsUnchanged;
        Console.WriteLine(passed ? (verifyOutput ? "PASS: route transport and HDA DSP-reference content." : "PASS: route transport only. HDA content was not verified.") : "FAIL: see route counters, output verification, and session state.");
        return passed ? 0 : 1;
    }

    /// <summary>
    /// Exports telemetry only when the session confirms that no writer can still record, and reports every outcome on the console.
    /// Export failures are reported, never thrown, so they cannot hide the route result or the original route exception.
    /// </summary>
    /// <param name="session">The stopped (or never started) route session.</param>
    /// <param name="directory">Existing evidence directory.</param>
    /// <param name="steadyStart">Steady window start ticks, or zero when the window was not reached.</param>
    /// <param name="steadyEnd">Steady window end ticks, or zero when the window was not reached.</param>
    private static void ExportTelemetry(AudioRouteSession session, string directory, long steadyStart, long steadyEnd)
    {
        AudioRouteTelemetrySnapshot? snapshot;
        try
        {
            snapshot = session.ExportTelemetry();
        }
        catch (InvalidOperationException exception)
        {
            Console.WriteLine($"RouteTelemetry: not exported; a consistent snapshot cannot be obtained. {exception.Message}");
            return;
        }
        try
        {
            if (snapshot is not null) RouteTelemetryExport.Write(snapshot, directory, steadyStart, steadyEnd);
        }
        catch (Exception exception)
        {
            Console.WriteLine($"RouteTelemetry: export failed (0x{exception.HResult:X8}): {exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>Rejects captures that are too short or too long for the measured steady interval.</summary>
    private static bool HasExpectedFrames(long frames, double expectedFrames) => expectedFrames > 0 && Math.Abs(frames - expectedFrames) <= expectedFrames * FrameRateTolerance;

    /// <summary>Checks continuity and independently matches HDA content after the recorder has been joined.</summary>
    private static bool VerifyOutput(CaptureBuffer output, long firstTick, long lastTick, double expectedFrames, int expectedSourceFrame, int seconds, string? directory)
    {
        if (directory is not null)
        {
            output.WriteWave(Path.Combine(directory, "hda.wav"));
            using var packets = new StreamWriter(new FileStream(Path.Combine(directory, "hda-packets.csv"), FileMode.CreateNew));
            output.Continuity.WriteCsv(packets);
        }
        float[] samples = output.Decode(out int invalidSamples);
        int start = 0, first = -1, last = 0, errors = 0;
        foreach (var packet in output.Continuity.Trace)
        {
            if (packet.Frames == 0) continue;
            if (packet.ArrivalTicks >= firstTick && packet.ArrivalTicks < lastTick)
            {
                if (first < 0) first = start;
                last = start + packet.Frames;
                if ((packet.Flags & (PacketContinuity.DataDiscontinuity | PacketContinuity.TimestampError)) != 0 || packet.Delta is Int128 delta && delta != 0 ||
                    packet.QpcDelta is Int128 qpcDelta && qpcDelta <= 0) errors++;
            }
            start += packet.Frames;
        }
        int frames = first < 0 ? 0 : last - first;
        int channels = AudioStreamFormat.RouteFormat.Channels;
        int rate = AudioStreamFormat.RouteFormat.SampleRate;
        Console.WriteLine($"HDA steady: frames={frames}, packet errors={errors}; full capture frames={output.Frames}, invalid samples={invalidSamples}, overflow={output.Overflow}");
        if (!HasExpectedFrames(frames, expectedFrames) || errors != 0 || invalidSamples != 0 || output.InvalidPacket || output.Overflow || output.Continuity.TraceOverflow || last > samples.Length / channels) return false;
        float[][] reference = RouteContent.BuildReference(checked((seconds + VerificationMarginSeconds) * rate), out int latencyFrames);
        using var report = directory is null ? null : new StreamWriter(new FileStream(Path.Combine(directory, "hda-content.csv"), FileMode.CreateNew));
        return RouteContent.Verify(samples.AsSpan(first * channels, frames * channels), reference, latencyFrames, expectedSourceFrame, report ?? Console.Out);
    }

    /// <summary>Feeds both reference channels on the same live render timeline.</summary>
    private sealed class StereoStimulus : WaveProvider32
    {
        private long _sample;

        /// <summary>Uses the fixed laboratory route format.</summary>
        public StereoStimulus() : base(AudioStreamFormat.RouteFormat.SampleRate, AudioStreamFormat.RouteFormat.Channels) { }

        /// <summary>Fills the entire render lease with the next samples of the deterministic stimulus.</summary>
        public override int Read(Span<float> buffer)
        {
            RouteContent.FillStimulus(buffer, _sample, WaveFormat.SampleRate);
            _sample += buffer.Length;
            return buffer.Length;
        }
    }

    /// <summary>Prints one line of routing counters from the main thread, never from an audio callback.</summary>
    /// <param name="label">The report label.</param>
    /// <param name="stats">The counters.</param>
    private static void Report(string label, AudioRouteStatistics stats)
        => Console.WriteLine($"{label}: state={stats.State}, captured={stats.CapturedFrames}, processed={stats.ProcessedFrames}, rendered={stats.RenderedFrames}, occupancy={stats.OccupancyFrames}/{stats.CapacityFrames} (max {stats.MaximumOccupancyFrames}), " +
            $"priming silence={stats.PrimingSilenceFrames}, underflows={stats.UnderflowEvents} ({stats.UnderflowSilenceFrames} frames), overflow drops={stats.OverflowDroppedFrames} ({stats.OverflowEvents} events), " +
            $"capture discontinuities={stats.CaptureDiscontinuities}, timestamp errors={stats.CaptureTimestampErrors}, silent packets={stats.SilentCapturePackets}");
}
