using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Platform.Windows.Devices;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks the coordinator with a simulated Windows, a simulated helper and simulated default devices. No test shows the UAC dialog, starts a program, or changes a device of
/// this computer. The tests do not show how Windows or the setup of the manufacturer behaves.
/// </summary>
public sealed class VbCableManagerTests
{
    private static readonly VbCablePackageFile Package = new(@"C:\package.zip", "license");

    /// <summary>A disabled device and a disabled CABLE Input must be enabled with one click through the helper, and only an own inspection may confirm it.</summary>
    [Fact]
    public async Task DisabledDeviceIsEnabledWithOneClick()
    {
        Fixture fixture = await Fixture.CreateAsync(system => system.DisableDevice(isInputDisabled: true));
        List<VbCablePhase> phases = [];
        fixture.Manager.StatusChanged += () => phases.Add(fixture.Manager.Status.Phase);
        await fixture.Manager.EnableAsync();
        fixture.AssertEnd(VbCableActionOutcome.Succeeded, VbCableOperation.EnableDevice);
        Assert.Equal([VbCableHelperCommand.Enable], fixture.Helper.Commands);
        Assert.Equal([VbCablePhase.Checking, VbCablePhase.WaitingForPermission, VbCablePhase.Working, VbCablePhase.Verifying, VbCablePhase.Idle], phases);
        Assert.False(fixture.Manager.IsChanging);
        Assert.Equal(1, fixture.Gate.Blocks);
        Assert.False(fixture.Gate.IsBlocked);
        Assert.Single(fixture.Log.Find(LogEvents.VbCableOperationStarted));
        Assert.Single(fixture.Log.Find(LogEvents.VbCableOperationEnded));
    }

    /// <summary>CABLE Input must be enabled without the UAC dialog when Windows permits it, and with it otherwise, for the same click.</summary>
    /// <param name="isRefused">Whether Windows refuses the access.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PermissionIsOnlyRequestedWhenNeeded(bool isRefused)
    {
        Fixture fixture = await Fixture.CreateAsync(system => system.Disable(0, 1, 2));
        if (isRefused) (fixture.System.Result, fixture.System.HasEffect) = (unchecked((int)0x80070005), false);
        await fixture.Manager.EnableAsync();
        fixture.AssertEnd(VbCableActionOutcome.Succeeded, VbCableOperation.EnableEndpoints);
        Assert.Equal(isRefused ? 1 : 0, fixture.Helper.Commands.Count);
        Assert.Equal([WindowsEndpointState.Disabled, WindowsEndpointState.Disabled], fixture.System.Windows.Endpoints.Skip(1).Select(endpoint => endpoint.State));
    }

    /// <summary>A declined UAC dialog must change nothing, be no error, and be separate from the same number as an exit code of the setup.</summary>
    [Fact]
    public async Task DeclinedPermissionIsNoExitCode()
    {
        Fixture fixture = await Fixture.CreateAsync(Remove);
        fixture.Helper.Report = new(null, StartError: 1223);
        await fixture.Manager.InstallAsync(Package);
        fixture.AssertEnd(VbCableActionOutcome.Declined, VbCableOperation.Install);
        fixture.Helper.Report = new(new(VbCableHelperOutcome.SetupEnded, 1223));
        await fixture.Manager.InstallAsync(Package);
        fixture.AssertEnd(VbCableActionOutcome.Failed, VbCableOperation.Install);
    }

    /// <summary>Every answer of the helper without an effect must have its own outcome, and none may be a success.</summary>
    /// <param name="answer">The answer.</param>
    /// <param name="code">Its code.</param>
    /// <param name="expected">The outcome.</param>
    [Theory]
    [InlineData(VbCableHelperOutcome.SetupEnded, 0, VbCableActionOutcome.Failed)]
    [InlineData(VbCableHelperOutcome.SetupEnded, 3010, VbCableActionOutcome.Failed)]
    [InlineData(VbCableHelperOutcome.SetupNotStarted, 1223, VbCableActionOutcome.Failed)]
    [InlineData(VbCableHelperOutcome.PackageRejected, 2, VbCableActionOutcome.PackageRejected)]
    [InlineData(VbCableHelperOutcome.Unprotected, 0, VbCableActionOutcome.Unprotected)]
    [InlineData(VbCableHelperOutcome.Busy, 0, VbCableActionOutcome.Busy)]
    [InlineData(VbCableHelperOutcome.NotElevated, 0, VbCableActionOutcome.AccessDenied)]
    [InlineData(VbCableHelperOutcome.NotApplicable, 0, VbCableActionOutcome.Uncertain)]
    [InlineData(null, 0, VbCableActionOutcome.Uncertain)]
    public async Task AnswersWithoutAnEffectAreNoSuccess(VbCableHelperOutcome? answer, int code, VbCableActionOutcome expected)
    {
        Fixture fixture = await Fixture.CreateAsync(Remove);
        fixture.Helper.Report = new(answer is VbCableHelperOutcome outcome ? new(outcome, code) : null);
        await fixture.Manager.InstallAsync(Package);
        fixture.AssertEnd(expected, VbCableOperation.Install);
        Assert.Single(fixture.Helper.Commands);
        Assert.False(fixture.Gate.IsBlocked);
        Assert.Single(fixture.Log.Find(LogEvents.VbCableOperationFailed));
    }

