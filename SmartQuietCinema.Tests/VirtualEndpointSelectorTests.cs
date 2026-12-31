using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using static SmartQuietCinema.Tests.AudioProcessingFixture;
using Fixture = SmartQuietCinema.Tests.AudioProcessingFixture;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks which virtual audio device is used for processing, when it is rejected, and that a rejection changes nothing on the computer.
/// All endpoints and applications are simulated; no audio device is opened.
/// </summary>
public sealed class VirtualEndpointSelectorTests
{
    private const string SysVadId = "sysvad";
    private const string CableId = "cable-input";
    private const string Cable16Id = "cable-in-16ch";
    private static readonly TimeSpan Timeout = Fixture.Timeout;
    private static readonly Version ValidatedDriver = new(3, 5, 2, 0);
    private static readonly VirtualAudioEndpoint SysVad = new(SysVadId, VirtualAudioTransport.SmartQuietCinema, MixFormat: AudioStreamFormat.RouteFormat);
    private static readonly VirtualAudioEndpoint Cable = new(CableId, VirtualAudioTransport.VbCable, IsSpeaker: true, ValidatedDriver, AudioStreamFormat.RouteFormat);
    private static readonly VirtualAudioEndpoint Cable16 = Cable with { Id = Cable16Id, IsSpeaker = false };

    /// <summary>Applies the selection rules to simulated endpoints and one physical output.</summary>
    /// <param name="endpoints">The endpoints of virtual devices.</param>
    /// <returns>The snapshot without any recording application.</returns>
    private static AudioEndpointSnapshot Select(params VirtualAudioEndpoint[] endpoints) => VirtualEndpointSelector.CreateSnapshot(endpoints, [Output], OutputId, () => []);

    /// <summary>
    /// Each supported device must be used when it is the only one, and SysVAD must have priority over VB-CABLE regardless of the enumeration
    /// order. CABLE In 16ch must never be used or make VB-CABLE ambiguous. Prevents a choice that depends on the device order.
    /// </summary>
    [Fact]
    public void SelectsTheDevicesInAFixedOrder()
    {
        Assert.Equal([SysVadId], Select(SysVad).VirtualEndpointIds);
        Assert.Equal([CableId], Select(Cable).VirtualEndpointIds);
        Assert.Equal([CableId], Select(Cable16, Cable).VirtualEndpointIds);
        Assert.Equal([SysVadId], Select(SysVad, Cable, Cable16).VirtualEndpointIds);
        Assert.Equal([SysVadId], Select(Cable16, Cable, SysVad).VirtualEndpointIds);
        Assert.All([Select(SysVad), Select(Cable), Select(Cable, Cable16), Select(Cable, SysVad)], snapshot => Assert.Null(snapshot.VirtualEndpointProblem));
    }

    /// <summary>
    /// Without a device that can be captured the device must be reported as missing, also when only CABLE In 16ch is active because CABLE
    /// Input was disabled in Windows. Prevents capturing the wrong VB-CABLE endpoint.
    /// </summary>
    [Fact]
    public void ReportsAMissingDevice()
    {
        Assert.Equal(AudioProcessingFailure.VirtualEndpointMissing, Select().VirtualEndpointProblem);
        Assert.Equal(AudioProcessingFailure.VirtualEndpointMissing, Select(Cable16).VirtualEndpointProblem);
    }

    /// <summary>
    /// Several endpoints of the preferred device must be rejected, also when the other device would be usable. Prevents guessing between
    /// two capture sources and an unnoticed change to another device.
    /// </summary>
    [Fact]
    public void RejectsAnAmbiguousDevice()
    {
        Assert.Equal(AudioProcessingFailure.MultipleVirtualEndpoints, Select(Cable, Cable with { Id = "second" }).VirtualEndpointProblem);
        AudioEndpointSnapshot both = Select(SysVad, SysVad with { Id = "second" }, Cable);
        Assert.Equal((AudioProcessingFailure.MultipleVirtualEndpoints, 2), (both.VirtualEndpointProblem, both.VirtualEndpointIds.Count));
        Assert.DoesNotContain(CableId, both.VirtualEndpointIds);
    }

    /// <summary>
    /// VB-CABLE must be accepted from the validated driver version on, and rejected with the installed version in the details when it is
    /// older or unknown. Prevents using a driver whose loopback was never validated.
    /// </summary>
    /// <param name="version">The installed version, or null when it could not be read.</param>
    /// <param name="isSupported">Whether the version is accepted.</param>
    [Theory]
    [InlineData("3.5.2.0", true)]
    [InlineData("3.5.2.1", true)]
    [InlineData("4.0.0.0", true)]
    [InlineData("3.5.1.9", false)]
    [InlineData("3.3.1.7", false)]
    [InlineData("1.0.3.5", false)]
    [InlineData(null, false)]
    public void RequiresTheValidatedVbCableDriver(string? version, bool isSupported)
    {
        AudioEndpointSnapshot snapshot = Select(Cable with { DriverVersion = version is null ? null : Version.Parse(version) });
        Assert.Equal(isSupported ? null : AudioProcessingFailure.VirtualEndpointUnsupported, snapshot.VirtualEndpointProblem);
        if (!isSupported) Assert.Contains(version ?? "unknown version", snapshot.VirtualEndpointError!.Message);
    }

