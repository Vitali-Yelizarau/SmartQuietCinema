using SmartQuietCinema.Core.Diagnostics;
using System.Runtime.InteropServices;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.AudioProcessingFixture;
using static SmartQuietCinema.Tests.OutputReconnectionTests;
using Fixture = SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Exercises the return of the default outputs while processing is off: their original output is missing when processing ends or when a crashed run
/// is recovered, and comes back at any later time. Devices, default outputs, notifications and time are simulated.
/// </summary>
public sealed class DeferredRestorationTests
{
    private const string OtherId = "other";
    private static readonly TimeSpan Timeout = Fixture.Timeout;
    private static readonly AudioOutputDevice Other = new(OtherId, "Monitor", IsRouteTarget: true);
    private static readonly DefaultRenderEndpoints Originals = new(OutputId, OutputId, OutputId);
    private static readonly DefaultRenderEndpoints Switched = new(VirtualId, VirtualId, OutputId);
    private static readonly AudioProcessingStatus Off = new(AudioProcessingState.Off);
    private static readonly AudioProcessingStatus Running = new(AudioProcessingState.Running);

    /// <summary>
    /// Manual acceptance of package v8, scenario A: the user turns processing off during the countdown and connects the device later. Windows must
    /// play through the device again without a restart, processing must stay off, and the communications output must stay unchanged. Prevents a
    /// computer that stays silent although its device is back.
    /// </summary>
    [Fact]
    public async Task TurningOffDuringTheCountdownRestoresTheOutputsWhenTheDeviceReturns()
    {
        Fixture fixture = await StartAsync(Output, Other);
        await LoseOutputAsync(fixture);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        AssertStillPending(fixture);

        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Defaults.Current == Originals && !fixture.Store.IsOwned && fixture.Store.Content is null);

