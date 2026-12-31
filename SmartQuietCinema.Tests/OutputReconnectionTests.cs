using SmartQuietCinema.Core.DSP;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.AudioProcessingFixture;
using Fixture = SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Exercises the loss and return of the selected output during active processing. Devices, default outputs, notifications and time are
/// simulated: no test opens an audio device, changes the audio routing of the computer, or waits for a real time limit. The tests do not show
/// how a physical device or Windows behaves.
/// </summary>
public sealed class OutputReconnectionTests
{
    private static readonly TimeSpan Timeout = Fixture.Timeout;
    private static readonly TimeSpan Window = OutputReconnection.Window;
    private static readonly TimeSpan Retry = OutputReconnection.RetryInterval;
    /// <summary>A short time in the scale of the simulated clock, to place an event just before or after a limit.</summary>
    private static readonly TimeSpan Moment = TimeSpan.FromMilliseconds(100);
    private static readonly AudioOutputDevice Other = new("other", "Monitor", IsRouteTarget: true);
    private static readonly DefaultRenderEndpoints Originals = new(OutputId, OutputId, OutputId);
    private static readonly DefaultRenderEndpoints Switched = new(VirtualId, VirtualId, OutputId);
    private static readonly AudioProcessingStatus Off = new(AudioProcessingState.Off);
    private static readonly AudioProcessingStatus Running = new(AudioProcessingState.Running);
    private static readonly AudioProcessingStatus Reconnecting = new(AudioProcessingState.Reconnecting, Output: Output);
    private static readonly AudioProcessingStatus TimedOut = new(AudioProcessingState.Suspended, Output: Output);

    /// <summary>
    /// Losing the output must release the streams and wait, without changing a default output, giving up the ownership, or opening another
    /// device. Prevents the sound of a film from continuing on laptop speakers when headphones disconnect at night.
    /// </summary>
    [Fact]
    public async Task LossSuspendsProcessingAndKeepsTheSilentRouting()
    {
        Fixture fixture = await StartAsync(Output, Other);
        string? stored = fixture.Store.Content;
        int requests = fixture.Defaults.Requests.Count;

        await LoseOutputAsync(fixture);

        Assert.Equal(Reconnecting, fixture.Controller.Status);
        Assert.Equal(Window - Retry, fixture.Controller.ReconnectionTimeRemaining);
        Assert.True(Assert.Single(fixture.Routes).IsReleased);
        Assert.Equal(Switched, fixture.Defaults.Current);
        Assert.Equal(requests, fixture.Defaults.Requests.Count);
        Assert.Equal(stored, fixture.Store.Content);
        Assert.True(fixture.Store.IsOwned);
    }

    /// <summary>
    /// The same output must continue by itself when it returns in time. The route must be new and silent until it has captured new audio, and no
    /// default output may be written. Prevents replaying audio from before the interruption and repeated changes of the Windows settings.
    /// </summary>
    [Fact]
    public async Task ReturningOutputContinuesWithoutStaleAudio()
    {
        const int Frames = 480; // One 10 ms packet, which is less than the prefill.
        Fixture fixture = await StartAsync();
        int requests = fixture.Defaults.Requests.Count;
        fixture.Routes[0].Capture.Push([.. Enumerable.Repeat(0.5f, 10 * Frames * AudioStreamFormat.RouteFormat.Channels)]);
        await LoseOutputAsync(fixture);

        await ReturnOutputAsync(fixture, Output);
        await fixture.WaitForStateAsync(AudioProcessingState.Running);

        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(2, fixture.Routes.Count);
        Assert.Equal((VirtualId, OutputId), (fixture.Routes[1].CaptureId, fixture.Routes[1].PlaybackId));
        Assert.All(fixture.Routes[1].Playback.Pull(Frames), sample => Assert.Equal(0f, sample));
        Assert.Equal(requests, fixture.Defaults.Requests.Count);
        Assert.Equal(TimeSpan.Zero, fixture.Controller.ReconnectionTimeRemaining);

        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertAllReleased(fixture);
    }

    /// <summary>
    /// After the waiting period the attempts must end, processing must stay suspended, and a later return must not start playback. The user can
    /// then continue on the returned output. Prevents sound that starts at a time when nobody expects it anymore.
    /// </summary>
    [Fact]
    public async Task TimeoutEndsTheAttemptsUntilTheUserDecides()
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        await LetTheWindowEndAsync(fixture);

        Assert.Equal(TimedOut, fixture.Controller.Status);
        Assert.Equal(TimeSpan.Zero, fixture.Controller.ReconnectionTimeRemaining);
        Assert.Equal(Switched, fixture.Defaults.Current);
        Assert.True(fixture.Store.IsOwned);

