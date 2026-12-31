using SmartQuietCinema.Core.DSP;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Exercises the platform-independent capture → DSP → FIFO → playback session with deterministic test streams.
/// None of these tests opens an audio device or requires the experimental driver.
/// </summary>
public sealed class AudioRouteSessionTests
{
    private const int Stereo = 2;
    // Small sizes make priming, wraparound, chunk splitting, and overflow reachable with a few packets.
    private static readonly AudioRouteBufferOptions SmallOptions = new(CapacityFrames: 32, PrefillFrames: 8, ProcessingChunkFrames: 5);

    /// <summary>
    /// Pushes numbered frames in irregular packet sizes (including packets longer than the processing chunk) and pulls in other
    /// sizes. After priming, playback must contain every processed frame exactly once, in order, with channels intact.
    /// Prevents reordering, chunk-boundary errors, and a pipeline that bypasses the processor.
    /// </summary>
    [Fact]
    public async Task DeliversProcessedFramesInOrderAcrossVariableBlockSizes()
    {
        var (session, capture, playback, processor) = Create();
        await session.StartAsync();
        int[] pushSizes = [3, 12, 1, 7, 9];
        int[] pullSizes = [4, 2, 6, 5];
        var received = new List<float>();
        int pushed = 0;
        for (int step = 0; step < 60; step++)
        {
            int frames = pushSizes[step % pushSizes.Length];
            if (session.GetStatistics().OccupancyFrames + frames <= SmallOptions.CapacityFrames)
            {
                capture.Push(InterleavedFrameFifoTests.Frames(pushed, frames));
                pushed += frames;
            }
            received.AddRange(playback.Pull(pullSizes[step % pullSizes.Length]));
        }

        float[] audio = received.SkipWhile(sample => sample == 0f).ToArray();
        Assert.True(audio.Length > 100);
        for (int frame = 1; frame < audio.Length / Stereo; frame++)
        {
            // Frame 0 is (0, -0.5) doubled to (0, -1), so the leading-silence skip starts at its right sample; realign from frame 1.
            int index = frame * Stereo - 1;
            Assert.Equal(2 * InterleavedFrameFifoTests.Left(frame), audio[index]);
            Assert.Equal(2 * InterleavedFrameFifoTests.Right(frame), audio[index + 1]);
        }
        AudioRouteStatistics stats = session.GetStatistics();
        Assert.Equal(pushed, stats.CapturedFrames);
        Assert.Equal(pushed, processor.Frames);
        Assert.Equal(stats.ProcessedFrames, stats.EnqueuedFrames + stats.OverflowDroppedFrames);
        Assert.Equal(0, stats.OverflowDroppedFrames);
        await session.DisposeAsync();
    }

    /// <summary>
    /// Playback submits silence until the prefill level is reached and only then releases audio, so startup latency equals the
    /// configured prefill. Prevents audible single-packet bursts at startup.
    /// </summary>
    [Fact]
    public async Task SubmitsSilenceUntilPrefillLevel()
    {
        var (session, capture, playback, _) = Create();
        await session.StartAsync();
        capture.Push(InterleavedFrameFifoTests.Frames(1, SmallOptions.PrefillFrames - 1));
        Assert.All(playback.Pull(4), sample => Assert.Equal(0f, sample));
        Assert.Equal(4, session.GetStatistics().PrimingSilenceFrames);

        capture.Push(InterleavedFrameFifoTests.Frames(SmallOptions.PrefillFrames, 1));
        float[] first = playback.Pull(1);
        Assert.Equal(2 * InterleavedFrameFifoTests.Left(1), first[0]);
        Assert.Equal(0, session.GetStatistics().UnderflowEvents);
        await session.DisposeAsync();
    }

