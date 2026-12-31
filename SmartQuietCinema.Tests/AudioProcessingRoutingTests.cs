using System.Runtime.InteropServices;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.AudioProcessingFixture;
using Fixture = SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Exercises the takeover, restoration, and crash recovery of the default outputs through the processing controller. All default outputs
/// and the recovery store are simulated, so the tests cannot change the audio routing of the computer that runs them.
/// </summary>
public sealed class AudioProcessingRoutingTests
{
    private static readonly TimeSpan Timeout = Fixture.Timeout;
    private const string ConsoleId = "console-original";
    private const string MultimediaId = "multimedia-original";
    private const string CommunicationsId = "communications-original";
    private const string UserChoiceId = "user-choice";
    private static readonly DefaultRenderEndpoints Originals = new(ConsoleId, MultimediaId, CommunicationsId);
    private static readonly DefaultRenderEndpoints Switched = new(VirtualId, VirtualId, CommunicationsId);
    private static readonly AudioProcessingStatus Off = new(AudioProcessingState.Off);
    private static readonly AudioProcessingStatus Running = new(AudioProcessingState.Running);

    /// <summary>
    /// Activation must move both roles only after the route runs and the recovery state is stored; deactivation must return each role to
    /// its own original output before the route stops. Communications never changes. Prevents a silent default output, lost originals
    /// after a crash, and restoring both roles to one device.
    /// </summary>
    [Fact]
    public async Task ActivationSwitchesAndDeactivationRestoresEachRole()
    {
        var fixture = new Fixture(new() { Current = Originals });
        fixture.Defaults.OnSet = (_, _) =>
        {
            Fixture.Route route = Assert.Single(fixture.Routes);
            Assert.True(route.Capture.Started && route.Playback.Started && route.Playback.StopCalls == 0 && !route.IsReleased);
            Assert.NotNull(fixture.Store.Content);
            Assert.True(fixture.Store.IsOwned);
            return true;
        };

        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(Switched, fixture.Defaults.Current);
        RoutingRecoveryState stored = RoutingRecoveryState.Parse(fixture.Store.Content!);
        Assert.Equal((VirtualId, new RoutingRecoveryRole(ConsoleId, true), new RoutingRecoveryRole(MultimediaId, true), Environment.ProcessId), (stored.VirtualEndpointId, stored.Console, stored.Multimedia, stored.OwnerProcessId));

        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
        Assert.True(fixture.Routes[0].IsReleased);
        Assert.Equal([(RoutedRenderRole.Console, VirtualId), (RoutedRenderRole.Multimedia, VirtualId), (RoutedRenderRole.Console, ConsoleId), (RoutedRenderRole.Multimedia, MultimediaId)], fixture.Defaults.Requests);
    }

