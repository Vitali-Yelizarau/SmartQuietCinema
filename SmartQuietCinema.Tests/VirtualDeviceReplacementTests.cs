using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.AudioProcessingFixture;
using Fixture = SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks what happens when VB-CABLE was removed and installed again, which gives its endpoints new identifiers, while something still depends on the old one. Everything is
/// simulated.
/// </summary>
public sealed class VirtualDeviceReplacementTests
{
    private const string NewId = "virtual new", UserId = "headset";
    private static readonly DefaultRenderEndpoints Originals = new(OutputId, OutputId, OutputId);

    /// <summary>
    /// After a crash and a new installation Windows can use the new CABLE Input. That is no choice of the user, so the original output must return. Before the correction the
    /// recovery kept the silent endpoint and forgot the original output.
    /// </summary>
    [Fact]
    public async Task RecoveryAfterACrashRecognizesTheReplacement()
    {
        (ManualDefaultEndpoints defaults, string stored) = await CrashAsync();
        defaults.Current = new(NewId, NewId, OutputId);
        defaults.Replacements[VirtualId] = NewId;
        Fixture next = new(defaults, new(stored));
        RecoveryReport report = await next.Controller.RecoverAsync();
        Assert.Equal(Originals, defaults.Current);
        Assert.Equal((2, 0), (report.RestoredOutputs, report.PendingOutputs));
        Assert.Null(next.Store.Content);
    }

    /// <summary>A role that the user has moved to another device must be kept, also while the other role still has the replacement.</summary>
    [Fact]
    public async Task ChoiceOfTheUserIsKept()
    {
        (ManualDefaultEndpoints defaults, string stored) = await CrashAsync();
        defaults.Current = new(NewId, UserId, OutputId);
        defaults.Replacements[VirtualId] = NewId;
        Fixture next = new(defaults, new(stored));
        await next.Controller.RecoverAsync();
        Assert.Equal(new(OutputId, UserId, OutputId), defaults.Current);
        Assert.Null(next.Store.Content);
    }

    /// <summary>Another virtual device that the user selected while the recorded one still exists is a choice and must be kept.</summary>
    [Fact]
    public async Task OtherVirtualDeviceIsAChoice()
    {
        (ManualDefaultEndpoints defaults, string stored) = await CrashAsync();
        defaults.Current = new(NewId, NewId, OutputId);
        await new Fixture(defaults, new(stored)).Controller.RecoverAsync();
        Assert.Equal(new(NewId, NewId, OutputId), defaults.Current);
    }

    /// <summary>A missing original output must stay recorded while Windows uses the replacement, and must return with its device.</summary>
    [Fact]
    public async Task MissingOriginalStaysRecorded()
    {
        (ManualDefaultEndpoints defaults, string stored) = await CrashAsync();
        defaults.Current = new(NewId, NewId, OutputId);
        defaults.Replacements[VirtualId] = NewId;
        defaults.Disconnected.Add(OutputId);
        Fixture next = new(defaults, new(stored));
        Assert.Equal(2, (await next.Controller.RecoverAsync()).PendingOutputs);
        Assert.NotNull(next.Store.Content);
        defaults.Disconnected.Clear();
        next.Monitor.Raise();
        await next.AdvanceUntilAsync(() => next.Controller.Status.Restoration is null);
        Assert.Equal(Originals, defaults.Current);
        Assert.Null(next.Store.Content);
    }

    /// <summary>A new activation must keep the original output of the unresolved one instead of recording the replacement as the choice of the user.</summary>
    [Fact]
    public async Task NewActivationKeepsTheOriginal()
    {
        (ManualDefaultEndpoints defaults, string stored) = await CrashAsync();
        defaults.Current = new(NewId, NewId, OutputId);
        defaults.Replacements[VirtualId] = NewId;
        Fixture next = new(defaults, new(stored)) { Endpoints = Snapshot(1, Output) with { VirtualEndpointIds = [NewId] } };
        await next.Controller.StartAsync(OutputId);
        Assert.Equal(AudioProcessingState.Running, next.Controller.Status.State);
        await next.Controller.StopAsync();
        Assert.Equal(Originals, defaults.Current);
    }