    /// <summary>
    /// When a playback buffer needs more frames than are buffered, the available frames are followed by silence, the underflow
    /// is counted, and playback re-primes before releasing audio again. Prevents uncounted gaps and stale-sentinel output.
    /// </summary>
    [Fact]
    public async Task UnderflowFillsSilenceCountsAndRestartsPriming()
    {
        var (session, capture, playback, _) = Create();
        await session.StartAsync();
        capture.Push(InterleavedFrameFifoTests.Frames(1, SmallOptions.PrefillFrames));
        float[] buffer = playback.Pull(SmallOptions.PrefillFrames + 3);
        Assert.Equal(2 * InterleavedFrameFifoTests.Left(SmallOptions.PrefillFrames), buffer[(SmallOptions.PrefillFrames - 1) * Stereo]);
        Assert.All(buffer[(SmallOptions.PrefillFrames * Stereo)..], sample => Assert.Equal(0f, sample));

        capture.Push(InterleavedFrameFifoTests.Frames(100, 2));
        Assert.All(playback.Pull(2), sample => Assert.Equal(0f, sample));
        AudioRouteStatistics stats = session.GetStatistics();
        Assert.Equal(1, stats.UnderflowEvents);
        Assert.Equal(3, stats.UnderflowSilenceFrames);
        Assert.Equal(2, stats.PrimingSilenceFrames);
        await session.DisposeAsync();
    }

    /// <summary>
    /// Capture that outpaces playback fills the FIFO; later frames are dropped and counted as one overflow episode, while the
    /// buffered frames stay intact and in order. Prevents unbounded growth and silent data loss.
    /// </summary>
    [Fact]
    public async Task OverflowDropsNewFramesAndCountsOneEpisode()
    {
        var (session, capture, playback, _) = Create();
        await session.StartAsync();
        for (int packet = 0; packet < 5; packet++) capture.Push(InterleavedFrameFifoTests.Frames(1 + packet * 10, 10));
        AudioRouteStatistics stats = session.GetStatistics();
        Assert.Equal(SmallOptions.CapacityFrames, stats.OccupancyFrames);
        Assert.Equal(50 - SmallOptions.CapacityFrames, stats.OverflowDroppedFrames);
        Assert.Equal(1, stats.OverflowEvents);
        Assert.Equal(SmallOptions.CapacityFrames, stats.MaximumOccupancyFrames);

        float[] buffer = playback.Pull(SmallOptions.CapacityFrames);
        for (int frame = 0; frame < SmallOptions.CapacityFrames; frame++) Assert.Equal(2 * InterleavedFrameFifoTests.Left(1 + frame), buffer[frame * Stereo]);
        capture.Push(InterleavedFrameFifoTests.Frames(200, SmallOptions.CapacityFrames + 1));
        Assert.Equal(2, session.GetStatistics().OverflowEvents);
        await session.DisposeAsync();
    }

    /// <summary>
    /// Silent, discontinuity, and timestamp error flags are counted separately. Prevents forwarding garbage from silent packets
    /// and concealing capture faults in transport acceptance.
    /// </summary>
    [Fact]
    public async Task CountsCaptureFlagsAndZeroesSilentPackets()
    {
        var (session, capture, playback, _) = Create();
        await session.StartAsync();
        capture.Push(InterleavedFrameFifoTests.Frames(1, SmallOptions.PrefillFrames), AudioCaptureFlags.Silent | AudioCaptureFlags.Discontinuity | AudioCaptureFlags.TimestampError);
        Assert.All(playback.Pull(SmallOptions.PrefillFrames), sample => Assert.Equal(0f, sample));
        AudioRouteStatistics stats = session.GetStatistics();
        Assert.Equal(1, stats.CaptureDiscontinuities);
        Assert.Equal(1, stats.CaptureTimestampErrors);
        Assert.Equal(1, stats.SilentCapturePackets);
        Assert.Equal(SmallOptions.PrefillFrames, stats.RenderedFrames);
        await session.DisposeAsync();
    }

