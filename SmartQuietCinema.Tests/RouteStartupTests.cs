using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Tools.VirtualAudioProbe;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks the <c>route-run</c> startup phases and options with manual streams and a controlled delay. No audio device is opened.
/// </summary>
public sealed class RouteStartupTests
{
    private const int WarmupMilliseconds = 5000;
    private const int PullFrames = 4;
    private static readonly AudioRouteBufferOptions SmallOptions = new(CapacityFrames: 32, PrefillFrames: 8, ProcessingChunkFrames: 5);

    /// <summary>Without a warm-up the phases, their order, and the output stay exactly as before, so baseline runs remain comparable.</summary>
    [Fact]
    public async Task DefaultStartupIsUnchanged()
    {
        var steps = new List<string>();
        var log = new StringWriter();
        await using var session = CreateSession(steps, out _, out _);
        var (stimulusStart, warmup) = await RouteStartup.RunAsync(session, 0, () => steps.Add("stimulus"), NoFailure(), log, Delay(steps));

        Assert.Equal(["playback", "capture", "250", "stimulus", "500"], steps);
        Assert.True(stimulusStart > 0);
        Assert.Equal(default, warmup);
        Assert.Empty(log.ToString());
    }

    /// <summary>
    /// The warm-up precedes the unchanged sequence, renders only silence, and continues into the route on the same started playback
    /// stream. Its counters are separated from startup, and a startup underflow stays visible. Prevents a warm-up that restarts
    /// playback, buffers stale audio, or hides failures.
    /// </summary>
    [Fact]
    public async Task WarmupRendersSilenceBeforeStimulusOnTheSameStream()
    {
        var steps = new List<string>();
        var log = new StringWriter();
        await using var session = CreateSession(steps, out var capture, out var playback);
        var silence = new List<float>();
        Task Phase(int milliseconds)
        {
            steps.Add(milliseconds.ToString());
            if (milliseconds == WarmupMilliseconds) for (int i = 0; i < 3; i++) silence.AddRange(playback.Pull(PullFrames));
            if (milliseconds == RouteStartup.SettleMilliseconds)
            {
                capture.Push(InterleavedFrameFifoTests.Frames(1, SmallOptions.PrefillFrames));
                Assert.Equal(2 * InterleavedFrameFifoTests.Left(1), playback.Pull(SmallOptions.PrefillFrames)[0]);
                playback.Pull(PullFrames);
            }
            return Task.CompletedTask;
        }
        var (_, warmup) = await RouteStartup.RunAsync(session, WarmupMilliseconds, () => steps.Add("stimulus"), NoFailure(), log, Phase);

        // The manual stream rejects a second start, so one "playback" step and no stop mean that the stream was never recreated.
        Assert.Equal(["playback", "capture", "5000", "250", "stimulus", "500"], steps);
        Assert.Equal(0, playback.StopCalls);
        Assert.False(playback.Disposed);
        Assert.All(silence, sample => Assert.Equal(0f, sample));
        Assert.Equal(3 * PullFrames, warmup.PrimingSilenceFrames);
        Assert.Equal(0, warmup.OccupancyFrames);
        Assert.Contains("RenderWarmup: requested_ms=5000", log.ToString());
        Assert.Contains("silence=12, captured=0, rendered=0, underflows=0, capture_idle=True", log.ToString());
        Assert.Equal("RouteStartup: captured=8, rendered=8, silence=0, underflows=1, capture_discontinuities=0", RouteStartup.FormatStartup(warmup, session.GetStatistics()));
    }

    /// <summary>Audio that reaches the endpoint during the warm-up is reported, so a run without an idle capture side is not mistaken for a clean experiment.</summary>
    [Fact]
    public async Task WarmupReportsUnexpectedCapture()
    {
        var log = new StringWriter();
        await using var session = CreateSession([], out var capture, out _);
        Task Phase(int milliseconds)
        {
            if (milliseconds == WarmupMilliseconds) capture.Push(InterleavedFrameFifoTests.Frames(1, PullFrames));
            return Task.CompletedTask;
        }
        await RouteStartup.RunAsync(session, WarmupMilliseconds, () => { }, NoFailure(), log, Phase);
        Assert.Contains("captured=4, rendered=0, underflows=0, capture_idle=False", log.ToString());
    }

