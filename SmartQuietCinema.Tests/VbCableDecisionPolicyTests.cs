using System.Runtime.InteropServices;
using SmartQuietCinema.Core.Models;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Tests;

/// <summary>Creates diagnoses with the production rules from synthetic inventories, so no test depends on a diagnosis that could not occur.</summary>
internal static class CableStates
{
    /// <summary>Gets a working installation.</summary>
    public static VbCableDiagnosis Usable => Diagnose(SimulatedCable.Healthy);

    /// <summary>Gets a system without any trace of VB-CABLE.</summary>
    public static VbCableDiagnosis NotInstalled => Diagnose(new() { AreAudioServicesRunning = true, IsSystemRestartPending = false });

    /// <summary>Gets the state after the removal with the setup of the manufacturer.</summary>
    public static VbCableDiagnosis PackageOnly => Diagnose(new() { Packages = SimulatedCable.Healthy.Packages, StaleEndpointCount = 3, AreAudioServicesRunning = true, IsSystemRestartPending = false });

    /// <summary>Evaluates an inventory.</summary>
    /// <param name="inventory">The inventory.</param>
    /// <returns>The diagnosis.</returns>
    public static VbCableDiagnosis Diagnose(VbCableInventory inventory) => VbCableEvaluator.Evaluate(inventory);

    /// <summary>Creates an installation whose device differs from the healthy one.</summary>
    /// <param name="change">The change.</param>
    /// <param name="hasEndpoints">Whether the endpoints exist. Windows has none for a disabled device.</param>
    /// <returns>The diagnosis.</returns>
    public static VbCableDiagnosis WithDevice(Func<VbCableDevice, VbCableDevice> change, bool hasEndpoints = true)
        => Diagnose(SimulatedCable.Healthy with { Devices = [change(SimulatedCable.Healthy.Devices[0])], Endpoints = hasEndpoints ? SimulatedCable.Healthy.Endpoints : [] });

    /// <summary>Creates an installation with the given endpoint states. Null means that the endpoint does not exist.</summary>
    /// <param name="input">CABLE Input.</param>
    /// <param name="output">CABLE Output.</param>
    /// <param name="line">CABLE In 16ch.</param>
    /// <returns>The diagnosis.</returns>
    public static VbCableDiagnosis WithEndpoints(VbCableEndpointState? input, VbCableEndpointState? output, VbCableEndpointState? line = VbCableEndpointState.Active)
    {
        (VbCableEndpointKind Kind, VbCableEndpointState? State)[] endpoints = [(VbCableEndpointKind.Playback, input), (VbCableEndpointKind.LinePlayback, line), (VbCableEndpointKind.Recording, output)];
        return Diagnose(SimulatedCable.Healthy with { Endpoints = [.. endpoints.Where(endpoint => endpoint.State is not null).Select(endpoint => new VbCableEndpoint(endpoint.Kind, endpoint.State!.Value))] });
    }

    /// <summary>Gets a disabled device.</summary>
    public static VbCableDiagnosis DeviceDisabled => WithDevice(device => device with { ProblemCode = 22 }, hasEndpoints: false);

    /// <summary>Gets a working device with CABLE Input and CABLE Output disabled.</summary>
    public static VbCableDiagnosis EndpointsDisabled => WithEndpoints(VbCableEndpointState.Disabled, VbCableEndpointState.Disabled);

    /// <summary>Creates a diagnosis for every known state.</summary>
    /// <param name="state">The state.</param>
    /// <returns>The diagnosis with this state.</returns>
    public static VbCableDiagnosis Create(VbCableState state)
    {
        VbCableDiagnosis diagnosis = state switch
        {
            VbCableState.Unknown => Diagnose(SimulatedCable.Healthy with { AreAudioServicesRunning = false }),
            VbCableState.Usable => Usable,
            VbCableState.NotInstalled => NotInstalled,
            VbCableState.PackageWithoutDevice => PackageOnly,
            VbCableState.DeviceDisabled => DeviceDisabled,
            VbCableState.DeviceProblem => WithDevice(device => device with { ProblemCode = 28 }),
            VbCableState.PlaybackEndpointMissing => WithEndpoints(null, VbCableEndpointState.Active),
            VbCableState.RecordingEndpointMissing => WithEndpoints(VbCableEndpointState.Active, null),
            VbCableState.EndpointDisabled => EndpointsDisabled,
            VbCableState.IncompleteInstallation => WithEndpoints(null, null, null),
            VbCableState.PossiblyIncompatible => WithDevice(device => device with { DriverVersion = new(3, 3, 1, 7) }),
            VbCableState.RestartRequired => WithDevice(device => device with { ProblemCode = 14 }),
            VbCableState.AmbiguousIdentity => Diagnose(SimulatedCable.Healthy with { Devices = [SimulatedCable.Healthy.Devices[0], SimulatedCable.Healthy.Devices[0]] }),
            VbCableState.InsufficientPermissions => Diagnose(new() { Failures = [new(VbCableInspectionPart.Devices, IsAccessDenied: true, "test")] }),
            VbCableState.InspectionFailed => VbCableEvaluator.CreateTimeout(),
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Add the new state and decide about it."),
        };
        Assert.Equal(state, diagnosis.State);
        return diagnosis;
    }
}