    /// <summary>
    /// Simulates 60 s of independent capture and playback clocks with a 2000 ppm mismatch in each direction, using 10 ms packets
    /// and buffers and the default FIFO sizes. A faster capture clock must produce counted overflow drops and a faster playback
    /// clock counted underflows; occupancy must stay within capacity and every frame must be accounted for. Documents that the
    /// FIFO bounds drift effects but does not correct them.
    /// </summary>
    [Theory]
    [InlineData(2000.0, true)]
    [InlineData(-2000.0, false)]
    public async Task IndependentClocksDriftIntoCountedOverflowOrUnderflow(double captureClockPpm, bool expectOverflow)
    {
        const int SampleRate = 48000;
        const int PeriodFrames = 480;
        const int Periods = 6000;
        const double PartsPerMillion = 1_000_000.0;
        AudioRouteBufferOptions options = AudioRouteBufferOptions.ForSampleRate(SampleRate);
        var capture = new ManualCapture();
        var playback = new ManualPlayback();
        await using var session = new AudioRouteSession(capture, playback, new DoublingProcessor(), options);
        await session.StartAsync();

        double captureAccumulator = 0;
        long pulledFrames = 0;
        int maximumOccupancy = 0;
        for (int period = 0; period < Periods; period++)
        {
            captureAccumulator += PeriodFrames * (1 + captureClockPpm / PartsPerMillion);
            int frames = (int)captureAccumulator;
            captureAccumulator -= frames;
            capture.Push(new float[frames * Stereo]);
            playback.Pull(PeriodFrames);
            pulledFrames += PeriodFrames;
            maximumOccupancy = Math.Max(maximumOccupancy, session.GetStatistics().OccupancyFrames);
        }

        AudioRouteStatistics stats = session.GetStatistics();
        Assert.True(maximumOccupancy <= options.CapacityFrames);
        Assert.Equal(stats.ProcessedFrames, stats.EnqueuedFrames + stats.OverflowDroppedFrames);
        Assert.Equal(pulledFrames, stats.RenderedFrames + stats.PrimingSilenceFrames + stats.UnderflowSilenceFrames);
        Assert.Equal(stats.EnqueuedFrames, stats.RenderedFrames + stats.OccupancyFrames);
        if (expectOverflow)
        {
            Assert.True(stats.OverflowDroppedFrames > 0);
            Assert.Equal(0, stats.UnderflowEvents);
        }
        else
        {
            Assert.True(stats.UnderflowEvents > 0);
            Assert.Equal(0, stats.OverflowDroppedFrames);
        }
    }