    /// <summary>
    /// A playback failure, an auxiliary stream failure, or a requested stop ends the warm-up at once with its cause. The stimulus never
    /// starts, and stop and disposal still release both streams.
    /// </summary>
    /// <param name="reason">What interrupts the warm-up.</param>
    [Theory]
    [InlineData("playback")]
    [InlineData("auxiliary")]
    [InlineData("stop")]
    public async Task InterruptedWarmupEndsWithoutStimulusAndCleansUp(string reason)
    {
        var cause = new IOException("device lost");
        var auxiliary = new TaskCompletionSource<Exception>();
        var session = CreateSession([], out var capture, out var playback);
        bool stimulusStarted = false;
        Task Phase(int milliseconds)
        {
            if (reason == "playback") playback.Fail(cause);
            else if (reason == "auxiliary") auxiliary.SetResult(cause);
            else _ = session.StopAsync();
            return Task.Delay(Timeout.Infinite);
        }
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => RouteStartup.RunAsync(session, WarmupMilliseconds, () => stimulusStarted = true, auxiliary.Task, TextWriter.Null, Phase).WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.Contains("render warm-up", failure.Message);
        Assert.Same(reason == "stop" ? null : cause, failure.InnerException);
        Assert.False(stimulusStarted);
        await session.StopAsync();
        await session.DisposeAsync();
        Assert.Equal((1, 1), (capture.StopCalls, playback.StopCalls));
        Assert.True(capture.Disposed && playback.Disposed);
    }

    /// <summary>The option defaults to zero, changes no other option, and an explicit value needs a stimulus and the documented range.</summary>
    [Fact]
    public void ParsesOptionalWarmup()
    {
        string[] original = ["route-run", "source", "hda", "20", "--stimulus", "--verify-output"];
        RouteRunOptions plain = RouteRunOptions.Parse(original)!;
        Assert.Equal(new RouteRunOptions("source", "hda", 20, true, true, false, 0, null), plain);
        Assert.Equal(plain with { RenderWarmupMilliseconds = WarmupMilliseconds }, RouteRunOptions.Parse([.. original, RouteRunOptions.RenderWarmupOption, "5000"]));

        string evidence = Path.GetFullPath(Path.GetTempPath());
        Assert.Equal(plain with { Telemetry = true, RenderWarmupMilliseconds = WarmupMilliseconds, EvidenceDirectory = evidence },
            RouteRunOptions.Parse([.. original, "--telemetry", RouteRunOptions.RenderWarmupOption, "5000", "--evidence", evidence]));

        foreach (string[] invalid in new string[][] { ["--render-warmup-ms"], ["--render-warmup-ms", "-1"], ["--render-warmup-ms", "30001"], ["--render-warmup-ms", "x"], ["--render-warmup-ms", "1", "--render-warmup-ms", "1"], ["--telemetry"], ["--unknown"] })
            Assert.Null(RouteRunOptions.Parse([.. original, .. invalid]));
        Assert.Null(RouteRunOptions.Parse(["route-run", "source", "hda", "20", "--render-warmup-ms", "5000"]));
        Assert.Null(RouteRunOptions.Parse(["route-run", "source", "hda", "61"]));
        Assert.Null(RouteRunOptions.Parse(["route-run", "source", "hda"]));
    }

    /// <summary>Creates a session over manual streams that append their start to <paramref name="steps"/>.</summary>
    private static AudioRouteSession CreateSession(List<string> steps, out ManualCapture capture, out ManualPlayback playback)
    {
        capture = new ManualCapture { OnStart = () => steps.Add("capture") };
        playback = new ManualPlayback { OnStart = () => steps.Add("playback") };
        return new(capture, playback, new DoublingProcessor(), SmallOptions);
    }

    /// <summary>Records each phase length and completes it immediately.</summary>
    private static Func<int, Task> Delay(List<string> steps) => milliseconds => { steps.Add(milliseconds.ToString()); return Task.CompletedTask; };

    /// <summary>Returns an auxiliary failure task that never completes.</summary>
    private static Task<Exception> NoFailure() => new TaskCompletionSource<Exception>().Task;
}