/// <summary>Checks the decisions before a change of VB-CABLE. Everything is simulated: no device, process or setting is touched.</summary>
public sealed class VbCableDecisionPolicyTests
{
    private static readonly VbCableConditions Idle = new(new(AudioProcessingState.Off), ApplicationProcessingStatus.Empty, IsRecoveryChecked: true, IsOperationRunning: false);

    /// <summary>Gets every combination of active and disabled endpoints, and CABLE In 16ch also as missing.</summary>
    public static TheoryData<VbCableEndpointState, VbCableEndpointState, VbCableEndpointState?> EndpointCombinations
    {
        get
        {
            TheoryData<VbCableEndpointState, VbCableEndpointState, VbCableEndpointState?> combinations = [];
            VbCableEndpointState[] states = [VbCableEndpointState.Active, VbCableEndpointState.Disabled];
            foreach (VbCableEndpointState input in states)
                foreach (VbCableEndpointState output in states)
                    foreach (VbCableEndpointState? line in new VbCableEndpointState?[] { VbCableEndpointState.Active, VbCableEndpointState.Disabled, null })
                        combinations.Add(input, output, line);
            return combinations;
        }
    }

    /// <summary>
    /// Every known state must have exactly the agreed recommendation, and only the four states with an operation may ask the user. The list must contain every state, so a new
    /// one cannot be added without a decision.
    /// </summary>
    [Fact]
    public void EveryStateHasItsRecommendation()
    {
        Dictionary<VbCableState, VbCableRecommendation> expected = new()
        {
            [VbCableState.Unknown] = VbCableRecommendation.InspectAgain,
            [VbCableState.Usable] = VbCableRecommendation.Preserve,
            [VbCableState.NotInstalled] = VbCableRecommendation.Install,
            [VbCableState.PackageWithoutDevice] = VbCableRecommendation.InstallOnRequest,
            [VbCableState.DeviceDisabled] = VbCableRecommendation.EnableDevice,
            [VbCableState.DeviceProblem] = VbCableRecommendation.ReviewManually,
            [VbCableState.PlaybackEndpointMissing] = VbCableRecommendation.InspectAgain,
            [VbCableState.RecordingEndpointMissing] = VbCableRecommendation.InspectAgain,
            [VbCableState.EndpointDisabled] = VbCableRecommendation.EnableEndpoints,
            [VbCableState.IncompleteInstallation] = VbCableRecommendation.InspectAgain,
            [VbCableState.PossiblyIncompatible] = VbCableRecommendation.ReviewManually,
            [VbCableState.RestartRequired] = VbCableRecommendation.RestartWindows,
            [VbCableState.AmbiguousIdentity] = VbCableRecommendation.ReviewManually,
            [VbCableState.InsufficientPermissions] = VbCableRecommendation.InspectAgain,
            [VbCableState.InspectionFailed] = VbCableRecommendation.InspectAgain,
        };
        Assert.Equal(Enum.GetValues<VbCableState>(), expected.Keys.Order());
        Assert.All(expected, pair =>
        {
            VbCableDecision decision = VbCableDecisionPolicy.Decide(CableStates.Create(pair.Key), Idle);
            Assert.Equal((pair.Value, VbCableReason.DiagnosedState), (decision.Recommendation, decision.Reason));
            Assert.Equal(decision.Operation is null ? VbCableAuthorization.NotApplicable : VbCableAuthorization.ConsentRequired, decision.Authorization);
            Assert.Equal(pair.Value == VbCableRecommendation.EnableEndpoints, decision.Endpoints.Count > 0);
        });
    }

