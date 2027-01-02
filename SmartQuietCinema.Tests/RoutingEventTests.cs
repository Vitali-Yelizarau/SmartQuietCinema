using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.AudioProcessingFixture;
using Fixture = SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>Checks that the log distinguishes own changes of the Windows outputs from roles that had the wanted output already, and reports the end of a recovery once.</summary>
public sealed class RoutingEventTests
{
    private static readonly TimeSpan Timeout = Fixture.Timeout;
    private static readonly DefaultRenderEndpoints Originals = new(OutputId, OutputId, OutputId);

    /// <summary>
    /// Windows changes the multimedia role together with the console role. Only the console role may be recorded as changed by the application, and the multimedia role
    /// must not look like a choice of somebody else. Reproduces the misleading RTE-005 of the acceptance of package v14.
    /// </summary>
    [Fact]
    public async Task CoupledRoleIsNotReportedAsAForeignChange()
    {
        var fixture = new Fixture(new() { IsCoupled = true });
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);

        Assert.Equal(Originals, fixture.Defaults.Current);
        Assert.Equal([(RoutedRenderRole.Console, VirtualId), (RoutedRenderRole.Console, OutputId)], fixture.Defaults.Requests);
        AssertRole(fixture, LogEvents.DefaultOutputChanged, RoutedRenderRole.Console);
        AssertRole(fixture, LogEvents.DefaultOutputAlreadyVirtual, RoutedRenderRole.Multimedia);
        AssertRole(fixture, LogEvents.DefaultOutputRestored, RoutedRenderRole.Console);
        AssertRole(fixture, LogEvents.DefaultOutputAlreadyOriginal, RoutedRenderRole.Multimedia);
        Assert.Empty(fixture.Log.Find(LogEvents.DefaultOutputKept));
        Assert.Empty(fixture.Log.Find(LogEvents.RecoveryFinished));
    }

    /// <summary>An output that the user selected during processing must stay and be recorded with the original one. Prevents the correction from hiding a real choice.</summary>
    [Fact]
    public async Task OtherOutputIsKept()
    {
        var fixture = new Fixture();
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        fixture.Defaults.Current = fixture.Defaults.Current with { MultimediaId = "chosen" };
        await fixture.Controller.StopAsync().WaitAsync(Timeout);

        Assert.Equal("chosen", fixture.Defaults.Current.MultimediaId);
        AssertRole(fixture, LogEvents.DefaultOutputKept, RoutedRenderRole.Multimedia);
        AssertRole(fixture, LogEvents.DefaultOutputRestored, RoutedRenderRole.Console);
    }

    /// <summary>
    /// The roles are coupled and had different original outputs. Restoring the console role then also moves the multimedia role to the output of the console role. The application keeps
    /// that as before, but must not claim that somebody chose it, and communications must stay unchanged. Documents a limit that was not observed on a real computer.
    /// </summary>
    [Fact]
    public async Task ChangeDuringTheRestorationHasAnUnknownOrigin()
    {
        var fixture = new Fixture(new() { IsCoupled = true, Current = new("console", "multimedia", "communications") });
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);

        Assert.Equal(new DefaultRenderEndpoints("console", "console", "communications"), fixture.Defaults.Current);
        AssertRole(fixture, LogEvents.DefaultOutputRestored, RoutedRenderRole.Console);
        AssertRole(fixture, LogEvents.DefaultOutputChangedMeanwhile, RoutedRenderRole.Multimedia);
        Assert.Empty(fixture.Log.Find(LogEvents.DefaultOutputKept));
    }

    /// <summary>
    /// Windows refuses the second role. The first one must be returned with an own entry, and the second one must be recorded as unchanged. Prevents a missing trace of the rollback and
    /// an entry about a change that never happened.
    /// </summary>
    [Fact]
    public async Task RollbackRecordsOnlyOwnChanges()
    {
        var fixture = new Fixture(new() { OnSet = (role, _) => role == RoutedRenderRole.Console ? true : throw new InvalidOperationException() });
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);

        Assert.Equal(Originals, fixture.Defaults.Current);
        AssertRole(fixture, LogEvents.DefaultOutputChanged, RoutedRenderRole.Console);
        AssertRole(fixture, LogEvents.DefaultOutputRestored, RoutedRenderRole.Console);
        AssertRole(fixture, LogEvents.DefaultOutputAlreadyOriginal, RoutedRenderRole.Multimedia);
        Assert.Single(fixture.Log.Find(LogEvents.ProcessingStartFailed));
    }

    /// <summary>
    /// The recovery after a crash with coupled roles must count both roles as original but only one as switched. Prevents a summary that contradicts the number of roles.
    /// </summary>
    [Fact]
    public async Task SummarySeparatesSwitchedRoles()
    {
        var crashed = new Fixture(new() { IsCoupled = true });
        await crashed.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        var next = new Fixture(crashed.Defaults, new(crashed.Store.Content));
        await next.Controller.RecoverAsync().WaitAsync(Timeout);

        Assert.Equal([2, 0, 1], Assert.Single(next.Log.Find(LogEvents.RecoveryCompleted)).Arguments);
        Assert.Empty(next.Log.Find(LogEvents.RecoveryFinished));
    }

    /// <summary>
    /// A recovery that waits for a device must be reported as finished once, after its device has returned, and later attempts must not repeat that. Prevents a missing or
    /// a repeated final entry.
    /// </summary>
    [Fact]
    public async Task DeferredRecoveryFinishesOnce()
    {
        var crashed = new Fixture();
        await crashed.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        crashed.Defaults.Disconnected.Add(OutputId);
        var next = new Fixture(crashed.Defaults, new(crashed.Store.Content)) { Endpoints = Snapshot(1) };
        await next.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal([2, 0], Assert.Single(next.Log.Find(LogEvents.RecoveryIncomplete)).Arguments);
        Assert.Empty(next.Log.Find(LogEvents.RecoveryFinished));

        next.Connect(Output);
        await next.AdvanceUntilAsync(() => next.Log.Find(LogEvents.RecoveryFinished).Count > 0);
        for (int i = 0; i < 3; i++) await next.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(Originals, next.Defaults.Current);
        Assert.Single(next.Log.Find(LogEvents.RecoveryFinished));
        Assert.Empty(next.Log.Find(LogEvents.RecoveryEnded));
    }

    /// <summary>Requires exactly one entry about exactly this role.</summary>
    /// <param name="fixture">The fixture.</param>
    /// <param name="logEvent">The event.</param>
    /// <param name="role">The role.</param>
    private static void AssertRole(Fixture fixture, LogEvent logEvent, RoutedRenderRole role) => Assert.Equal(role, Assert.Single(fixture.Log.Find(logEvent)).Arguments[0]);
}
