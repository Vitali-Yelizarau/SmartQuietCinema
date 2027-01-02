using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Tests;

/// <summary>Checks the time limit, the cancellation and the log of the VB-CABLE diagnostics with a simulated inspection.</summary>
[Collection(nameof(PageScenario))]
public sealed class VbCableDiagnosticsTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(50);

    /// <summary>A query of Windows that hangs must end in a failure that says nothing about the driver, and later callers must not block further threads.</summary>
    [Fact]
    public async Task HangingInspectionTimesOut()
    {
        using var end = new ManualResetEventSlim();
        var cable = new SimulatedCable { Hang = end };
        var diagnostics = new VbCableDiagnostics(cable, TimeProvider.System, Short);
        for (int i = 0; i < 3; i++)
        {
            VbCableDiagnosis diagnosis = await diagnostics.DiagnoseAsync();
            Assert.Equal((VbCableState.InspectionFailed, VbCableAction.InspectAgain), (diagnosis.State, diagnosis.Action));
            Assert.Equal([VbCableFinding.TimedOut], diagnosis.Findings);
        }

        Assert.Equal(1, cable.Inspections);
        end.Set();
    }

    /// <summary>An inspection that notices the end of its time must give the same result as one that does not.</summary>
    [Fact]
    public async Task CooperativeInspectionTimesOut()
    {
        using var end = new ManualResetEventSlim();
        var diagnostics = new VbCableDiagnostics(new SimulatedCable { Hang = end, IsCancelable = true }, TimeProvider.System, Short);
        Assert.Equal([VbCableFinding.TimedOut], (await diagnostics.DiagnoseAsync()).Findings);
    }

    /// <summary>A canceled caller must stop waiting at once without a diagnosis, before and during an inspection.</summary>
    [Fact]
    public async Task CallerCanCancel()
    {
        using var end = new ManualResetEventSlim();
        var cable = new SimulatedCable { Hang = end };
        var diagnostics = new VbCableDiagnostics(cable, TimeProvider.System);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => diagnostics.DiagnoseAsync(new CancellationToken(canceled: true)));
        Assert.Equal(0, cable.Inspections);

        using var cancellation = new CancellationTokenSource();
        Task<VbCableDiagnosis> waiting = diagnostics.DiagnoseAsync(cancellation.Token), other = diagnostics.DiagnoseAsync();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        end.Set();
        Assert.Equal(VbCableState.Usable, (await other).State);
        Assert.Equal(1, cable.Inspections);
    }

    /// <summary>Every new request after the end of an inspection must read the system again. Prevents an outdated state after a repair or a removal.</summary>
    [Fact]
    public async Task ResultIsNotStored()
    {
        var cable = new SimulatedCable();
        var diagnostics = new VbCableDiagnostics(cable, TimeProvider.System);
        Assert.Equal(VbCableState.Usable, (await diagnostics.DiagnoseAsync()).State);
        cable.Inventory = new();
        Assert.Equal(VbCableState.NotInstalled, (await diagnostics.DiagnoseAsync()).State);
    }

    /// <summary>An unexpected error must become a failed inspection, and a refused access must be named. Prevents an exception in the application and a false absence.</summary>
    [Fact]
    public async Task ErrorIsAFailedInspection()
    {
        VbCableDiagnosis failed = await new VbCableDiagnostics(new SimulatedCable { Error = new InvalidOperationException("secret") }, TimeProvider.System).DiagnoseAsync();
        VbCableDiagnosis denied = await new VbCableDiagnostics(new SimulatedCable { Error = new UnauthorizedAccessException() }, TimeProvider.System).DiagnoseAsync();
        Assert.Equal((VbCableState.InspectionFailed, VbCableState.InsufficientPermissions), (failed.State, denied.State));
        Assert.All(failed.Inventory!.Failures, failure => Assert.DoesNotContain("secret", failure.Detail));
    }

    /// <summary>The conditions for processing must match the accepted selection of the virtual device for every version and number of inputs.</summary>
    /// <param name="version">The driver version.</param>
    /// <param name="inputs">The number of active CABLE Input endpoints.</param>
    [Theory]
    [InlineData("3.5.2.0", 1)]
    [InlineData("3.5.1.9", 1)]
    [InlineData("4.0.0.0", 1)]
    [InlineData("3.5.2.0", 0)]
    [InlineData("3.5.2.0", 2)]
    [InlineData(null, 1)]
    public void AgreesWithTheRouting(string? version, int inputs)
    {
        Version? driver = version is null ? null : new(version);
        VirtualAudioEndpoint[] endpoints = [.. Enumerable.Range(0, inputs).Select(index => new VirtualAudioEndpoint($"input{index}", VirtualAudioTransport.VbCable, IsSpeaker: true, driver)), new("line", VirtualAudioTransport.VbCable, IsSpeaker: false, driver)];
        AudioEndpointSnapshot snapshot = VirtualEndpointSelector.CreateSnapshot(endpoints, [], null, () => []);
        VbCableInventory inventory = SimulatedCable.Healthy with
        {
            Devices = [SimulatedCable.Healthy.Devices[0] with { DriverVersion = driver }],
            Endpoints = [.. Enumerable.Repeat(new VbCableEndpoint(VbCableEndpointKind.Playback, VbCableEndpointState.Active), inputs), new(VbCableEndpointKind.LinePlayback, VbCableEndpointState.Active), new(VbCableEndpointKind.Recording, VbCableEndpointState.Active)],
        };
        Assert.Equal(snapshot.VirtualEndpointProblem is null, VbCableEvaluator.Evaluate(inventory).IsUsableForProcessing);
    }

    /// <summary>
    /// A missing virtual device must be explained once in the log, a healthy one not at all, and repeated lists must neither inspect again nor repeat the entry. The
    /// interface must show the same as before.
    /// </summary>
    [Fact]
    public void MissingDeviceIsExplainedOnce() => PageScenario.Run(async page =>
    {
        Assert.Equal(0, page.Cable.Inspections);
        page.Cable.Inventory = SimulatedCable.Healthy with { Devices = [SimulatedCable.Healthy.Devices[0] with { ProblemCode = 22 }], Endpoints = [] };
        page.Audio.Endpoints = AudioProcessingFixture.Snapshot(0, AudioProcessingFixture.Output);
        for (int i = 0; i < 5; i++) await page.Model.LoadOutputDevicesAsync();
        await page.UntilAsync(() => page.Audio.Log.Find(LogEvents.VbCableInspected).Count > 0);
        Assert.Equal([VbCableState.DeviceDisabled, VbCableConfidence.Confirmed, "3.5.2.0"], Assert.Single(page.Audio.Log.Find(LogEvents.VbCableInspected)).Arguments);
        Assert.Equal(1, page.Cable.Inspections);
        Assert.False(page.Model.IsProcessingEnabled);
    });

    /// <summary>The same explanation must not be repeated when the device comes and goes, but a different one must be recorded.</summary>
    [Fact]
    public async Task UnchangedExplanationIsNotRepeated()
    {
        var log = new MemoryDiagnosticLog();
        var cable = new SimulatedCable { Inventory = new() };
        var explanation = new VbCableLog(new(cable, TimeProvider.System), log);
        for (int i = 0; i < 3; i++) await explanation.ExplainAsync();
        cable.Error = new InvalidOperationException();
        await explanation.ExplainAsync();
        Assert.Equal([VbCableState.NotInstalled, VbCableState.InspectionFailed], log.Find(LogEvents.VbCableInspected).Select(entry => entry.Arguments[0]));
        Assert.All(log.Find(LogEvents.VbCableInspected), entry => Assert.Equal("-", entry.Arguments[2]));
    }
}