    /// <summary>
    /// No state except the intended one may be authorized, even with an acceptance for that very state and for both questions. Prevents an installation over an ambiguous,
    /// failed, damaged or unverified installation.
    /// </summary>
    /// <param name="scope">The question.</param>
    [Theory]
    [InlineData(VbCableConsentScope.Installation)]
    [InlineData(VbCableConsentScope.Activation)]
    public void AcceptanceAuthorizesOnlyTheIntendedStates(VbCableConsentScope scope)
    {
        VbCableState[] authorized = [.. Enum.GetValues<VbCableState>().Where(state => VbCableDecisionPolicy.Decide(CableStates.Create(state), Idle, new(scope, VbCableAnswer.Accepted, state)).Authorization == VbCableAuthorization.Authorized)];
        VbCableState[] expected = scope == VbCableConsentScope.Installation ? [VbCableState.NotInstalled, VbCableState.PackageWithoutDevice] : [VbCableState.DeviceDisabled, VbCableState.EndpointDisabled];
        Assert.Equal(expected, authorized);
    }

    /// <summary>A working VB-CABLE must be kept without a question, an operation or a warning, also while processing runs and when its driver is newer or its provider unknown.</summary>
    [Fact]
    public void WorkingInstallationIsPreserved()
    {
        VbCableConditions busy = new(new(AudioProcessingState.Running), ApplicationProcessingStatus.Empty, IsRecoveryChecked: false, IsOperationRunning: true);
        VbCableDiagnosis[] working = [CableStates.Usable, CableStates.WithDevice(device => device with { DriverVersion = new(4, 0, 0, 0) }), CableStates.WithDevice(device => device with { Provider = null })];
        Assert.All(working, diagnosis =>
        {
            VbCableDecision decision = VbCableDecisionPolicy.Decide(diagnosis, busy, new(VbCableConsentScope.Installation, VbCableAnswer.Accepted, VbCableState.NotInstalled));
            Assert.Equal((VbCableRecommendation.Preserve, null, VbCableAuthorization.NotApplicable), (decision.Recommendation, decision.Operation, decision.Authorization));
            Assert.Empty(decision.Blockers);
        });
    }

    /// <summary>Every answer except an acceptance must prevent the operation and stay distinguishable. A missing, unknown or foreign answer must never count as an acceptance.</summary>
    /// <param name="answer">The answer, or null for none.</param>
    /// <param name="expected">The authorization.</param>
    [Theory]
    [InlineData(null, VbCableAuthorization.ConsentRequired)]
    [InlineData(VbCableAnswer.NotAsked, VbCableAuthorization.ConsentRequired)]
    [InlineData(VbCableAnswer.Accepted, VbCableAuthorization.Authorized)]
    [InlineData(VbCableAnswer.Declined, VbCableAuthorization.Declined)]
    [InlineData(VbCableAnswer.Skipped, VbCableAuthorization.Skipped)]
    [InlineData(VbCableAnswer.Cancelled, VbCableAuthorization.Cancelled)]
    [InlineData((VbCableAnswer)99, VbCableAuthorization.ConsentRequired)]
    public void OnlyAnAcceptanceAuthorizes(VbCableAnswer? answer, VbCableAuthorization expected)
    {
        (VbCableDiagnosis Diagnosis, VbCableConsentScope Scope)[] cases =
        [
            (CableStates.NotInstalled, VbCableConsentScope.Installation), (CableStates.PackageOnly, VbCableConsentScope.Installation),
            (CableStates.DeviceDisabled, VbCableConsentScope.Activation), (CableStates.EndpointsDisabled, VbCableConsentScope.Activation),
        ];
        Assert.All(cases, item =>
        {
            Assert.Equal(expected, VbCableDecisionPolicy.Decide(item.Diagnosis, Idle, answer is null ? null : new(item.Scope, answer.Value, item.Diagnosis.State)).Authorization);
            VbCableConsentScope other = item.Scope == VbCableConsentScope.Installation ? VbCableConsentScope.Activation : VbCableConsentScope.Installation;
            Assert.Equal(VbCableAuthorization.ConsentRequired, VbCableDecisionPolicy.Decide(item.Diagnosis, Idle, new(other, answer ?? VbCableAnswer.Accepted, item.Diagnosis.State)).Authorization);
            Assert.Equal(VbCableAuthorization.ConsentRequired, VbCableDecisionPolicy.Decide(item.Diagnosis, Idle, new((VbCableConsentScope)99, VbCableAnswer.Accepted, item.Diagnosis.State)).Authorization);
        });
    }

