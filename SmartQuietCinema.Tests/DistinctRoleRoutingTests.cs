using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.AudioProcessingFixture;
using Fixture = SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks the two playback roles of Windows when they had different original outputs, with a simulated Windows that changes them independently or together. Nothing here describes how a
/// real Windows reacts to a request for the multimedia role: that was never observed.
/// </summary>
public sealed class DistinctRoleRoutingTests
{
    private const string First = "first", Second = "second", Third = "third";
    private static readonly TimeSpan Timeout = Fixture.Timeout;
    private static readonly DefaultRenderEndpoints Distinct = new(First, Second, "communications");

    /// <summary>
    /// The originals of both roles must be stored separately before the first request, also when the console role moves the multimedia role. Prevents a record that already contains the
    /// effect of an own request.
    /// </summary>
    /// <param name="isCoupled">Whether the multimedia role follows the console role.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalsAreStoredSeparately(bool isCoupled)
    {
        Fixture fixture = await StartAsync(new() { IsCoupled = isCoupled, Current = Distinct });
        RoutingRecoveryState stored = RoutingRecoveryState.Parse(fixture.Store.Content!);
        Assert.Equal((new RoutingRecoveryRole(First, true), new RoutingRecoveryRole(Second, true)), (stored.Console, stored.Multimedia));
        Assert.Equal(new DefaultRenderEndpoints(VirtualId, VirtualId, "communications"), fixture.Defaults.Current);
        Assert.Equal(isCoupled ? 1 : 2, fixture.Defaults.Requests.Count);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
    }

    /// <summary>Independent roles must both get their own output back, after a normal end and after a crash. Prevents a restoration that uses one output for both.</summary>
    /// <param name="isInterrupted">Whether the next start restores them.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndependentRolesAreRestored(bool isInterrupted)
    {
        Fixture ended = await EndAsync(await StartAsync(new() { Current = Distinct }), isInterrupted);
        Assert.Equal(Distinct, ended.Defaults.Current);
        Assert.Equal(2, ended.Log.Find(LogEvents.DefaultOutputRestored).Count);
        Assert.Empty(ended.Log.Find(LogEvents.DefaultOutputChangedMeanwhile));
        if (isInterrupted) Assert.Equal([2, 0, 2], Assert.Single(ended.Log.Find(LogEvents.RecoveryCompleted)).Arguments);
    }

    /// <summary>
    /// The multimedia role follows the console role to the wrong output. That must be recorded with both outputs and must never be called a complete recovery. The application must not
    /// send a second request, because it cannot prove who changed the role. Documents the known limit and prevents the false success message after a crash.
    /// </summary>
    /// <param name="isInterrupted">Whether the next start restores them.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CoupledRestorationIsNotComplete(bool isInterrupted)
    {
        Fixture ended = await EndAsync(await StartAsync(new() { IsCoupled = true, Current = Distinct }), isInterrupted);
        Assert.Equal(new DefaultRenderEndpoints(First, First, "communications"), ended.Defaults.Current);
        Assert.Equal([(RoutedRenderRole.Console, VirtualId), (RoutedRenderRole.Console, First)], ended.Defaults.Requests);
        AssertChanged(ended, RoutedRenderRole.Multimedia);
        AssertSummary(ended, isInterrupted);
    }

    /// <summary>
    /// The request for the multimedia role moves the console role, which was restored and verified already. The application must notice that afterwards and must not repeat the first
    /// request. Prevents a restoration that is called complete although an earlier role is wrong again, and requests that alternate forever.
    /// </summary>
    /// <param name="isInterrupted">Whether the next start restores them.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SecondRequestThatChangesTheFirstRoleIsNoticed(bool isInterrupted)
    {
        Fixture ended = await EndAsync(await StartAsync(new() { IsReverseCoupled = true, Current = Distinct }), isInterrupted);
        Assert.Equal(new DefaultRenderEndpoints(Second, Second, "communications"), ended.Defaults.Current);
        Assert.Equal(4, ended.Defaults.Requests.Count);
        AssertChanged(ended, RoutedRenderRole.Console);
        AssertSummary(ended, isInterrupted);
    }

