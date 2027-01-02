using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Platform.Windows.Devices;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks the activation of a disabled VB-CABLE device with the production rules, a simulated Windows and a simulated call. No test reads or changes a device of this computer,
/// and none asks for higher rights.
/// </summary>
public sealed class VbCableDeviceActivationTests
{
    private const uint AccessDenied = 0x33; // CR_ACCESS_DENIED.
    private const uint Failure = 0x13; // CR_FAILURE.
    private const uint NeedsRestart = 0x22; // CR_NEED_RESTART.
    private const uint NoSuchDevice = 0x0D; // CR_NO_SUCH_DEVNODE.
    private const int Disabled = 22;
    private const string Cable = SimulatedWindows.Cable;

    private static readonly VbCableConditions Idle = new(new(AudioProcessingState.Off), ApplicationProcessingStatus.Empty, IsRecoveryChecked: true, IsOperationRunning: false);
    private static readonly VbCableConsent Click = new(VbCableConsentScope.Activation, VbCableAnswer.Accepted, VbCableState.DeviceDisabled);

    /// <summary>The only disabled device must be enabled with one call, and only the inspection afterwards may confirm it.</summary>
    [Fact]
    public async Task DisabledDeviceIsEnabledAndVerified()
    {
        var fixture = new Fixture();
        VbCableActivationResult result = await fixture.EnableAsync();
        Assert.Equal((VbCableActivationStatus.Ready, VbCableOutcome.Confirmed, VbCableRecommendation.Preserve), (result.Status, result.Result.Outcome, result.Result.Recommendation));
        Assert.Equal((VbCableState.DeviceDisabled, VbCableState.Usable), (result.Result.Attempt.Before!.State, result.Result.Attempt.After!.State));
        Assert.Equal([$"locate {Cable}", "conditions", "enable"], fixture.Steps);
    }

    /// <summary>Optional endpoints must not influence the success and must not be enabled, and a disabled CABLE Input must continue the same click without a new question.</summary>
    /// <param name="index">0 for CABLE Input, 1 for CABLE In 16ch, 2 for CABLE Output.</param>
    /// <param name="expected">The expected status.</param>
    [Theory]
    [InlineData(0, VbCableActivationStatus.InputDisabled)]
    [InlineData(1, VbCableActivationStatus.Ready)]
    [InlineData(2, VbCableActivationStatus.Ready)]
    public async Task DisabledEndpointsAreReported(int index, VbCableActivationStatus expected)
    {
        var fixture = new Fixture();
        fixture.OnEnable = () => { fixture.Start(); fixture.Windows.Endpoints[index] = fixture.Windows.Endpoints[index] with { State = WindowsEndpointState.Disabled }; };
        VbCableActivationResult result = await fixture.EnableAsync();
        Assert.Equal(expected, result.Status);
        Assert.Equal(1, fixture.Calls);
        Assert.Equal(WindowsEndpointState.Disabled, fixture.Windows.Endpoints[index].State);

        VbCableDecision next = VbCableDecisionPolicy.Decide(result.Result.Attempt.After!, Idle, Click);
        if (index == 0) Assert.Equal((VbCableOperation.EnableEndpoints, VbCableAuthorization.Authorized), (next.Operation, next.Authorization));
        else Assert.Equal(VbCableRecommendation.Preserve, next.Recommendation);
    }