    /// <summary>
    /// An acceptance must not survive a changed state. If VB-CABLE was removed, appeared or became ambiguous after the question, the earlier answer authorizes nothing. A
    /// refusal stays a refusal.
    /// </summary>
    [Fact]
    public void ChangedStateNeedsANewDecision()
    {
        VbCableConsent accepted = new(VbCableConsentScope.Installation, VbCableAnswer.Accepted, VbCableState.NotInstalled);
        Assert.Equal(VbCableAuthorization.Authorized, VbCableDecisionPolicy.Decide(CableStates.NotInstalled, Idle, accepted).Authorization);
        Assert.Equal(VbCableAuthorization.ConsentOutdated, VbCableDecisionPolicy.Decide(CableStates.PackageOnly, Idle, accepted).Authorization);
        Assert.Equal(VbCableAuthorization.ConsentRequired, VbCableDecisionPolicy.Decide(CableStates.DeviceDisabled, Idle, accepted).Authorization);
        Assert.Equal(VbCableAuthorization.Declined, VbCableDecisionPolicy.Decide(CableStates.PackageOnly, Idle, accepted with { Answer = VbCableAnswer.Declined }).Authorization);
        foreach (VbCableState state in Enum.GetValues<VbCableState>().Where(state => state != VbCableState.NotInstalled))
            Assert.NotEqual(VbCableAuthorization.Authorized, VbCableDecisionPolicy.Decide(CableStates.Create(state), Idle, accepted).Authorization);

        VbCableConsent click = new(VbCableConsentScope.Activation, VbCableAnswer.Accepted, VbCableState.NotInstalled);
        Assert.Equal(VbCableAuthorization.ConsentOutdated, VbCableDecisionPolicy.Decide(CableStates.DeviceDisabled, Idle, click).Authorization);
    }

    /// <summary>One click must cover the disabled device and then CABLE Input, which becomes visible as disabled, but only after a new decision with the new diagnosis.</summary>
    [Fact]
    public void OneClickCoversDeviceAndEndpoints()
    {
        VbCableConsent click = new(VbCableConsentScope.Activation, VbCableAnswer.Accepted, VbCableState.DeviceDisabled);
        VbCableDecision device = VbCableDecisionPolicy.Decide(CableStates.DeviceDisabled, Idle, click), endpoints = VbCableDecisionPolicy.Decide(CableStates.EndpointsDisabled, Idle, click);
        Assert.Equal((VbCableOperation.EnableDevice, VbCableAuthorization.Authorized), (device.Operation, device.Authorization));
        Assert.Empty(device.Endpoints);
        Assert.Equal((VbCableOperation.EnableEndpoints, VbCableAuthorization.Authorized), (endpoints.Operation, endpoints.Authorization));
        Assert.Equal([VbCableEndpointKind.Playback], endpoints.Endpoints);
        Assert.Equal(VbCableRecommendation.Preserve, VbCableDecisionPolicy.Decide(CableStates.Usable, Idle, click).Recommendation);
    }