    /// <summary>
    /// The SmartQuietCinema device must be accepted without a driver version and with any form factor, as before VB-CABLE was supported.
    /// Prevents the VB-CABLE rules from breaking the existing device.
    /// </summary>
    [Fact]
    public void VbCableRulesDoNotApplyToSysVad() => Assert.Null(Select(SysVad with { IsSpeaker = false, DriverVersion = null }).VirtualEndpointProblem);

    /// <summary>
    /// A capture format other than 48 kHz stereo float must be rejected for both devices before a stream is opened, and a format that could
    /// not be read must be left to the start, which reports the platform error. Prevents processing audio at a wrong rate or channel layout.
    /// </summary>
    [Fact]
    public void RejectsOtherCaptureFormats()
    {
        AudioStreamFormat route = AudioStreamFormat.RouteFormat;
        AudioStreamFormat[] unsupported = [route with { SampleRate = 44100 }, route with { SampleRate = 96000 }, route with { Channels = 8, BlockAlign = 32, ChannelMask = 0x63F }, route with { IsIeeeFloat = false }];
        foreach (VirtualAudioEndpoint endpoint in new[] { SysVad, Cable })
        {
            Assert.All(unsupported, format => Assert.Equal(AudioProcessingFailure.VirtualFormatUnsupported, Select(endpoint with { MixFormat = format }).VirtualEndpointProblem));
            Assert.Contains("44100 Hz", Select(endpoint with { MixFormat = unsupported[0] }).VirtualEndpointError!.Message);
            Assert.Null(Select(endpoint with { MixFormat = null }).VirtualEndpointProblem);
        }
    }

    /// <summary>
    /// The route factory checks a single endpoint without the selection, so CABLE In 16ch must be rejected there as well. Prevents a route
    /// on an endpoint that Windows does not use as a normal output.
    /// </summary>
    [Fact]
    public void TheFactoryCheckRejectsTheSecondCableEndpoint()
    {
        Assert.Equal(AudioProcessingFailure.VirtualEndpointUnsupported, VirtualEndpointSelector.FindProblem(Cable16)?.Failure);
        Assert.Null(VirtualEndpointSelector.FindProblem(Cable));
        Assert.Null(VirtualEndpointSelector.FindProblem(SysVad));
    }

    /// <summary>
    /// Applications that record from VB-CABLE must block it and be named, but must not matter while SysVAD is used. Prevents sending the
    /// sound of the whole computer to another application, and a useless restriction for the device without a recording side.
    /// </summary>
    [Fact]
    public void RecordingApplicationsBlockOnlyVbCable()
    {
        int queries = 0;
        IReadOnlyList<string> Find() { queries++; return ["Discord", "obs64"]; }
        AudioEndpointSnapshot cable = VirtualEndpointSelector.CreateSnapshot([Cable, Cable16], [Output], OutputId, Find);
        Assert.Equal((AudioProcessingFailure.VirtualEndpointInUse, 1), (cable.VirtualEndpointProblem, queries));
        Assert.Equal("Discord, obs64", cable.VirtualEndpointError!.Detail);
        Assert.Contains("Discord, obs64", cable.VirtualEndpointError.Message);

        Assert.Null(VirtualEndpointSelector.CreateSnapshot([SysVad, Cable], [Output], OutputId, Find).VirtualEndpointProblem);
        Assert.Equal(1, queries);
    }

    /// <summary>
    /// When the use of VB-CABLE cannot be checked, processing must stay off, but the outputs must still be listed. Prevents treating a failed
    /// check as an unused device, and an empty window because of one error.
    /// </summary>
    [Fact]
    public void AFailedUsageCheckBlocksVbCable()
    {
        var error = new InvalidOperationException("Sessions are unavailable.");
        AudioEndpointSnapshot snapshot = VirtualEndpointSelector.CreateSnapshot([Cable], [Output], OutputId, () => throw error);
        Assert.Equal(AudioProcessingFailure.StartFailed, snapshot.VirtualEndpointProblem);
        Assert.Same(error, snapshot.VirtualEndpointError!.InnerException);
        Assert.Equal(Output, Assert.Single(snapshot.OutputDevices));
    }

