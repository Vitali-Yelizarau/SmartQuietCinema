using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Platform.Windows.Devices;

namespace SmartQuietCinema.Tests;

/// <summary>Checks the activation of CABLE Input, alone and after the device, with the production rules and a simulated Windows. No endpoint of this computer is read or changed.</summary>
public sealed class VbCableInputActivationTests
{
    private const int Disabled = 22, AccessDenied = unchecked((int)0x80070005);
    private const string Cable = SimulatedWindows.Cable;
    private static readonly VbCableConditions Idle = new(new(AudioProcessingState.Off), ApplicationProcessingStatus.Empty, IsRecoveryChecked: true, IsOperationRunning: false);
    private static readonly VbCableConsent Click = new(VbCableConsentScope.Activation, VbCableAnswer.Accepted, VbCableState.EndpointDisabled);

    /// <summary>Only CABLE Input must be enabled, with one call, and disabled optional endpoints must keep their state.</summary>
    [Fact]
    public async Task OnlyCableInputIsEnabled()
    {
        var fixture = new Fixture();
        fixture.Disable(0, 1, 2);
        VbCableActivationResult result = await fixture.Input.EnableAsync(Click, () => Idle);
        Assert.Equal((VbCableActivationStatus.Ready, VbCableOutcome.Confirmed), (result.Status, result.Result.Outcome));
        Assert.Equal([SimulatedWindows.InputId], fixture.Endpoints);
        Assert.Equal([WindowsEndpointState.Active, WindowsEndpointState.Disabled, WindowsEndpointState.Disabled], fixture.Windows.Endpoints.Select(endpoint => endpoint.State));
    }

    /// <summary>A system in which CABLE Input is not certainly the disabled endpoint of the working standard device must never reach the call.</summary>
    /// <param name="system">The system.</param>
    /// <param name="expected">The expected status.</param>
    [Theory]
    [InlineData("working", VbCableActivationStatus.AlreadyEnabled)]
    [InlineData("optional disabled", VbCableActivationStatus.AlreadyEnabled)]
    [InlineData("device disabled", VbCableActivationStatus.NotPossible)]
    [InlineData("nothing", VbCableActivationStatus.DeviceMissing)]
    [InlineData("package only", VbCableActivationStatus.DeviceMissing)]
    [InlineData("several devices", VbCableActivationStatus.AmbiguousIdentity)]
    [InlineData("several inputs", VbCableActivationStatus.AmbiguousIdentity)]
    [InlineData("other provider", VbCableActivationStatus.AmbiguousIdentity)]
    [InlineData("endpoint of a sound card", VbCableActivationStatus.NotPossible)]
    public async Task OtherSystemsNeverReachTheCall(string system, VbCableActivationStatus expected)
    {
        var fixture = new Fixture();
        SimulatedWindows windows = fixture.Windows;
        if (system is not ("working" or "optional disabled")) fixture.Disable(0);
        switch (system)
        {
            case "optional disabled": fixture.Disable(1, 2); break;
            case "device disabled": windows.Devices[Cable] = SimulatedWindows.Device(problem: Disabled); windows.Endpoints.Clear(); break;
            case "nothing": windows.Devices.Clear(); windows.Endpoints.Clear(); windows.Packages.Clear(); break;
            case "package only": windows.Devices.Clear(); windows.Endpoints.Clear(); break;
            case "several devices": windows.Devices[@"ROOT\MEDIA\0002"] = SimulatedWindows.Device(); break;
            case "several inputs": windows.Endpoints.Add(windows.Endpoints[0] with { Id = "second" }); break;
            case "other provider": windows.Devices[Cable] = SimulatedWindows.Device(provider: "Other"); break;
            case "endpoint of a sound card": for (int i = 0; i < 3; i++) windows.Endpoints[i] = windows.Endpoints[i] with { DeviceInstanceId = @"HDAUDIO\0001" }; break;
        }

        VbCableActivationResult result = await fixture.Input.EnableAsync(Click, () => Idle);
        Assert.Equal(expected, result.Status);
        Assert.Empty(fixture.Endpoints);
    }

    /// <summary>The identifier must come from the moment of the call, because a new installation gives new ones, and never from an earlier inspection.</summary>
    [Fact]
    public async Task TheIdentifierIsNeverStored()
    {
        var fixture = new Fixture();
        for (int round = 0; round < 2; round++)
        {
            fixture.Disable(0);
            fixture.Windows.Endpoints[0] = fixture.Windows.Endpoints[0] with { Id = $"input {round}" };
            Assert.Equal(VbCableActivationStatus.Ready, (await fixture.Input.EnableAsync(Click, () => Idle)).Status);
        }

        Assert.Equal(["input 0", "input 1"], fixture.Endpoints);
    }

    /// <summary>A success of Windows without an effect must not be presented as a success, and the errors of Windows must keep their meaning.</summary>
    /// <param name="result">The HRESULT.</param>
    /// <param name="error">The expected error.</param>
    /// <param name="expected">The expected status.</param>
    [Theory]
    [InlineData(0, null, VbCableActivationStatus.NotReady)]
    [InlineData(AccessDenied, 5, VbCableActivationStatus.ElevationRequired)]
    [InlineData(unchecked((int)0x88890008), unchecked((int)0x88890008), VbCableActivationStatus.NativeError)]
    public async Task ResultsWithoutAnEffectAreReported(int result, int? error, VbCableActivationStatus expected)
    {
        var fixture = new Fixture { Result = result, HasEffect = false };
        fixture.Disable(0);
        VbCableActivationResult activation = await fixture.Input.EnableAsync(Click, () => Idle);
        Assert.Equal((expected, error), (activation.Status, activation.Result.Attempt.NativeError));
        Assert.Single(fixture.Endpoints);
    }