    /// <summary>
    /// Every combination of active and disabled endpoints: only a disabled CABLE Input may be enabled, and only it. CABLE Output and CABLE In 16ch must stay a visible fact and never
    /// become a recommendation, an authorized component or a reason to call a working device unusable.
    /// </summary>
    /// <param name="input">CABLE Input.</param>
    /// <param name="output">CABLE Output.</param>
    /// <param name="line">CABLE In 16ch, or null for an older driver without it.</param>
    [Theory]
    [MemberData(nameof(EndpointCombinations))]
    public void OnlyCableInputIsEverEnabled(VbCableEndpointState input, VbCableEndpointState output, VbCableEndpointState? line)
    {
        VbCableDiagnosis diagnosis = CableStates.WithEndpoints(input, output, line);
        bool isReady = input == VbCableEndpointState.Active;
        Assert.Equal((isReady ? VbCableState.Usable : VbCableState.EndpointDisabled, isReady ? VbCableAction.None : VbCableAction.EnableEndpoint, isReady), (diagnosis.State, diagnosis.Action, diagnosis.IsUsableForProcessing));
        Assert.Equal(output == VbCableEndpointState.Disabled, diagnosis.Findings.Contains(VbCableFinding.RecordingDisabled));
        Assert.Equal(line != VbCableEndpointState.Active, diagnosis.Findings.Contains(VbCableFinding.LinePlaybackUnavailable));

        foreach (VbCableConsentScope scope in Enum.GetValues<VbCableConsentScope>())
            foreach (VbCableState asked in new[] { diagnosis.State, VbCableState.DeviceDisabled, VbCableState.EndpointDisabled })
            {
                VbCableDecision decision = VbCableDecisionPolicy.Decide(diagnosis, Idle, new(scope, VbCableAnswer.Accepted, asked));
                Assert.Equal(isReady ? VbCableRecommendation.Preserve : VbCableRecommendation.EnableEndpoints, decision.Recommendation);
                Assert.Equal(isReady ? [] : [VbCableEndpointKind.Playback], decision.Endpoints);
                Assert.Equal(isReady ? VbCableAuthorization.NotApplicable : scope == VbCableConsentScope.Activation ? VbCableAuthorization.Authorized : VbCableAuthorization.ConsentRequired, decision.Authorization);
            }
    }

    /// <summary>
    /// A missing endpoint must keep its own meaning, because it can appear later: CABLE Input is not enabled while CABLE Output is missing, and a missing CABLE Output is not
    /// treated like a disabled one, although processing works.
    /// </summary>
    [Fact]
    public void MissingEndpointsAreNotTreatedAsDisabled()
    {
        foreach (VbCableEndpointState input in new[] { VbCableEndpointState.Active, VbCableEndpointState.Disabled })
        {
            VbCableDiagnosis diagnosis = CableStates.WithEndpoints(input, null);
            VbCableDecision decision = VbCableDecisionPolicy.Decide(diagnosis, Idle, new(VbCableConsentScope.Activation, VbCableAnswer.Accepted, VbCableState.DeviceDisabled));
            Assert.Equal((VbCableState.RecordingEndpointMissing, input == VbCableEndpointState.Active), (diagnosis.State, diagnosis.IsUsableForProcessing));
            Assert.Equal((VbCableRecommendation.InspectAgain, VbCableAuthorization.NotApplicable), (decision.Recommendation, decision.Authorization));
        }
    }

    /// <summary>
    /// A waiting restoration must block the click, but not the harmless decision to keep a working device. After it is resolved a new decision may continue the same operation, and
    /// the old answer must not authorize an operation that the changed state would need instead.
    /// </summary>
    [Fact]
    public void ResolvedRestorationNeedsANewDecision()
    {
        VbCableConditions waiting = Idle with { Processing = new(AudioProcessingState.Off, Restoration: new PendingRestoration(["Speakers"])), Applications = new([], [], [new(null!, "Player", ApplicationRestorationObstacle.NotRunning, DateTimeOffset.UnixEpoch, [], [])], HasLostRecovery: false) };
        VbCableDecision preserved = VbCableDecisionPolicy.Decide(CableStates.WithEndpoints(VbCableEndpointState.Active, VbCableEndpointState.Disabled), waiting);
        Assert.Equal((VbCableRecommendation.Preserve, VbCableAuthorization.NotApplicable, 0), (preserved.Recommendation, preserved.Authorization, preserved.Blockers.Count));

        VbCableConsent click = new(VbCableConsentScope.Activation, VbCableAnswer.Accepted, VbCableState.DeviceDisabled);
        Assert.Equal(VbCableAuthorization.Blocked, VbCableDecisionPolicy.Decide(CableStates.DeviceDisabled, waiting, click).Authorization);
        Assert.Equal(VbCableAuthorization.Authorized, VbCableDecisionPolicy.Decide(CableStates.DeviceDisabled, Idle, click).Authorization);
        Assert.Equal(VbCableAuthorization.ConsentRequired, VbCableDecisionPolicy.Decide(CableStates.NotInstalled, Idle, click).Authorization);
        Assert.Equal(VbCableAuthorization.ConsentRequired, VbCableDecisionPolicy.Decide(CableStates.PackageOnly, Idle, click).Authorization);
        Assert.Equal(VbCableAuthorization.NotApplicable, VbCableDecisionPolicy.Decide(CableStates.Usable, Idle, click).Authorization);
    }