        int timers = fixture.Time.CreatedTimers;
        fixture.Connect(Output);
        fixture.Time.Advance(2 * Window);
        Assert.Equal(timers, fixture.Time.CreatedTimers);
        Assert.Single(fixture.Routes);
        Assert.Equal([AudioProcessingState.Starting, AudioProcessingState.Running, AudioProcessingState.Reconnecting, AudioProcessingState.Suspended], fixture.States);

        await fixture.Controller.ResumeAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        AssertAllReleased(fixture);
    }

    /// <summary>
    /// An output that returns just before the limit must continue, because the attempt at the limit still sees it, and an output that returns just
    /// after the limit must not. Prevents an undefined result when both events nearly coincide.
    /// </summary>
    /// <param name="isInTime">Whether the output returns before the limit.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReturnNearTheLimitHasOneResult(bool isInTime)
    {
        Fixture fixture = await StartAsync();
        await LoseOutputAsync(fixture);
        await AdvanceWhileAbsentAsync(fixture, untilRemaining: Moment);
        if (isInTime)
        {
            await ReturnOutputAsync(fixture, Output);
            await fixture.WaitForStateAsync(AudioProcessingState.Running);
            Assert.Equal(2, fixture.Routes.Count);
        }
        else
        {
            await LetTheWindowEndAsync(fixture);
            fixture.Connect(Output);
            Assert.Equal(TimedOut, fixture.Controller.Status);
            Assert.Single(fixture.Routes);
        }

        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        AssertAllReleased(fixture);
    }

    /// <summary>
    /// Selecting another output while waiting must continue there at once, and the return of the first output must not change that. Prevents
    /// sound from jumping back to a device the user has given up, and forcing the user to wait.
    /// </summary>
    /// <param name="isWindowOver">Whether the user selects after the waiting period instead of during it.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectionOfAnotherOutputIsFinal(bool isWindowOver)
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        if (isWindowOver) await LetTheWindowEndAsync(fixture);

        await fixture.Controller.ResumeAsync(Other.Id).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        fixture.Connect(Output);
        fixture.Time.Advance(2 * Window);
        await fixture.Controller.RecoverAsync().WaitAsync(Timeout); // Passes the lifecycle semaphore, so every earlier operation has ended.

        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal([OutputId, Other.Id], fixture.Routes.Select(route => route.PlaybackId));
        Assert.False(fixture.Routes[1].IsReleased);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertAllReleased(fixture);
    }

    /// <summary>
    /// A selection that arrives while the first output is just being reopened must win, and only one route may remain. Prevents two playback
    /// streams and an automatic result that replaces an explicit decision.
    /// </summary>
    [Fact]
    public async Task SelectionWinsOverAReconnectionInProgress()
    {
        using var opening = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        fixture.OnPlaybackStart = () => { opening.Set(); Assert.True(release.Wait(Timeout)); };
        await ReturnOutputAsync(fixture, Output);
        Assert.True(opening.Wait(Timeout));

        Task selection = fixture.Controller.ResumeAsync(Other.Id);
        fixture.OnPlaybackStart = null;
        release.Set();
        await selection.WaitAsync(Timeout);

        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal([OutputId, OutputId, Other.Id], fixture.Routes.Select(route => route.PlaybackId));
        Assert.Equal([true, true, false], fixture.Routes.Select(route => route.IsReleased));
        Assert.False(fixture.Routes[1].Capture.Started); // The replaced attempt ended before it could play anything.
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        AssertAllReleased(fixture);
    }

    /// <summary>
    /// A selection that arrives directly after the first output was reopened must replace that route, while selecting the same output must keep it.
    /// </summary>
    /// <param name="selectsOther">Whether the user selected the other output.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectionAfterAReconnectionReplacesOnlyAnotherOutput(bool selectsOther)
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        await ReturnOutputAsync(fixture, Output);
        await fixture.WaitForStateAsync(AudioProcessingState.Running);

        await fixture.Controller.ResumeAsync(selectsOther ? Other.Id : OutputId).WaitAsync(Timeout);

        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(selectsOther ? [OutputId, OutputId, Other.Id] : [OutputId, OutputId], fixture.Routes.Select(route => route.PlaybackId));
        Assert.False(fixture.Routes[^1].IsReleased);
        Assert.All(fixture.Routes.SkipLast(1), route => Assert.True(route.IsReleased));
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// Turning processing off while waiting must end the wait for good. With a missing original output nothing may be guessed: the role stays on
    /// the silent virtual device and the recovery state is kept. When the output returns, only the routing is restored. Prevents both a
    /// reactivation after the user said no and lost recovery data.
    /// </summary>
    [Fact]
    public async Task TurningOffEndsTheWaitAndKeepsUnresolvedRecoveryData()
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        Assert.Empty(await fixture.Controller.FindOutputsRestoredByStopAsync().WaitAsync(Timeout));
        int requests = fixture.Defaults.Requests.Count;

        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        AssertWaitsForOutput(fixture);
        AssertStillPending(fixture);
        Assert.Equal(requests, fixture.Defaults.Requests.Count);

        fixture.Connect(Output);
        await fixture.Controller.ResumeAsync(OutputId).WaitAsync(Timeout);
        await fixture.Controller.ResumeAsync(Other.Id).WaitAsync(Timeout);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);

        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Single(fixture.Routes);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// When another device was the default output before, the user must be able to learn its name before turning processing off, because sound
    /// returns to it. Prevents unexpected playback on a monitor or on speakers without a warning.
    /// </summary>
    [Fact]
    public async Task OtherDeviceThatWouldPlayAgainIsNamedBeforeTurningOff()
    {
        var fixture = new Fixture(new() { Current = new(Other.Id, OutputId, OutputId) }) { Endpoints = Snapshot(1, Output, Other) };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Empty(await fixture.Controller.FindOutputsRestoredByStopAsync().WaitAsync(Timeout));
        await LoseOutputAsync(fixture);

        Assert.Equal([Other.Name], await fixture.Controller.FindOutputsRestoredByStopAsync().WaitAsync(Timeout));
        Assert.Equal(new(VirtualId, VirtualId, OutputId), fixture.Defaults.Current);

        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(new(Other.Id, VirtualId, OutputId), fixture.Defaults.Current);
        AssertWaitsForOutput(fixture);
    }

    /// <summary>
    /// Turning processing off or closing the application while an attempt is opening the output must cancel the attempt before it is announced as
    /// running. Prevents a short burst of sound after the user turned processing off.
    /// </summary>
    /// <param name="isShutdown">Whether the application closes instead of the user turning processing off.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EndingDuringAnAttemptPreventsPlayback(bool isShutdown)
    {
        using var opening = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Fixture fixture = await StartAsync();
        await LoseOutputAsync(fixture);
        fixture.OnPlaybackStart = () => { opening.Set(); Assert.True(release.Wait(Timeout)); };
        await ReturnOutputAsync(fixture, Output);
        Assert.True(opening.Wait(Timeout));

        Task end = isShutdown ? fixture.Controller.DisposeAsync().AsTask() : fixture.Controller.StopAsync();
        release.Set();
        await end.WaitAsync(Timeout);

        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal([AudioProcessingState.Starting, AudioProcessingState.Running, AudioProcessingState.Reconnecting, AudioProcessingState.Stopping, AudioProcessingState.Off], fixture.States);
        Assert.Equal(Originals, fixture.Defaults.Current);
        Assert.False(fixture.Routes[1].Capture.Started);
        AssertAllReleased(fixture);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// Closing the application while it waits must end the wait, stop listening for devices, and keep the recovery state of a missing original
    /// output for the next start. Prevents background work after shutdown and a permanently silent computer.
    /// </summary>
    [Fact]
    public async Task ShutdownWhileWaitingKeepsRecoveryDataAndStopsListening()
    {
        Fixture fixture = await StartAsync();
        await LoseOutputAsync(fixture);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);

        Assert.False(fixture.Monitor.IsObserved);
        AssertWaitsForOutput(fixture);
        AssertStillPending(fixture);
        fixture.Connect(Output);
        fixture.Time.Advance(2 * Window);
        await fixture.Controller.ResumeAsync(OutputId).WaitAsync(Timeout);
        Assert.Single(fixture.Routes);
        AssertStillPending(fixture);

        var next = new Fixture(fixture.Defaults, new(fixture.Store.Content));
        await next.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(Off, next.Controller.Status);
        Assert.Equal(Originals, next.Defaults.Current);
        AssertNothingPending(next);
    }

    /// <summary>
    /// After a forced termination while waiting, the next start must keep the recovery state as long as the original output is missing and restore
    /// it later. Processing must not start by itself. Prevents losing the original output and guessing another one.
    /// </summary>
    [Fact]
    public async Task CrashWhileWaitingIsRecoveredWhenTheOutputIsBack()
    {
        Fixture crashed = await StartAsync(Output, Other);
        await LoseOutputAsync(crashed);

        var next = new Fixture(crashed.Defaults, new(crashed.Store.Content)) { Endpoints = Snapshot(1, Other) };
        await next.Controller.RecoverAsync().WaitAsync(Timeout);
        AssertWaitsForOutput(next);
        AssertStillPending(next);

        next.Connect(Output);
        await next.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(Off, next.Controller.Status);
        Assert.Equal(Originals, next.Defaults.Current);
        Assert.Empty(next.Routes);
        AssertNothingPending(next);
    }

    /// <summary>
    /// Many notifications for one loss and one return must cause one interruption and one new route. Prevents repeated messages and concurrent
    /// streams, because Windows reports one Bluetooth device as several changes.
    /// </summary>
    [Fact]
    public async Task DuplicateNotificationsCauseOneReaction()
    {
        const int Notifications = 20;
        Fixture fixture = await StartAsync();
        int timers = fixture.Time.CreatedTimers;
        fixture.Disconnect();
        Parallel.For(0, Notifications, _ => fixture.Monitor.Raise());
        await fixture.Time.WaitForNewTimerAsync(timers);
        Assert.Equal(Reconnecting, fixture.Controller.Status);

        fixture.Connect(Output);
        Parallel.For(0, Notifications, _ => fixture.Monitor.Raise());
        fixture.Time.Advance(Retry);
        await fixture.WaitForStateAsync(AudioProcessingState.Running);
        Parallel.For(0, Notifications, _ => fixture.Monitor.Raise());
        await fixture.Controller.RecoverAsync().WaitAsync(Timeout);

        Assert.Equal(2, fixture.Routes.Count);
        Assert.Equal([AudioProcessingState.Starting, AudioProcessingState.Running, AudioProcessingState.Reconnecting, AudioProcessingState.Running], fixture.States);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        AssertAllReleased(fixture);
    }

    /// <summary>
    /// Every loss after stable playback must get a full waiting period and exactly one new route. Prevents a second loss that is not handled, and
    /// streams that accumulate over an evening.
    /// </summary>
    [Fact]
    public async Task RepeatedLossesAreHandledTheSameWay()
    {
        const int Cycles = 4;
        Fixture fixture = await StartAsync();
        for (int cycle = 1; cycle <= Cycles; cycle++)
        {
            fixture.Time.Advance(TimeSpan.FromMinutes(1));
            await LoseOutputAsync(fixture);
            Assert.Equal(Window - Retry, fixture.Controller.ReconnectionTimeRemaining);
            await ReturnOutputAsync(fixture, Output);
            await fixture.WaitForStateAsync(AudioProcessingState.Running);
            Assert.Equal(cycle + 1, fixture.Routes.Count);
            Assert.Equal([fixture.Routes[^1]], fixture.Routes.Where(route => !route.IsReleased));
        }

        Assert.Equal(2, fixture.Defaults.Requests.Count);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// A connection that fails shortly after every reconnection must not get a new waiting period each time. After the limit of the first period
    /// the application must stop trying. Prevents endless attempts and interrupted fragments of sound with a weak Bluetooth connection.
    /// </summary>
    [Fact]
    public async Task UnstableConnectionDoesNotExtendTheWait()
    {
        Fixture fixture = await StartAsync();
        fixture.Time.Advance(TimeSpan.FromMinutes(1));
        TimeSpan previous = Window;
        int losses = 0;
        while (true)
        {
            int timers = fixture.Time.CreatedTimers;
            fixture.Routes[^1].Playback.Fail(new AudioRoutePlaybackException(new IOException("The connection was lost.")));
            await fixture.WaitForStateAsync(AudioProcessingState.Reconnecting);
            TimeSpan remaining = fixture.Controller.ReconnectionTimeRemaining;
            Assert.True(++losses == 1 ? remaining == Window : remaining < previous, $"Loss {losses}: {remaining} after {previous}.");
            previous = remaining;
            // The clock may only move after the controller started its pause, otherwise the pause would begin too late and never end.
            await fixture.Time.WaitForNewTimerAsync(timers);
            if (remaining <= Retry) break;
            fixture.Time.Advance(Retry);
            await fixture.WaitForStateAsync(AudioProcessingState.Running);
        }

        fixture.Defaults.Disconnected.Add(OutputId);
        fixture.Endpoints = Snapshot(1);
        fixture.Time.Advance(Retry);
        await fixture.WaitForStateAsync(AudioProcessingState.Suspended);
        Assert.True(losses <= Window / Retry + 1, $"{losses} losses.");
        AssertAllReleased(fixture);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// An output that is listed before it accepts a stream must be tried again after a pause and continue when it is ready. Prevents giving up
    /// because Windows reported a Bluetooth device too early.
    /// </summary>
    [Fact]
    public async Task OutputThatIsNotReadyIsTriedAgain()
    {
        const int Failures = 5;
        Fixture fixture = await StartAsync();
        await LoseOutputAsync(fixture);
        fixture.PlaybackStartException = new AudioRoutePlaybackException(new IOException("Not ready."));
        await ReturnOutputAsync(fixture, Output);
        for (int i = 1; i < Failures; i++) await AdvanceToNextTimerAsync(fixture, Retry);
        await fixture.Time.WaitForNewTimerAsync(0);
        Assert.Equal(Reconnecting, fixture.Controller.Status);
        Assert.Equal(1 + Failures, fixture.Routes.Count);
        Assert.All(fixture.Routes, route => Assert.True(route.IsReleased));

        fixture.PlaybackStartException = null;
        fixture.Time.Advance(Retry);
        await fixture.WaitForStateAsync(AudioProcessingState.Running);
        Assert.Equal(2 + Failures, fixture.Routes.Count);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// An output that never accepts a stream must get a limited number of attempts, and the error must be reported at the end instead of a
    /// missing device. Prevents busy retries and a misleading message.
    /// </summary>
    [Fact]
    public async Task PermanentPlaybackErrorIsReportedAfterTheLimit()
    {
        var error = new AudioRoutePlaybackException(new IOException("In use by another application."));
        Fixture fixture = await StartAsync();
        fixture.PlaybackStartException = error;
        fixture.Routes[0].Playback.Fail(new AudioRoutePlaybackException(new IOException("The stream was interrupted.")));
        await fixture.WaitForStateAsync(AudioProcessingState.Reconnecting);
        while (fixture.Controller.ReconnectionTimeRemaining > Retry) await AdvanceToNextTimerAsync(fixture, Retry);
        fixture.Time.Advance(Retry);
        await fixture.WaitForStateAsync(AudioProcessingState.Suspended);

        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Suspended, AudioProcessingFailure.OutputFailed, error, Output), fixture.Controller.Status);
        Assert.Equal(1 + (int)(Window / Retry), fixture.Routes.Count);
        AssertAllReleased(fixture);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// A new device with the same display name but another ID must not be used, neither during the wait nor after it. Prevents playing on a
    /// different device that only looks the same.
    /// </summary>
    [Fact]
    public async Task DeviceWithTheSameNameIsNotTheSameDevice()
    {
        Fixture fixture = await StartAsync();
        await LoseOutputAsync(fixture);
        await ReturnOutputAsync(fixture, Output with { Id = "replacement" });
        await fixture.Time.WaitForNewTimerAsync(0);
        Assert.Equal(Reconnecting, fixture.Controller.Status);
        await LetTheWindowEndAsync(fixture);
        Assert.Equal(TimedOut, fixture.Controller.Status);
        Assert.Single(fixture.Routes);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// A present device that is not verified hardware or does not answer audio queries yet must not be opened, but checked again. Prevents a
    /// feedback route and a missed return when Windows lists the device before its format can be read.
    /// </summary>
    [Fact]
    public async Task OutputThatCannotBeVerifiedYetIsCheckedAgain()
    {
        Fixture fixture = await StartAsync();
        await LoseOutputAsync(fixture);
        await ReturnOutputAsync(fixture, Output with { IsRouteTarget = false });
        await fixture.Time.WaitForNewTimerAsync(0);
        Assert.Single(fixture.Routes);

        fixture.Endpoints = Snapshot(1, Output);
        fixture.Time.Advance(Retry);
        await fixture.WaitForStateAsync(AudioProcessingState.Running);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// A device that Windows reports as disabled must suspend processing even if its stream reports no error, while a change of an unrelated
    /// device must not interrupt anything. Prevents a route that plays into a disabled device, and interruptions by a connected headset.
    /// </summary>
    [Fact]
    public async Task OnlyTheSelectedOutputMatters()
    {
        Fixture fixture = await StartAsync();
        fixture.Connect(Other);
        fixture.RemoveFromList(Other);
        fixture.Monitor.Raise();
        await fixture.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.False(Assert.Single(fixture.Routes).IsReleased);

        fixture.RemoveFromList(Output);
        fixture.Monitor.Raise();
        await fixture.WaitForStateAsync(AudioProcessingState.Reconnecting);
        Assert.Null(fixture.Controller.Status.Failure);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        AssertAllReleased(fixture);
    }

    /// <summary>
    /// A default output that the user changes while the application waits must be kept by the automatic reconnection and by the final
    /// restoration. Prevents overwriting a deliberate choice.
    /// </summary>
    [Fact]
    public async Task DefaultOutputChangedWhileWaitingIsRespected()
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        fixture.Defaults.Current = Switched with { ConsoleId = Other.Id };
        int requests = fixture.Defaults.Requests.Count;
        await ReturnOutputAsync(fixture, Output);
        await fixture.WaitForStateAsync(AudioProcessingState.Running);
        Assert.Equal(requests, fixture.Defaults.Requests.Count);
        Assert.Equal(Switched with { ConsoleId = Other.Id }, fixture.Defaults.Current);

        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Originals with { ConsoleId = Other.Id }, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// When the user asks to continue on a selected output, processing must receive the sound again even if a default output was changed meanwhile,
    /// and that changed output must be restored later. Prevents showing active processing that no application uses.
    /// </summary>
    [Fact]
    public async Task ExplicitContinuationTakesTheDefaultOutputsAgain()
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        fixture.Defaults.Current = Switched with { ConsoleId = Other.Id };
        await fixture.Controller.ResumeAsync(Other.Id).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(Switched, fixture.Defaults.Current);

        fixture.Defaults.Disconnected.Clear();
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Originals with { ConsoleId = Other.Id }, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// A selected output that cannot be used must leave processing suspended with the reason and allow another selection. No automatic attempt may
    /// follow. Prevents a dead end and playback on the output the user has just replaced.
    /// </summary>
    [Fact]
    public async Task FailedSelectionStaysSuspendedAndCanBeRepeated()
    {
        var error = new AudioRoutePlaybackException(new IOException("Unsupported."));
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        fixture.PlaybackStartException = error;
        await fixture.Controller.ResumeAsync(Other.Id).WaitAsync(Timeout);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Suspended, AudioProcessingFailure.OutputFailed, error, Other), fixture.Controller.Status);
        await fixture.Controller.ResumeAsync(VirtualId).WaitAsync(Timeout);
        Assert.Equal((AudioProcessingState.Suspended, AudioProcessingFailure.InvalidOutput), (fixture.Controller.Status.State, fixture.Controller.Status.Failure));

        fixture.PlaybackStartException = null;
        fixture.Connect(Output);
        fixture.Time.Advance(2 * Window);
        Assert.Equal(2, fixture.Routes.Count);
        Assert.Equal(Switched, fixture.Defaults.Current);
        await fixture.Controller.ResumeAsync(Other.Id).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// An application that starts to record from the virtual device during the interruption must prevent the reconnection, and the reason must be
    /// reported at the end. Prevents sending the sound of the computer to a recording without the check of a normal activation.
    /// </summary>
    [Fact]
    public async Task ReconnectionRepeatsTheChecksOfTheVirtualDevice()
    {
        var conflict = new AudioRoutingException(AudioProcessingFailure.VirtualEndpointInUse, "Recording applications: recorder.", detail: "recorder");
        Fixture fixture = await StartAsync();
        fixture.Endpoints = fixture.Endpoints with { VirtualEndpointError = conflict };
        fixture.Routes[0].Playback.Fail(new AudioRoutePlaybackException(new IOException("The stream was interrupted.")));
        await fixture.WaitForStateAsync(AudioProcessingState.Reconnecting);
        while (fixture.Controller.ReconnectionTimeRemaining > Retry) await AdvanceToNextTimerAsync(fixture, Retry);
        fixture.Time.Advance(Retry);
        await fixture.WaitForStateAsync(AudioProcessingState.Suspended);

        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Suspended, AudioProcessingFailure.VirtualEndpointInUse, conflict, Output), fixture.Controller.Status);
        Assert.Single(fixture.Routes);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// Another virtual device that becomes preferred during the interruption must not be used, because the default outputs name the first one.
    /// Prevents a route that runs without receiving any sound.
    /// </summary>
    [Fact]
    public async Task ReconnectionKeepsTheVirtualDeviceOfTheActivation()
    {
        Fixture fixture = await StartAsync();
        await LoseOutputAsync(fixture);
        fixture.Endpoints = new(["preferred"], [], null);
        await ReturnOutputAsync(fixture, Output);
        await fixture.WaitForStateAsync(AudioProcessingState.Running);
        Assert.Equal(VirtualId, fixture.Routes[1].CaptureId);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// An output that fails while it is being opened for the first time must end the activation as before, because processing was never active. An
    /// output that fails while the default outputs are already being switched must lead to the wait. Prevents a loss that nobody handles.
    /// </summary>
    /// <param name="isSwitching">Whether the output fails after the streams started.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LossDuringActivationHasADefinedResult(bool isSwitching)
    {
        var error = new AudioRoutePlaybackException(new IOException("The device was removed."));
        var fixture = new Fixture { PlaybackStartException = isSwitching ? null : error };
        fixture.Defaults.OnSet = (role, _) =>
        {
            if (role == RoutedRenderRole.Multimedia && isSwitching) fixture.Routes[0].Playback.Fail(error);
            return true;
        };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        if (isSwitching)
        {
            await fixture.WaitForStateAsync(AudioProcessingState.Reconnecting);
            Assert.Equal(Switched, fixture.Defaults.Current);
        }
        else
        {
            Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off, AudioProcessingFailure.OutputFailed, error), fixture.Controller.Status);
            Assert.Equal(Originals, fixture.Defaults.Current);
            AssertNothingPending(fixture);
        }

        fixture.Defaults.OnSet = null;
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        AssertAllReleased(fixture);
    }

    /// <summary>
    /// An output that disappears while the user turns processing off or closes the application must not announce a wait. Prevents a message about a
    /// lost device during an intended end.
    /// </summary>
    /// <param name="isShutdown">Whether the application closes instead of the user turning processing off.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LossDuringAnIntendedEndIsNotAnnounced(bool isShutdown)
    {
        Fixture fixture = await StartAsync();
        fixture.Defaults.OnSet = (_, id) =>
        {
            // The first restored role is the moment when the stop already holds the route.
            if (id == OutputId && !fixture.Defaults.Disconnected.Contains(Other.Id))
            {
                fixture.Defaults.Disconnected.Add(Other.Id);
                fixture.Routes[0].Playback.Fail(new AudioRoutePlaybackException(new IOException("The device was removed.")));
                fixture.Monitor.Raise();
            }

            return true;
        };
        await (isShutdown ? fixture.Controller.DisposeAsync().AsTask() : fixture.Controller.StopAsync()).WaitAsync(Timeout);
        await fixture.Controller.RecoverAsync().WaitAsync(Timeout);

        Assert.Equal(AudioProcessingState.Off, fixture.Controller.Status.State);
        Assert.DoesNotContain(AudioProcessingState.Reconnecting, fixture.States);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertAllReleased(fixture);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// A loss that is noticed just before the user turns processing off, but handled only afterwards, must not announce a wait either. Prevents a
    /// notification that flashes up during the shutdown.
    /// </summary>
    /// <remarks>
    /// The order in which both operations continue cannot be observed from outside. A short pause makes the intended order practically certain; in
    /// the other order the test passes without checking anything.
    /// </remarks>
    [Fact]
    public async Task LossBeforeAnIntendedEndIsNotAnnounced()
    {
        using var checking = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Fixture fixture = await StartAsync();
        // An unrelated device change occupies the controller, so the loss and the stop have to wait in this order.
        fixture.Defaults.OnIsActive = () => { checking.Set(); Assert.True(release.Wait(Timeout)); };
        fixture.Monitor.Raise();
        Assert.True(checking.Wait(Timeout));
        fixture.Routes[0].Playback.Fail(new AudioRoutePlaybackException(new IOException("The device was removed.")));
        await Task.Delay(Moment);
        Task stop = fixture.Controller.StopAsync();
        fixture.Defaults.OnIsActive = null;
        release.Set();
        await stop.WaitAsync(Timeout);

        Assert.Equal(AudioProcessingState.Off, fixture.Controller.Status.State);
        Assert.DoesNotContain(AudioProcessingState.Reconnecting, fixture.States);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertAllReleased(fixture);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// The continued route must use the correction intensity selected by the user, here 0 percent, which leaves the samples unchanged after the
    /// lookahead delay. Prevents a reconnection that falls back to the default intensity and changes the volume.
    /// </summary>
    [Fact]
    public async Task ReconnectionKeepsTheCorrectionIntensity()
    {
        const float Quiet = 0.01f; // -40 dBFS, which the default intensity would boost.
        const int Frames = 480;
        const int Packets = 20;
        var intensity = new CorrectionIntensity { Percent = 0 };
        var fixture = new Fixture { CreateProcessor = () => new SmartQuietCinemaDspChain(Frames * AudioStreamFormat.RouteFormat.Channels, intensity) };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        await LoseOutputAsync(fixture);
        await ReturnOutputAsync(fixture, Output);
        await fixture.WaitForStateAsync(AudioProcessingState.Running);

        float[] last = [];
        for (int i = 0; i < Packets; i++)
        {
            fixture.Routes[1].Capture.Push([.. Enumerable.Repeat(Quiet, Frames * AudioStreamFormat.RouteFormat.Channels)]);
            last = fixture.Routes[1].Playback.Pull(Frames);
        }

        Assert.Equal(CorrectionIntensity.MinimumPercent, intensity.Percent);
        Assert.All(last, sample => Assert.Equal(Quiet, sample, tolerance: 1e-6f));
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>Activates processing with the given devices.</summary>
    /// <param name="outputs">The available outputs, or none for only the selected one.</param>
    /// <returns>The running fixture.</returns>
    internal static async Task<Fixture> StartAsync(params AudioOutputDevice[] outputs)
    {
        var fixture = new Fixture { Endpoints = Snapshot(1, outputs.Length == 0 ? [Output] : outputs) };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        return fixture;
    }

    /// <summary>Removes the output and waits until the controller has looked for it once and sleeps until the next notification.</summary>
    /// <param name="fixture">The running fixture.</param>
    internal static async Task LoseOutputAsync(Fixture fixture)
    {
        int timers = fixture.Time.CreatedTimers;
        fixture.Disconnect();
        await fixture.Time.WaitForNewTimerAsync(timers);
        Assert.Equal(Window, fixture.Controller.ReconnectionTimeRemaining);
        await AdvanceToNextTimerAsync(fixture, Retry);
    }

    /// <summary>Lets a device appear while the controller waits for a notification, and ends the pause before the following attempt.</summary>
    /// <param name="fixture">The waiting fixture.</param>
    /// <param name="output">The device that appears.</param>
    internal static async Task ReturnOutputAsync(Fixture fixture, AudioOutputDevice output)
    {
        int timers = fixture.Time.CreatedTimers;
        fixture.Connect(output);
        await fixture.Time.WaitForNewTimerAsync(timers);
        fixture.Time.Advance(Retry);
    }

    /// <summary>Moves the clock and waits until the controller sleeps again.</summary>
    /// <param name="fixture">The fixture, whose controller already sleeps on a timer that becomes due.</param>
    /// <param name="time">The elapsed time.</param>
    internal static async Task AdvanceToNextTimerAsync(Fixture fixture, TimeSpan time)
    {
        await fixture.Time.WaitForNewTimerAsync(0);
        int timers = fixture.Time.CreatedTimers;
        fixture.Time.Advance(time);
        await fixture.Time.WaitForNewTimerAsync(timers);
    }

    /// <summary>Lets time pass without any device change until only a given time of the waiting period is left.</summary>
    /// <param name="fixture">The waiting fixture.</param>
    /// <param name="untilRemaining">The time that must be left.</param>
    private static async Task AdvanceWhileAbsentAsync(Fixture fixture, TimeSpan untilRemaining)
    {
        while (fixture.Controller.ReconnectionTimeRemaining > untilRemaining)
        {
            await fixture.Time.WaitForNewTimerAsync(0);
            TimeSpan left = fixture.Controller.ReconnectionTimeRemaining - untilRemaining;
            int timers = fixture.Time.CreatedTimers;
            // The controller looks for the output whenever one of its timers is due, and must finish that before more time passes.
            if (fixture.Time.Advance(left < Retry ? left : Retry)) await fixture.Time.WaitForNewTimerAsync(timers);
        }

        await fixture.Time.WaitForNewTimerAsync(0);
        Assert.Equal(Reconnecting, fixture.Controller.Status);
    }

    /// <summary>Lets the rest of the waiting period pass without the output.</summary>
    /// <param name="fixture">The waiting fixture.</param>
    internal static async Task LetTheWindowEndAsync(Fixture fixture)
    {
        await AdvanceWhileAbsentAsync(fixture, untilRemaining: Moment);
        fixture.Time.Advance(Moment);
        await fixture.WaitForStateAsync(AudioProcessingState.Suspended);
    }

    /// <summary>Checks that no stream of any route remains open.</summary>
    /// <param name="fixture">The fixture to check.</param>
    internal static void AssertAllReleased(Fixture fixture) => Assert.All(fixture.Routes, route => Assert.True(route.IsReleased));

    /// <summary>Checks that processing is off without an error and the default outputs wait for the lost output.</summary>
    /// <param name="fixture">The fixture to check.</param>
    internal static void AssertWaitsForOutput(Fixture fixture)
    {
        AudioProcessingStatus status = fixture.Controller.Status;
        Assert.Equal(Off, status with { Restoration = null });
        Assert.Equal([Output.Name], status.Restoration!.OutputNames);
        Assert.False(status.Restoration.IsFailed);
    }

    /// <summary>Checks that both roles are still on the silent virtual device and will be restored to the lost output later.</summary>
    /// <param name="fixture">The fixture to check.</param>
    internal static void AssertStillPending(Fixture fixture)
    {
        Assert.Equal(Switched, fixture.Defaults.Current);
        RoutingRecoveryState state = RoutingRecoveryState.Parse(fixture.Store.Content!);
        Assert.Equal((VirtualId, new RoutingRecoveryRole(OutputId, true), new RoutingRecoveryRole(OutputId, true)), (state.VirtualEndpointId, state.Console, state.Multimedia));
        Assert.False(fixture.Store.IsOwned);
    }

    /// <summary>Checks that no recovery state remains and another instance could take the ownership.</summary>
    /// <param name="fixture">The fixture to check.</param>
    internal static void AssertNothingPending(Fixture fixture)
    {
        Assert.Null(fixture.Store.Content);
        Assert.False(fixture.Store.IsOwned);
    }
}
