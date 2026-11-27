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
/// </remarks>
internal static class RouteRun
{
    private const int MinimumSeconds = 1;
    private const int MaximumSeconds = 60;
    // Time for priming and stream startup after the stimulus starts; counters from this interval are excluded from acceptance.
    private const int SettleMilliseconds = 500;
    private const int LeadInMilliseconds = 250;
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
        int evidenceIndex = Array.IndexOf(args, "--evidence");
        bool hasEvidence = evidenceIndex >= 4 && evidenceIndex == args.Length - 2;
        var flags = args.Skip(4).Take((hasEvidence ? evidenceIndex : args.Length) - 4).ToArray();
        bool stimulus = flags.Contains("--stimulus"), verifyOutput = flags.Contains("--verify-output");
        if (args.Length < 4 || !int.TryParse(args[3], out int seconds) || seconds is < MinimumSeconds or > MaximumSeconds ||
            flags.Any(option => option is not ("--stimulus" or "--verify-output")) || (verifyOutput && !stimulus) ||
            (hasEvidence && (!verifyOutput || !Directory.Exists(args[evidenceIndex + 1]))))
        {
            Console.Error.WriteLine($"Usage: VirtualAudioProbe route-run <virtual-render-id> <HDA-render-id> <{MinimumSeconds}-{MaximumSeconds} seconds> [--stimulus [--verify-output [--evidence <existing-directory>]]]");
            return 2;
        }
        return await RunAsync(args[1], args[2], seconds, stimulus, verifyOutput, hasEvidence ? Path.GetFullPath(args[evidenceIndex + 1]) : null);
    }

    /// <summary>
    /// Creates the session with laboratory HDA enforcement, runs it for the requested time, and evaluates the steady-state window.
    /// </summary>
    /// <param name="captureId">The verified SmartQuietCinema virtual render endpoint ID.</param>
    /// <param name="playbackId">The HDA render endpoint ID.</param>
    /// <param name="seconds">Steady-state duration after settling.</param>
    /// <param name="stimulus">Whether to render the aperiodic voices into the virtual endpoint.</param>
    /// <param name="verifyOutput">Whether to capture the HDA endpoint loopback during the run.</param>
    /// <param name="evidenceDirectory">An existing directory for new output evidence, or null to report to the console only.</param>
    /// <returns>The acceptance exit code.</returns>
    private static async Task<int> RunAsync(string captureId, string playbackId, int seconds, bool stimulus, bool verifyOutput, string? evidenceDirectory)
    {
        string defaultsBefore = Program.SnapshotDefaultEndpoints();
        await using AudioRouteSession session = WindowsAudioRouteFactory.CreateSession(captureId, playbackId, WindowsRoutePlaybackPolicy.RequireHdaCodec);
        Console.WriteLine($"Route: capture {captureId} -> playback {playbackId}");
        Console.WriteLine($"Format: {AudioStreamFormat.RouteFormat}; FIFO capacity={session.Options.CapacityFrames} frames, prefill={session.Options.PrefillFrames} frames, processing chunk={session.Options.ProcessingChunkFrames} frames");

        using var enumerator = new MMDeviceEnumerator();
        using MMDevice? verificationDevice = verifyOutput ? enumerator.GetDevice(playbackId) : null;
        using MMDevice? stimulusDevice = stimulus ? enumerator.GetDevice(captureId) : null;
        await using WasapiPlayer? player = stimulusDevice is null ? null : new WasapiPlayerBuilder().WithDevice(stimulusDevice).WithSharedMode().WithEventSync().WithLatency(StimulusLatencyMilliseconds).Build();
        player?.Init(new StereoStimulus());
        var auxiliaryFailure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        int stopping = 0;
        if (player is not null) player.PlaybackStopped += (_, args) =>
        {
            if (Volatile.Read(ref stopping) == 0) auxiliaryFailure.TrySetResult(args.Exception ?? new InvalidOperationException("Stimulus stopped early."));
        };

        long origin = Stopwatch.GetTimestamp(), stimulusStart = 0, steadyStart = 0, steadyEnd = 0;
        AudioRouteStatistics start = default, end = default;
        CaptureBuffer? output = null;
        bool completed = false;
        await using (WasapiRecorder? verifier = verificationDevice is null ? null : new WasapiRecorderBuilder().WithDevice(verificationDevice).WithLoopbackCapture().WithSharedMode().WithEventSync().WithBufferLength(VerificationBufferMilliseconds).Build())
        {
            if (verifier is not null)
            {
                var format = verifier.WaveFormat;
                AudioRouteRequirements.EnsureSupportedFormats(AudioStreamFormat.RouteFormat, WasapiStreamFormat.ToRouteFormat(format));
                output = new CaptureBuffer(format, seconds + VerificationMarginSeconds, origin);
                verifier.DataAvailable += output.Append;
                verifier.RecordingStopped += (_, args) =>
                {
                    if (Volatile.Read(ref stopping) == 0) auxiliaryFailure.TrySetResult(args.Exception ?? new InvalidOperationException("HDA loopback stopped early."));
                };
                verifier.StartRecording();
            }
            try
            {
                await session.StartAsync();
                Task terminated = Task.WhenAny(session.Completion, auxiliaryFailure.Task);
                if (!await WaitPhaseAsync(LeadInMilliseconds, terminated)) throw new InvalidOperationException("Route stopped during startup.", session.Fault);
                stimulusStart = Stopwatch.GetTimestamp();
                player?.Play();
                if (!await WaitPhaseAsync(SettleMilliseconds, terminated)) throw new InvalidOperationException("Route or an auxiliary stream stopped during priming.", session.Fault);

                start = session.GetStatistics();
                steadyStart = Stopwatch.GetTimestamp();
                for (int elapsed = 0; elapsed < seconds; elapsed++)
                {
                    if (!await WaitPhaseAsync(ReportIntervalMilliseconds, terminated)) break;
                    Report($"t={elapsed + 1}s", session.GetStatistics());
                    completed = elapsed == seconds - 1 && !terminated.IsCompleted;
                }
                steadyEnd = Stopwatch.GetTimestamp();
                end = session.GetStatistics();
            }
            finally
            {
                Interlocked.Exchange(ref stopping, 1);
                try { await session.StopAsync(); }
                finally { player?.Stop(); }
            }
        }
        Console.WriteLine($"RouteTiming: frequency_hz={Stopwatch.Frequency}, steady_start_ticks={steadyStart}, steady_end_ticks={steadyEnd}");
        string defaultsAfter = Program.SnapshotDefaultEndpoints();

        Report("final", session.GetStatistics());
        long captured = end.CapturedFrames - start.CapturedFrames;
        long rendered = end.RenderedFrames - start.RenderedFrames;
        long underflows = end.UnderflowEvents - start.UnderflowEvents;
        long reprime = end.PrimingSilenceFrames - start.PrimingSilenceFrames;
        long overflowDrops = end.OverflowDroppedFrames - start.OverflowDroppedFrames;
        long discontinuities = end.CaptureDiscontinuities - start.CaptureDiscontinuities;
        long timestampErrors = end.CaptureTimestampErrors - start.CaptureTimestampErrors;
        Console.WriteLine($"Startup priming silence={start.PrimingSilenceFrames}; steady: captured={captured}, rendered={rendered}, underflow events={underflows}, re-prime silence={reprime}, overflow drops={overflowDrops}, capture discontinuities={discontinuities}, timestamp errors={timestampErrors}");
        Console.WriteLine("Rendered frames were submitted to the WASAPI playback API; submission is not proof of audible presentation.");

        int sampleRate = AudioStreamFormat.RouteFormat.SampleRate;
        double expectedFrames = (steadyEnd - steadyStart) * (double)sampleRate / Stopwatch.Frequency;
        bool outputPassed = output is null || VerifyOutput(output, steadyStart - origin, steadyEnd - origin, expectedFrames, (int)((steadyStart - stimulusStart) * (double)sampleRate / Stopwatch.Frequency), seconds, evidenceDirectory);

        bool defaultsUnchanged = string.Equals(defaultsBefore, defaultsAfter, StringComparison.Ordinal);
        Console.WriteLine(defaultsUnchanged ? "Default render roles unchanged." : $"Default render roles changed.\nBefore:\n{defaultsBefore}\nAfter:\n{defaultsAfter}");
        if (session.Fault is not null) Console.WriteLine($"Session fault (0x{session.Fault.HResult:X8}): {session.Fault.Message}");
        if (auxiliaryFailure.Task.IsCompletedSuccessfully) Console.WriteLine($"Auxiliary stream failure: {auxiliaryFailure.Task.Result}");

        bool passed = completed && session.Fault is null && !auxiliaryFailure.Task.IsCompleted && HasExpectedFrames(captured, expectedFrames) && HasExpectedFrames(rendered, expectedFrames) &&
            underflows == 0 && reprime == 0 && overflowDrops == 0 && discontinuities == 0 && timestampErrors == 0 && outputPassed && defaultsUnchanged;
        Console.WriteLine(passed ? (verifyOutput ? "PASS: route transport and HDA DSP-reference content." : "PASS: route transport only. HDA content was not verified.") : "FAIL: see route counters, output verification, and session state.");
        return passed ? 0 : 1;
    }

    /// <summary>Waits for a timed phase and returns false if any stream has already ended.</summary>
    private static async Task<bool> WaitPhaseAsync(int milliseconds, Task terminated)
    {
        Task delay = Task.Delay(milliseconds);
        return await Task.WhenAny(delay, terminated) == delay && !terminated.IsCompleted;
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