    /// <summary>The limit to x64 must only concern an installation. A working VB-CABLE on Arm64 is kept like any other.</summary>
    [Fact]
    public void WorkingInstallationOnArm64IsPreserved()
    {
        VbCableDiagnosis diagnosis = CableStates.Diagnose(SimulatedCable.Healthy with { Architecture = Architecture.Arm64 });
        Assert.Contains(VbCableFinding.ArchitectureNotVerified, diagnosis.Findings);
        Assert.Equal(VbCableRecommendation.Preserve, VbCableDecisionPolicy.Decide(diagnosis, Idle).Recommendation);
    }

    /// <summary>Without a proven identity nothing may be enabled, also after a click: an unknown provider, another provider, several devices or several inputs.</summary>
    [Fact]
    public void UncertainIdentityIsNeverEnabled()
    {
        VbCableEndpoint disabled = new(VbCableEndpointKind.Playback, VbCableEndpointState.Disabled);
        (VbCableDiagnosis Diagnosis, VbCableReason Reason)[] cases =
        [
            (CableStates.WithDevice(device => device with { ProblemCode = 22, Provider = null }, hasEndpoints: false), VbCableReason.IdentityUncertain),
            (CableStates.Diagnose(CableStates.EndpointsDisabled.Inventory! with { Devices = [SimulatedCable.Healthy.Devices[0] with { Provider = null }] }), VbCableReason.IdentityUncertain),
            (CableStates.WithDevice(device => device with { ProblemCode = 22, Provider = "Another company" }), VbCableReason.DiagnosedState),
            (CableStates.Diagnose(SimulatedCable.Healthy with { Devices = [.. Enumerable.Repeat(SimulatedCable.Healthy.Devices[0] with { ProblemCode = 22 }, 2)] }), VbCableReason.DiagnosedState),
            (CableStates.Diagnose(SimulatedCable.Healthy with { Endpoints = [disabled, disabled, .. SimulatedCable.Healthy.Endpoints.Skip(1)] }), VbCableReason.DiagnosedState),
        ];
        Assert.All(cases, item =>
        {
            VbCableDecision decision = VbCableDecisionPolicy.Decide(item.Diagnosis, Idle, new(VbCableConsentScope.Activation, VbCableAnswer.Accepted, item.Diagnosis.State));
            Assert.Equal((VbCableRecommendation.ReviewManually, item.Reason, VbCableAuthorization.NotApplicable), (decision.Recommendation, decision.Reason, decision.Authorization));
        });
    }

    /// <summary>A state that can be temporary must not authorize a change, and an absence on an architecture that was never examined must not lead to an installation.</summary>
    [Fact]
    public void UnconfirmedStatesAuthorizeNothing()
    {
        VbCableDiagnosis changing = CableStates.Diagnose(CableStates.DeviceDisabled.Inventory! with { HasChangedDuringInspection = true });
        Assert.Equal(VbCableConfidence.Likely, changing.Confidence);
        VbCableDecision decision = VbCableDecisionPolicy.Decide(changing, Idle, new(VbCableConsentScope.Activation, VbCableAnswer.Accepted, changing.State));
        Assert.Equal((VbCableRecommendation.InspectAgain, VbCableReason.StateNotConfirmed, VbCableAuthorization.NotApplicable), (decision.Recommendation, decision.Reason, decision.Authorization));

        Assert.All([Architecture.Arm64, Architecture.X86], architecture =>
        {
            VbCableDiagnosis absent = CableStates.Diagnose(CableStates.NotInstalled.Inventory! with { Architecture = architecture });
            VbCableDecision other = VbCableDecisionPolicy.Decide(absent, Idle, new(VbCableConsentScope.Installation, VbCableAnswer.Accepted, absent.State));
            Assert.Equal((VbCableRecommendation.ReviewManually, VbCableReason.ArchitectureNotVerified, VbCableAuthorization.NotApplicable), (other.Recommendation, other.Reason, other.Authorization));
        });
    }