    /// <summary>
    /// When no virtual endpoint exists or the route cannot start, no default output may change and the ownership must be released.
    /// Prevents sending the user's sound to an endpoint that nobody processes.
    /// </summary>
    [Theory]
    [InlineData(true, AudioProcessingFailure.VirtualEndpointMissing)]
    [InlineData(false, AudioProcessingFailure.StartFailed)]
    public async Task NothingIsSwitchedWhenTheRouteIsNotRunning(bool isEndpointMissing, AudioProcessingFailure expected)
    {
        var fixture = new Fixture { Endpoints = Snapshot(isEndpointMissing ? 0 : 1, Output), CaptureStartException = new InvalidOperationException("Capture is unavailable.") };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal((AudioProcessingState.Off, expected), (fixture.Controller.Status.State, fixture.Controller.Status.Failure));
        Assert.Empty(fixture.Defaults.Requests);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// When one role cannot be switched, because the call fails or because it reports success and changes nothing, the other role must be
    /// rolled back and the route released. Prevents trusting a success code and leaving half of the applications silent.
    /// </summary>
    [Theory]
    [InlineData(RoutedRenderRole.Console, true)]
    [InlineData(RoutedRenderRole.Console, false)]
    [InlineData(RoutedRenderRole.Multimedia, true)]
    [InlineData(RoutedRenderRole.Multimedia, false)]
    public async Task PartialSwitchFailureIsRolledBack(RoutedRenderRole failingRole, bool throws)
    {
        var error = new COMException("Rejected.", unchecked((int)0x80070490)); // HRESULT_FROM_WIN32(ERROR_NOT_FOUND)
        var fixture = new Fixture(new() { Current = Originals });
        fixture.Defaults.OnSet = (role, id) => role != failingRole || id != VirtualId || (throws ? throw error : false);

        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal((AudioProcessingState.Off, AudioProcessingFailure.SwitchFailed), (fixture.Controller.Status.State, fixture.Controller.Status.Failure));
        if (throws) Assert.Same(error, fixture.Controller.Status.Error!.InnerException);
        Assert.Equal(Originals, fixture.Defaults.Current);
        Assert.True(Assert.Single(fixture.Routes).IsReleased);
        Assert.DoesNotContain(AudioProcessingState.Running, fixture.States);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// A change that becomes visible shortly after the request must count as successful in both directions. Prevents rolling back a working
    /// activation, or reporting an unrestored output, only because the system applies the change with a delay.
    /// </summary>
    [Fact]
    public async Task DelayedChangesAreAccepted()
    {
        TimeSpan delay = TimeSpan.FromMilliseconds(200); // Several verification intervals, but well below the verification timeout.
        var fixture = new Fixture(new() { Current = Originals });
        fixture.Defaults.OnSet = (role, id) =>
        {
            _ = Task.Delay(delay).ContinueWith(_ => fixture.Defaults.Current = role == RoutedRenderRole.Console ? fixture.Defaults.Current with { ConsoleId = id } : fixture.Defaults.Current with { MultimediaId = id }, TaskScheduler.Default);
            return false;
        };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Equal(Switched, fixture.Defaults.Current);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// If the communications output changes while the other roles are switched, activation must fail and roll back both roles. The changed
    /// communications role itself is reported, not written. Prevents redirecting calls to the virtual endpoint unnoticed.
    /// </summary>
    [Fact]
    public async Task CommunicationsChangeAbortsActivation()
    {
        var fixture = new Fixture(new() { Current = Originals });
        fixture.Defaults.OnSet = (role, id) =>
        {
            if (id == VirtualId && role == RoutedRenderRole.Multimedia) fixture.Defaults.Current = fixture.Defaults.Current with { CommunicationsId = VirtualId };
            return true;
        };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(AudioProcessingFailure.SwitchFailed, fixture.Controller.Status.Failure);
        Assert.Equal(Originals with { CommunicationsId = VirtualId }, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// If the recovery state cannot be stored, no default output may change. Prevents a switch that a later crash could not undo.
    /// </summary>
    [Fact]
    public async Task UnstoredRecoveryStatePreventsSwitching()
    {
        var error = new IOException("The disk is full.");
        var fixture = new Fixture(new() { Current = Originals }, new() { WriteException = error });
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(AudioProcessingFailure.SwitchFailed, fixture.Controller.Status.Failure);
        Assert.Same(error, fixture.Controller.Status.Error!.InnerException);
        Assert.Empty(fixture.Defaults.Requests);
        Assert.True(Assert.Single(fixture.Routes).IsReleased);
        Assert.False(fixture.Store.IsOwned);
    }

    /// <summary>
    /// A role that the user moved to another output while processing was active keeps that output; only the other role is restored.
    /// Prevents overwriting a deliberate choice.
    /// </summary>
    [Theory]
    [InlineData(RoutedRenderRole.Console)]
    [InlineData(RoutedRenderRole.Multimedia)]
    public async Task ExternalChangesAreKept(RoutedRenderRole changedRole)
    {
        var fixture = new Fixture(new() { Current = Originals });
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        fixture.Defaults.Current = changedRole == RoutedRenderRole.Console ? Switched with { ConsoleId = UserChoiceId } : Switched with { MultimediaId = UserChoiceId };
        await fixture.Controller.StopAsync().WaitAsync(Timeout);

        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(changedRole == RoutedRenderRole.Console ? Originals with { ConsoleId = UserChoiceId } : Originals with { MultimediaId = UserChoiceId }, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// When the virtual endpoint was already selected manually, activation must work without any change request, and deactivation must
    /// explain that sound stays silent. This is the documented fallback when automatic switching is unavailable. Prevents recording the
    /// virtual endpoint as an original output.
    /// </summary>
    [Fact]
    public async Task ManuallySelectedVirtualEndpointNeedsNoSwitching()
    {
        var fixture = new Fixture(new() { Current = Switched, OnSet = (_, _) => throw new PlatformNotSupportedException() });
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        Assert.Null(fixture.Store.Content);

        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal((AudioProcessingState.Off, AudioProcessingFailure.VirtualStillDefault), (fixture.Controller.Status.State, fixture.Controller.Status.Failure));
        Assert.Empty(fixture.Defaults.Requests);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// A route whose virtual device fails while running, for example after a reconfiguration, must restore the default outputs, release its
    /// streams, and report the original cause. Prevents a silent computer after a failure that waiting for the output cannot repair.
    /// </summary>
    [Fact]
    public async Task RuntimeFailureRestoresOutputs()
    {
        var error = new COMException("The device was reconfigured.", unchecked((int)0x88890004)); // AUDCLNT_E_DEVICE_INVALIDATED
        var fixture = new Fixture(new() { Current = Originals });
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Task off = fixture.WaitForOffAsync();
        fixture.Routes[0].Capture.Fail(error);
        await off.WaitAsync(Timeout);

        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off, AudioProcessingFailure.RouteFailed, error), fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        Assert.True(fixture.Routes[0].IsReleased);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// When a route fails together with the original output, both problems must be reported and the unrestored role must stay in the recovery
    /// state. The next activation must keep the true original instead of recording the virtual endpoint, and restore it once the device is
    /// back. Prevents losing the user's output after a device was unplugged.
    /// </summary>
    [Fact]
    public async Task UnrestoredRoleSurvivesARouteFailureAndTheNextActivation()
    {
        var fixture = new Fixture(new() { Current = Originals });
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        fixture.Defaults.Disconnected.Add(MultimediaId);
        Task off = fixture.WaitForOffAsync();
        fixture.Routes[0].Capture.Fail(new IOException("The device was removed."));
        await off.WaitAsync(Timeout);

        Assert.Equal(AudioProcessingFailure.RouteFailed, fixture.Controller.Status.Failure);
        Assert.Equal("The device was removed.", fixture.Controller.Status.Error!.Message);
        Assert.False(fixture.Controller.Status.Restoration!.IsFailed);
        Assert.Equal(Originals with { MultimediaId = VirtualId }, fixture.Defaults.Current);
        AssertPending(fixture, isConsolePending: false, isMultimediaPending: true);
        Assert.True(fixture.Routes[0].IsReleased);

        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        AssertPending(fixture, isConsolePending: true, isMultimediaPending: true);
        fixture.Defaults.Disconnected.Clear();
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// A restoration that fails or reports success without an effect must be reported and stay pending, and shutdown must try again and
    /// withdraw the error when it succeeds. Prevents clearing the recovery state too early and a false warning while closing.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedRestorationIsRetriedAtShutdown(bool throws)
    {
        var fixture = new Fixture(new() { Current = Originals });
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        fixture.Defaults.OnSet = (role, _) => role != RoutedRenderRole.Console || (throws ? throw new COMException("Rejected.") : false);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.True(fixture.Controller.Status.Restoration!.IsFailed);
        Assert.Equal(throws ? typeof(COMException) : typeof(InvalidOperationException), fixture.Controller.Status.Restoration.Error!.GetType());
        Assert.Equal(Originals with { ConsoleId = VirtualId }, fixture.Defaults.Current);
        AssertPending(fixture, isConsolePending: true, isMultimediaPending: false);
        Assert.True(fixture.Routes[0].IsReleased);

        fixture.Defaults.OnSet = null;
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// Closing the application while processing is active must restore the outputs before the route stops, and repeated shutdown must change
    /// nothing. Prevents silence after closing the window.
    /// </summary>
    [Fact]
    public async Task ShutdownRestoresOutputsBeforeStoppingTheRoute()
    {
        var fixture = new Fixture(new() { Current = Originals });
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        fixture.Defaults.OnSet = (_, _) => fixture.Routes[0].Playback.StopCalls == 0 && !fixture.Routes[0].Playback.Disposed;
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        int requests = fixture.Defaults.Requests.Count;
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);

        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        Assert.Equal(requests, fixture.Defaults.Requests.Count);
        Assert.True(fixture.Routes[0].IsReleased);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// Shutdown and stop requests that arrive while the first role is being switched must wait, then leave the original outputs and no
    /// route. Shutdown must also prevent the second role from being switched. Prevents interleaved switching and restoration.
    /// </summary>
    [Fact]
    public async Task OverlappingOperationsDuringSwitchingEndRestored()
    {
        using var switching = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var fixture = new Fixture(new() { Current = Originals });
        fixture.Defaults.OnSet = (_, id) =>
        {
            if (id != VirtualId) return true;
            switching.Set();
            return release.Wait(Timeout);
        };

        Task start = fixture.Controller.StartAsync(OutputId);
        Assert.True(switching.Wait(Timeout));
        Task[] others = [fixture.Controller.StopAsync(), fixture.Controller.RecoverAsync(), fixture.Controller.StartAsync(OutputId), fixture.Controller.DisposeAsync().AsTask()];
        Assert.All(others, task => Assert.False(task.IsCompleted));
        release.Set();
        await Task.WhenAll([start, .. others]).WaitAsync(Timeout);

        Assert.Equal(Off, fixture.Controller.Status);
        Assert.Equal(Originals, fixture.Defaults.Current);
        Assert.Equal([(RoutedRenderRole.Console, VirtualId), (RoutedRenderRole.Console, ConsoleId)], fixture.Defaults.Requests);
        Assert.True(Assert.Single(fixture.Routes).IsReleased);
        AssertNothingPending(fixture);
    }

    /// <summary>
    /// After a process died before, between, or after the two switches, the next start must restore exactly the roles that still name the
    /// virtual endpoint and keep everything else. Prevents a permanently silent computer after a crash.
    /// </summary>
    [Theory]
    [InlineData(ConsoleId, MultimediaId, ConsoleId, MultimediaId)]
    [InlineData(VirtualId, MultimediaId, ConsoleId, MultimediaId)]
    [InlineData(VirtualId, VirtualId, ConsoleId, MultimediaId)]
    [InlineData(VirtualId, UserChoiceId, ConsoleId, UserChoiceId)]
    public async Task RecoveryRestoresAnInterruptedActivation(string console, string multimedia, string expectedConsole, string expectedMultimedia)
    {
        Fixture restarted = await RestartAfterCrashAsync(Originals with { ConsoleId = console, MultimediaId = multimedia });
        await restarted.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(Off, restarted.Controller.Status);
        Assert.Equal(Originals with { ConsoleId = expectedConsole, MultimediaId = expectedMultimedia }, restarted.Defaults.Current);
        AssertNothingPending(restarted);
    }

    /// <summary>
    /// When an original output is disconnected at the next start, no other output may be guessed: the available role is restored, the other
    /// stays pending and is reported, and a later recovery completes it. Prevents discarding unresolved recovery information.
    /// </summary>
    [Fact]
    public async Task RecoveryKeepsARoleWhoseOriginalOutputIsMissing()
    {
        Fixture restarted = await RestartAfterCrashAsync(Switched);
        restarted.Defaults.Disconnected.Add(ConsoleId);
        await restarted.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal((AudioProcessingState.Off, null, false), (restarted.Controller.Status.State, restarted.Controller.Status.Failure, restarted.Controller.Status.Restoration!.IsFailed));
        Assert.Equal([(RoutedRenderRole.Multimedia, MultimediaId)], restarted.Defaults.Requests);
        AssertPending(restarted, isConsolePending: true, isMultimediaPending: false);

        restarted.Defaults.Disconnected.Clear();
        await restarted.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(Off, restarted.Controller.Status);
        Assert.Equal(Originals, restarted.Defaults.Current);
        AssertNothingPending(restarted);
    }

    /// <summary>
    /// Damaged, incomplete, contradictory, or unsupported recovery states must change no output, stay available for inspection, be reported,
    /// and not block a later activation. Prevents restoring to a wrong device and silently discarding the state.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("{\"version\":1,\"ownerPro")]
    [InlineData("null")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"version\":2,\"ownerProcessId\":1,\"activatedUtc\":\"2026-01-01T00:00:00+00:00\",\"virtualEndpointId\":\"virtual\",\"console\":{\"originalEndpointId\":\"a\",\"restorePending\":true},\"multimedia\":{\"originalEndpointId\":\"b\",\"restorePending\":true}}")]
    [InlineData("{\"version\":1,\"ownerProcessId\":1,\"activatedUtc\":\"2026-01-01T00:00:00+00:00\",\"virtualEndpointId\":\"virtual\",\"console\":{\"originalEndpointId\":\"a\",\"restorePending\":true},\"multimedia\":null}")]
    [InlineData("{\"version\":1,\"ownerProcessId\":1,\"activatedUtc\":\"2026-01-01T00:00:00+00:00\",\"virtualEndpointId\":\"virtual\",\"console\":{\"originalEndpointId\":\"\",\"restorePending\":true},\"multimedia\":{\"originalEndpointId\":\"b\",\"restorePending\":true}}")]
    [InlineData("{\"version\":1,\"ownerProcessId\":1,\"activatedUtc\":\"2026-01-01T00:00:00+00:00\",\"virtualEndpointId\":\"virtual\",\"console\":{\"originalEndpointId\":\"VIRTUAL\",\"restorePending\":true},\"multimedia\":{\"originalEndpointId\":\"b\",\"restorePending\":true}}")]
    public async Task UnusableRecoveryStateIsKeptAsideAndReported(string content)
    {
        var fixture = new Fixture(new() { Current = Originals }, new(content));
        await fixture.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal((AudioProcessingState.Off, AudioProcessingFailure.RecoveryStateInvalid), (fixture.Controller.Status.State, fixture.Controller.Status.Failure));
        Assert.Equal(content, fixture.Store.Quarantined);
        Assert.Empty(fixture.Defaults.Requests);
        AssertNothingPending(fixture);

        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, fixture.Controller.Status);
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(Originals, fixture.Defaults.Current);
    }

    /// <summary>
    /// A second application instance must neither recover nor take over the routing of a running first one, and must work after the first
    /// one stopped. Prevents two instances from overwriting each other's original outputs.
    /// </summary>
    [Fact]
    public async Task SecondInstanceCannotTakeOverActiveRouting()
    {
        var first = new Fixture(new() { Current = Originals });
        var second = new Fixture(first.Defaults, first.Store);
        await first.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        string? stored = first.Store.Content;

        await second.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(Off, second.Controller.Status);
        await second.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal((AudioProcessingState.Off, AudioProcessingFailure.RoutingInUse), (second.Controller.Status.State, second.Controller.Status.Failure));
        Assert.Empty(second.Routes);
        Assert.Equal(Switched, first.Defaults.Current);
        Assert.Equal(stored, first.Store.Content);
        Assert.True(first.Store.IsOwned);

        await first.Controller.StopAsync().WaitAsync(Timeout);
        await second.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(Running, second.Controller.Status);
        await second.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(Originals, first.Defaults.Current);
    }

    /// <summary>
    /// Activates processing, then continues with a new controller that sees only the stored text and the given outputs, like a new process
    /// after the previous one was terminated.
    /// </summary>
    /// <param name="current">The default outputs found by the new process.</param>
    /// <returns>The fixture of the new process.</returns>
    private static async Task<Fixture> RestartAfterCrashAsync(DefaultRenderEndpoints current)
    {
        var crashed = new Fixture(new() { Current = Originals });
        await crashed.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.NotNull(crashed.Store.Content);
        return new Fixture(new() { Current = current }, new(crashed.Store.Content));
    }

    /// <summary>Checks that no recovery state remains and another instance could take the ownership.</summary>
    /// <param name="fixture">The fixture to check.</param>
    private static void AssertNothingPending(Fixture fixture)
    {
        Assert.Null(fixture.Store.Content);
        Assert.False(fixture.Store.IsOwned);
    }

    /// <summary>Checks which roles the stored state still has to restore, always to their original outputs.</summary>
    /// <param name="fixture">The fixture to check.</param>
    /// <param name="isConsolePending">Whether the console role must be pending.</param>
    /// <param name="isMultimediaPending">Whether the multimedia role must be pending.</param>
    private static void AssertPending(Fixture fixture, bool isConsolePending, bool isMultimediaPending)
    {
        RoutingRecoveryState state = RoutingRecoveryState.Parse(fixture.Store.Content!);
        Assert.Equal((new RoutingRecoveryRole(ConsoleId, isConsolePending), new RoutingRecoveryRole(MultimediaId, isMultimediaPending)), (state.Console, state.Multimedia));
    }
}