    /// <summary>The same original output for coupled roles is the ordinary case and must stay a complete restoration with one request. Prevents a false warning by the new check.</summary>
    /// <param name="isInterrupted">Whether the next start restores them.</param>
    /// <param name="isReverse">Whether the coupling also exists in the other direction.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CoupledRolesWithOneOriginalAreRestored(bool isInterrupted, bool isReverse)
    {
        var originals = new DefaultRenderEndpoints(First, First, "communications");
        Fixture ended = await EndAsync(await StartAsync(new() { IsCoupled = true, IsReverseCoupled = isReverse, Current = originals }), isInterrupted);
        Assert.Equal(originals, ended.Defaults.Current);
        Assert.Equal(2, ended.Defaults.Requests.Count);
        Assert.Empty(ended.Log.Find(LogEvents.DefaultOutputChangedMeanwhile));
        if (isInterrupted) Assert.Equal([2, 0, 1], Assert.Single(ended.Log.Find(LogEvents.RecoveryCompleted)).Arguments);
    }

    /// <summary>
    /// The user selects a third output for one role during processing. It must stay, and the other role must get its own original output. Prevents a correction that overwrites a choice.
    /// </summary>
    /// <param name="role">The role that the user changes.</param>
    /// <param name="isInterrupted">Whether the next start restores them.</param>
    [Theory]
    [InlineData(RoutedRenderRole.Console, false)]
    [InlineData(RoutedRenderRole.Multimedia, false)]
    [InlineData(RoutedRenderRole.Console, true)]
    [InlineData(RoutedRenderRole.Multimedia, true)]
    public async Task ChoiceDuringProcessingIsKept(RoutedRenderRole role, bool isInterrupted)
    {
        Fixture fixture = await StartAsync(new() { Current = Distinct });
        bool isConsole = role == RoutedRenderRole.Console;
        fixture.Defaults.Current = isConsole ? fixture.Defaults.Current with { ConsoleId = Third } : fixture.Defaults.Current with { MultimediaId = Third };
        Fixture ended = await EndAsync(fixture, isInterrupted);
        Assert.Equal(isConsole ? Distinct with { ConsoleId = Third } : Distinct with { MultimediaId = Third }, ended.Defaults.Current);
        Assert.Equal(role, Assert.Single(ended.Log.Find(LogEvents.DefaultOutputKept)).Arguments[0]);
        AssertSummary(ended, isInterrupted);
    }

    /// <summary>
    /// The original output of one role is missing. The other role must be restored, the missing one must stay stored, and its return must complete the recovery. Prevents a record that
    /// is lost by a partial result.
    /// </summary>
    /// <param name="missing">The missing output.</param>
    /// <param name="isInterrupted">Whether the next start restores them.</param>
    [Theory]
    [InlineData(First, false)]
    [InlineData(Second, false)]
    [InlineData(First, true)]
    [InlineData(Second, true)]
    public async Task MissingOriginalStaysStored(string missing, bool isInterrupted)
    {
        Fixture fixture = await StartAsync(new() { Current = Distinct });
        fixture.Defaults.Disconnected.Add(missing);
        Fixture ended = await EndAsync(fixture, isInterrupted, isComplete: false);
        bool isConsole = missing == First;
        Assert.Equal(isConsole ? Distinct with { ConsoleId = VirtualId } : Distinct with { MultimediaId = VirtualId }, ended.Defaults.Current);
        RoutingRecoveryState stored = RoutingRecoveryState.Parse(ended.Store.Content!);
        Assert.Equal((isConsole, !isConsole), (stored.Console.RestorePending, stored.Multimedia.RestorePending));
        Assert.Equal((First, Second), (stored.Console.OriginalEndpointId, stored.Multimedia.OriginalEndpointId));

        ended.Defaults.Disconnected.Clear();
        await ended.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(Distinct, ended.Defaults.Current);
        Assert.Null(ended.Store.Content);
        Assert.Single(ended.Log.Find(LogEvents.RecoveryFinished));
    }

    /// <summary>
    /// The output of the multimedia role is missing, and the restoration of the console role moves the multimedia role away from the virtual device. Nothing can wait for it then, so the
    /// loss must be visible and not be called complete. Documents the second known limit of coupled roles.
    /// </summary>
    [Fact]
    public async Task CoupledRoleDoesNotWaitForItsMissingOriginal()
    {
        Fixture fixture = await StartAsync(new() { IsCoupled = true, Current = Distinct });
        fixture.Defaults.Disconnected.Add(Second);
        Fixture ended = await EndAsync(fixture, isInterrupted: true);
        AssertChanged(ended, RoutedRenderRole.Multimedia);
        AssertSummary(ended, isInterrupted: true);
    }