    /// <summary>
    /// A rejected device must end the activation with the reason and details, before the routing ownership is taken, a session is created or
    /// a default output changes. After the conflict is gone the next activation must work. Prevents a short exposure of the system sound.
    /// </summary>
    /// <param name="isConflict">Whether another application records, instead of an outdated driver.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARejectedDeviceChangesNothing(bool isConflict)
    {
        AudioEndpointSnapshot rejected = isConflict ? VirtualEndpointSelector.CreateSnapshot([Cable], [Output], OutputId, () => ["obs64"]) : Select(Cable with { DriverVersion = new(3, 3, 1, 7) });
        var fixture = new Fixture { Endpoints = rejected };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off, isConflict ? AudioProcessingFailure.VirtualEndpointInUse : AudioProcessingFailure.VirtualEndpointUnsupported, rejected.VirtualEndpointError), fixture.Controller.Status);
        Assert.Empty(fixture.Routes);
        Assert.Empty(fixture.Defaults.Requests);
        Assert.Null(fixture.Store.Content);
        Assert.False(fixture.Store.IsOwned);

        fixture.Endpoints = Select(Cable, Cable16);
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Running), fixture.Controller.Status);
        Assert.Equal((CableId, OutputId), (fixture.Routes[0].CaptureId, fixture.Routes[0].PlaybackId));
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// A running route must keep VB-CABLE when SysVAD appears, and restore the outputs from VB-CABLE when it stops. Only the next activation
    /// may use SysVAD. Prevents changing the device under a playing movie and restoring roles of the wrong device.
    /// </summary>
    [Fact]
    public async Task ARunningRouteKeepsItsDevice()
    {
        var fixture = new Fixture { Endpoints = Select(Cable) };
        DefaultRenderEndpoints originals = fixture.Defaults.Current;
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        fixture.Endpoints = Select(SysVad, Cable);
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(CableId, Assert.Single(fixture.Routes).CaptureId);
        Assert.Equal((CableId, CableId), (fixture.Defaults.Current.ConsoleId, fixture.Defaults.Current.MultimediaId));

        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(originals, fixture.Defaults.Current);
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(SysVadId, fixture.Routes[1].CaptureId);
        Assert.Equal((SysVadId, SysVadId), (fixture.Defaults.Current.ConsoleId, fixture.Defaults.Current.MultimediaId));
        await fixture.Controller.DisposeAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(originals, fixture.Defaults.Current);
    }

    /// <summary>
    /// When VB-CABLE disappears while processing runs, processing must end with the stream error instead of continuing on SysVAD.
    /// Prevents a silent change of the device after a failure.
    /// </summary>
    [Fact]
    public async Task AFailedRouteDoesNotContinueOnTheOtherDevice()
    {
        var fixture = new Fixture { Endpoints = Select(Cable) };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        fixture.Endpoints = Select(SysVad);
        Task off = fixture.WaitForOffAsync();
        fixture.Routes[0].Playback.Fail(new IOException("The device was removed."));
        await off.WaitAsync(Timeout);
        Assert.Equal((AudioProcessingState.Off, AudioProcessingFailure.RouteFailed), (fixture.Controller.Status.State, fixture.Controller.Status.Failure));
        Assert.Single(fixture.Routes);
        Assert.DoesNotContain(fixture.Defaults.Requests, request => request.EndpointId == SysVadId);
    }

    /// <summary>
    /// If a role could not be restored from VB-CABLE and the next activation uses SysVAD, the user's original output must be kept and
    /// restored at the end. Prevents recording silent CABLE Input as the original output after the virtual device changed.
    /// </summary>
    [Fact]
    public async Task AnUnrestoredRoleSurvivesAChangeOfTheDevice()
    {
        const string OriginalId = "original";
        var originals = new DefaultRenderEndpoints(OriginalId, OriginalId, OriginalId);
        var fixture = new Fixture(new() { Current = originals }) { Endpoints = Select(Cable) };
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        fixture.Defaults.Disconnected.Add(OriginalId);
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.NotNull(fixture.Controller.Status.Restoration);
        Assert.Equal(CableId, fixture.Defaults.Current.MultimediaId);

        fixture.Endpoints = Select(SysVad, Cable);
        await fixture.Controller.StartAsync(OutputId).WaitAsync(Timeout);
        Assert.Equal(AudioProcessingState.Running, fixture.Controller.Status.State);
        RoutingRecoveryState stored = RoutingRecoveryState.Parse(fixture.Store.Content!);
        Assert.Equal((SysVadId, new RoutingRecoveryRole(OriginalId, true), new RoutingRecoveryRole(OriginalId, true)), (stored.VirtualEndpointId, stored.Console, stored.Multimedia));

        fixture.Defaults.Disconnected.Clear();
        await fixture.Controller.StopAsync().WaitAsync(Timeout);
        Assert.Equal(new AudioProcessingStatus(AudioProcessingState.Off), fixture.Controller.Status);
        Assert.Equal(originals, fixture.Defaults.Current);
        Assert.Null(fixture.Store.Content);
    }
}