    /// <summary>
    /// Every system without exactly one proven and disabled VB-CABLE must never reach the call: a working or missing device, several ones, other hardware, also from the same
    /// manufacturer, and an unknown or another provider. The name of a device is not even available to the rules.
    /// </summary>
    /// <param name="system">The system.</param>
    /// <param name="expected">The expected status.</param>
    [Theory]
    [InlineData("working", VbCableActivationStatus.AlreadyEnabled)]
    [InlineData("input disabled", VbCableActivationStatus.AlreadyEnabled)]
    [InlineData("nothing", VbCableActivationStatus.DeviceMissing)]
    [InlineData("package only", VbCableActivationStatus.DeviceMissing)]
    [InlineData("removed", VbCableActivationStatus.DeviceMissing)]
    [InlineData("several", VbCableActivationStatus.AmbiguousIdentity)]
    [InlineData("similar hardware", VbCableActivationStatus.DeviceMissing)]
    [InlineData("sound card", VbCableActivationStatus.DeviceMissing)]
    [InlineData("unknown provider", VbCableActivationStatus.AmbiguousIdentity)]
    [InlineData("other provider", VbCableActivationStatus.AmbiguousIdentity)]
    [InlineData("device problem", VbCableActivationStatus.NotPossible)]
    [InlineData("restart", VbCableActivationStatus.RestartRequired)]
    [InlineData("unreadable", VbCableActivationStatus.NotPossible)]
    [InlineData("changing", VbCableActivationStatus.NotPossible)]
    public async Task OtherSystemsNeverReachTheCall(string system, VbCableActivationStatus expected)
    {
        var fixture = new Fixture();
        SimulatedWindows windows = fixture.Windows;
        switch (system)
        {
            case "working": fixture.Start(); break;
            case "input disabled": fixture.Start(); windows.Endpoints[0] = windows.Endpoints[0] with { State = WindowsEndpointState.Disabled }; break;
            case "nothing": windows.Devices.Clear(); windows.Packages.Clear(); break;
            case "package only": windows.Devices.Clear(); break;
            case "removed": windows.Devices[Cable] = SimulatedWindows.Device(isPresent: false, problem: Disabled); break;
            case "several": windows.Devices[@"ROOT\MEDIA\0002"] = SimulatedWindows.Device(problem: Disabled); break;
            case "similar hardware": windows.Devices[Cable] = SimulatedWindows.Device("VBAudioVACWDM_A", problem: Disabled); break;
            case "sound card": windows.Devices[Cable] = SimulatedWindows.Device(@"HDAUDIO\FUNC_01", problem: Disabled, provider: "Another company"); break;
            case "unknown provider": windows.Devices[Cable] = SimulatedWindows.Device(problem: Disabled, provider: null); break;
            case "other provider": windows.Devices[Cable] = SimulatedWindows.Device(problem: Disabled, provider: "VB-Audio Software Ltd"); break;
            case "device problem": windows.Devices[Cable] = SimulatedWindows.Device(problem: 10); break;
            case "restart": windows.Devices[Cable] = SimulatedWindows.Device(problem: 14); break;
            case "unreadable": windows.Fail(nameof(IWindowsDeviceSource.ListSoundDevices), 5); break;
            case "changing": windows.HasLostEndpoint = true; break;
        }

        VbCableActivationResult result = await fixture.EnableAsync();
        Assert.Equal((expected, VbCableOutcome.NotExecuted, 0), (result.Status, result.Result.Outcome, fixture.Calls));
        Assert.NotNull(result.Decision);
    }

    /// <summary>A device that changed between the inspection and the call must be noticed by the last check, so that an old instance ID never enables something else.</summary>
    /// <param name="change">The change after the handle was opened.</param>
    /// <param name="expected">The expected status.</param>
    [Theory]
    [InlineData("enabled", VbCableActivationStatus.AlreadyEnabled)]
    [InlineData("gone", VbCableActivationStatus.DeviceMissing)]
    [InlineData("not present", VbCableActivationStatus.DeviceMissing)]
    [InlineData("other hardware", VbCableActivationStatus.DeviceChanged)]
    [InlineData("other provider", VbCableActivationStatus.DeviceChanged)]
    [InlineData("unknown provider", VbCableActivationStatus.DeviceChanged)]
    [InlineData("other problem", VbCableActivationStatus.DeviceChanged)]
    [InlineData("unreadable", VbCableActivationStatus.NotPossible)]
    [InlineData("access refused", VbCableActivationStatus.NotPossible)]
    public async Task ChangesBeforeTheCallPreventIt(string change, VbCableActivationStatus expected)
    {
        var fixture = new Fixture();
        fixture.OnLocate = () =>
        {
            if (change == "unreadable") fixture.Windows.Fail(nameof(IWindowsDeviceSource.ReadDevice), 13);
            else if (change == "access refused") fixture.Windows.Errors[nameof(IWindowsDeviceSource.ReadDevice)] = new UnauthorizedAccessException();
            else fixture.Windows.Devices[Cable] = change switch
            {
                "enabled" => SimulatedWindows.Device(),
                "gone" => null,
                "not present" => SimulatedWindows.Device(isPresent: false, problem: Disabled),
                "other hardware" => SimulatedWindows.Device("Another", problem: Disabled),
                "other provider" => SimulatedWindows.Device(problem: Disabled, provider: "Another company"),
                "unknown provider" => SimulatedWindows.Device(problem: Disabled, provider: null),
                _ => SimulatedWindows.Device(problem: 10),
            };
            return 0;
        };
        VbCableActivationResult result = await fixture.EnableAsync();
        Assert.Equal((expected, VbCableOutcome.NotExecuted, 0), (result.Status, result.Result.Outcome, fixture.Calls));
    }