    /// <summary>
    /// Windows refuses one of the two requests of the restoration. The other role must be restored, and the refused one must stay stored with its own original output. Prevents a failure
    /// that also loses the role that was not involved.
    /// </summary>
    /// <param name="refused">The role that Windows refuses.</param>
    [Theory]
    [InlineData(RoutedRenderRole.Console)]
    [InlineData(RoutedRenderRole.Multimedia)]
    public async Task RefusedRoleStaysStored(RoutedRenderRole refused)
    {
        Fixture fixture = await StartAsync(new() { Current = Distinct });
        fixture.Defaults.OnSet = (role, _) => role == refused ? throw new InvalidOperationException() : true;
        Fixture ended = await EndAsync(fixture, isInterrupted: true, isComplete: false);
        bool isConsole = refused == RoutedRenderRole.Console;
        Assert.Equal(isConsole ? Distinct with { ConsoleId = VirtualId } : Distinct with { MultimediaId = VirtualId }, ended.Defaults.Current);
        RoutingRecoveryState stored = RoutingRecoveryState.Parse(ended.Store.Content!);
        Assert.Equal((isConsole, !isConsole), (stored.Console.RestorePending, stored.Multimedia.RestorePending));
        Assert.Equal([1, 0], Assert.Single(ended.Log.Find(LogEvents.RecoveryIncomplete)).Arguments);

        ended.Defaults.OnSet = null;
        await ended.Controller.RecoverAsync().WaitAsync(Timeout);
        Assert.Equal(Distinct, ended.Defaults.Current);
    }

    /// <summary>
    /// The output that the user selects when the application closes applies to both roles, also with coupled ones, and must not be reported as an unknown change. Prevents a false warning
    /// by the new check.
    /// </summary>
    [Fact]
    public async Task SelectedExitOutputAppliesToBothRoles()
    {
        Fixture fixture = await StartAsync(new() { IsCoupled = true, IsReverseCoupled = true, Current = Distinct });
        fixture.Defaults.Disconnected.Add(First);
        fixture.Defaults.Disconnected.Add(Second);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        await fixture.Controller.AssignExitOutputAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(new DefaultRenderEndpoints(OutputId, OutputId, "communications"), fixture.Defaults.Current);
        Assert.Empty(fixture.Log.Find(LogEvents.DefaultOutputChangedMeanwhile));
        Assert.Null(fixture.Store.Content);
    }

    /// <summary>Starts processing over the simulated Windows.</summary>
    /// <param name="defaults">The simulated default outputs.</param>
    /// <returns>The fixture with active processing.</returns>
    private static async Task<Fixture> StartAsync(ManualDefaultEndpoints defaults)
    {
        var fixture = new Fixture(defaults);
        Assert.True(await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout));
        Assert.Equal(AudioProcessingState.Running, fixture.Controller.Status.State);
        return fixture;
    }

    /// <summary>Ends processing normally, or simulates a crash and the recovery of the next start.</summary>
    /// <param name="fixture">The fixture with active processing.</param>
    /// <param name="isInterrupted">Whether the application crashes.</param>
    /// <param name="isComplete">Whether nothing may be left to do.</param>
    /// <returns>The fixture that restored the outputs.</returns>
    private static async Task<Fixture> EndAsync(Fixture fixture, bool isInterrupted, bool isComplete = true)
    {
        Fixture ended = isInterrupted ? new(fixture.Defaults, new(fixture.Store.Content)) : fixture;
        if (isInterrupted) await ended.Controller.RecoverAsync().WaitAsync(Timeout);
        else await ended.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(isComplete, ended.Store.Content is null);
        return ended;
    }

    /// <summary>Requires exactly one entry about a role that changed during the restoration, with its original output.</summary>
    /// <param name="fixture">The fixture.</param>
    /// <param name="role">The role.</param>
    private static void AssertChanged(Fixture fixture, RoutedRenderRole role)
    {
        Assert.Equal(role, Assert.Single(fixture.Log.Find(LogEvents.DefaultOutputChangedMeanwhile)).Arguments[0]);
        Assert.Empty(fixture.Log.Find(LogEvents.DefaultOutputKept));
    }

    /// <summary>Requires after an interruption that one role counts as restored and one as kept, and that nothing claims a complete recovery.</summary>
    /// <param name="fixture">The fixture.</param>
    /// <param name="isInterrupted">Whether there was an interruption. A normal end has no summary.</param>
    private static void AssertSummary(Fixture fixture, bool isInterrupted)
    {
        Assert.Empty(fixture.Log.Find(LogEvents.RecoveryCompleted));
        Assert.Empty(fixture.Log.Find(LogEvents.RecoveryFinished));
        if (isInterrupted) Assert.Equal([1, 1, 0], Assert.Single(fixture.Log.Find(LogEvents.RecoveryEnded)).Arguments);
        else Assert.Empty(fixture.Log.Find(LogEvents.RecoveryEnded));
    }
}