    /// <summary>
    /// Processing that waits for a lost output must continue with the new CABLE Input by itself and give the original output back later. Before the correction it used the
    /// old identifier until the user turned processing off and on again.
    /// </summary>
    /// <param name="isMovedByWindows">Whether Windows has made the replacement the default output.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WaitingProcessingContinuesWithTheReplacement(bool isMovedByWindows)
    {
        Fixture fixture = new();
        await fixture.Controller.StartAsync(OutputId);
        fixture.Disconnect();
        await fixture.WaitForStateAsync(AudioProcessingState.Reconnecting);
        DefaultRenderEndpoints moved = isMovedByWindows ? new(NewId, NewId, OutputId) : new(UserId, UserId, OutputId);
        fixture.Defaults.Current = moved;
        fixture.Defaults.Replacements[VirtualId] = NewId;
        fixture.Endpoints = fixture.Endpoints with { VirtualEndpointIds = [NewId] };
        int requests = fixture.Defaults.Requests.Count;

        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.Running);
        Assert.Equal((NewId, OutputId), (fixture.Routes[^1].CaptureId, fixture.Routes[^1].PlaybackId));
        Assert.Equal(requests, fixture.Defaults.Requests.Count);

        await fixture.Controller.StopAsync();
        Assert.Equal(isMovedByWindows ? Originals : moved, fixture.Defaults.Current);
        Assert.Null(fixture.Store.Content);
    }

    /// <summary>A crash after the change to the replacement must still find the original output, so the new identifier has to be stored.</summary>
    [Fact]
    public async Task ReplacementIsStored()
    {
        Fixture fixture = new();
        await fixture.Controller.StartAsync(OutputId);
        fixture.Disconnect();
        await fixture.WaitForStateAsync(AudioProcessingState.Reconnecting);
        fixture.Defaults.Current = new(NewId, NewId, OutputId);
        fixture.Defaults.Replacements[VirtualId] = NewId;
        fixture.Endpoints = fixture.Endpoints with { VirtualEndpointIds = [NewId] };
        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.Running);
        RoutingRecoveryState state = RoutingRecoveryState.Parse(fixture.Store.Content!);
        Assert.Equal((NewId, OutputId), (state.VirtualEndpointId, state.Console.OriginalEndpointId));
    }

    /// <summary>A virtual device that is missing during the wait must not be replaced by an unrelated one.</summary>
    [Fact]
    public async Task UnrelatedDeviceIsNeverUsed()
    {
        Fixture fixture = new();
        await fixture.Controller.StartAsync(OutputId);
        fixture.Disconnect();
        await fixture.WaitForStateAsync(AudioProcessingState.Reconnecting);
        fixture.Endpoints = fixture.Endpoints with { VirtualEndpointIds = [NewId] };
        fixture.Connect(Output);
        await fixture.AdvanceUntilAsync(() => fixture.Controller.Status.State == AudioProcessingState.Running);
        Assert.Equal(VirtualId, fixture.Routes[^1].CaptureId);
    }

    /// <summary>A change of the virtual device and processing must exclude each other in both directions.</summary>
    [Fact]
    public async Task MaintenanceAndProcessingExcludeEachOther()
    {
        Fixture fixture = new();
        Assert.Null(await fixture.Controller.TryBlockAsync()); // The recovery of an earlier run was not checked yet.
        await fixture.Controller.RecoverAsync();
        IDisposable? block = await fixture.Controller.TryBlockAsync();
        Assert.NotNull(block);
        Assert.Null(await fixture.Controller.TryBlockAsync());
        await fixture.Controller.StartAsync(OutputId);
        Assert.Empty(fixture.Routes);
        block.Dispose();
        await fixture.Controller.StartAsync(OutputId);
        Assert.Single(fixture.Routes);
        Assert.Null(await fixture.Controller.TryBlockAsync());
        await fixture.Controller.StopAsync();
        Assert.NotNull(await fixture.Controller.TryBlockAsync());
    }

    /// <summary>Creates the situation after a process that ended during active processing.</summary>
    /// <returns>The default outputs, which still name the old virtual endpoint, and the stored recovery state.</returns>
    private static async Task<(ManualDefaultEndpoints Defaults, string Stored)> CrashAsync()
    {
        Fixture fixture = new();
        await fixture.Controller.StartAsync(OutputId);
        return (fixture.Defaults, fixture.Store.Content!);
    }
}
