using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.DSP;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.AudioProcessingFixture;
using static SmartQuietCinema.Tests.OutputReconnectionTests;
using Fixture = SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Exercises sleep and resume while audio processing is off, active, starting, stopping, waiting or suspended. Power notifications, the sleep clock,
/// devices, default outputs and time are simulated: the computer that runs the tests never sleeps, and no audio device is opened. The tests do not show how
/// Windows, a driver or a Bluetooth device behaves after a real sleep.
/// </summary>
public sealed class SleepLifecycleTests
{
    /// <summary>One 10 ms packet, which is less than the prefill of a route.</summary>
    private const int Frames = 480;

    private static readonly TimeSpan Timeout = Fixture.Timeout;
    private static readonly TimeSpan Night = TimeSpan.FromHours(8);
    private static readonly AudioOutputDevice Other = new("other", "Monitor", IsRouteTarget: true);
    private static readonly DefaultRenderEndpoints Originals = new(OutputId, OutputId, OutputId);
    private static readonly DefaultRenderEndpoints Switched = new(VirtualId, VirtualId, OutputId);
    private static readonly AudioProcessingStatus Off = new(AudioProcessingState.Off);
    private static readonly AudioProcessingStatus Running = new(AudioProcessingState.Running);

    /// <summary>
    /// A sleep while processing is off must change nothing: no state, no question, no default output and no device. Prevents a useless question after every
    /// sleep and a start that nobody requested.
    /// </summary>
    [Fact]
    public async Task SleepWithoutProcessingChangesNothing()
    {
        var fixture = new Fixture();
        Sleep(fixture);
        Wake(fixture);
        await PassTwoMinutesAsync(fixture);

        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Empty(fixture.States);
        Assert.Empty(fixture.Routes);
        Assert.Empty(fixture.Defaults.Requests);
        Assert.Null(fixture.Store.Content);
    }