    /// <summary>
    /// If capture fails to start after playback started, playback is stopped, the original exception propagates, the session is
    /// faulted, and Completion reports the failure. Prevents an orphaned playback stream after partial initialization.
    /// </summary>
    [Fact]
    public async Task CaptureStartFailureStopsPlaybackAndFaults()
    {
        var failure = new InvalidOperationException("capture start");
        var capture = new ManualCapture { StartException = failure };
        var playback = new ManualPlayback();
        var session = new AudioRouteSession(capture, playback, new DoublingProcessor(), SmallOptions);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => session.StartAsync()));
        Assert.Equal(1, playback.StopCalls);
        Assert.Equal(AudioRouteState.Faulted, session.State);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => session.Completion));
        await session.DisposeAsync();
        Assert.True(capture.Disposed && playback.Disposed);
    }

    /// <summary>A playback start exception stops the attempted playback and never opens capture, preventing leaks after partial startup.</summary>
    [Fact]
    public async Task PlaybackStartFailureNeverStartsCapture()
    {
        var capture = new ManualCapture();
        var playback = new ManualPlayback { StartException = new IOException("playback start") };
        await using var session = new AudioRouteSession(capture, playback, new DoublingProcessor(), SmallOptions);
        await Assert.ThrowsAsync<IOException>(() => session.StartAsync());
        Assert.False(capture.Started);
        Assert.Equal(1, playback.StopCalls);
        Assert.Equal(AudioRouteState.Faulted, session.State);
    }

    /// <summary>A playback error reported during Start aborts startup, preventing an orphaned capture on an already faulted route.</summary>
    [Fact]
    public async Task PlaybackCallbackFailureDuringStartStopsAttemptedPlayback()
    {
        var failure = new IOException("playback callback");
        var capture = new ManualCapture();
        var playback = new ManualPlayback { FailureDuringStart = failure };
        await using var session = new AudioRouteSession(capture, playback, new DoublingProcessor(), SmallOptions);
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => session.StartAsync()));
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => session.Completion));
        Assert.False(capture.Started);
        Assert.Equal(1, playback.StopCalls);
    }

    /// <summary>
    /// Cancellation requested while starting stops the already started playback, leaves the session stopped, and completes
    /// Completion as canceled rather than faulted. A token canceled before start opens no stream.
    /// </summary>
    [Fact]
    public async Task CancellationDuringStartStopsStartedStreams()
    {
        using var cancellation = new CancellationTokenSource();
        var capture = new ManualCapture();
        var playback = new ManualPlayback { OnStart = cancellation.Cancel };
        await using var session = new AudioRouteSession(capture, playback, new DoublingProcessor(), SmallOptions);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.StartAsync(cancellation.Token));
        Assert.Equal(1, playback.StopCalls);
        Assert.False(capture.Started);
        Assert.Equal(AudioRouteState.Stopped, session.State);
        Assert.True(session.Completion.IsCanceled);

        var (other, otherCapture, otherPlayback, _) = Create();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => other.StartAsync(cancellation.Token));
        Assert.False(otherCapture.Started || otherPlayback.Started);
        await other.DisposeAsync();
    }

    /// <summary>
    /// A capture stream or an application playback stream outside the route format is rejected before any stream starts.
    /// Prevents a relaxed output mix format from relaxing the internal 48 kHz stereo float32 format.
    /// </summary>
    [Theory]
    [InlineData(44100, 2, true, true)]
    [InlineData(48000, 6, true, true)]
    [InlineData(48000, 2, false, true)]
    [InlineData(44100, 2, true, false)]
    [InlineData(96000, 2, true, false)]
    [InlineData(48000, 6, true, false)]
    [InlineData(48000, 2, false, false)]
    public async Task RejectsUnsupportedFormatsBeforeStarting(int sampleRate, int channels, bool isFloat, bool onCapture)
    {
        var format = new AudioStreamFormat(sampleRate, channels, 32, 32, channels * sizeof(float), isFloat, channels == 2 ? AudioStreamFormat.FrontLeftRightMask : 0x3Fu);
        var capture = new ManualCapture(onCapture ? format : null);
        var playback = new ManualPlayback(onCapture ? null : format);
        await using var session = new AudioRouteSession(capture, playback, new DoublingProcessor(), SmallOptions);
        await Assert.ThrowsAsync<NotSupportedException>(() => session.StartAsync());
        Assert.False(capture.Started || playback.Started);
    }

    /// <summary>Identical endpoint IDs, compared case-insensitively, and empty IDs are rejected as a feedback route.</summary>
    [Theory]
    [InlineData("{0.0.0.00000000}.{abc}", "{0.0.0.00000000}.{ABC}")]
    [InlineData("", "endpoint")]
    [InlineData("endpoint", " ")]
    public void RejectsIdenticalOrEmptyEndpointIds(string capture, string playback) => Assert.ThrowsAny<ArgumentException>(() => AudioRouteRequirements.ValidateEndpointPair(capture, playback));

    /// <summary>
    /// A device-loss failure reported by playback stops both streams, faults the session with that exception, and stops
    /// accepting audio. Prevents a capture stream from continuing after its output device disappeared.
    /// </summary>
    [Fact]
    public async Task DeviceLossFaultsSessionAndStopsBothStreams()
    {
        var (session, capture, playback, _) = Create();
        await session.StartAsync();
        var lost = new IOException("device invalidated");
        playback.Fail(lost);
        Assert.Same(lost, await Assert.ThrowsAsync<IOException>(() => session.Completion.WaitAsync(TimeSpan.FromSeconds(10))));
        Assert.Equal(AudioRouteState.Faulted, session.State);
        Assert.Same(lost, session.Fault);
        Assert.Equal(1, capture.StopCalls);
        Assert.Equal(1, playback.StopCalls);
        await session.StopAsync();
        await session.DisposeAsync();
    }

    /// <summary>An exception thrown by the processor in the capture callback faults the session instead of being swallowed.</summary>
    [Fact]
    public async Task ProcessorExceptionFaultsSession()
    {
        var capture = new ManualCapture();
        var processor = new DoublingProcessor { DuringProcess = () => throw new InvalidDataException("dsp") };
        await using var session = new AudioRouteSession(capture, new ManualPlayback(), processor, SmallOptions);
        await session.StartAsync();
        capture.Push(new float[4]);
        await Assert.ThrowsAsync<InvalidDataException>(() => session.Completion.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(AudioRouteState.Faulted, session.State);
    }

    /// <summary>
    /// Calling a lifecycle method from inside an audio callback is rejected, because stopping waits for callbacks to end and
    /// would deadlock. The rejection itself faults the session through the callback's failure path.
    /// </summary>
    [Fact]
    public async Task LifecycleCallsFromCallbacksAreRejected()
    {
        var capture = new ManualCapture();
        var processor = new DoublingProcessor();
        await using var session = new AudioRouteSession(capture, new ManualPlayback(), processor, SmallOptions);
        Exception? observed = null;
        processor.DuringProcess = () =>
        {
            try { session.StopAsync(); }
            catch (Exception exception) { observed = exception; throw; }
        };
        await session.StartAsync();
        capture.Push(new float[4]);
        Assert.IsType<InvalidOperationException>(observed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.Completion.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    /// <summary>
    /// Normal stop completes successfully, is idempotent, disposal releases both streams, and a disposed session cannot be
    /// restarted. Prevents leaked native resources and double stops.
    /// </summary>
    [Fact]
    public async Task StopAndDisposeAreIdempotentAndReleaseStreams()
    {
        var (session, capture, playback, _) = Create();
        await session.StartAsync();
        await session.StopAsync();
        await session.StopAsync();
        Assert.Equal(AudioRouteState.Stopped, session.State);
        await session.Completion;
        Assert.Equal(1, capture.StopCalls);
        await session.DisposeAsync();
        await session.DisposeAsync();
        Assert.Equal(AudioRouteState.Disposed, session.State);
        Assert.True(capture.Disposed && playback.Disposed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.StartAsync());
    }

    /// <summary>A session can be started only once; repeated routing must create a new session.</summary>
    [Fact]
    public async Task SecondStartOnSameSessionIsRejected()
    {
        var (session, _, _, _) = Create();
        await session.StartAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.StartAsync());
        await session.DisposeAsync();
    }

    /// <summary>
    /// Audio left in a stopped session's FIFO must not appear in the next session, which starts primed from empty.
    /// Prevents stale audio after stop/start cycles.
    /// </summary>
    [Fact]
    public async Task RepeatedSessionsDoNotReplayStaleAudio()
    {
        for (int cycle = 0; cycle < 3; cycle++)
        {
            var (session, capture, playback, _) = Create();
            await session.StartAsync();
            Assert.All(playback.Pull(4), sample => Assert.Equal(0f, sample));
            float marker = 1000 * (cycle + 1);
            capture.Push(Enumerable.Repeat(marker, SmallOptions.PrefillFrames * 2 * Stereo).ToArray());
            Assert.All(playback.Pull(SmallOptions.PrefillFrames), sample => Assert.Equal(2 * marker, sample));
            await session.DisposeAsync();
        }
    }

    /// <summary>
    /// With telemetry enabled, concurrent capture and playback threads record into one recorder. After stop, the export is complete,
    /// timestamps are ordered, and the recorded FIFO writes and reads add up exactly to the session counters. Prevents lost or
    /// corrupted records from concurrent audio workers.
    /// </summary>
    [Fact]
    public async Task ConcurrentWorkersRecordConsistentTelemetry()
    {
        var telemetry = new AudioRouteTelemetry();
        var capture = new ThreadedCapture();
        var playback = new ThreadedPlayback();
        await using var session = new AudioRouteSession(capture, playback, new DoublingProcessor(), new AudioRouteBufferOptions(256, 32, 16), telemetry);
        await session.StartAsync();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (session.GetStatistics().RenderedFrames < 200 && DateTime.UtcNow < deadline) await Task.Delay(10);
        await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));

        AudioRouteStatistics stats = session.GetStatistics();
        AudioRouteTelemetrySnapshot snapshot = telemetry.Export();
        Assert.True(snapshot.IsComplete);
        Assert.True(snapshot.Records.Zip(snapshot.Records.Skip(1)).All(pair => pair.First.Ticks <= pair.Second.Ticks));
        Assert.Equal(stats.EnqueuedFrames, snapshot.Records.Where(r => r.Event == AudioRouteTelemetryEvent.FifoWrite).Sum(r => (long)r.Value));
        Assert.Equal(stats.RenderedFrames, snapshot.Records.Where(r => r.Event == AudioRouteTelemetryEvent.FifoRead).Sum(r => (long)r.Value));
        Assert.Equal(stats.UnderflowEvents, snapshot.Records.Count(r => r.Event == AudioRouteTelemetryEvent.Underflow));
        Assert.Equal(stats.PrimingSilenceFrames, snapshot.Records.Where(r => r.Event == AudioRouteTelemetryEvent.PrimingSilence).Sum(r => (long)r.Frames));
        Assert.Contains(snapshot.Records, r => r.Event == AudioRouteTelemetryEvent.SessionState && r.Value == (int)AudioRouteState.Stopped);
    }

    /// <summary>
    /// A capture thread and a faster playback thread run concurrently against the session while the test stops it. Stop must
    /// finish promptly (no deadlock with active callbacks), and the audio delivered before stop must be ordered and complete,
    /// with underflow silence as the only interruption.
    /// </summary>
    [Fact]
    public async Task ConcurrentStreamsStopWithoutDeadlockAndKeepOrder()
    {
        var capture = new ThreadedCapture();
        var playback = new ThreadedPlayback();
        await using var session = new AudioRouteSession(capture, playback, new DoublingProcessor(), new AudioRouteBufferOptions(256, 32, 16));
        await session.StartAsync();
        // Wait for real traffic instead of a fixed delay, because Thread.Sleep granularity varies between machines.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (session.GetStatistics().RenderedFrames < 200 && DateTime.UtcNow < deadline) await Task.Delay(10);
        await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));

        // Numbering starts at frame 1, so every captured left sample is nonzero and silence frames can be skipped unambiguously.
        float[] output = playback.Output.ToArray();
        int frame = 1;
        for (int index = 0; index + 1 < output.Length; index += Stereo)
        {
            if (output[index] == 0f && output[index + 1] == 0f) continue;
            Assert.Equal(2 * InterleavedFrameFifoTests.Left(frame), output[index]);
            Assert.Equal(2 * InterleavedFrameFifoTests.Right(frame), output[index + 1]);
            frame++;
        }
        Assert.True(frame > 200, "Too little audio reached playback.");
        Assert.Equal(0, session.GetStatistics().OverflowDroppedFrames);
    }

    /// <summary>
    /// Routes a signal with quiet and loud passages through a session using the real DSP chain, in 480-frame packets, and
    /// compares it with the existing processing order applied to the whole signal at once. Results must match exactly and differ
    /// from the input, proving the route uses the existing DSP with continuous state and does not bypass it.
    /// </summary>
    [Fact]
    public async Task RealDspChainMatchesExistingProcessingOrder()
    {
        const int SampleRate = 48000;
        const int Packet = 480;
        const int Packets = 200;
        float[] input = TestSignal(Packet * Packets, SampleRate);

        float[] reference = (float[])input.Clone();
        float[] original = (float[])input.Clone();
        new AdaptiveDynamicsProcessor().Process(reference, Stereo, SampleRate);
        new LookaheadTransientController().Process(reference, original, Stereo, SampleRate);

        var options = new AudioRouteBufferOptions(CapacityFrames: Packet * Packets + 1, PrefillFrames: 1, ProcessingChunkFrames: 333);
        var capture = new ManualCapture();
        var playback = new ManualPlayback();
        await using var session = new AudioRouteSession(capture, playback, new SmartQuietCinemaDspChain(options.ProcessingChunkFrames * Stereo), options);
        await session.StartAsync();
        for (int packet = 0; packet < Packets; packet++) capture.Push(input.AsSpan(packet * Packet * Stereo, Packet * Stereo).ToArray());
        float[] routed = playback.Pull(Packet * Packets);

        Assert.Equal(reference, routed);
        Assert.NotEqual(input, routed);
    }

    /// <summary>
    /// Moves the correction intensity while a session runs, in the same way as the slider does. The output before the change must equal the
    /// default processing, the change must be audible afterwards, and the session must continue without lost, repeated or missing frames.
    /// </summary>
    [Fact]
    public async Task IntensityChangeAffectsRunningSessionWithoutInterruption()
    {
        const int SampleRate = 48000;
        const int Packet = 480;
        const int Packets = 500; // Leaves four seconds after the change for all gains to settle.
        const int ChangePacket = 100;
        float[] input = TestSignal(Packet * Packets, SampleRate);
        float[] reference = (float[])input.Clone();
        new SmartQuietCinemaDspChain(Packet * Stereo).Process(reference, Stereo, SampleRate);

        var intensity = new CorrectionIntensity();
        var options = new AudioRouteBufferOptions(CapacityFrames: Packet * 4, PrefillFrames: Packet, ProcessingChunkFrames: Packet);
        var capture = new ManualCapture();
        var playback = new ManualPlayback();
        await using var session = new AudioRouteSession(capture, playback, new SmartQuietCinemaDspChain(options.ProcessingChunkFrames * Stereo, intensity), options);
        await session.StartAsync();
        var routed = new List<float>();
        for (int packet = 0; packet < Packets; packet++)
        {
            if (packet == ChangePacket) intensity.Percent = 0;
            capture.Push(input.AsSpan(packet * Packet * Stereo, Packet * Stereo).ToArray());
            routed.AddRange(playback.Pull(Packet));
        }

        const int UnchangedSamples = ChangePacket * Packet * Stereo;
        Assert.Equal(reference[..UnchangedSamples], routed.Take(UnchangedSamples));
        // At zero percent the last packets are the input itself, delayed only by the lookahead of 576 frames.
        const double SettledTolerance = 1e-4;
        const int LatencySamples = 576 * Stereo;
        const int LastSamples = 5 * Packet * Stereo;
        Assert.True(input[^(LastSamples + LatencySamples)..^LatencySamples].Zip(routed.TakeLast(LastSamples), (expected, actual) => Math.Abs(expected - actual)).Max() < SettledTolerance);
        AudioRouteStatistics statistics = session.GetStatistics();
        Assert.Equal(0, statistics.OverflowDroppedFrames);
        Assert.Equal(0, statistics.UnderflowSilenceFrames);
    }

    /// <summary>
    /// When the buffered audio has become obsolete, the first callback of either stream must end the session, and playback must submit silence although the
    /// FIFO is full. Prevents sound from before a sleep at the moment the computer resumes.
    /// </summary>
    /// <param name="isCaptureFirst">Whether the capture callback runs first.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptionSilencesPlaybackAndEndsTheSession(bool isCaptureFirst)
    {
        var (session, capture, playback, processor) = Create();
        bool isObsolete = false;
        await session.StartAsync(isInterrupted: () => isObsolete);
        capture.Push(InterleavedFrameFifoTests.Frames(1, 20));
        Assert.Contains(playback.Pull(4), sample => sample != 0f);

        isObsolete = true;
        if (isCaptureFirst) capture.Push(InterleavedFrameFifoTests.Frames(21, 8));
        Assert.All(playback.Pull(4), sample => Assert.True(sample == 0f || float.IsNaN(sample))); // NaN: the stream has already stopped and asks for nothing.
        await Assert.ThrowsAsync<AudioRouteInterruptedException>(() => session.Completion.WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.IsType<AudioRouteInterruptedException>(session.Fault);
        Assert.Equal(20, processor.Frames);
        Assert.True(capture.StopCalls > 0 && playback.StopCalls > 0);
        await session.DisposeAsync();
    }

    /// <summary>
    /// The computer can also sleep after a playback callback has already copied audio. The copied audio must be erased. Prevents one buffer of old sound.
    /// </summary>
    [Fact]
    public async Task InterruptionDuringAPlaybackCallbackErasesItsAudio()
    {
        var (session, capture, playback, _) = Create();
        bool isObsolete = false, isArmed = false;
        await session.StartAsync(isInterrupted: () =>
        {
            // The sleep happens after the copy: the frames have left the FIFO when the check runs.
            if (isArmed) isObsolete = session.GetStatistics().OccupancyFrames < 20;
            return isObsolete;
        });
        capture.Push(InterleavedFrameFifoTests.Frames(1, 20));
        isArmed = true;
        Assert.All(playback.Pull(4), sample => Assert.Equal(0f, sample));
        Assert.True(isObsolete);
        await Assert.ThrowsAsync<AudioRouteInterruptedException>(() => session.Completion.WaitAsync(TimeSpan.FromSeconds(10)));
        await session.DisposeAsync();
    }

    /// <summary>Creates a session over manual streams with the small test buffer sizes.</summary>
    private static (AudioRouteSession Session, ManualCapture Capture, ManualPlayback Playback, DoublingProcessor Processor) Create()
    {
        var capture = new ManualCapture();
        var playback = new ManualPlayback();
        var processor = new DoublingProcessor();
        return (new AudioRouteSession(capture, playback, processor, SmallOptions), capture, playback, processor);
    }

    /// <summary>Builds stereo audio alternating quiet and loud tone passages so both DSP directions are exercised.</summary>
    private static float[] TestSignal(int frames, int sampleRate)
    {
        const double FrequencyHz = 440.0;
        const int PassageFrames = 9600;
        const float QuietAmplitude = 0.01f;
        const float LoudAmplitude = 0.9f;
        var samples = new float[frames * Stereo];
        for (int frame = 0; frame < frames; frame++)
        {
            float amplitude = frame / PassageFrames % 2 == 0 ? QuietAmplitude : LoudAmplitude;
            float value = amplitude * (float)Math.Sin(2 * Math.PI * FrequencyHz * frame / sampleRate);
            samples[frame * Stereo] = value;
            samples[frame * Stereo + 1] = -value;
        }
        return samples;
    }

    /// <summary>A capture stream with its own thread that pushes numbered 20-frame packets, starting at frame 1, until stopped.</summary>
    private sealed class ThreadedCapture : IAudioRouteCapture
    {
        private const int PacketFrames = 20;
        private volatile bool _stop;
        private Task _worker = Task.CompletedTask;

        public AudioStreamFormat Format => AudioStreamFormat.RouteFormat;

        /// <summary>Starts the producer thread.</summary>
        public void Start(AudioCaptureCallback onSamples, Action<Exception> onFailure)
        {
            _worker = Task.Factory.StartNew(() =>
            {
                int next = 1;
                while (!_stop)
                {
                    onSamples(InterleavedFrameFifoTests.Frames(next, PacketFrames), AudioCaptureFlags.None);
                    next += PacketFrames;
                    Thread.Sleep(1);
                }
            }, TaskCreationOptions.LongRunning);
        }

        /// <summary>Stops the producer and waits for its thread, so no callback runs afterwards.</summary>
        public Task StopAsync()
        {
            _stop = true;
            return _worker;
        }

        /// <summary>Stops if needed.</summary>
        public async ValueTask DisposeAsync() => await StopAsync();
    }

    /// <summary>A playback stream with its own thread that pulls 24-frame buffers, faster than the producer, until stopped.</summary>
    private sealed class ThreadedPlayback : IAudioRoutePlayback
    {
        private const int BufferFrames = 24;
        private volatile bool _stop;
        private Task _worker = Task.CompletedTask;

        public AudioStreamFormat Format => AudioStreamFormat.RouteFormat;
        public List<float> Output { get; } = [];

        /// <summary>Starts the consumer thread.</summary>
        public void Start(AudioRenderCallback fill, Action<Exception> onFailure)
        {
            _worker = Task.Factory.StartNew(() =>
            {
                var buffer = new float[BufferFrames * Stereo];
                while (!_stop)
                {
                    fill(buffer);
                    Output.AddRange(buffer);
                    Thread.Sleep(1);
                }
            }, TaskCreationOptions.LongRunning);
        }

        /// <summary>Stops the consumer and waits for its thread, so no callback runs afterwards.</summary>
        public Task StopAsync()
        {
            _stop = true;
            return _worker;
        }

        /// <summary>Stops if needed.</summary>
        public async ValueTask DisposeAsync() => await StopAsync();
    }
}