    /// <summary>Errors of an activation must keep their meaning: a needed restart, a refused access and any other error.</summary>
    /// <param name="answer">The answer.</param>
    /// <param name="code">Its code.</param>
    /// <param name="expected">The outcome.</param>
    [Theory]
    [InlineData(VbCableHelperOutcome.RestartRequired, 0, VbCableActionOutcome.RestartRequired)]
    [InlineData(VbCableHelperOutcome.NativeError, 5, VbCableActionOutcome.AccessDenied)]
    [InlineData(VbCableHelperOutcome.NativeError, 31, VbCableActionOutcome.Failed)]
    [InlineData(VbCableHelperOutcome.Completed, 0, VbCableActionOutcome.Failed)]
    public async Task ErrorsOfAnActivationAreSeparate(VbCableHelperOutcome answer, int code, VbCableActionOutcome expected)
    {
        Fixture fixture = await Fixture.CreateAsync(system => system.DisableDevice(isInputDisabled: false));
        fixture.Helper.Report = new(new(answer, code));
        await fixture.Manager.EnableAsync();
        fixture.AssertEnd(expected, VbCableOperation.EnableDevice);
    }

    /// <summary>A missing or unprotected helper must be found before the UAC dialog.</summary>
    /// <param name="problem">The problem.</param>
    /// <param name="expected">The outcome.</param>
    [Theory]
    [InlineData(VbCableHelperProblem.Missing, VbCableActionOutcome.HelperMissing)]
    [InlineData(VbCableHelperProblem.Unprotected, VbCableActionOutcome.Unprotected)]
    public async Task UnusableHelperIsNeverStarted(VbCableHelperProblem problem, VbCableActionOutcome expected)
    {
        Fixture fixture = await Fixture.CreateAsync(system => system.DisableDevice(isInputDisabled: false));
        fixture.Helper.Problem = problem;
        await fixture.Manager.EnableAsync();
        fixture.AssertEnd(expected, VbCableOperation.EnableDevice);
        Assert.Empty(fixture.Helper.Commands);
    }

    /// <summary>Active processing or a waiting restoration must prevent the operation before anything is asked or changed.</summary>
    [Fact]
    public async Task ActiveProcessingPreventsAnOperation()
    {
        Fixture fixture = await Fixture.CreateAsync(system => system.DisableDevice(isInputDisabled: false));
        fixture.Gate.State = AudioProcessingState.Running;
        await fixture.Manager.EnableAsync();
        fixture.AssertEnd(VbCableActionOutcome.Blocked, VbCableOperation.EnableDevice);
        Assert.Empty(fixture.Helper.Commands);
        Assert.Null(fixture.Store.Read());
    }

    /// <summary>A VB-CABLE that somebody has repaired meanwhile must not be changed anymore, and a wish to install must never touch a present one.</summary>
    [Fact]
    public async Task WorkingCableIsNeverChanged()
    {
        Fixture fixture = await Fixture.CreateAsync(Remove);
        Restore(fixture.System);
        await fixture.Manager.InstallAsync(Package);
        fixture.AssertEnd(VbCableActionOutcome.NotNeeded, VbCableOperation.Install);
        await fixture.Manager.EnableAsync();
        Assert.Equal(VbCableActionOutcome.NotNeeded, fixture.Manager.Status.Outcome);
        Assert.Empty(fixture.Helper.Commands);
    }

    /// <summary>A state that is another question than the one the user has answered must not lead to a change.</summary>
    [Fact]
    public async Task ConsentBelongsToTheShownState()
    {
        Fixture fixture = await Fixture.CreateAsync(system => system.DisableDevice(isInputDisabled: false));
        Remove(fixture.System);
        await fixture.Manager.EnableAsync();
        Assert.Null(fixture.Manager.Status.Outcome);
        Assert.Equal(VbCableState.NotInstalled, fixture.Manager.Status.Diagnosis!.State);
        Assert.Empty(fixture.Helper.Commands);
    }