    /// <summary>
    /// A diagnosis that does not follow from its inventory must authorize nothing: an absence without an inventory, an absence next to a working device, hidden doubts, a raised
    /// confidence, and values that this version does not know.
    /// </summary>
    [Fact]
    public void ContradictoryAndUnknownDiagnosesAuthorizeNothing()
    {
        VbCableDiagnosis absent = CableStates.NotInstalled, unreadable = CableStates.Diagnose(absent.Inventory! with { Failures = [new(VbCableInspectionPart.Packages, IsAccessDenied: false, "test")] });
        (VbCableDiagnosis Diagnosis, VbCableReason Reason)[] cases =
        [
            (absent with { Inventory = null }, VbCableReason.ContradictoryDiagnosis),
            (absent with { Inventory = SimulatedCable.Healthy }, VbCableReason.ContradictoryDiagnosis),
            (absent with { Inventory = unreadable.Inventory }, VbCableReason.ContradictoryDiagnosis),
            (absent with { Confidence = VbCableConfidence.Likely }, VbCableReason.ContradictoryDiagnosis),
            (absent with { Findings = [VbCableFinding.SeveralDevices] }, VbCableReason.ContradictoryDiagnosis),
            (CableStates.Usable with { Inventory = absent.Inventory }, VbCableReason.ContradictoryDiagnosis),
            (absent with { State = (VbCableState)99 }, VbCableReason.UnknownValue),
            (absent with { Confidence = (VbCableConfidence)99 }, VbCableReason.UnknownValue),
        ];
        Assert.All(cases, item => Assert.All(Enum.GetValues<VbCableConsentScope>(), scope =>
        {
            VbCableDecision decision = VbCableDecisionPolicy.Decide(item.Diagnosis, Idle, new(scope, VbCableAnswer.Accepted, item.Diagnosis.State));
            Assert.Equal((item.Reason, VbCableAuthorization.NotApplicable), (decision.Reason, decision.Authorization));
            Assert.Contains(decision.Recommendation, new[] { VbCableRecommendation.InspectAgain, VbCableRecommendation.ReviewManually });
        }));
    }

    /// <summary>Every state of processing except Off must prevent all operations, including unknown future states.</summary>
    [Fact]
    public void UnfinishedProcessingBlocksEveryOperation()
    {
        Dictionary<AudioProcessingState, VbCableBlocker?> expected = new()
        {
            [AudioProcessingState.Off] = null,
            [AudioProcessingState.Starting] = VbCableBlocker.ProcessingChanging,
            [AudioProcessingState.Running] = VbCableBlocker.ProcessingActive,
            [AudioProcessingState.Reconnecting] = VbCableBlocker.OutputMissing,
            [AudioProcessingState.Suspended] = VbCableBlocker.OutputMissing,
            [AudioProcessingState.SleepSuspended] = VbCableBlocker.SleepUnresolved,
            [AudioProcessingState.WaitingAfterSleep] = VbCableBlocker.SleepUnresolved,
            [AudioProcessingState.AwaitingConfirmation] = VbCableBlocker.SleepUnresolved,
            [AudioProcessingState.Stopping] = VbCableBlocker.ProcessingChanging,
        };
        Assert.Equal(Enum.GetValues<AudioProcessingState>(), expected.Keys.Order());
        expected.Add((AudioProcessingState)99, VbCableBlocker.ProcessingUnknown);
        Assert.All(expected, pair => CheckBlockers(Idle with { Processing = new(pair.Key) }, pair.Value is VbCableBlocker blocker ? [blocker] : []));
    }

    /// <summary>Unfinished restorations, an unchecked or damaged recovery, another instance and a running operation must each prevent all operations, and all reasons must be visible together.</summary>
    [Fact]
    public void UnresolvedRecoveryBlocksEveryOperation()
    {
        PendingRestoration waiting = new(["Speakers"]);
        PendingApplicationRestoration application = new(null!, "Player", ApplicationRestorationObstacle.NotRunning, DateTimeOffset.UnixEpoch, [], []);
        CheckBlockers(Idle with { IsRecoveryChecked = false }, VbCableBlocker.RecoveryNotChecked);
        CheckBlockers(Idle with { Processing = new(AudioProcessingState.Off, Restoration: waiting) }, VbCableBlocker.OutputRestorationPending);
        CheckBlockers(Idle with { Applications = new([], [], [application], HasLostRecovery: false) }, VbCableBlocker.ApplicationRestorationPending);
        CheckBlockers(Idle with { Applications = new([], [], [], HasLostRecovery: true) }, VbCableBlocker.RecoveryInformationLost);
        CheckBlockers(Idle with { Processing = new(AudioProcessingState.Off, AudioProcessingFailure.RecoveryStateInvalid) }, VbCableBlocker.RecoveryInformationLost);
        CheckBlockers(Idle with { Processing = new(AudioProcessingState.Off, AudioProcessingFailure.RoutingInUse) }, VbCableBlocker.RoutingInUse);
        CheckBlockers(Idle with { IsOperationRunning = true }, VbCableBlocker.OperationRunning);
        CheckBlockers(Idle with { Processing = new(AudioProcessingState.Off, AudioProcessingFailure.VirtualEndpointMissing) });
        CheckBlockers(new(new(AudioProcessingState.Stopping, Restoration: waiting), new([], [], [application], HasLostRecovery: false), IsRecoveryChecked: true, IsOperationRunning: true),
            VbCableBlocker.ProcessingChanging, VbCableBlocker.OutputRestorationPending, VbCableBlocker.ApplicationRestorationPending, VbCableBlocker.OperationRunning);
    }