    /// <summary>An instance ID that Windows does not know any more must end the attempt, and another error of this query must stay readable.</summary>
    [Fact]
    public async Task StaleInstanceIsNotUsed()
    {
        var fixture = new Fixture { OnLocate = () => NoSuchDevice };
        Assert.Equal(VbCableActivationStatus.DeviceMissing, (await fixture.EnableAsync()).Status);
        fixture.OnLocate = () => Failure;
        VbCableActivationResult result = await fixture.EnableAsync();
        Assert.Equal((VbCableActivationStatus.NotPossible, (int)Failure, 31, 0), (result.Status, result.Report!.NativeResult, result.Report.NativeError, fixture.Calls));
    }

    /// <summary>Only an acceptance of the activation may reach the call. A missing, refused or foreign answer must be told apart by the existing authorization.</summary>
    [Fact]
    public async Task OnlyTheClickReachesTheCall()
    {
        (VbCableConsent? Consent, VbCableAuthorization Expected)[] cases =
        [
            (null, VbCableAuthorization.ConsentRequired), (Click with { Answer = VbCableAnswer.NotAsked }, VbCableAuthorization.ConsentRequired), (Click with { Answer = (VbCableAnswer)99 }, VbCableAuthorization.ConsentRequired),
            (Click with { Answer = VbCableAnswer.Declined }, VbCableAuthorization.Declined), (Click with { Answer = VbCableAnswer.Cancelled }, VbCableAuthorization.Cancelled),
            (Click with { Scope = VbCableConsentScope.Installation }, VbCableAuthorization.ConsentRequired), (Click with { State = VbCableState.NotInstalled }, VbCableAuthorization.ConsentOutdated),
        ];
        var fixture = new Fixture();
        foreach ((VbCableConsent? consent, VbCableAuthorization expected) in cases)
        {
            VbCableActivationResult result = await fixture.Activation.EnableAsync(consent, () => Idle);
            Assert.Equal((VbCableActivationStatus.NotAuthorized, expected), (result.Status, result.Decision!.Authorization));
        }

        Assert.Equal(0, fixture.Calls);
    }

    /// <summary>Every unfinished state of the application must prevent the call, and a working device must be kept in all of them without a complaint.</summary>
    [Fact]
    public async Task UnfinishedAudioWorkPreventsTheCall()
    {
        PendingApplicationRestoration application = new(null!, "Player", ApplicationRestorationObstacle.NotRunning, DateTimeOffset.UnixEpoch, [], []);
        VbCableConditions[] busy =
        [
            .. Enum.GetValues<AudioProcessingState>().Where(state => state != AudioProcessingState.Off).Select(state => Idle with { Processing = new(state) }),
            Idle with { Processing = new(AudioProcessingState.Off, Restoration: new PendingRestoration(["Speakers"])) }, Idle with { Applications = new([], [], [application], HasLostRecovery: false) },
            Idle with { IsRecoveryChecked = false }, Idle with { IsOperationRunning = true },
        ];
        var fixture = new Fixture();
        foreach (VbCableConditions conditions in busy)
        {
            fixture.Conditions = conditions;
            VbCableActivationResult result = await fixture.EnableAsync();
            Assert.Equal((VbCableActivationStatus.NotAuthorized, VbCableAuthorization.Blocked), (result.Status, result.Decision!.Authorization));
        }

        fixture.Start();
        Assert.Equal(VbCableActivationStatus.AlreadyEnabled, (await fixture.EnableAsync()).Status);
        Assert.Equal(0, fixture.Calls);
    }

    /// <summary>The situation must be read after the slow inspection, so processing that started meanwhile still prevents the call.</summary>
    [Fact]
    public async Task ConditionsAreReadDirectlyBeforeTheCall()
    {
        var fixture = new Fixture();
        fixture.OnLocate = () => { fixture.Conditions = Idle with { Processing = new(AudioProcessingState.Starting) }; return 0; };
        Assert.Equal((VbCableActivationStatus.NotAuthorized, 0), ((await fixture.EnableAsync()).Status, fixture.Calls));
    }

    /// <summary>Repeated clicks must cause one call: a second attempt during the first one reads nothing, and a later one finds the enabled device.</summary>
    [Fact]
    public async Task RepeatedClicksCauseOneCall()
    {
        using var end = new ManualResetEventSlim();
        var fixture = new Fixture();
        fixture.OnEnable = () => { end.Wait(AudioProcessingFixture.Timeout); fixture.Start(); };
        Task<VbCableActivationResult> first = fixture.EnableAsync();
        await fixture.WaitForCallAsync();
        for (int i = 0; i < 3; i++) Assert.Equal(VbCableActivationStatus.AlreadyRunning, (await fixture.EnableAsync()).Status);
        end.Set();
        Assert.Equal(VbCableActivationStatus.Ready, (await first).Status);
        Assert.Equal(VbCableActivationStatus.AlreadyEnabled, (await fixture.EnableAsync()).Status);
        Assert.Equal(1, fixture.Calls);
    }