    /// <summary>
    /// An installation must return the default devices that the setup has moved, keep their record until the restart that the manufacturer asks for, and recommend this restart.
    /// </summary>
    [Fact]
    public async Task InstallationProtectsTheDefaultDevices()
    {
        Fixture fixture = await Fixture.CreateAsync(Remove);
        fixture.Helper.OnRun = () =>
        {
            Restore(fixture.System);
            foreach (AudioDefaultRole role in Enum.GetValues<AudioDefaultRole>()) if (role != AudioDefaultRole.PlaybackCommunications) fixture.Roles.Current[role] = "cable";
        };
        fixture.Helper.Report = new(new(VbCableHelperOutcome.SetupEnded));
        await fixture.Manager.InstallAsync(Package);
        fixture.AssertEnd(VbCableActionOutcome.Succeeded, VbCableOperation.Install);
        Assert.True(fixture.Manager.Status.IsRestartRecommended);
        Assert.DoesNotContain("cable", fixture.Roles.Current.Values);
        Assert.NotNull(fixture.Store.Read());
        Assert.True(fixture.Manager.IsCheckNeeded);
        Assert.Equal(5, Assert.Single(fixture.Log.Find(LogEvents.DefaultDevicesReturned)).Arguments[0]);

        await fixture.Manager.CheckAsync(isRequested: false); // The same run of Windows.
        Assert.NotNull(fixture.Store.Read());
        fixture.Uptime = TimeSpan.Zero;
        fixture.Manager.Dismiss();
        await fixture.Manager.CheckAsync(isRequested: false); // After the restart nothing has moved.
        Assert.Null(fixture.Store.Read());
        Assert.False(fixture.Manager.IsCheckNeeded);
    }

    /// <summary>Devices that move only after the restart must be reported with a button, never changed without the user, and returned by one click.</summary>
    [Fact]
    public async Task DevicesMovedAfterTheRestartAreOffered()
    {
        Fixture fixture = await Fixture.CreateAsync(Remove);
        fixture.Helper.OnRun = () => Restore(fixture.System);
        fixture.Helper.Report = new(new(VbCableHelperOutcome.SetupEnded));
        await fixture.Manager.InstallAsync(Package);
        fixture.Uptime = TimeSpan.Zero;
        fixture.Roles.Current[AudioDefaultRole.RecordingConsole] = "cable";
        await fixture.Manager.CheckAsync(isRequested: false);
        Assert.Equal([AudioDefaultRole.RecordingConsole], fixture.Manager.Status.MovedRoles);
        Assert.Equal(0, fixture.Roles.Changes);

        await fixture.Manager.RestoreAudioAsync();
        Assert.Empty(fixture.Manager.Status.MovedRoles);
        Assert.Equal("microphone", fixture.Roles.Current[AudioDefaultRole.RecordingConsole]);
        Assert.Null(fixture.Store.Read());
    }

    /// <summary>A user who closes the message about moved devices has decided to keep them, so it must not return.</summary>
    [Fact]
    public async Task DismissedDevicesAreKept()
    {
        Fixture fixture = await Fixture.CreateAsync(Remove);
        fixture.Helper.OnRun = () => { Restore(fixture.System); fixture.Roles.Current[AudioDefaultRole.PlaybackConsole] = "cable"; fixture.Roles.Missing.Add("speakers"); };
        fixture.Helper.Report = new(new(VbCableHelperOutcome.SetupEnded));
        await fixture.Manager.InstallAsync(Package);
        Assert.Equal([AudioDefaultRole.PlaybackConsole], fixture.Manager.Status.MovedRoles);
        fixture.Manager.Dismiss();
        await fixture.Manager.CheckAsync(isRequested: true);
        Assert.Empty(fixture.Manager.Status.MovedRoles);
        Assert.Equal("cable", fixture.Roles.Current[AudioDefaultRole.PlaybackConsole]);
    }

    /// <summary>The virtual device is the default output during processing. That must never look like a device moved by an operation.</summary>
    [Fact]
    public async Task ProcessingIsNoMovedDevice()
    {
        Fixture fixture = await Fixture.CreateAsync(Remove);
        fixture.Helper.OnRun = () => Restore(fixture.System);
        fixture.Helper.Report = new(new(VbCableHelperOutcome.SetupEnded));
        await fixture.Manager.InstallAsync(Package);
        fixture.Gate.State = AudioProcessingState.Running;
        fixture.Roles.Current[AudioDefaultRole.PlaybackConsole] = "cable";
        await fixture.Manager.CheckAsync(isRequested: false);
        Assert.Empty(fixture.Manager.Status.MovedRoles);
    }