    /// <summary>The blockers must follow the real controller during processing and after its end. Prevents rules for states that the controller does not publish.</summary>
    [Fact]
    public async Task BlockersFollowTheController()
    {
        var fixture = new AudioProcessingFixture();
        await fixture.Controller.RecoverAsync().WaitAsync(AudioProcessingFixture.Timeout);
        await fixture.Controller.StartAsync(AudioProcessingFixture.OutputId).WaitAsync(AudioProcessingFixture.Timeout);
        CheckBlockers(Idle with { Processing = fixture.Controller.Status }, VbCableBlocker.ProcessingActive);
        await fixture.Controller.StopAsync().WaitAsync(AudioProcessingFixture.Timeout);
        CheckBlockers(Idle with { Processing = fixture.Controller.Status });
    }

    /// <summary>A general pending restart must neither become a restart for VB-CABLE nor hide the real decision. It stays visible in the diagnosis.</summary>
    [Fact]
    public void UnrelatedRestartChangesNoDecision()
    {
        Assert.All(new[] { CableStates.Usable, CableStates.NotInstalled, CableStates.DeviceDisabled }, diagnosis =>
        {
            VbCableDiagnosis waiting = CableStates.Diagnose(diagnosis.Inventory! with { IsSystemRestartPending = true });
            VbCableDecision decision = VbCableDecisionPolicy.Decide(waiting, Idle);
            Assert.Equal(VbCableDecisionPolicy.Decide(diagnosis, Idle).Recommendation, decision.Recommendation);
            Assert.Contains(VbCableFinding.UnattributedRestartPending, decision.Diagnosis.Findings);
        });
    }

    /// <summary>A record of a removed device must lead to a review, because waiting cannot help there.</summary>
    [Fact]
    public void RemainsAreReviewed()
    {
        VbCableDiagnosis remains = CableStates.Diagnose(new() { Devices = [SimulatedCable.Healthy.Devices[0] with { IsPresent = false }], AreAudioServicesRunning = true });
        Assert.Equal((VbCableState.IncompleteInstallation, VbCableRecommendation.ReviewManually), (remains.State, VbCableDecisionPolicy.Decide(remains, Idle).Recommendation));
    }

    /// <summary>Checks one situation for all operations: with an acceptance and already before the question.</summary>
    /// <param name="conditions">The situation.</param>
    /// <param name="expected">The blockers, none for an authorized operation.</param>
    private static void CheckBlockers(VbCableConditions conditions, params VbCableBlocker[] expected)
    {
        foreach (VbCableDiagnosis diagnosis in new[] { CableStates.NotInstalled, CableStates.PackageOnly, CableStates.DeviceDisabled, CableStates.EndpointsDisabled })
        {
            bool isInstallation = diagnosis.State is VbCableState.NotInstalled or VbCableState.PackageWithoutDevice;
            VbCableDecision accepted = VbCableDecisionPolicy.Decide(diagnosis, conditions, new(isInstallation ? VbCableConsentScope.Installation : VbCableConsentScope.Activation, VbCableAnswer.Accepted, diagnosis.State));
            Assert.Equal(expected, accepted.Blockers);
            Assert.Equal(expected.Length == 0 ? VbCableAuthorization.Authorized : VbCableAuthorization.Blocked, accepted.Authorization);
            VbCableDecision unanswered = VbCableDecisionPolicy.Decide(diagnosis, conditions);
            Assert.Equal(expected, unanswered.Blockers);
            Assert.Equal(VbCableAuthorization.ConsentRequired, unanswered.Authorization);
        }
    }
}