    /// <summary>
    /// A sleep must release the devices but keep the silent routing, so no other device plays when the computer resumes. When the output is available, the
    /// default outputs return and only a question remains, without a time limit. Prevents processing that starts by itself after a sleep, and sound on the
    /// laptop speakers before the headphones have reconnected.
    /// </summary>
    [Fact]
    public async Task ResumeGivesTheOutputsBackAndAsks()
    {
        Fixture fixture = await StartAsync();
        fixture.Power.Raise(SystemPowerEvent.Suspending);
        await fixture.WaitForStateAsync(AudioProcessingState.SleepSuspended);
        await WaitUntilAsync(() => fixture.Routes[0].IsReleased);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.SleepSuspended, Output: Output, SleepCycle: 1), fixture.Controller.Status);
        Assert.Equal(Switched, fixture.Defaults.Current);
        Assert.True(fixture.Store.IsOwned);

        fixture.Power.SleepSilently(Night);
        Wake(fixture);
        await AssertAskedAsync(fixture, cycle: 1);
        await PassTwoMinutesAsync(fixture);

        AssertAsks(fixture, cycle: 1);
        Assert.Single(fixture.Routes);
        Assert.Equal([AudioProcessingState.Starting, AudioProcessingState.Running, AudioProcessingState.SleepSuspended, AudioProcessingState.AwaitingConfirmation], fixture.States);
        Assert.Contains(fixture.Log.Entries, entry => entry.Event == LogEvents.SleepEnded && entry.Message.Contains($" {Night.TotalSeconds:F0} s."));
    }

    /// <summary>
    /// The confirmed route must be new, silent until it has captured new audio, and use the selected correction intensity, here 0 percent, which leaves the
    /// samples unchanged after the lookahead delay. Prevents replayed audio from before the sleep, and a changed volume after it.
    /// </summary>
    [Fact]
    public async Task ConfirmationOpensAFreshRouteWithTheSelectedIntensity()
    {
        const float Quiet = 0.01f; // -40 dBFS, which the default intensity would boost.
        const int Packets = 20;
        float[] packet = [.. Enumerable.Repeat(Quiet, Frames * AudioStreamFormat.RouteFormat.Channels)];
        var intensity = new CorrectionIntensity { Percent = 0 };
        var fixture = new Fixture { CreateProcessor = () => new SmartQuietCinemaDspChain(Frames * AudioStreamFormat.RouteFormat.Channels, intensity) };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        for (int i = 0; i < Packets; i++) fixture.Routes[0].Capture.Push(packet);
        await SleepUntilAskedAsync(fixture);

        await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(2, fixture.Routes.Count);
        Assert.Equal((VirtualId, OutputId), (fixture.Routes[1].CaptureId, fixture.Routes[1].PlaybackId));
        Assert.True(fixture.Routes[0].IsReleased);
        Assert.Equal(Switched, fixture.Defaults.Current);
        Assert.All(fixture.Routes[1].Playback.Pull(Frames), sample => Assert.Equal(0f, sample));

        float[] last = [];
        for (int i = 0; i < Packets; i++)
        {
            fixture.Routes[1].Capture.Push(packet);
            last = fixture.Routes[1].Playback.Pull(Frames);
        }

        Assert.Equal(CorrectionIntensity.MinimumPercent, intensity.Percent);
        Assert.All(last, sample => Assert.Equal(Quiet, sample, tolerance: 1e-6f));
        await StopAndCheckAsync(fixture);
    }

    /// <summary>
    /// A refusal must turn processing off without another change of the outputs, and the same sleep must not lead to a second question, whatever Windows
    /// reports afterwards. Prevents a question that returns after it was answered.
    /// </summary>
    [Fact]
    public async Task RefusalEndsTheQuestionForThisSleep()
    {
        Fixture fixture = await StartAsync();
        await SleepUntilAskedAsync(fixture);
        int requests = fixture.Defaults.Requests.Count;

        await fixture.Controller.DeclineResumeAsync(1).WaitAsync(Timeout);
        Assert.Equal(Off, fixture.Controller.Status);
        AssertNothingPending(fixture);

        Wake(fixture);
        fixture.Monitor.Raise();
        await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout);
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(requests, fixture.Defaults.Requests.Count);
        Assert.Single(fixture.Routes);
        Assert.Single(fixture.States, AudioProcessingState.AwaitingConfirmation);

        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await StopAndCheckAsync(fixture);
    }

    /// <summary>
    /// Every notification can arrive several times. One sleep must lead to one release, one restoration and one question. Prevents duplicate questions.
    /// </summary>
    [Fact]
    public async Task RepeatedNotificationsAreOneSleep()
    {
        Fixture fixture = await StartAsync();
        for (int i = 0; i < 3; i++) fixture.Power.Raise(SystemPowerEvent.Suspending);
        fixture.Power.SleepSilently(Night);
        for (int i = 0; i < 3; i++) Wake(fixture);
        await AssertAskedAsync(fixture, cycle: 1);
        for (int i = 0; i < 3; i++) Wake(fixture);
        await PassTwoMinutesAsync(fixture);

        AssertAsks(fixture, cycle: 1);
        Assert.Single(fixture.States, AudioProcessingState.SleepSuspended);
        Assert.Single(fixture.States, AudioProcessingState.AwaitingConfirmation);
        Assert.Equal(4, fixture.Defaults.Requests.Count); // Both roles to the virtual device and back.
    }

    /// <summary>
    /// A resume notification without a sleep must not interrupt a running route. Windows sends one to a program that registers shortly after a resume.
    /// Prevents a film that stops because of a late notification.
    /// </summary>
    [Fact]
    public async Task ResumeWithoutSleepIsIgnored()
    {
        Fixture fixture = await StartAsync();
        Wake(fixture);
        fixture.Power.SleepSilently(TimeSpan.FromMilliseconds(16)); // The jitter of the sleep clock.
        Wake(fixture);
        fixture.Monitor.Raise();
        await PassTwoMinutesAsync(fixture);

        Assert.Equal(Running, fixture.Controller.Status);
        Assert.False(fixture.Routes[0].IsReleased);
        await StopAndCheckAsync(fixture);
    }

    /// <summary>
    /// A sleep that Windows did not announce, for example because the battery failed, must be recognized by the first audio callback: it submits silence
    /// although the buffer is full, and the question follows without any notification. Prevents old sound at the moment the computer resumes.
    /// </summary>
    /// <param name="isCaptureFirst">Whether the capture stream continues before the playback stream.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnannouncedSleepIsNoticedByTheAudioThreads(bool isCaptureFirst)
    {
        Fixture fixture = await StartAsync();
        Fixture.Route route = fixture.Routes[0];
        float[] packet = [.. Enumerable.Repeat(0.5f, Frames * AudioStreamFormat.RouteFormat.Channels)];
        for (int i = 0; i < 20; i++) route.Capture.Push(packet);
        Assert.Contains(route.Playback.Pull(Frames), sample => sample != 0);

        fixture.Power.SleepSilently(Night);
        if (isCaptureFirst) route.Capture.Push(packet);
        else Assert.All(route.Playback.Pull(Frames), sample => Assert.Equal(0f, sample));

        await AssertAskedAsync(fixture, cycle: 1);
        Assert.True(route.IsReleased);
        Assert.Single(fixture.Routes);
        Assert.DoesNotContain(AudioProcessingState.Reconnecting, fixture.States);
        await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout);
        await StopAndCheckAsync(fixture);
    }

    /// <summary>
    /// A stream error or a device change that arrives before the power notification must be treated as a part of the sleep. Prevents the automatic
    /// reconnection of a lost output, which would start processing after the sleep without a confirmation.
    /// </summary>
    /// <param name="isError">Whether the stream fails; otherwise only the device list changes.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeviceLossBeforeTheNotificationIsPartOfTheSleep(bool isError)
    {
        Fixture fixture = await StartAsync();
        fixture.Power.SleepSilently(Night);
        if (isError) fixture.Disconnect();
        else
        {
            fixture.RemoveFromList(Output);
            fixture.Monitor.Raise();
        }

        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.WaitingAfterSleep);
        Wake(fixture);
        fixture.Connect(Output);
        await AssertAskedAsync(fixture, cycle: 1);
        Assert.DoesNotContain(AudioProcessingState.Reconnecting, fixture.States);
        Assert.Single(fixture.Routes);
    }

    /// <summary>
    /// A Bluetooth device that needs some seconds must get a new full waiting period. Its return only leads to the question, and not before two checks have
    /// found it. Prevents a route that opens by itself, and a question about a device that was listed only for a moment.
    /// </summary>
    [Fact]
    public async Task DelayedOutputGetsANewWaitingPeriodAndAQuestion()
    {
        Fixture fixture = await StartAsync(Output, Other);
        Sleep(fixture);
        fixture.RemoveFromList(Output);
        Wake(fixture);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.WaitingAfterSleep);
        Assert.InRange(fixture.Controller.ReconnectionTimeRemaining, OutputReconnection.Window - TimeSpan.FromSeconds(2), OutputReconnection.Window);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.WaitingAfterSleep, Output: Output, SleepCycle: 1), fixture.Controller.Status);
        Assert.Equal(Switched, fixture.Defaults.Current);

        await fixture.AdvanceUntilAsync(() => fixture.Controller.ReconnectionTimeRemaining < TimeSpan.FromSeconds(15));
        fixture.Connect(Output);
        TimeSpan seen = fixture.Controller.ReconnectionTimeRemaining;
        await AssertAskedAsync(fixture, cycle: 1);
        Assert.True(seen > TimeSpan.Zero);
        Assert.Single(fixture.Routes);
        Assert.DoesNotContain(AudioProcessingState.Suspended, fixture.States);
    }

    /// <summary>
    /// An output that disappears again after one successful check must not lead to the question. Prevents default outputs that move to a device whose
    /// connection did not survive the sleep.
    /// </summary>
    [Fact]
    public async Task OneSuccessfulCheckIsNotEnough()
    {
        Fixture fixture = await StartAsync(Output, Other);
        Sleep(fixture);
        await fixture.WaitForStateAsync(AudioProcessingState.SleepSuspended);
        int queries = 0;
        fixture.OnQuery = () =>
        {
            if (Interlocked.Increment(ref queries) == 2) fixture.RemoveFromList(Output);
        };
        Wake(fixture);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.WaitingAfterSleep);

        Assert.True(queries >= 2);
        Assert.DoesNotContain(AudioProcessingState.AwaitingConfirmation, fixture.States);
        Assert.Equal(Switched, fixture.Defaults.Current);
    }

    /// <summary>
    /// After the waiting period the application must stop waiting visibly and offer another output, but keep the silent routing. The user can continue on
    /// another device, and a later stop still waits for the original one. Prevents sound on an unrelated device without a decision.
    /// </summary>
    [Fact]
    public async Task MissingOutputLeadsToTheSelectionOfAnother()
    {
        Fixture fixture = await SleepAndTimeOutAsync();
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Suspended, Output: Output, SleepCycle: 1), fixture.Controller.Status);
        Assert.Equal(TimeSpan.Zero, fixture.Controller.ReconnectionTimeRemaining);
        Assert.Equal(Switched, fixture.Defaults.Current);
        Assert.True(fixture.Store.IsOwned);
        Assert.Single(fixture.Routes);

        await fixture.Controller.ResumeAsync(Other.Id).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(Other.Id, fixture.Routes[1].PlaybackId);
        fixture.Connect(Output);
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(2, fixture.Routes.Count);
        await StopAndCheckAsync(fixture);
    }

    /// <summary>
    /// An output that returns after the waiting period must get the default outputs back and lead to the question, also after a long time and without a
    /// periodic check. Prevents a computer that stays silent although its device is available again.
    /// </summary>
    [Fact]
    public async Task OutputThatReturnsAfterTheWaitingPeriodLeadsToTheQuestion()
    {
        Fixture fixture = await SleepAndTimeOutAsync();
        await PassTwoMinutesAsync(fixture);
        Assert.False(fixture.Time.Advance(TimeSpan.FromDays(1)));
        Assert.Equal(AudioProcessingState.Suspended, fixture.Controller.Status.State);

        fixture.Connect(Output);
        await AssertAskedAsync(fixture, cycle: 1);
        Assert.Single(fixture.Routes);
    }

    /// <summary>
    /// Turning processing off while the output is missing after a sleep must behave as without a sleep: the default outputs wait for the device without a
    /// time limit. Prevents a lost restoration.
    /// </summary>
    /// <param name="isTimedOut">Whether the waiting period is over.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopAfterTheSleepWaitsForTheMissingOutput(bool isTimedOut)
    {
        Fixture fixture = isTimedOut ? await SleepAndTimeOutAsync() : await SleepWithoutOutputAsync();
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        AssertWaitsForOutput(fixture);
        await PassTwoMinutesAsync(fixture);
        AssertStillPending(fixture);

        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
        Assert.Single(fixture.Routes);
    }

    /// <summary>
    /// Processing that already waited for a decision about a missing output before the sleep must keep waiting for it, also when the output is back
    /// afterwards. Prevents a sleep that replaces the required action of the user.
    /// </summary>
    [Fact]
    public async Task SuspendedProcessingStaysSuspended()
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        await LetTheWindowEndAsync(fixture);
        AudioProcessingStatus before = fixture.Controller.Status;

        Sleep(fixture);
        Wake(fixture);
        fixture.Connect(Output);
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(before, fixture.Controller.Status);
        Assert.Equal(Switched, fixture.Defaults.Current);
        Assert.Single(fixture.Routes);

        await fixture.Controller.ResumeAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await StopAndCheckAsync(fixture);
    }

    /// <summary>
    /// A pending restoration must continue after a sleep without a time limit and without a question, also when Windows did not report the returned device.
    /// Prevents a computer that stays silent because a notification was lost during the sleep.
    /// </summary>
    /// <param name="returnsDuringSleep">Whether the device is back when the computer resumes; otherwise it returns much later.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeferredRestorationContinuesAfterTheSleep(bool returnsDuringSleep)
    {
        Fixture fixture = await StartAsync();
        await LoseOutputAsync(fixture);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        await PassTwoMinutesAsync(fixture);
        AssertWaitsForOutput(fixture);

        Sleep(fixture);
        if (returnsDuringSleep) ReturnUnnoticed(fixture);
        Wake(fixture);
        if (!returnsDuringSleep)
        {
            await PassTwoMinutesAsync(fixture);
            AssertWaitsForOutput(fixture);
            AssertStillPending(fixture);
            fixture.Connect(Output);
        }

        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
        Assert.Single(fixture.Routes);
        Assert.DoesNotContain(AudioProcessingState.AwaitingConfirmation, fixture.States);
    }

    /// <summary>
    /// A sleep during the start must end the start and undo it, and the request must lead to the question afterwards. The sleep can be announced or
    /// discovered later. Prevents a route that begins to play after the sleep because its start was still in progress.
    /// </summary>
    /// <param name="isAnnounced">Whether Windows announces the sleep.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SleepDuringTheStartEndsIt(bool isAnnounced)
    {
        Fixture fixture = null!;
        fixture = new Fixture { OnPlaybackStart = () => Interrupt(fixture, isAnnounced) };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        fixture.OnPlaybackStart = null;
        Assert.DoesNotContain(AudioProcessingState.Running, fixture.States);
        Assert.True(Assert.Single(fixture.Routes).IsReleased);
        if (isAnnounced) Wake(fixture);

        await AssertAskedAsync(fixture, cycle: 1);
        await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await StopAndCheckAsync(fixture);
    }

    /// <summary>
    /// A start that fails because the computer slept must be treated as interrupted and not as failed. Prevents an error message about a device that only
    /// needed a new stream.
    /// </summary>
    [Fact]
    public async Task StartThatFailsBecauseOfTheSleepLeadsToTheQuestion()
    {
        Fixture fixture = null!;
        fixture = new Fixture { OnPlaybackStart = () => fixture.Power.SleepSilently(Night), PlaybackStartException = new IOException("The stream is invalid.") };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        await AssertAskedAsync(fixture, cycle: 1);
        Assert.DoesNotContain(AudioProcessingState.Off, fixture.States);
    }

    /// <summary>
    /// A sleep while processing is being stopped must not bring it back. Prevents a question about processing that the user has already turned off.
    /// </summary>
    [Fact]
    public async Task SleepDuringTheStopLeavesProcessingOff()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixture = new Fixture { CaptureDisposeHook = () => release.Task };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Task stop = fixture.Controller.StopAsync();
        await fixture.WaitForStateAsync(AudioProcessingState.Stopping);
        Sleep(fixture);
        release.SetResult();
        await stop.WaitAsync(Timeout);
        Wake(fixture);
        await PassTwoMinutesAsync(fixture);

        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        Assert.DoesNotContain(AudioProcessingState.SleepSuspended, fixture.States);
        AssertAllReleased(fixture);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// A stop at the same moment as the sleep must not be reported as an unexpected error, although the audio threads have already ended the route. Prevents
    /// a misleading message.
    /// </summary>
    [Fact]
    public async Task StopOfAnInterruptedRouteReportsNoError()
    {
        Fixture fixture = await StartAsync();
        fixture.Defaults.OnSet = (_, _) =>
        {
            fixture.Power.SleepSilently(Night);
            // The capture callback checks for a sleep first. An empty playback buffer would submit silence without a check.
            fixture.Routes[0].Capture.Push(new float[Frames * AudioStreamFormat.RouteFormat.Channels]);
            return true;
        };
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Off, fixture.Controller.Status);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// A sleep must end the automatic reconnection of a lost output. The device that returns afterwards gets a new waiting period and the question. Prevents
    /// the most important violation of the approved behavior: processing that continues by itself after a sleep.
    /// </summary>
    /// <param name="isAnnounced">Whether Windows announces the sleep.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SleepEndsTheAutomaticReconnection(bool isAnnounced)
    {
        Fixture fixture = await StartAsync();
        await LoseOutputAsync(fixture);
        Interrupt(fixture, isAnnounced);
        if (isAnnounced) Wake(fixture);
        fixture.Connect(Output);

        await AssertAskedAsync(fixture, cycle: 1);
        await PassTwoMinutesAsync(fixture);
        AssertAsks(fixture, cycle: 1);
        Assert.Single(fixture.Routes);
        Assert.Single(fixture.States, AudioProcessingState.Running);
    }

    /// <summary>
    /// A reconnection attempt that is opening the route when the computer goes to sleep must not finish. Prevents a late success that publishes a running
    /// route after the sleep.
    /// </summary>
    /// <param name="isAnnounced">Whether Windows announces the sleep.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SleepDuringAReconnectionAttemptEndsIt(bool isAnnounced)
    {
        Fixture fixture = await StartAsync();
        await LoseOutputAsync(fixture);
        fixture.OnPlaybackStart = () => Interrupt(fixture, isAnnounced);
        await ReturnOutputAsync(fixture, Output);
        await fixture.WaitForStateAsync(AudioProcessingState.SleepSuspended);
        fixture.OnPlaybackStart = null;
        if (isAnnounced) Wake(fixture);

        await AssertAskedAsync(fixture, cycle: 1);
        Assert.Equal(2, fixture.Routes.Count);
        AssertAllReleased(fixture);
        Assert.Single(fixture.States, AudioProcessingState.Running);
    }

    /// <summary>
    /// A sleep while the user continues on another output must end that attempt too, and the question afterwards must name the newly selected output.
    /// Prevents a question about the device that the user has just replaced.
    /// </summary>
    [Fact]
    public async Task SleepDuringTheSelectionOfAnotherOutputAsksAboutThatOutput()
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        fixture.OnPlaybackStart = () => fixture.Power.SleepSilently(Night);
        await fixture.Controller.ResumeAsync(Other.Id).WaitAsync(Timeout);
        fixture.OnPlaybackStart = null;

        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.AwaitingConfirmation);
        Assert.Equal(Other, fixture.Controller.Status.Output);
        Assert.Single(fixture.States, AudioProcessingState.Running);
        await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout);
        Assert.Equal(Other.Id, fixture.Routes[^1].PlaybackId);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        AssertAllReleased(fixture);
    }

    /// <summary>
    /// A further sleep must replace the open question by a new one, and an answer to the old question must have no effect. Prevents a click that was made
    /// for an earlier situation from starting processing.
    /// </summary>
    [Fact]
    public async Task FurtherSleepReplacesTheQuestion()
    {
        Fixture fixture = await StartAsync();
        await SleepUntilAskedAsync(fixture);
        Sleep(fixture);
        await fixture.WaitForStateAsync(AudioProcessingState.SleepSuspended);
        await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout);
        await fixture.Controller.DeclineResumeAsync(1).WaitAsync(Timeout);
        Wake(fixture);
        await AssertAskedAsync(fixture, cycle: 2);

        await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout);
        await fixture.Controller.DeclineResumeAsync(1).WaitAsync(Timeout);
        AssertAsks(fixture, cycle: 2);
        await fixture.Controller.ConfirmResumeAsync(2).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await StopAndCheckAsync(fixture);
    }

    /// <summary>
    /// A sleep that begins while the confirmed route is being opened must end the attempt and lead to a new question. Prevents an old confirmation that
    /// takes effect after another sleep.
    /// </summary>
    /// <param name="isAnnounced">Whether Windows announces the sleep.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SleepDuringTheConfirmedStartAsksAgain(bool isAnnounced)
    {
        Fixture fixture = await StartAsync();
        await SleepUntilAskedAsync(fixture);
        fixture.OnPlaybackStart = () => Interrupt(fixture, isAnnounced);
        await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout);
        fixture.OnPlaybackStart = null;
        if (isAnnounced) Wake(fixture);

        await AssertAskedAsync(fixture, cycle: 2);
        Assert.Single(fixture.States, AudioProcessingState.Running);
        AssertAllReleased(fixture);
    }

    /// <summary>
    /// Many sleeps in quick succession, partly before the previous one was handled, must end with one question about the last one and no route. Prevents
    /// operations of an older cycle that change the state of a newer one.
    /// </summary>
    [Fact]
    public async Task RapidCyclesEndWithOneQuestion()
    {
        const int Cycles = 20;
        Fixture fixture = await StartAsync();
        for (int i = 0; i < Cycles; i++)
        {
            Sleep(fixture);
            Wake(fixture);
            fixture.Time.Advance(TimeSpan.FromMilliseconds(700));
            await Task.Yield();
        }

        await AssertAskedAsync(fixture, Cycles);
        await PassTwoMinutesAsync(fixture);
        AssertAsks(fixture, Cycles);
        Assert.Single(fixture.Routes);
        Assert.Single(fixture.States, AudioProcessingState.Running);
    }

    /// <summary>
    /// A sleep that was announced but did not happen, and whose end is never reported, must not leave processing suspended forever. A real sleep that begins
    /// after that must count as a new one. Prevents silence until the application is restarted.
    /// </summary>
    [Fact]
    public async Task MissingResumeNotificationIsReplacedByATimeLimit()
    {
        Fixture fixture = await StartAsync();
        fixture.Power.Raise(SystemPowerEvent.Suspending);
        await fixture.WaitForStateAsync(AudioProcessingState.SleepSuspended);
        await AssertAskedAsync(fixture, cycle: 1);
        Assert.Contains(fixture.Log.Entries, entry => entry.Event == LogEvents.SleepDidNotHappen);

        fixture.Power.SleepSilently(Night);
        Wake(fixture);
        await AssertAskedAsync(fixture, cycle: 2);
        Assert.Single(fixture.Routes);
    }

    /// <summary>
    /// The audio services can fail for some seconds after a resume. The application must keep looking within the waiting period and must not report an
    /// error. Prevents a lost question because the first query came too early.
    /// </summary>
    [Fact]
    public async Task TemporaryServiceFailureOnlyDelaysTheQuestion()
    {
        Fixture fixture = await StartAsync();
        Sleep(fixture);
        await fixture.WaitForStateAsync(AudioProcessingState.SleepSuspended);
        fixture.DiscoveryException = new InvalidOperationException("The audio service is not running.");
        Wake(fixture);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.WaitingAfterSleep);
        Assert.Null(fixture.Controller.Status.Failure);

        fixture.DiscoveryException = null; // No notification follows, so only the regular check can find the output.
        await AssertAskedAsync(fixture, cycle: 1);
    }

    /// <summary>
    /// A confirmed start that fails for a moment must be repeated a few times, because the services or the format of a device can need time. Prevents an
    /// error message for a problem that solves itself.
    /// </summary>
    [Fact]
    public async Task ConfirmedStartIsRepeatedAfterATemporaryError()
    {
        Fixture fixture = await StartAsync();
        await SleepUntilAskedAsync(fixture);
        fixture.PlaybackStartException = new AudioRoutePlaybackException(new IOException("The device is not ready."));
        fixture.OnPlaybackStart = () => { if (fixture.Routes.Count == 2) fixture.PlaybackStartException = null; };
        Task confirmation = fixture.Controller.ConfirmResumeAsync(1);
        await fixture.AdvanceUntilAsync(() => confirmation.IsCompleted);

        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(3, fixture.Routes.Count);
        Assert.DoesNotContain(AudioProcessingState.Off, fixture.States);
        await StopAndCheckAsync(fixture);
    }

    /// <summary>
    /// A permanent error of the output, for example a new format that the route does not support, must end after a few attempts with the original outputs and
    /// the same question, which can be answered again. Prevents a silent computer and endless attempts.
    /// </summary>
    [Fact]
    public async Task PermanentErrorKeepsTheOriginalOutputsAndTheQuestion()
    {
        Fixture fixture = await StartAsync();
        await SleepUntilAskedAsync(fixture);
        var error = new AudioRoutePlaybackException(new NotSupportedException("The format is not supported."));
        fixture.PlaybackStartException = error;
        Task confirmation = fixture.Controller.ConfirmResumeAsync(1);
        await fixture.AdvanceUntilAsync(() => confirmation.IsCompleted);

        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.AwaitingConfirmation, AudioProcessingFailure.OutputFailed, error, Output, SleepCycle: 1), fixture.Controller.Status);
        Assert.Equal(1 + 3, fixture.Routes.Count);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
        AssertAllReleased(fixture);
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(1 + 3, fixture.Routes.Count);

        fixture.PlaybackStartException = null;
        await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await StopAndCheckAsync(fixture);
    }

    /// <summary>
    /// The confirmation must check the output and the virtual device at that moment. Each problem must be reported at once, without opening a route or
    /// writing a default output. Prevents playback through a stale device, and sound for a program that records from the virtual device.
    /// </summary>
    /// <param name="expected">The problem.</param>
    [Theory]
    [InlineData(AudioProcessingFailure.InvalidOutput)]
    [InlineData(AudioProcessingFailure.VirtualEndpointMissing)]
    [InlineData(AudioProcessingFailure.VirtualEndpointInUse)]
    public async Task ConfirmationChecksEverythingAgain(AudioProcessingFailure expected)
    {
        Fixture fixture = await StartAsync();
        await SleepUntilAskedAsync(fixture);
        int requests = fixture.Defaults.Requests.Count;
        fixture.Endpoints = expected switch
        {
            AudioProcessingFailure.InvalidOutput => Snapshot(1, Other),
            AudioProcessingFailure.VirtualEndpointMissing => Snapshot(0, Output),
            _ => Snapshot(1, Output) with { VirtualEndpointError = new AudioRoutingException(expected, "Recording applications: recorder.", detail: "recorder") },
        };
        await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout);

        AudioProcessingStatus status = fixture.Controller.Status;
        Assert.Equal((AudioProcessingState.AwaitingConfirmation, expected, Output, 1), (status.State, status.Failure, status.Output, status.SleepCycle));
        Assert.Single(fixture.Routes);
        Assert.Equal(requests, fixture.Defaults.Requests.Count);
        await fixture.Controller.DeclineResumeAsync(1).WaitAsync(Timeout);
        Assert.Equal(Off, fixture.Controller.Status);
    }

    /// <summary>
    /// The switch on the main page must also work while the question is open. It starts on the selected output, which can be another one. Prevents an
    /// application that cannot be used when the dialog could not be shown.
    /// </summary>
    [Fact]
    public async Task ExplicitStartReplacesTheQuestion()
    {
        Fixture fixture = await StartAsync(Output, Other);
        await SleepUntilAskedAsync(fixture);
        await fixture.Controller.StartAsync(Other.Id).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(Other.Id, fixture.Routes[1].PlaybackId);
        await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout);
        await fixture.Controller.DeclineResumeAsync(1).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await StopAndCheckAsync(fixture);
    }

    /// <summary>
    /// A default output that the user changed in Windows after the sleep must stay, while the other role is restored independently. The question about the
    /// original device remains, and the confirmed route later returns what it found. Prevents an application that takes the choice of the user back.
    /// </summary>
    [Fact]
    public async Task ManualChangeAfterTheSleepIsKept()
    {
        Fixture fixture = await SleepWithoutOutputAsync();
        fixture.Defaults.Current = fixture.Defaults.Current with { ConsoleId = Other.Id };
        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.AwaitingConfirmation);
        DefaultRenderEndpoints manual = Originals with { ConsoleId = Other.Id };
        Assert.Equal(manual, fixture.Defaults.Current);
        AssertNothingPending(fixture);

        fixture.Defaults.Current = manual = new(Other.Id, Other.Id, OutputId);
        fixture.Monitor.Raise();
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(manual, fixture.Defaults.Current);

        await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout);
        Assert.Equal(new(VirtualId, VirtualId, OutputId), fixture.Defaults.Current);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(manual, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// When Windows has already moved both roles to a physical output during the sleep, the restoration must write nothing. Prevents needless changes of the
    /// Windows settings.
    /// </summary>
    [Fact]
    public async Task OutputsThatWindowsHasRestoredAreNotWritten()
    {
        Fixture fixture = await StartAsync();
        Sleep(fixture);
        await fixture.WaitForStateAsync(AudioProcessingState.SleepSuspended);
        fixture.Defaults.Current = Originals;
        int requests = fixture.Defaults.Requests.Count;
        Wake(fixture);
        await AssertAskedAsync(fixture, cycle: 1);
        Assert.Equal(requests, fixture.Defaults.Requests.Count);
    }

    /// <summary>
    /// When an original default output other than the processing output is missing, the question must still appear, and that role must be restored later and
    /// independently, also after a refusal. Prevents a forgotten role.
    /// </summary>
    [Fact]
    public async Task MissingOriginalOutputIsRestoredIndependently()
    {
        Fixture fixture = new() { Endpoints = Snapshot(1, Output, Other) };
        fixture.Defaults.Names[Other.Id] = Other.Name;
        fixture.Defaults.Current = Originals with { MultimediaId = Other.Id };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Sleep(fixture);
        fixture.RemoveFromList(Other);
        Wake(fixture);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.AwaitingConfirmation);
        Assert.Equal([Other.Name], fixture.Controller.Status.Restoration!.OutputNames);
        Assert.Equal(Originals with { MultimediaId = VirtualId }, fixture.Defaults.Current);

        await fixture.Controller.DeclineResumeAsync(1).WaitAsync(Timeout);
        Assert.Equal([Other.Name], fixture.Controller.Status.Restoration!.OutputNames);
        fixture.Connect(Other);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);
        Assert.Equal(Originals with { MultimediaId = Other.Id }, fixture.Defaults.Current);
        Assert.Equal(Off, fixture.Controller.Status);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// Closing must work in every phase after a sleep: it restores what is possible, leaves the rest to the next start, ends every wait and removes every
    /// subscription. Prevents work that continues in a closed application.
    /// </summary>
    /// <param name="state">The phase.</param>
    [Theory]
    [InlineData(AudioProcessingState.SleepSuspended)]
    [InlineData(AudioProcessingState.WaitingAfterSleep)]
    [InlineData(AudioProcessingState.Suspended)]
    [InlineData(AudioProcessingState.AwaitingConfirmation)]
    public async Task ClosingWorksInEveryPhase(AudioProcessingState state)
    {
        Fixture fixture = await ReachAsync(state);
        bool isMissing = state is AudioProcessingState.WaitingAfterSleep or AudioProcessingState.Suspended;
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);

        Assert.Equal(AudioProcessingState.Off, fixture.Controller.Status.State);
        Assert.Equal(isMissing ? Switched : Originals, fixture.Defaults.Current);
        Assert.Equal(isMissing, fixture.Store.Content is not null);
        Assert.False(fixture.Store.IsOwned);
        Assert.False(fixture.Power.IsObserved);
        Assert.False(fixture.Monitor.IsObserved);
        AudioProcessingState[] states = [.. fixture.States];
        await PassTwoMinutesAsync(fixture);
        Assert.Equal(states, fixture.States);
        Assert.Single(fixture.Routes);
    }

    /// <summary>
    /// While the application is asked to close, a returned output must not lead to the question. After the request was canceled, the question follows. The
    /// open question must block nothing either. Prevents two dialogs at the same time.
    /// </summary>
    [Fact]
    public async Task ExitRequestPostponesTheQuestion()
    {
        Fixture fixture = await SleepAndTimeOutAsync();
        Assert.NotNull(await fixture.Controller.RequestExitAsync().WaitAsync(Timeout));
        Assert.Equal(AudioProcessingState.Suspended, fixture.Controller.Status.State);
        await fixture.Controller.CancelExitAsync().WaitAsync(Timeout);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Suspended, Output: Output, SleepCycle: 1), fixture.Controller.Status);

        fixture.Connect(Output);
        await AssertAskedAsync(fixture, cycle: 1);
        Assert.Null(await fixture.Controller.RequestExitAsync().WaitAsync(Timeout));
        await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout);
        Assert.Single(fixture.Routes);
        await fixture.Controller.CancelExitAsync().WaitAsync(Timeout);
        AssertAsks(fixture, cycle: 1);
        await fixture.Controller.ConfirmResumeAsync(1).WaitAsync(Timeout);
        await StopAndCheckAsync(fixture);
    }

    /// <summary>
    /// While the application is asked to close and an original default output is still missing, the return of the processing output must change nothing,
    /// because the user can still cancel. After that the question follows. Prevents default outputs that move while the dialog before closing is open.
    /// </summary>
    [Fact]
    public async Task ExitRequestKeepsTheRoutingWhileAnOriginalOutputIsMissing()
    {
        Fixture fixture = new() { Endpoints = Snapshot(1, Output, Other) };
        fixture.Defaults.Names[Other.Id] = Other.Name;
        fixture.Defaults.Current = Originals with { MultimediaId = Other.Id };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Sleep(fixture);
        fixture.RemoveFromList(Output);
        fixture.RemoveFromList(Other);
        Wake(fixture);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.WaitingAfterSleep);
        Assert.NotNull(await fixture.Controller.RequestExitAsync().WaitAsync(Timeout));

        fixture.Connect(Output);
        await PassTwoMinutesAsync(fixture);
        Assert.DoesNotContain(AudioProcessingState.AwaitingConfirmation, fixture.States);
        Assert.Equal(Switched, fixture.Defaults.Current);
        Assert.True(fixture.Store.IsOwned);

        await fixture.Controller.CancelExitAsync().WaitAsync(Timeout);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.AwaitingConfirmation);
        Assert.Equal(Originals with { MultimediaId = VirtualId }, fixture.Defaults.Current);
        Assert.Equal([Other.Name], fixture.Controller.Status.Restoration!.OutputNames);
        Assert.Single(fixture.Routes);
    }

    /// <summary>
    /// An application that ended during or after the sleep must only restore the outputs at the next start. The earlier request must not turn processing on
    /// and must not ask. Prevents processing that starts after a crash.
    /// </summary>
    /// <param name="state">The phase in which the application crashed.</param>
    [Theory]
    [InlineData(AudioProcessingState.SleepSuspended)]
    [InlineData(AudioProcessingState.WaitingAfterSleep)]
    public async Task CrashAroundTheSleepOnlyRestoresTheOutputs(AudioProcessingState state)
    {
        Fixture crashed = await ReachAsync(state);
        crashed.Defaults.Disconnected.Clear();
        var next = new Fixture(crashed.Defaults, new(crashed.Store.Content));
        await next.Controller.RecoverAsync().WaitAsync(Timeout);
        Wake(next);
        await PassTwoMinutesAsync(next);

        Assert.Equal(Off, next.Controller.Status);
        Assert.Equal(Originals, next.Defaults.Current);
        Assert.Empty(next.Routes);
        AssertNothingPending(next);
    }

    /// <summary>
    /// A power notification must return at once, even while an audio operation holds the lifecycle for a long time, because Windows waits for it before it
    /// sleeps. Prevents an application that delays the sleep.
    /// </summary>
    [Fact]
    public async Task NotificationDoesNotWaitForAnAudioOperation()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var fixture = new Fixture { OnPlaybackStart = () => { started.Set(); Assert.True(release.Wait(Timeout)); } };
        Task start = fixture.Controller.StartAsync(OutputId);
        Assert.True(started.Wait(Timeout));

        Task notification = Task.Run(() => Sleep(fixture));
        Task first = await Task.WhenAny(notification, Task.Delay(Timeout));
        Assert.Same(notification, first);
        Assert.False(start.IsCompleted);
        release.Set();
        await start.WaitAsync(Timeout);
        fixture.OnPlaybackStart = null;
        Wake(fixture);
        await AssertAskedAsync(fixture, cycle: 1);
    }

    /// <summary>Announces a sleep and lets the clocks run as if the computer had slept for a night.</summary>
    /// <param name="fixture">The fixture.</param>
    private static void Sleep(Fixture fixture)
    {
        fixture.Power.Raise(SystemPowerEvent.Suspending);
        fixture.Power.SleepSilently(Night);
    }

    /// <summary>Reports that the computer resumed and a user operates it.</summary>
    /// <param name="fixture">The fixture.</param>
    private static void Wake(Fixture fixture)
    {
        fixture.Power.Raise(SystemPowerEvent.Resumed);
        fixture.Power.Raise(SystemPowerEvent.ResumedByUser);
    }

    /// <summary>Lets the computer sleep in the middle of an operation.</summary>
    /// <param name="fixture">The fixture.</param>
    /// <param name="isAnnounced">Whether Windows announces the sleep.</param>
    private static void Interrupt(Fixture fixture, bool isAnnounced)
    {
        if (isAnnounced) Sleep(fixture);
        else fixture.Power.SleepSilently(Night);
    }

    /// <summary>Adds the output to the device list without a notification.</summary>
    /// <param name="fixture">The fixture.</param>
    private static void ReturnUnnoticed(Fixture fixture)
    {
        fixture.Defaults.Disconnected.Remove(OutputId);
        fixture.Endpoints = fixture.Endpoints with { OutputDevices = [.. fixture.Endpoints.OutputDevices, Output] };
    }

    /// <summary>Lets the computer sleep and resume, and waits for the question.</summary>
    /// <param name="fixture">The running fixture.</param>
    internal static async Task SleepUntilAskedAsync(Fixture fixture)
    {
        int cycle = fixture.Controller.Status.SleepCycle + 1;
        Sleep(fixture);
        Wake(fixture);
        await AssertAskedAsync(fixture, cycle);
    }

    /// <summary>Lets the output disappear during the sleep and waits until the application waits for it.</summary>
    /// <returns>The waiting fixture.</returns>
    internal static async Task<Fixture> SleepWithoutOutputAsync()
    {
        Fixture fixture = await StartAsync(Output, Other);
        Sleep(fixture);
        fixture.RemoveFromList(Output);
        Wake(fixture);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.WaitingAfterSleep);
        return fixture;
    }

    /// <summary>As <see cref="SleepWithoutOutputAsync"/>, until the waiting period is over.</summary>
    /// <returns>The suspended fixture.</returns>
    internal static async Task<Fixture> SleepAndTimeOutAsync()
    {
        Fixture fixture = await SleepWithoutOutputAsync();
        for (long started = Environment.TickCount64; fixture.Controller.Status.State != AudioProcessingState.Suspended; await Task.Delay(1))
        {
            Assert.True(Environment.TickCount64 - started < Timeout.TotalMilliseconds, "The waiting period did not end.");
            fixture.Time.Advance(EndpointWatch.RetryInterval);
        }

        return fixture;
    }

    /// <summary>Brings a fixture into a phase after a sleep.</summary>
    /// <param name="state">The phase.</param>
    /// <returns>The fixture.</returns>
    private static async Task<Fixture> ReachAsync(AudioProcessingState state)
    {
        if (state == AudioProcessingState.WaitingAfterSleep) return await SleepWithoutOutputAsync();
        if (state == AudioProcessingState.Suspended) return await SleepAndTimeOutAsync();
        Fixture fixture = await StartAsync();
        Sleep(fixture);
        if (state == AudioProcessingState.AwaitingConfirmation) Wake(fixture);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == state);
        return fixture;
    }

    /// <summary>Lets time pass until the question is open, and checks it.</summary>
    /// <param name="fixture">The fixture.</param>
    /// <param name="cycle">The expected sleep.</param>
    private static async Task AssertAskedAsync(Fixture fixture, int cycle)
    {
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status is { State: AudioProcessingState.AwaitingConfirmation } status && status.SleepCycle == cycle);
        AssertAsks(fixture, cycle);
    }

    /// <summary>Checks that the question is open, the default outputs were given back, and nothing is left to restore.</summary>
    /// <param name="fixture">The fixture.</param>
    /// <param name="cycle">The expected sleep.</param>
    private static void AssertAsks(Fixture fixture, int cycle)
    {
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.AwaitingConfirmation, Output: Output, SleepCycle: cycle), fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
        AssertAllReleased(fixture);
    }

    /// <summary>Turns processing off and checks that everything is as before the first start.</summary>
    /// <param name="fixture">The running fixture.</param>
    private static async Task StopAndCheckAsync(Fixture fixture)
    {
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertAllReleased(fixture);
        AssertNothingPending(fixture);
    }

    /// <summary>Waits for a condition that needs no simulated time.</summary>
    /// <param name="condition">The expected condition.</param>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (long started = Environment.TickCount64; !condition(); await Task.Delay(1)) Assert.True(Environment.TickCount64 - started < Timeout.TotalMilliseconds, "The condition was not reached.");
    }

    /// <summary>Lets much more time pass than any waiting period of the application has, in steps that wake every retry.</summary>
    /// <param name="fixture">The fixture.</param>
    internal static async Task PassTwoMinutesAsync(Fixture fixture)
    {
        const int Steps = 40;
        for (int step = 0; step < Steps; step++)
        {
            fixture.Time.Advance(TimeSpan.FromSeconds(3));
            await Task.Delay(1);
        }
    }
}