    /// <summary>Endpoints that appear later must be waited for, without a second call and without using the whole time.</summary>
    [Fact]
    public async Task DelayedEndpointsAreAwaited()
    {
        var fixture = new Fixture();
        fixture.OnEnable = () => fixture.Windows.Devices[Cable] = SimulatedWindows.Device();
        fixture.Clock.OnPause = count => { if (count == 4) fixture.Start(); };
        VbCableActivationResult result = await fixture.EnableAsync();
        Assert.Equal((VbCableActivationStatus.Ready, 1, 4), (result.Status, fixture.Calls, fixture.Clock.Pauses));
    }

    /// <summary>An enabled device whose endpoints do not appear must be reported as unfinished after the limit, not as failed and not as ready.</summary>
    [Fact]
    public async Task MissingEndpointsStayUnfinished()
    {
        var fixture = new Fixture();
        fixture.OnEnable = () => fixture.Windows.Devices[Cable] = SimulatedWindows.Device();
        VbCableActivationResult result = await fixture.EnableAsync();
        Assert.Equal((VbCableActivationStatus.Initializing, VbCableOutcome.Undetermined, VbCableRecommendation.InspectAgain, 1), (result.Status, result.Result.Outcome, result.Result.Recommendation, fixture.Calls));
        Assert.Equal(VbCableDeviceActivation.ObservationLimit / VbCableDeviceActivation.ObservationInterval, fixture.Clock.Pauses);
    }

    /// <summary>A success of Windows without an effect must not be a success, and the next step must be the manual way and never an installation.</summary>
    [Fact]
    public async Task NativeSuccessWithoutEffectIsNoSuccess()
    {
        var fixture = new Fixture { OnEnable = () => { } };
        VbCableActivationResult result = await fixture.EnableAsync();
        Assert.Equal((VbCableActivationStatus.NotReady, VbCableOutcome.Failed, VbCableRecommendation.EnableManually, 1), (result.Status, result.Result.Outcome, result.Result.Recommendation, fixture.Calls));
    }

    /// <summary>Errors of Windows must keep both codes and be told apart. They must not be repeated, and a second look is enough.</summary>
    /// <param name="native">The result of the Configuration Manager.</param>
    /// <param name="error">The Win32 error.</param>
    /// <param name="expected">The expected status.</param>
    [Theory]
    [InlineData(AccessDenied, 5, VbCableActivationStatus.ElevationRequired)]
    [InlineData(Failure, 31, VbCableActivationStatus.NativeError)]
    [InlineData(0x99u, 31, VbCableActivationStatus.NativeError)]
    [InlineData(NeedsRestart, 3010, VbCableActivationStatus.RestartRequired)]
    public async Task NativeErrorsAreDistinguished(uint native, int error, VbCableActivationStatus expected)
    {
        var fixture = new Fixture { OnEnable = () => { }, Result = native };
        VbCableActivationResult result = await fixture.EnableAsync();
        Assert.Equal((expected, error, (int)native), (result.Status, result.Result.Attempt.NativeError, result.Report!.NativeResult));
        Assert.Equal((1, 1), (fixture.Calls, fixture.Clock.Pauses));
        Assert.Contains(VbCableDoubt.NativeErrorReported, result.Result.Doubts);
    }

    /// <summary>An error of Windows together with a working device must stay a visible contradiction, neither a clean success nor a failure.</summary>
    [Fact]
    public async Task ErrorWithAWorkingDeviceStaysVisible()
    {
        var fixture = new Fixture { Result = Failure };
        VbCableActivationResult result = await fixture.EnableAsync();
        Assert.Equal((VbCableActivationStatus.ReadyUnconfirmed, VbCableOutcome.Unconfirmed), (result.Status, result.Result.Outcome));
        Assert.Equal([VbCableDoubt.NativeErrorReported], result.Result.Doubts);
    }