        Assert.Equal(AudioProcessingState.Off, fixture.Controller.Status.State);
        Assert.Null(fixture.Controller.Status.Failure);
        Assert.Single(fixture.Routes);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        AssertAllReleased(fixture);
    }

    /// <summary>
    /// Manual acceptance of package v8, scenario C, and the second half of scenario B: the process ends while the device is missing, the next start
    /// happens before the device is back, and the device returns later. The new process must restore the outputs by itself without starting processing.
    /// Prevents a computer that stays silent until the application is closed or restarted once more.
    /// </summary>
    [Fact]
    public async Task NextStartWithoutTheDeviceRestoresTheOutputsWhenItReturns()
    {
        Fixture crashed = await StartAsync(Output, Other);
        await LoseOutputAsync(crashed);
        var next = new Fixture(crashed.Defaults, new(crashed.Store.Content)) { Endpoints = Snapshot(1, Other) };
        await next.Controller.RecoverAsync().WaitAsync(Timeout);
        AssertStillPending(next);

        next.Connect(Output);
        await next.AdvanceUntilAsync(() => next.Defaults.Current == Originals && !next.Store.IsOwned && next.Store.Content is null);

        Assert.Equal(AudioProcessingState.Off, next.Controller.Status.State);
        Assert.Null(next.Controller.Status.Failure);
        Assert.Empty(next.Routes);
    }

    /// <summary>
    /// The wait must be announced with the name of the device, last much longer than the reconnection of processing, and use no timer while nothing
    /// changes. The message must disappear with the restoration, and only the two changed roles may be written, each once. Prevents a time limit,
    /// polling, and a warning that stays visible.
    /// </summary>
    [Fact]
    public async Task WaitHasNoLimitAndNoPolling()
    {
        Fixture fixture = await StartAsync();
        await LoseOutputAsync(fixture);
        int requests = fixture.Defaults.Requests.Count, timers = fixture.Time.CreatedTimers;
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        AssertWaitsForOutput(fixture);
        await PassFirstAttemptAsync(fixture, timers);

        timers = fixture.Time.CreatedTimers;
        Assert.False(fixture.Time.Advance(TimeSpan.FromDays(1)));
        await fixture.Controller.RecoverAsync().WaitAsync(Timeout); // Passes the lifecycle semaphore, so every earlier operation has ended.
        Assert.Equal(timers, fixture.Time.CreatedTimers);
        AssertWaitsForOutput(fixture);
        AssertStillPending(fixture);

        await ReturnOutputAsync(fixture, Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal([(RoutedRenderRole.Console, OutputId), (RoutedRenderRole.Multimedia, OutputId)], fixture.Defaults.Requests.Skip(requests));
        AssertNothingPending(fixture);
        Assert.False(fixture.Time.Advance(TimeSpan.FromDays(1)));
    }

    /// <summary>
    /// An output that the user selects in Windows during the wait must be kept, now and when the original device returns. The other role is still
    /// restored. When nothing is left, the recovery state and the message must disappear at once. Prevents overwriting a deliberate choice.
    /// </summary>
    /// <param name="changesBothRoles">Whether the user changed both roles, as the Windows settings do, or only one.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OutputSelectedInWindowsDuringTheWaitIsKept(bool changesBothRoles)
    {
        Fixture fixture = await StartWaitingAsync(Output, Other);
        int requests = fixture.Defaults.Requests.Count;
        fixture.Defaults.Current = Switched with { ConsoleId = OtherId, MultimediaId = changesBothRoles ? OtherId : VirtualId };
        fixture.Monitor.Raise();
        if (changesBothRoles)
        {
            await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);
            AssertNothingPending(fixture);
            fixture.Connect(Output);
            Assert.False(fixture.Time.Advance(TimeSpan.FromDays(1)));
            Assert.Equal(requests, fixture.Defaults.Requests.Count);
            Assert.Equal(Originals with { ConsoleId = OtherId, MultimediaId = OtherId }, fixture.Defaults.Current);
            return;
        }

        await fixture.AdvanceUntilAsync(() => fixture.Store.Content is string content && !RoutingRecoveryState.Parse(content).Console.RestorePending && !fixture.Store.IsOwned);
        AssertWaitsForOutput(fixture);
        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);
        Assert.Equal([(RoutedRenderRole.Multimedia, OutputId)], fixture.Defaults.Requests.Skip(requests));
        Assert.Equal(Originals with { ConsoleId = OtherId }, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// A role that was already resolved must never be written again, even if the user later selects the virtual device for it. Prevents an application
    /// that changes Windows settings it no longer owns.
    /// </summary>
    [Fact]
    public async Task ResolvedRoleIsNotOwnedAnymore()
    {
        Fixture fixture = await StartWaitingAsync(Output, Other);
        fixture.Defaults.Current = Switched with { ConsoleId = OtherId };
        fixture.Monitor.Raise();
        await fixture.AdvanceUntilAsync(() => fixture.Store.Content is string content && !RoutingRecoveryState.Parse(content).Console.RestorePending && !fixture.Store.IsOwned);
        fixture.Defaults.Current = Switched;

        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);
        Assert.Equal(Originals with { ConsoleId = VirtualId }, fixture.Defaults.Current);
        Assert.Equal(AudioProcessingFailure.VirtualStillDefault, fixture.Controller.Status.Failure);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// Roles with different original outputs must return independently, each when its own device is available, and the message must name only the
    /// device that is still missing. Prevents one missing device from keeping the other role silent.
    /// </summary>
    /// <param name="consoleReturnsFirst">The order in which the devices return.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RolesReturnIndependently(bool consoleReturnsFirst)
    {
        var headset = new AudioOutputDevice("headset", "Headset", IsRouteTarget: true);
        var fixture = new Fixture(new() { Current = new(headset.Id, OutputId, headset.Id), Names = { [headset.Id] = headset.Name } }) { Endpoints = Snapshot(1, Output, headset, Other) };
        await fixture.Controller.StartAsync(OtherId).WaitAsync(Timeout);
        fixture.RemoveFromList(Output);
        fixture.RemoveFromList(headset);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal([headset.Name, Output.Name], fixture.Controller.Status.Restoration!.OutputNames);

        (AudioOutputDevice first, AudioOutputDevice second) = consoleReturnsFirst ? (headset, Output) : (Output, headset);
        fixture.Connect(first);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration!.OutputNames.Count == 1);
        Assert.Equal([second.Name], fixture.Controller.Status.Restoration!.OutputNames);
        Assert.Equal(consoleReturnsFirst ? new(headset.Id, VirtualId, headset.Id) : new(VirtualId, OutputId, headset.Id), fixture.Defaults.Current);

        fixture.Connect(second);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(new(headset.Id, OutputId, headset.Id), fixture.Defaults.Current);
        Assert.Equal(4, fixture.Defaults.Requests.Count);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// A device that is available again but rejected by Windows must be reported as a failure, tried a limited number of times, and tried again after
    /// the next device change. Prevents endless attempts, and giving up on a device that needs a moment.
    /// </summary>
    [Fact]
    public async Task RejectedRestorationIsRepeatedALimitedNumberOfTimes()
    {
        const int Attempts = 10;
        var error = new COMException("Rejected.");
        Fixture fixture = await StartWaitingAsync(Output);
        fixture.Defaults.OnSet = (_, _) => throw error;
        int requests = fixture.Defaults.Requests.Count, timers = fixture.Time.CreatedTimers;
        fixture.Connect(Output);
        for (int i = 0; i < Attempts; i++)
        {
            await fixture.Time.WaitForNewTimerAsync(timers);
            timers = fixture.Time.CreatedTimers;
            fixture.Time.Advance(EndpointWatch.RetryInterval);
        }

        await fixture.AdvanceUntilAsync(() => fixture.Defaults.Requests.Count == requests + 2 * Attempts && !fixture.Store.IsOwned);
        Assert.False(fixture.Time.Advance(TimeSpan.FromDays(1)));
        Assert.Equal((AudioProcessingState.Off, null), (fixture.Controller.Status.State, fixture.Controller.Status.Failure));
        Assert.True(fixture.Controller.Status.Restoration!.IsFailed);
        Assert.Equal([Output.Name], fixture.Controller.Status.Restoration.OutputNames);
        Assert.Same(error, fixture.Controller.Status.Restoration.Error);
        Assert.Contains(fixture.Log.Entries, entry => entry.Error == error);
        AssertStillPending(fixture);

        fixture.Defaults.OnSet = null;
        fixture.Monitor.Raise();
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// A device that disappears again during the request must count as missing, not as rejected. Prevents an error message for a device that the user
    /// has just switched off.
    /// </summary>
    [Fact]
    public async Task DeviceThatDisappearsDuringTheRestorationIsAwaitedAgain()
    {
        Fixture fixture = await StartWaitingAsync(Output);
        int requests = fixture.Defaults.Requests.Count;
        fixture.Defaults.OnSet = (_, _) =>
        {
            fixture.Defaults.Disconnected.Add(OutputId);
            throw new COMException("The device was removed.");
        };
        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Defaults.Requests.Count > requests && !fixture.Store.IsOwned);
        await fixture.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(requests + 1, fixture.Defaults.Requests.Count);
        AssertWaitsForOutput(fixture);

        fixture.Defaults.OnSet = null;
        fixture.Defaults.Disconnected.Clear();
        fixture.Monitor.Raise();
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);
        Assert.Equal(Originals, fixture.Defaults.Current);
    }

    /// <summary>
    /// Turning processing on again during the wait must end the wait, keep the true original output, and return to it at the end. Prevents a watch that
    /// moves the default outputs away from running processing, and recording the virtual device as the output of the user.
    /// </summary>
    [Fact]
    public async Task NewActivationTakesOverTheUnfinishedRestoration()
    {
        Fixture fixture = await StartWaitingAsync(Output, Other);
        await fixture.Controller.StartAsync(OtherId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);

        int requests = fixture.Defaults.Requests.Count;
        fixture.Connect(Output);
        fixture.Time.Advance(TimeSpan.FromDays(1));
        await fixture.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(requests, fixture.Defaults.Requests.Count);
        Assert.Equal(Switched, fixture.Defaults.Current);

        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// An activation that fails during the wait must report its own reason and must not end the wait, whether it failed before or after it took the
    /// ownership. Prevents a silent computer after an unsuccessful attempt to use another device.
    /// </summary>
    /// <param name="opensRoute">Whether the activation gets as far as opening the output.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedActivationKeepsTheWait(bool opensRoute)
    {
        Fixture fixture = await StartWaitingAsync(Output, Other);
        fixture.PlaybackStartException = new AudioRoutePlaybackException(new IOException("In use."));
        await fixture.Controller.StartAsync(opensRoute ? OtherId : OutputId).WaitAsync(Timeout);
        Assert.Equal((AudioProcessingState.Off, opensRoute ? AudioProcessingFailure.OutputFailed : AudioProcessingFailure.InvalidOutput), (fixture.Controller.Status.State, fixture.Controller.Status.Failure));
        Assert.Equal([Output.Name], fixture.Controller.Status.Restoration!.OutputNames);
        AssertStillPending(fixture);

        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertAllReleased(fixture);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// An activation that cannot take the ownership, for example because the recovery folder is not accessible, changes nothing and must not
    /// end the wait. Prevents a silent computer although the device returns later.
    /// </summary>
    [Fact]
    public async Task ActivationWithoutTheOwnershipKeepsTheWait()
    {
        Fixture fixture = await StartWaitingAsync(Output, Other);
        fixture.Store.AcquireException = new IOException("The folder is not accessible.");
        await fixture.Controller.StartAsync(OtherId).WaitAsync(Timeout);
        Assert.Equal((AudioProcessingState.Off, AudioProcessingFailure.StartFailed), (fixture.Controller.Status.State, fixture.Controller.Status.Failure));
        Assert.Equal([Output.Name], fixture.Controller.Status.Restoration!.OutputNames);

        fixture.Store.AcquireException = null;
        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// A recovery state that cannot be opened for a moment must not end the wait, while a state that was unusable from the beginning is reported and not
    /// awaited. Prevents giving up because a backup program has opened the file.
    /// </summary>
    [Fact]
    public async Task TemporarilyLockedRecoveryStateDoesNotEndTheWait()
    {
        Fixture fixture = await StartWaitingAsync(Output);
        fixture.Store.AcquireException = new IOException("The file is in use.");
        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration!.IsFailed);
        Assert.Null(fixture.Controller.Status.Failure);
        Assert.Equal([Output.Name], fixture.Controller.Status.Restoration!.OutputNames);

        fixture.Store.AcquireException = null;
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.Restoration is null);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);

        var unusable = new Fixture { Store = { AcquireException = new IOException("The file is in use.") } };
        await unusable.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal((AudioProcessingFailure.RecoveryStateInvalid, null), (unusable.Controller.Status.Failure, unusable.Controller.Status.Restoration));
    }

    /// <summary>
    /// A device that Windows does not know anymore must be awaited without a name. Prevents an exception, and an endpoint ID in a message.
    /// </summary>
    [Fact]
    public async Task UnknownDeviceHasNoName()
    {
        Fixture fixture = await StartAsync();
        await LoseOutputAsync(fixture);
        fixture.Defaults.Names.Clear();
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Empty(fixture.Controller.Status.Restoration!.OutputNames);
        AssertStillPending(fixture);
    }

    /// <summary>
    /// Many simultaneous notifications, a starting and stopping user and the end of the application must leave one consistent result: no route, the
    /// original outputs, no recovery state and no listener. Prevents a restoration that interferes with an activation.
    /// </summary>
    [Fact]
    public async Task ConcurrentChangesAndActionsEndRestored()
    {
        const int Rounds = 20;
        Fixture fixture = await StartWaitingAsync(Output, Other);
        fixture.Connect(Output);
        Task[] users = [.. Enumerable.Range(0, Rounds).Select(i => Task.Run(async () =>
        {
            fixture.Monitor.Raise();
            fixture.Time.Advance(EndpointWatch.RetryInterval);
            await (i % 2 == 0 ? fixture.Controller.StartAsync(OtherId) : fixture.Controller.StopAsync());
        }))];
        await Task.WhenAll(users).WaitAsync(Timeout);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);

        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertAllReleased(fixture);
        AssertNothingPending(fixture);
        Assert.False(fixture.Monitor.IsObserved);
    }

    /// <summary>
    /// The end of the application must end the wait and keep the recovery state for the next start. Prevents a process that continues in the
    /// background and changes Windows settings after its window has closed.
    /// </summary>
    [Fact]
    public async Task ShutdownEndsTheWaitAndKeepsTheRecoveryState()
    {
        Fixture fixture = await StartWaitingAsync(Output);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        fixture.Connect(Output);
        fixture.Time.Advance(TimeSpan.FromDays(1));
        await fixture.Controller.StopAsync().WaitAsync(Timeout);

        AssertWaitsForOutput(fixture);
        AssertStillPending(fixture);
        Assert.False(fixture.Monitor.IsObserved);
    }

    /// <summary>
    /// The diagnostic log must contain the technical reason of every failure, because the interface no longer shows it, and one entry per change.
    /// Prevents problems that cannot be analyzed, and a log that fills up while the devices change.
    /// </summary>
    [Fact]
    public async Task LogKeepsTheTechnicalReasonOnce()
    {
        Fixture fixture = await StartWaitingAsync(Output);
        int entries = fixture.Log.Entries.Count;
        for (int i = 0; i < 5; i++) await fixture.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(entries, fixture.Log.Entries.Count);
        Assert.Contains(fixture.Log.Entries, entry => entry.Error is AudioRoutePlaybackException);
        Assert.Contains(Output.Name, Assert.Single(fixture.Log.Find(LogEvents.DefaultOutputsWaiting)).Message);
    }

    /// <summary>Loses the output of running processing, turns processing off, and lets the first attempt to restore the outputs pass.</summary>
    /// <param name="outputs">The devices that are available before the loss.</param>
    /// <returns>The fixture, whose controller sleeps until the devices change.</returns>
    private static async Task<Fixture> StartWaitingAsync(params AudioOutputDevice[] outputs)
    {
        Fixture fixture = await StartAsync(outputs);
        await LoseOutputAsync(fixture);
        int timers = fixture.Time.CreatedTimers;
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        AssertWaitsForOutput(fixture);
        await PassFirstAttemptAsync(fixture, timers);
        return fixture;
    }

    /// <summary>Lets the attempt pass that follows the start of the wait without a notification.</summary>
    /// <param name="fixture">The waiting fixture.</param>
    /// <param name="timers">The number of timers that existed before the wait began.</param>
    private static async Task PassFirstAttemptAsync(Fixture fixture, int timers)
    {
        await fixture.Time.WaitForNewTimerAsync(timers);
        int queries = 0;
        fixture.Defaults.OnIsActive = () => Interlocked.Increment(ref queries);
        fixture.Time.Advance(EndpointWatch.RetryInterval);
        await fixture.AdvanceUntilAsync(() => Volatile.Read(ref queries) > 0);
        fixture.Defaults.OnIsActive = null;
        await fixture.Controller.RecoverAsync().WaitAsync(Timeout);
    }
}