    /// <summary>A setup that does not end must keep processing off and refuse a second operation until it has ended, without being interrupted.</summary>
    [Fact]
    public async Task UnfinishedSetupKeepsProcessingOff()
    {
        Fixture fixture = await Fixture.CreateAsync(Remove);
        fixture.Helper.Report = new(new(VbCableHelperOutcome.SetupRunning));
        fixture.Helper.IsRunning = true;
        await fixture.Manager.InstallAsync(Package);
        fixture.AssertEnd(VbCableActionOutcome.StillRunning, VbCableOperation.Install);
        Assert.True(fixture.Manager.IsChanging && fixture.Gate.IsBlocked);

        await fixture.Manager.InstallAsync(Package);
        Assert.Equal(VbCableActionOutcome.Blocked, fixture.Manager.Status.Outcome);
        Assert.Single(fixture.Helper.Commands);

        fixture.Helper.IsRunning = false;
        Restore(fixture.System);
        await fixture.Manager.CheckAsync(isRequested: false);
        Assert.Equal((false, false, null), (fixture.Manager.IsChanging, fixture.Gate.IsBlocked, fixture.Manager.Status.Outcome));
        Assert.Equal(VbCableState.Usable, fixture.Manager.Status.Diagnosis!.State);
    }

    /// <summary>Repeated clicks must lead to one UAC dialog and one operation.</summary>
    [Fact]
    public async Task RepeatedClicksAreOneOperation()
    {
        Fixture fixture = await Fixture.CreateAsync(system => system.DisableDevice(isInputDisabled: false));
        fixture.Helper.Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task first = fixture.Manager.EnableAsync();
        await VbCableDeviceActivationTests.ActivationClock.WaitAsync(() => fixture.Helper.Commands.Count == 1);
        await Task.WhenAll(fixture.Manager.EnableAsync(), fixture.Manager.InstallAsync(Package), fixture.Manager.CheckAsync(isRequested: true), fixture.Manager.RestoreAudioAsync());
        fixture.Manager.Dismiss();
        Assert.Equal(VbCablePhase.Working, fixture.Manager.Status.Phase);
        fixture.Helper.Answer.SetResult();
        await first;
        fixture.AssertEnd(VbCableActionOutcome.Succeeded, VbCableOperation.EnableDevice);
        Assert.Single(fixture.Helper.Commands);
    }

    /// <summary>A record that cannot be written must not prevent the operation and its protection in the same run.</summary>
    [Fact]
    public async Task UnwritableRecordStillProtects()
    {
        Fixture fixture = await Fixture.CreateAsync(system => system.DisableDevice(isInputDisabled: false));
        fixture.Store.Error = new IOException();
        fixture.Helper.OnRun = () => fixture.Roles.Current[AudioDefaultRole.PlaybackConsole] = "cable";
        await fixture.Manager.EnableAsync();
        fixture.AssertEnd(VbCableActionOutcome.Succeeded, VbCableOperation.EnableDevice);
        Assert.Equal("speakers", fixture.Roles.Current[AudioDefaultRole.PlaybackConsole]);
        Assert.NotEmpty(fixture.Log.Find(LogEvents.OperationFailed));
    }

    /// <summary>Removes the simulated VB-CABLE completely.</summary>
    /// <param name="system">The system.</param>
    private static void Remove(VbCableInputActivationTests.Fixture system)
    {
        system.Windows.Devices.Clear();
        system.Windows.Endpoints.Clear();
        system.Windows.Packages.Clear();
    }

    /// <summary>Lets a working VB-CABLE appear.</summary>
    /// <param name="system">The system.</param>
    private static void Restore(VbCableInputActivationTests.Fixture system)
    {
        system.Windows.Devices[SimulatedWindows.Cable] = SimulatedWindows.Device();
        system.Windows.Endpoints.AddRange(SimulatedWindows.EndpointsOf(SimulatedWindows.Cable));
        system.Windows.Packages.Add(new(SimulatedWindows.CableId, new(3, 5, 2, 0)));
    }

    /// <summary>The coordinator with everything around it.</summary>
    private sealed class Fixture
    {
        /// <summary>Connects the parts.</summary>
        private Fixture()
        {
            var clock = new VbCableDeviceActivationTests.ActivationClock();
            var inspector = new X64Inspector(System.Windows);
            Helper = new(System);
            Manager = new(inspector, new(new(inspector, clock), Log), System.Input, Helper, new(Roles, clock), Store, Gate, () => Uptime, clock, Log);
        }