    /// <summary>What happens to the device during the call must come from the inspection afterwards: it disappeared, became ambiguous, needs a restart or cannot be inspected.</summary>
    /// <param name="change">The change.</param>
    /// <param name="native">The result of the call.</param>
    /// <param name="expected">The expected status.</param>
    [Theory]
    [InlineData("gone", 0u, VbCableActivationStatus.DeviceMissing)]
    [InlineData("gone", NoSuchDevice, VbCableActivationStatus.DeviceMissing)]
    [InlineData("other provider", 0u, VbCableActivationStatus.AmbiguousIdentity)]
    [InlineData("second device", 0u, VbCableActivationStatus.AmbiguousIdentity)]
    [InlineData("restart", 0u, VbCableActivationStatus.RestartRequired)]
    [InlineData("device problem", 0u, VbCableActivationStatus.NotReady)]
    [InlineData("unreadable", 0u, VbCableActivationStatus.NotVerified)]
    [InlineData("unreadable", AccessDenied, VbCableActivationStatus.ElevationRequired)]
    public async Task ChangesDuringTheCallAreReported(string change, uint native, VbCableActivationStatus expected)
    {
        var fixture = new Fixture { Result = native };
        fixture.OnEnable = () =>
        {
            switch (change)
            {
                case "gone": fixture.Windows.Devices.Clear(); break;
                case "other provider": fixture.Windows.Devices[Cable] = SimulatedWindows.Device(provider: "Another company"); break;
                case "second device": fixture.Windows.Devices[@"ROOT\MEDIA\0002"] = SimulatedWindows.Device(); break;
                case "restart": fixture.Windows.Devices[Cable] = SimulatedWindows.Device(isRestartRequired: true); break;
                case "device problem": fixture.Windows.Devices[Cable] = SimulatedWindows.Device(problem: 10); break;
                default: fixture.Windows.Fail(nameof(IWindowsDeviceSource.ListSoundDevices), 13); break;
            }
        };
        VbCableActivationResult result = await fixture.EnableAsync();
        Assert.Equal((expected, 1), (result.Status, fixture.Calls));
    }

    /// <summary>A cancellation before the call must prevent it for good, also when the search continues to run and ends later.</summary>
    [Fact]
    public async Task CancellationBeforeTheCallPreventsIt()
    {
        using var end = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        var fixture = new Fixture();
        fixture.OnLocate = () => { end.Wait(AudioProcessingFixture.Timeout); return 0; };
        Task<VbCableActivationResult> attempt = fixture.EnableAsync(cancellation.Token);
        await fixture.WaitForStepAsync($"locate {Cable}");
        cancellation.Cancel();
        VbCableActivationResult result = await attempt;
        Assert.Equal((VbCableActivationStatus.Cancelled, VbCableOutcome.Cancelled), (result.Status, result.Result.Outcome));
        Assert.Equal(VbCableActivationStatus.AlreadyRunning, (await fixture.EnableAsync()).Status);
        end.Set();
        await fixture.WaitUntilFreeAsync(cancellation.Token);
        Assert.Equal(0, fixture.Calls);
    }

    /// <summary>
    /// A cancellation during the call must never claim that nothing happened. The end of the call is awaited and inspected once: a working device is reported with the doubt, an
    /// unfinished one as inconclusive.
    /// </summary>
    /// <param name="isReady">Whether the device works after the call.</param>
    /// <param name="expected">The expected status.</param>
    [Theory]
    [InlineData(true, VbCableActivationStatus.ReadyUnconfirmed)]
    [InlineData(false, VbCableActivationStatus.Inconclusive)]
    public async Task CancellationAfterTheCallIsInconclusive(bool isReady, VbCableActivationStatus expected)
    {
        using var cancellation = new CancellationTokenSource();
        var fixture = new Fixture();
        fixture.OnEnable = () => { cancellation.Cancel(); if (isReady) fixture.Start(); };
        VbCableActivationResult result = await fixture.EnableAsync(cancellation.Token);
        Assert.Equal((expected, 1), (result.Status, fixture.Calls));
        Assert.True(result.Result.Attempt is { WasStarted: true, HasEnded: true, After: not null });
        Assert.Contains(VbCableDoubt.CancelledAfterStart, result.Result.Doubts);
    }

    /// <summary>A call that does not return must end the wait without a statement about the device, and no second call may start before the first one really ended.</summary>
    [Fact]
    public async Task HangingCallIsInconclusive()
    {
        using var end = new ManualResetEventSlim();
        var fixture = new Fixture();
        fixture.OnEnable = () => end.Wait(AudioProcessingFixture.Timeout);
        Task<VbCableActivationResult> attempt = fixture.EnableAsync();
        await fixture.WaitForCallAsync();
        fixture.Clock.Fire(VbCableDeviceActivation.CallLimit);
        VbCableActivationResult result = await attempt;
        Assert.Equal((VbCableActivationStatus.Inconclusive, VbCableOutcome.Undetermined, true), (result.Status, result.Result.Outcome, result.Result.Attempt.HasTimedOut));
        Assert.Equal(VbCableActivationStatus.AlreadyRunning, (await fixture.EnableAsync()).Status);
        end.Set();
        await fixture.WaitUntilFreeAsync(new(canceled: true));
        Assert.Equal(1, fixture.Calls);
    }