    /// <summary>A Windows version without the undocumented function must end safely.</summary>
    [Fact]
    public async Task MissingFunctionIsReported()
    {
        var fixture = new Fixture { Error = new PlatformNotSupportedException() };
        fixture.Disable(0);
        VbCableActivationResult result = await fixture.Input.EnableAsync(Click, () => Idle);
        Assert.Equal(50, result.Report!.NativeError);
        Assert.False(result.Report.WasCalled);
        Assert.NotEqual(VbCableOutcome.Confirmed, result.Result.Outcome);
    }

    /// <summary>One click must enable the device and then CABLE Input, which has its own fresh inspection, and must stop after a failure of the device.</summary>
    /// <param name="isInputDisabled">Whether CABLE Input is disabled when the device appears.</param>
    /// <param name="calls">The expected calls for the endpoint.</param>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task OneClickEnablesDeviceAndInput(bool isInputDisabled, int calls)
    {
        var fixture = new Fixture();
        fixture.DisableDevice(isInputDisabled);
        VbCableActivationResult result = await fixture.Sequence.EnableAsync(Click, () => Idle);
        Assert.Equal(VbCableActivationStatus.Ready, result.Status);
        Assert.Equal((1, calls), (fixture.DeviceCalls, fixture.Endpoints.Count));
    }

    /// <summary>A failed device must end the sequence. CABLE Input must not be tried and nothing else may follow.</summary>
    [Fact]
    public async Task FailedDeviceEndsTheSequence()
    {
        var fixture = new Fixture();
        fixture.DisableDevice(isInputDisabled: true);
        fixture.DeviceResult = 0x33; // CR_ACCESS_DENIED
        VbCableActivationResult result = await fixture.Sequence.EnableAsync(Click, () => Idle);
        Assert.Equal(VbCableActivationStatus.ElevationRequired, result.Status);
        Assert.Equal((1, 0), (fixture.DeviceCalls, fixture.Endpoints.Count));
    }

    /// <summary>A working device with a disabled CABLE Input must need only the second step.</summary>
    [Fact]
    public async Task WorkingDeviceIsNotEnabledAgain()
    {
        var fixture = new Fixture();
        fixture.Disable(0);
        Assert.Equal(VbCableActivationStatus.Ready, (await fixture.Sequence.EnableAsync(Click, () => Idle)).Status);
        Assert.Equal((0, 1), (fixture.DeviceCalls, fixture.Endpoints.Count));
    }

    /// <summary>A simulated Windows with both functions.</summary>
    internal sealed class Fixture : IWindowsEndpointControl, IWindowsDeviceControl
    {
        private bool _isInputDisabled;

        /// <summary>Connects the production classes.</summary>
        public Fixture()
        {
            var clock = new VbCableDeviceActivationTests.ActivationClock();
            var inspector = new WindowsVbCableInspector(Windows);
            Input = new(new WindowsVbCableInputEnabler(Windows, this), inspector, clock, VbCableOperation.EnableEndpoints);
            Sequence = new(new(new WindowsVbCableDeviceEnabler(Windows, this), inspector, clock), Input);
        }

        public SimulatedWindows Windows { get; } = new();
        public VbCableDeviceActivation Input { get; }
        public VbCableActivationSequence Sequence { get; }
        public List<string> Endpoints { get; } = [];
        public int DeviceCalls { get; private set; }
        public int Result { get; set; }
        public uint DeviceResult { get; set; }
        public bool HasEffect { get; set; } = true;
        public Exception? Error { get; set; }

        /// <summary>Disables endpoints by their position.</summary>
        /// <param name="indexes">0 for CABLE Input, 1 for CABLE In 16ch, 2 for CABLE Output.</param>
        public void Disable(params int[] indexes) { foreach (int index in indexes) Windows.Endpoints[index] = Windows.Endpoints[index] with { State = WindowsEndpointState.Disabled }; }

        /// <summary>Disables the device, which removes its endpoints.</summary>
        /// <param name="isInputDisabled">Whether CABLE Input is still disabled afterwards.</param>
        public void DisableDevice(bool isInputDisabled)
        {
            _isInputDisabled = isInputDisabled;
            Windows.Devices[Cable] = SimulatedWindows.Device(problem: Disabled);
            Windows.Endpoints.Clear();
        }

        /// <inheritdoc />
        int IWindowsEndpointControl.Enable(string endpointId)
        {
            if (Error is not null) throw Error;
            Endpoints.Add(endpointId);
            if (HasEffect) Windows.Endpoints[0] = Windows.Endpoints[0] with { State = WindowsEndpointState.Active };
            return Result;
        }

        /// <inheritdoc />
        public uint Locate(string instanceId, out uint node) { node = 1; return 0; }

        /// <inheritdoc />
        uint IWindowsDeviceControl.Enable(uint node)
        {
            DeviceCalls++;
            if (DeviceResult != 0) return DeviceResult;
            Windows.Devices[Cable] = SimulatedWindows.Device();
            Windows.Endpoints.AddRange(SimulatedWindows.EndpointsOf(Cable));
            if (_isInputDisabled) Disable(0);
            return 0;
        }

        /// <inheritdoc />
        public uint ToWindowsError(uint result, uint fallback) => result == 0x33 ? 5 : fallback;
    }
}