        public VbCableInputActivationTests.Fixture System { get; } = new();
        public Helper Helper { get; }
        public VbCableRoleProtectionTests.Roles Roles { get; } = new();
        public RoleStore Store { get; } = new();
        public Gate Gate { get; } = new();
        public MemoryDiagnosticLog Log { get; } = new();
        public TimeSpan Uptime { get; set; } = TimeSpan.FromHours(1);
        public VbCableManager Manager { get; }

        /// <summary>Creates the coordinator and lets it show the state to the user.</summary>
        /// <param name="prepare">Changes the system before.</param>
        /// <returns>The fixture.</returns>
        public static async Task<Fixture> CreateAsync(Action<VbCableInputActivationTests.Fixture> prepare)
        {
            var fixture = new Fixture();
            prepare(fixture.System);
            await fixture.Manager.CheckAsync(isRequested: false);
            return fixture;
        }

        /// <summary>Checks the final status.</summary>
        /// <param name="outcome">The outcome.</param>
        /// <param name="operation">The operation.</param>
        public void AssertEnd(VbCableActionOutcome outcome, VbCableOperation operation) => Assert.Equal((VbCablePhase.Idle, outcome, operation), (Manager.Status.Phase, Manager.Status.Outcome, Manager.Status.Operation));
    }

    /// <summary>Inspects the simulated system as a computer with x64, whatever runs the tests.</summary>
    /// <param name="windows">The system.</param>
    private sealed class X64Inspector(SimulatedWindows windows) : IVbCableInspector
    {
        /// <inheritdoc />
        public VbCableInventory Inspect(CancellationToken cancellationToken) => new WindowsVbCableInspector(windows).Inspect(cancellationToken) with { Architecture = global::System.Runtime.InteropServices.Architecture.X64 };
    }

    /// <summary>A helper that runs the real sequence in the simulated system, or only answers.</summary>
    /// <param name="system">The system.</param>
    private sealed class Helper(VbCableInputActivationTests.Fixture system) : IVbCableHelper
    {
        public List<VbCableHelperCommand> Commands { get; } = [];
        public VbCableHelperReport? Report { get; set; }
        public VbCableHelperProblem? Problem { get; set; }
        public Action? OnRun { get; set; }
        public TaskCompletionSource? Answer { get; set; }
        public bool IsRunning { get; set; }

        /// <inheritdoc />
        public VbCableHelperProblem? FindProblem() => Problem;

        /// <inheritdoc />
        public bool IsOperationRunning() => IsRunning;

        /// <inheritdoc />
        public async Task<VbCableHelperReport> RunAsync(VbCableHelperRequest request, Action onStarted)
        {
            Commands.Add(request.Command);
            onStarted();
            OnRun?.Invoke();
            if (Answer is not null) await Answer.Task;
            if (Report is not null) return Report;
            (system.Result, system.HasEffect) = (0, true);
            var idle = new VbCableConditions(new(AudioProcessingState.Off), ApplicationProcessingStatus.Empty, IsRecoveryChecked: true, IsOperationRunning: false);
            return new(VbCableHelperResult.FromActivation(await system.Sequence.EnableAsync(new(VbCableConsentScope.Activation, VbCableAnswer.Accepted, VbCableState.DeviceDisabled), () => idle)));
        }
    }

    /// <summary>The processing of the application.</summary>
    private sealed class Gate : IProcessingMaintenance
    {
        public AudioProcessingState State { get; set; } = AudioProcessingState.Off;
        public int Blocks { get; private set; }
        public bool IsBlocked { get; private set; }

        /// <inheritdoc />
        public VbCableConditions Conditions => new(new(State), ApplicationProcessingStatus.Empty, IsRecoveryChecked: true, IsOperationRunning: false);

        /// <inheritdoc />
        public Task<IDisposable?> TryBlockAsync()
        {
            if (IsBlocked || State != AudioProcessingState.Off) return Task.FromResult<IDisposable?>(null);
            Blocks++;
            IsBlocked = true;
            return Task.FromResult<IDisposable?>(new Release(() => IsBlocked = false));
        }

        /// <summary>Ends the block.</summary>
        /// <param name="action">The end.</param>
        private sealed class Release(Action action) : IDisposable
        {
            /// <inheritdoc />
            public void Dispose() => action();
        }
    }

    /// <summary>A store in memory.</summary>
    internal sealed class RoleStore : IVbCableRoleStore
    {
        private string? _content;
        public Exception? Error { get; set; }

        /// <inheritdoc />
        public string? Read() => _content;

        /// <inheritdoc />
        public void Write(string content) => _content = Error is null ? content : throw Error;

        /// <inheritdoc />
        public void Clear() => _content = null;
    }
}