    /// <summary>A search that hangs must end without a change, and its late end must not call the system.</summary>
    [Fact]
    public async Task HangingSearchNeverCallsLater()
    {
        using var end = new ManualResetEventSlim();
        var fixture = new Fixture();
        fixture.OnLocate = () => { end.Wait(AudioProcessingFixture.Timeout); return 0; };
        Task<VbCableActivationResult> attempt = fixture.EnableAsync();
        await fixture.WaitForStepAsync($"locate {Cable}");
        fixture.Clock.Fire(VbCableDeviceActivation.CallLimit);
        VbCableActivationResult result = await attempt;
        Assert.Equal((VbCableActivationStatus.NotPossible, VbCableOutcome.NotExecuted), (result.Status, result.Result.Outcome));
        end.Set();
        await fixture.WaitUntilFreeAsync(new(canceled: true));
        Assert.Equal(0, fixture.Calls);
    }

    /// <summary>An inspection that hangs after the call must leave the result unverified.</summary>
    [Fact]
    public async Task HangingVerificationIsNotVerified()
    {
        using var end = new ManualResetEventSlim();
        var fixture = new Fixture();
        var activation = new VbCableDeviceActivation(fixture.Enabler, new SimulatedCable { Hang = end }, fixture.Clock);
        Task<VbCableActivationResult> attempt = activation.EnableAsync(Click, () => Idle);
        await fixture.Clock.WaitForAsync(VbCableDiagnostics.DefaultTimeout);
        while (!attempt.IsCompleted) { fixture.Clock.Fire(VbCableDiagnostics.DefaultTimeout); await Task.Delay(1); }
        Assert.Equal((VbCableActivationStatus.NotVerified, VbCableOutcome.Undetermined), ((await attempt).Status, (await attempt).Result.Outcome));
        end.Set();
    }

    /// <summary>
    /// A later helper with administrator rights must fit the same contract: a declined UAC dialog is a cancellation, a refused start needs rights, and a lost answer after the
    /// permission is inconclusive. An error before the permission changed nothing.
    /// </summary>
    [Fact]
    public async Task OtherImplementationsFitTheContract()
    {
        VbCableEnableReport found = new(CableStates.DeviceDisabled, VbCableTarget.Confirmed);
        Assert.Equal(VbCableActivationStatus.Cancelled, (await RunAsync(may => { may(found.Diagnosis); return found with { NativeError = VbCableAttempt.CancelledError }; })).Status);
        Assert.Equal(VbCableActivationStatus.ElevationRequired, (await RunAsync(may => { may(found.Diagnosis); return found with { NativeError = VbCableAttempt.AccessDeniedError }; })).Status);
        VbCableActivationResult lost = await RunAsync(may => { may(found.Diagnosis); throw new InvalidOperationException("test"); });
        Assert.Equal((VbCableActivationStatus.Inconclusive, true), (lost.Status, lost.Error is InvalidOperationException));
        VbCableActivationResult early = await RunAsync(_ => throw new InvalidOperationException("test"));
        Assert.Equal((VbCableActivationStatus.NotPossible, VbCableOutcome.NotExecuted, true), (early.Status, early.Result.Outcome, early.Error is InvalidOperationException));

        static Task<VbCableActivationResult> RunAsync(Func<Func<VbCableDiagnosis, bool>, VbCableEnableReport> enable)
            => new VbCableDeviceActivation(new OtherEnabler(enable), new SimulatedCable(), new ActivationClock()).EnableAsync(Click, () => Idle);
    }

    /// <summary>Only the two reviewed functions may be imported for a change, and nothing except the adapter and its factory may use them. The application must not be connected yet.</summary>
    [Fact]
    public void OnlyTheAdapterCanEnableADevice()
    {
        MethodInfo[] imports = [.. typeof(DeviceControlNative).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)];
        Assert.Equal(["CM_Enable_DevNode", "CM_MapCrToWin32Err"], imports.Select(import => import.GetCustomAttribute<DllImportAttribute>()?.EntryPoint).Order(StringComparer.Ordinal));

