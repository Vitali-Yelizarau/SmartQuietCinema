using System.ComponentModel;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Platform.Windows.Devices;

namespace SmartQuietCinema.Tests;

/// <summary>An inspection with a predefined result. It never touches a device of this computer.</summary>
internal sealed class SimulatedCable : IVbCableInspector
{
    private int _inspections;

    /// <summary>A complete and healthy installation of the verified version.</summary>
    public static readonly VbCableInventory Healthy = new()
    {
        Devices = [new(IsPresent: true, ProblemCode: 0, new(3, 5, 2, 0), VbCableEvaluator.ExpectedProvider, IsRestartRequired: false)],
        Endpoints = [new(VbCableEndpointKind.Playback, VbCableEndpointState.Active), new(VbCableEndpointKind.LinePlayback, VbCableEndpointState.Active), new(VbCableEndpointKind.Recording, VbCableEndpointState.Active)],
        Packages = [new(new(3, 5, 2, 0))],
        AreAudioServicesRunning = true,
        IsSystemRestartPending = false,
    };

    /// <summary>Gets or sets the result.</summary>
    public VbCableInventory Inventory { get; set; } = Healthy;

    /// <summary>Gets or sets an error that replaces the result.</summary>
    public Exception? Error { get; set; }

    /// <summary>Gets or sets an event that an inspection waits for, like a query of Windows that hangs.</summary>
    public ManualResetEventSlim? Hang { get; set; }

    /// <summary>Gets or sets whether a waiting inspection notices its cancellation.</summary>
    public bool IsCancelable { get; set; }

    /// <summary>Gets the number of started inspections.</summary>
    public int Inspections => Volatile.Read(ref _inspections);

    /// <inheritdoc />
    public VbCableInventory Inspect(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _inspections);
        Hang?.Wait(IsCancelable ? cancellationToken : CancellationToken.None);
        return Error is null ? Inventory : throw Error;
    }
}

/// <summary>A simulated Windows for the inspection: devices, endpoints, packages, services, and errors of single queries.</summary>
internal sealed class SimulatedWindows : IWindowsDeviceSource
{
    /// <summary>The instance ID of the first VB-CABLE.</summary>
    public const string Cable = @"ROOT\MEDIA\0001";

    /// <summary>The hardware ID of the standard VB-CABLE.</summary>
    public const string CableId = "VBAudioVACWDM";

    /// <summary>The endpoint ID of CABLE Input.</summary>
    public const string InputId = "input";

    private const uint Speakers = 1;
    private const uint LineLevel = 2;

    /// <summary>Gets the sound devices by instance ID. Null is a device that disappears after it was listed.</summary>
    public Dictionary<string, WindowsDevice?> Devices { get; } = new() { [Cable] = Device() };

    /// <summary>Gets the endpoints.</summary>
    public List<WindowsEndpoint> Endpoints { get; } = [.. EndpointsOf(Cable)];

    /// <summary>Gets the driver packages.</summary>
    public List<WindowsDriverPackage> Packages { get; } = [new(CableId, new(3, 5, 2, 0))];

    /// <summary>Gets or sets whether the audio services run.</summary>
    public bool AreServicesRunning { get; set; } = true;

    /// <summary>Gets or sets whether Windows waits for a restart.</summary>
    public bool IsWaitingForRestart { get; set; }

    /// <summary>Gets or sets whether an endpoint disappears while the list is read.</summary>
    public bool HasLostEndpoint { get; set; }

    /// <summary>Gets the errors of single queries by the name of the method.</summary>
    public Dictionary<string, Exception> Errors { get; } = [];

    /// <summary>Creates a device.</summary>
    /// <param name="hardwareId">The hardware ID.</param>
    /// <param name="isPresent">Whether it exists now.</param>
    /// <param name="problem">The problem code.</param>
    /// <param name="version">The driver version.</param>
    /// <param name="provider">The provider.</param>
    /// <param name="isRestartRequired">Whether it needs a restart.</param>
    /// <returns>The device.</returns>
    public static WindowsDevice Device(string hardwareId = CableId, bool isPresent = true, int? problem = 0, string? version = "3.5.2.0", string? provider = "VB-Audio Software", bool? isRestartRequired = false) => new([hardwareId], isPresent, problem, version, provider, isRestartRequired);

    /// <summary>Creates the three endpoints of a device in the order CABLE Input, CABLE In 16ch and CABLE Output.</summary>
    /// <param name="instanceId">The instance ID of the device.</param>
    /// <param name="state">Their state.</param>
    /// <returns>The endpoints.</returns>
    public static WindowsEndpoint[] EndpointsOf(string? instanceId, WindowsEndpointState state = WindowsEndpointState.Active) => [new(true, state, Speakers, instanceId, InputId), new(true, state, LineLevel, instanceId, "16ch"), new(false, state, LineLevel, instanceId, "output")];

    /// <summary>Lets a query fail like Windows with a native error.</summary>
    /// <param name="query">The name of the method.</param>
    /// <param name="code">The native error.</param>
    public void Fail(string query, int code) => Errors[query] = new Win32Exception(code);

    /// <summary>Inspects and evaluates this system with the production code.</summary>
    /// <returns>The diagnosis.</returns>
    public VbCableDiagnosis Diagnose() => VbCableEvaluator.Evaluate(new WindowsVbCableInspector(this).Inspect(CancellationToken.None) with { Architecture = System.Runtime.InteropServices.Architecture.X64 });

    /// <inheritdoc />
    public IReadOnlyList<string> ListSoundDevices() => Answer(nameof(ListSoundDevices), () => Devices.Keys.ToArray());

    /// <inheritdoc />
    public WindowsDevice? ReadDevice(string instanceId) => Answer(nameof(ReadDevice), () => Devices[instanceId]);

    /// <inheritdoc />
    public IReadOnlyList<WindowsEndpoint> ListEndpoints(out bool hasChanged)
    {
        hasChanged = HasLostEndpoint;
        return Answer(nameof(ListEndpoints), () => Endpoints);
    }

    /// <inheritdoc />
    public IReadOnlyList<WindowsDriverPackage> ListSoundPackages() => Answer(nameof(ListSoundPackages), () => Packages);

    /// <inheritdoc />
    public bool AreAudioServicesRunning() => Answer(nameof(AreAudioServicesRunning), () => AreServicesRunning);

    /// <inheritdoc />
    public bool IsRestartPending() => Answer(nameof(IsRestartPending), () => IsWaitingForRestart);

    /// <summary>Returns an answer, or throws the error that the test planned for the query.</summary>
    /// <param name="query">The name of the method.</param>
    /// <param name="answer">The answer.</param>
    /// <returns>The answer.</returns>
    private T Answer<T>(string query, Func<T> answer) => Errors.TryGetValue(query, out Exception? error) ? throw error : answer();
}