        string root = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..");
        string[] projects = ["SmartQuietCinema.Core", "SmartQuietCinema.Platform.Windows", "SmartQuietCinema.Helper", "SmartQuietCinema.Maui", "SmartQuietCinema.Tools.VbCableDiagnostics", "SmartQuietCinema.Tools.VirtualAudioProbe"];
        string[] sources = [.. projects.SelectMany(project => Directory.GetFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories)).Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];
        Assert.Equal(["DeviceControlNative.cs", "WindowsDeviceControl.cs"], FindUsers("DeviceControlNative"));
        Assert.Equal(["WindowsDeviceControl.cs", "WindowsVbCableActivation.cs"], FindUsers("class WindowsDeviceControl", "new WindowsDeviceControl"));
        Assert.Equal(["WindowsVbCableActivation.cs", "WindowsVbCableHelperHost.cs"], FindUsers("class WindowsVbCableActivation", "WindowsVbCableActivation.Create("));
        Assert.Equal(["WindowsEndpointControl.cs"], FindUsers("PolicyConfigClient.EnableEndpoint"));
        Assert.Equal(["WindowsEndpointControl.cs", "WindowsVbCableActivation.cs"], FindUsers("class WindowsEndpointControl", "new WindowsEndpointControl"));
        Assert.Equal(["IVbCableSetupProgram.cs", "WindowsVbCableHelper.cs", "WindowsVbCableHelperHost.cs"], FindUsers("class WindowsVbCableSetupProgram", "new WindowsVbCableSetupProgram"));

        string[] FindUsers(params string[] texts) => [.. sources.Where(file => texts.Any(text => File.ReadAllText(file).Contains(text, StringComparison.Ordinal))).Select(file => Path.GetFileName(file)!).Order(StringComparer.Ordinal)];
    }

    /// <summary>An implementation of the contract with a predefined behavior.</summary>
    /// <param name="enable">The behavior.</param>
    private sealed class OtherEnabler(Func<Func<VbCableDiagnosis, bool>, VbCableEnableReport> enable) : IVbCableDeviceEnabler
    {
        /// <inheritdoc />
        public VbCableEnableReport Enable(Func<VbCableDiagnosis, bool> mayStart, CancellationToken cancellationToken) => enable(mayStart);
    }

    /// <summary>A simulated Windows with one disabled VB-CABLE, the production adapter, and a call that makes the device and its endpoints work.</summary>
    private sealed class Fixture : IWindowsDeviceControl
    {
        private const uint Node = 7;
        private readonly Lock _lock = new();
        private readonly List<string> _steps = [];

        /// <summary>Creates the system. Windows has no endpoints for a disabled device.</summary>
        public Fixture()
        {
            Windows.Devices[Cable] = SimulatedWindows.Device(problem: Disabled);
            Windows.Endpoints.Clear();
            OnEnable = Start;
            Enabler = new(Windows, this);
            Activation = new(Enabler, new WindowsVbCableInspector(Windows), Clock);
        }

        public SimulatedWindows Windows { get; } = new();
        public ActivationClock Clock { get; } = new();
        public WindowsVbCableDeviceEnabler Enabler { get; }
        public VbCableDeviceActivation Activation { get; }
        public VbCableConditions Conditions { get; set; } = Idle;

        /// <summary>Gets or sets what happens when the handle is opened. It returns the result of Windows.</summary>
        public Func<uint> OnLocate { get; set; } = () => 0;

        /// <summary>Gets or sets what the call does to the system.</summary>
        public Action OnEnable { get; set; }

        /// <summary>Gets or sets the result of the call.</summary>
        public uint Result { get; set; }

        /// <summary>Gets the steps in their order.</summary>
        public string[] Steps { get { lock (_lock) return [.. _steps]; } }

        /// <summary>Gets how often the system was called to enable a device.</summary>
        public int Calls => Steps.Count(step => step == "enable");

        /// <summary>Lets the device and all endpoints work.</summary>
        public void Start()
        {
            Windows.Devices[Cable] = SimulatedWindows.Device();
            Windows.Endpoints.Clear();
            Windows.Endpoints.AddRange(SimulatedWindows.EndpointsOf(Cable));
        }

        /// <summary>Runs an attempt with the click of the user.</summary>
        /// <param name="cancellationToken">Cancels it.</param>
        /// <returns>The result.</returns>
        public Task<VbCableActivationResult> EnableAsync(CancellationToken cancellationToken = default) => Activation.EnableAsync(Click, () => { Add("conditions"); return Conditions; }, cancellationToken);

        /// <summary>Waits until the system was called.</summary>
        /// <returns>The wait.</returns>
        public Task WaitForCallAsync() => WaitForStepAsync("enable");

        /// <summary>Waits for a step on another thread.</summary>
        /// <param name="step">The step.</param>
        /// <returns>The wait. It fails after the general limit of the tests.</returns>
        public async Task WaitForStepAsync(string step) => await ActivationClock.WaitAsync(() => Steps.Contains(step));

        /// <summary>Waits until a new attempt is accepted again. The attempts are canceled from the beginning, so they change nothing.</summary>
        /// <param name="canceled">A canceled token.</param>
        /// <returns>The wait.</returns>
        public async Task WaitUntilFreeAsync(CancellationToken canceled)
        {
            while ((await EnableAsync(canceled).WaitAsync(AudioProcessingFixture.Timeout)).Status == VbCableActivationStatus.AlreadyRunning) await Task.Delay(1);
        }

        /// <inheritdoc />
        public uint Locate(string instanceId, out uint node)
        {
            Add($"locate {instanceId}");
            node = Node;
            return OnLocate();
        }

        /// <inheritdoc />
        public uint Enable(uint node)
        {
            Assert.Equal(Node, node);
            Add("enable");
            OnEnable();
            return Result;
        }

        /// <inheritdoc />
        /// <remarks>The pairs were read from the converting function of Windows, which changes nothing.</remarks>
        public uint ToWindowsError(uint result, uint fallback) => result switch { AccessDenied => 5, NoSuchDevice => 1168, _ => fallback };

        /// <summary>Records a step.</summary>
        /// <param name="step">The step.</param>
        private void Add(string step) { lock (_lock) _steps.Add(step); }
    }

    /// <summary>A clock whose pauses between two inspections end at once and count as elapsed time. Time limits end only on request.</summary>
    internal sealed class ActivationClock : TimeProvider
    {
        private readonly Lock _lock = new();
        private readonly List<Limit> _limits = [];
        private long _now;
        private int _pauses;

        /// <summary>Gets or sets what happens during a pause, with its number.</summary>
        public Action<int>? OnPause { get; set; }

        /// <summary>Gets the number of pauses.</summary>
        public int Pauses => Volatile.Read(ref _pauses);

        /// <inheritdoc />
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        /// <inheritdoc />
        public override long GetTimestamp() => Interlocked.Read(ref _now);

        /// <inheritdoc />
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var limit = new Limit(this, dueTime, () => callback(state));
            if (dueTime == VbCableDeviceActivation.ObservationInterval)
            {
                Interlocked.Add(ref _now, dueTime.Ticks);
                int pause = Interlocked.Increment(ref _pauses);
                OnPause?.Invoke(pause);
                ThreadPool.QueueUserWorkItem(_ => limit.Callback());
            }
            else lock (_lock) _limits.Add(limit);
            return limit;
        }

        /// <summary>Ends all time limits of one length.</summary>
        /// <param name="length">The length.</param>
        public void Fire(TimeSpan length)
        {
            Limit[] due;
            lock (_lock) due = [.. _limits.Where(limit => limit.Length == length)];
            Interlocked.Add(ref _now, length.Ticks);
            foreach (Limit limit in due) ThreadPool.QueueUserWorkItem(_ => limit.Callback());
        }

        /// <summary>Waits until a time limit of one length exists.</summary>
        /// <param name="length">The length.</param>
        /// <returns>The wait.</returns>
        public Task WaitForAsync(TimeSpan length) => WaitAsync(() => { lock (_lock) return _limits.Any(limit => limit.Length == length); });

        /// <summary>Waits for code on another thread.</summary>
        /// <param name="condition">The condition.</param>
        /// <returns>The wait. It fails after the general limit of the tests.</returns>
        public static async Task WaitAsync(Func<bool> condition)
        {
            long started = Stopwatch.GetTimestamp();
            while (!condition())
            {
                Assert.True(Stopwatch.GetElapsedTime(started) < AudioProcessingFixture.Timeout, "The expected step did not happen.");
                await Task.Delay(1);
            }
        }

        /// <summary>A time limit that ends only on request.</summary>
        /// <param name="owner">The clock.</param>
        /// <param name="length">The length.</param>
        /// <param name="callback">The work at its end.</param>
        private sealed class Limit(ActivationClock owner, TimeSpan length, Action callback) : ITimer
        {
            public TimeSpan Length { get; } = length;
            public Action Callback { get; } = callback;

            /// <inheritdoc />
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            /// <inheritdoc />
            public void Dispose() { lock (owner._lock) owner._limits.Remove(this); }

            /// <inheritdoc />
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
