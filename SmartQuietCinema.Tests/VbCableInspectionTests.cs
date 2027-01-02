using System.Reflection;
using System.Runtime.InteropServices;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Platform.Windows.Devices;
using static SmartQuietCinema.Core.VirtualCable.VbCableFinding;
using static SmartQuietCinema.Tests.SimulatedWindows;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Inspects simulated Windows systems with the production rules for the identity and the state of VB-CABLE. No test reads the devices of this computer.
/// </summary>
public sealed class VbCableInspectionTests
{
    private const string Other = @"ROOT\MEDIA\0002";
    private const int AccessDenied = 5;
    private const int OtherError = 31;

    /// <summary>A complete installation must be recognized without any doubt or recommendation. Prevents a repair offer for a healthy driver.</summary>
    [Fact]
    public void HealthyInstallationIsUsable()
    {
        VbCableDiagnosis diagnosis = new SimulatedWindows().Diagnose();
        Check(diagnosis, VbCableState.Usable, VbCableConfidence.Confirmed, VbCableAction.None);
        Assert.Empty(diagnosis.Findings);
        Assert.True(diagnosis.IsUsableForProcessing);
        Assert.Equal(new Version(3, 5, 2, 0), diagnosis.Device?.DriverVersion);
    }

    /// <summary>A computer without device and package must be the only situation in which an installation is offered.</summary>
    [Fact]
    public void AbsentInstallationIsConfirmed() => Check(Empty().Diagnose(), VbCableState.NotInstalled, VbCableConfidence.Confirmed, VbCableAction.OfferInstallation);

    /// <summary>A package without a device must not be confused with an absent driver. Prevents a second package of the same driver.</summary>
    [Fact]
    public void PackageWithoutDeviceIsNotAbsence()
    {
        SimulatedWindows windows = Empty();
        windows.Packages.Add(new(CableId, new(3, 5, 2, 0)));
        Check(windows.Diagnose(), VbCableState.PackageWithoutDevice, VbCableConfidence.Confirmed, VbCableAction.OfferRepair);
    }

    /// <summary>Problem codes of a present device must lead to their own states, and a disabled device never to an installation.</summary>
    /// <param name="problem">The problem code of Windows.</param>
    /// <param name="state">The expected state.</param>
    /// <param name="action">The expected recommendation.</param>
    [Theory]
    [InlineData(22, VbCableState.DeviceDisabled, VbCableAction.EnableDevice)]
    [InlineData(14, VbCableState.RestartRequired, VbCableAction.RestartWindows)]
    [InlineData(52, VbCableState.DeviceProblem, VbCableAction.ReviewManually)]
    [InlineData(10, VbCableState.DeviceProblem, VbCableAction.ReviewManually)]
    [InlineData(28, VbCableState.DeviceProblem, VbCableAction.OfferRepair)]
    public void DeviceProblemsAreDistinguished(int problem, VbCableState state, VbCableAction action)
    {
        var windows = new SimulatedWindows { Devices = { [Cable] = Device(problem: problem) } };
        windows.Endpoints.Clear();
        VbCableDiagnosis diagnosis = windows.Diagnose();
        Check(diagnosis, state, VbCableConfidence.Confirmed, action);
        Assert.Equal(problem, diagnosis.Device?.ProblemCode);
        Assert.False(diagnosis.IsUsableForProcessing);
    }

    /// <summary>Missing and disabled endpoints must be told apart for each direction. The existing list of outputs contains only active ones and cannot do that. A disabled CABLE Output is only a fact, because processing does not need it.</summary>
    /// <param name="index">0 for CABLE Input, 2 for CABLE Output.</param>
    /// <param name="isDisabled">Whether the endpoint is disabled. Otherwise it is missing.</param>
    /// <param name="state">The expected state.</param>
    /// <param name="finding">The expected fact.</param>
    /// <param name="isUsable">Whether processing would still work.</param>
    [Theory]
    [InlineData(0, false, VbCableState.PlaybackEndpointMissing, PlaybackMissing, false)]
    [InlineData(2, false, VbCableState.RecordingEndpointMissing, RecordingMissing, true)]
    [InlineData(0, true, VbCableState.EndpointDisabled, PlaybackDisabled, false)]
    [InlineData(2, true, VbCableState.Usable, RecordingDisabled, true)]
    public void MissingAndDisabledEndpointsAreDistinguished(int index, bool isDisabled, VbCableState state, VbCableFinding finding, bool isUsable)
    {
        var windows = new SimulatedWindows();
        if (isDisabled) windows.Endpoints[index] = windows.Endpoints[index] with { State = WindowsEndpointState.Disabled };
        else windows.Endpoints.RemoveAt(index);
        VbCableDiagnosis diagnosis = windows.Diagnose();
        Check(diagnosis, state, isDisabled ? VbCableConfidence.Confirmed : VbCableConfidence.Likely, !isDisabled ? VbCableAction.InspectAgain : isUsable ? VbCableAction.None : VbCableAction.EnableEndpoint);
        Assert.Equal([finding], diagnosis.Findings);
        Assert.Equal(isUsable, diagnosis.IsUsableForProcessing);
    }

    /// <summary>A working device without any endpoint is incomplete, but this can be temporary after a start, so it must not be certain.</summary>
    [Fact]
    public void DeviceWithoutEndpointsIsIncomplete()
    {
        var windows = new SimulatedWindows();
        windows.Endpoints.Clear();
        Check(windows.Diagnose(), VbCableState.IncompleteInstallation, VbCableConfidence.Likely, VbCableAction.InspectAgain);
    }

    /// <summary>CABLE In 16ch alone must never stand for CABLE Input, and its absence must not matter. Older drivers do not have it.</summary>
    [Fact]
    public void LineEndpointIsSeparate()
    {
        var withoutLine = new SimulatedWindows();
        withoutLine.Endpoints.RemoveAt(1);
        VbCableDiagnosis diagnosis = withoutLine.Diagnose();
        Check(diagnosis, VbCableState.Usable, VbCableConfidence.Confirmed, VbCableAction.None);
        Assert.Equal([LinePlaybackUnavailable], diagnosis.Findings);

        var unknownFormFactor = new SimulatedWindows();
        unknownFormFactor.Endpoints[0] = unknownFormFactor.Endpoints[0] with { FormFactor = null };
        Assert.Equal(VbCableState.PlaybackEndpointMissing, unknownFormFactor.Diagnose().State);
    }

    /// <summary>
    /// The inspection must have no access to display names, so renamed endpoints and localized names cannot change the result. Prevents a later comparison of names.
    /// </summary>
    [Fact]
    public void NamesAreNotPartOfTheIdentity()
    {
        string[] properties = [.. new[] { typeof(WindowsDevice), typeof(WindowsEndpoint), typeof(WindowsDriverPackage), typeof(VbCableDevice), typeof(VbCableEndpoint) }.SelectMany(type => type.GetProperties()).Select(property => property.Name)];
        Assert.DoesNotContain(properties, name => name.Contains("Name", StringComparison.Ordinal) || name.Contains("Description", StringComparison.Ordinal));
    }

    /// <summary>The hardware ID must be compared without case, because Windows does not guarantee one.</summary>
    [Fact]
    public void HardwareIdIgnoresCase()
    {
        var windows = new SimulatedWindows { Devices = { [Cable] = Device("vbaudiovacwdm") } };
        Assert.Equal(VbCableState.Usable, windows.Diagnose().State);
    }

    /// <summary>
    /// Other products of VB-Audio and similar devices must never stand for the standard VB-CABLE, whatever endpoints they have. The IDs are invented: the rule accepts
    /// only the exact ID, so the real ones of the other products do not matter.
    /// </summary>
    /// <param name="hardwareId">The hardware ID of the other product.</param>
    /// <param name="provider">Its provider.</param>
    /// <param name="isVbAudio">Whether it counts as another product of VB-Audio.</param>
    [Theory]
    [InlineData("VBAudioVACWDM_A", "VB-Audio Software", true)]
    [InlineData("VBAudioVACWDM_C", "VB-Audio Software", true)]
    [InlineData("SomeVoicemeeterId", "VB-Audio Software", true)]
    [InlineData("SomeHiFiCableId", "VB-Audio Software", true)]
    [InlineData("XVBAudioVACWDM", "CABLE Input Company", false)]
    [InlineData(@"USB\VID_0001&PID_0002", "My VB-CABLE Fan Club", false)]
    public void OtherProductsAreNotVbCable(string hardwareId, string provider, bool isVbAudio)
    {
        SimulatedWindows windows = Empty();
        windows.Devices[Cable] = Device(hardwareId, provider: provider);
        windows.Devices[Other] = Device(hardwareId, provider: provider);
        windows.Endpoints.AddRange([.. EndpointsOf(Cable), .. EndpointsOf(Other)]);
        windows.Packages.Add(new(hardwareId, new(3, 5, 2, 0)));
        VbCableDiagnosis diagnosis = windows.Diagnose();
        Check(diagnosis, VbCableState.NotInstalled, VbCableConfidence.Confirmed, VbCableAction.OfferInstallation);
        Assert.Equal(isVbAudio, diagnosis.Findings.Contains(OtherProductsPresent));
    }

    /// <summary>Other VB-Audio products beside a healthy VB-CABLE must not disturb its diagnosis.</summary>
    [Fact]
    public void SeveralProductsAreSeparated()
    {
        var windows = new SimulatedWindows { Devices = { [Other] = Device("VBAudioVACWDM_A", version: "1.0.3.5", problem: 22) } };
        windows.Endpoints.AddRange(EndpointsOf(Other, WindowsEndpointState.Disabled));
        VbCableDiagnosis diagnosis = windows.Diagnose();
        Check(diagnosis, VbCableState.Usable, VbCableConfidence.Confirmed, VbCableAction.None);
        Assert.Equal([OtherProductsPresent], diagnosis.Findings);
        Assert.Equal(1, diagnosis.Inventory?.OtherProductCount);
    }

    /// <summary>Two present devices, two candidates for CABLE Input, and a foreign provider must be reported as ambiguous and never lead to a repair.</summary>
    [Fact]
    public void AmbiguousIdentitiesAreReported()
    {
        var twoDevices = new SimulatedWindows { Devices = { [Other] = Device() } };
        var twoInputs = new SimulatedWindows();
        twoInputs.Endpoints.Add(twoInputs.Endpoints[0]);
        var foreign = new SimulatedWindows { Devices = { [Cable] = Device(provider: "Somebody Else") } };
        Assert.All((SimulatedWindows[])[twoDevices, twoInputs, foreign], windows => Check(windows.Diagnose(), VbCableState.AmbiguousIdentity, VbCableConfidence.Confirmed, VbCableAction.ReviewManually));
        Assert.Null(twoDevices.Diagnose().Device);
        Assert.Contains(UnexpectedProvider, foreign.Diagnose().Findings);
    }

    /// <summary>Records of earlier devices and endpoints must be mentioned, but must not count as devices. They remain after every new installation.</summary>
    [Fact]
    public void StaleRecordsAreHarmless()
    {
        var windows = new SimulatedWindows { Devices = { [Other] = Device(isPresent: false, problem: 45) } };
        windows.Endpoints.AddRange([.. EndpointsOf(Other, WindowsEndpointState.NotPresent), .. EndpointsOf(Cable, WindowsEndpointState.NotPresent)]);
        VbCableDiagnosis diagnosis = windows.Diagnose();
        Check(diagnosis, VbCableState.Usable, VbCableConfidence.Confirmed, VbCableAction.None);
        Assert.Equal([StaleRecords], diagnosis.Findings);
        Assert.Equal(6, diagnosis.Inventory?.StaleEndpointCount);
    }

    /// <summary>Only remains of a removed device must neither be a working installation nor a confirmed damage.</summary>
    [Fact]
    public void OnlyStaleRecordsAreIncomplete()
    {
        SimulatedWindows windows = Empty();
        windows.Devices[Cable] = Device(isPresent: false, problem: 45);
        Check(windows.Diagnose(), VbCableState.IncompleteInstallation, VbCableConfidence.Likely, VbCableAction.ReviewManually);
    }

    /// <summary>An older, a newer and an unknown version must be described without claiming that an upgrade is necessary.</summary>
    /// <param name="version">The installed version.</param>
    /// <param name="state">The expected state.</param>
    /// <param name="confidence">The expected reliability.</param>
    /// <param name="finding">The expected fact.</param>
    /// <param name="isUsable">Whether the processing accepts the version.</param>
    [Theory]
    [InlineData("1.0.3.5", VbCableState.PossiblyIncompatible, VbCableConfidence.Likely, DriverOlderThanVerified, false)]
    [InlineData("3.3.1.7", VbCableState.PossiblyIncompatible, VbCableConfidence.Likely, DriverOlderThanVerified, false)]
    [InlineData("3.5.3.0", VbCableState.Usable, VbCableConfidence.Confirmed, DriverNewerThanVerified, true)]
    [InlineData(null, VbCableState.PossiblyIncompatible, VbCableConfidence.Uncertain, DriverVersionUnknown, false)]
    public void VersionsAreDescribed(string? version, VbCableState state, VbCableConfidence confidence, VbCableFinding finding, bool isUsable)
    {
        var windows = new SimulatedWindows { Devices = { [Cable] = Device(version: version) } };
        windows.Packages.Clear();
        if (version is not null) windows.Packages.Add(new(CableId, Version.Parse(version)));
        VbCableDiagnosis diagnosis = windows.Diagnose();
        Assert.Equal((state, confidence, isUsable), (diagnosis.State, diagnosis.Confidence, diagnosis.IsUsableForProcessing));
        Assert.Contains(finding, diagnosis.Findings);
        Assert.DoesNotContain(diagnosis.Action, (VbCableAction[])[VbCableAction.OfferInstallation, VbCableAction.OfferRepair]);
    }

    /// <summary>A package of another version, or none, beside a working driver is only a remark.</summary>
    [Fact]
    public void DifferentPackageIsOnlyARemark()
    {
        var windows = new SimulatedWindows();
        windows.Packages.Add(new(CableId, new(3, 3, 1, 7)));
        VbCableDiagnosis different = windows.Diagnose();
        windows.Packages.Clear();
        VbCableDiagnosis missing = windows.Diagnose();
        Assert.Equal([PackageVersionDiffers], different.Findings);
        Assert.Equal([PackageMissing], missing.Findings);
        Assert.All((VbCableDiagnosis[])[different, missing], diagnosis => Check(diagnosis, VbCableState.Usable, VbCableConfidence.Confirmed, VbCableAction.None));
    }

    /// <summary>A restart that Windows requires for the device itself is a state. A restart for any other reason is only a remark, also when VB-CABLE is missing.</summary>
    [Fact]
    public void RestartIsOnlyAttributedToTheDevice()
    {
        var device = new SimulatedWindows { Devices = { [Cable] = Device(isRestartRequired: true) } };
        Check(device.Diagnose(), VbCableState.RestartRequired, VbCableConfidence.Confirmed, VbCableAction.RestartWindows);

        VbCableDiagnosis unrelated = new SimulatedWindows { IsWaitingForRestart = true }.Diagnose();
        Check(unrelated, VbCableState.Usable, VbCableConfidence.Confirmed, VbCableAction.None);
        Assert.Equal([UnattributedRestartPending], unrelated.Findings);

        SimulatedWindows absent = Empty();
        absent.IsWaitingForRestart = true;
        Check(absent.Diagnose(), VbCableState.NotInstalled, VbCableConfidence.Confirmed, VbCableAction.OfferInstallation);
    }

    /// <summary>A refused access and another error while the devices are read must never look like an absent driver.</summary>
    /// <param name="code">The native error.</param>
    /// <param name="state">The expected state.</param>
    [Theory]
    [InlineData(AccessDenied, VbCableState.InsufficientPermissions)]
    [InlineData(OtherError, VbCableState.InspectionFailed)]
    public void UnreadableDevicesAreNotAbsent(int code, VbCableState state)
    {
        SimulatedWindows windows = Empty();
        windows.Fail(nameof(IWindowsDeviceSource.ListSoundDevices), code);
        VbCableDiagnosis diagnosis = windows.Diagnose();
        Check(diagnosis, state, VbCableConfidence.Uncertain, VbCableAction.InspectAgain);
        Assert.Equal(code == AccessDenied, diagnosis.Findings.Contains(VbCableFinding.AccessDenied));
        Assert.EndsWith($"0x{code:X8}", Assert.Single(diagnosis.Inventory!.Failures).Detail);
    }

    /// <summary>When only one part fails, the others must still be used, and the missing part decides whether a statement is possible.</summary>
    /// <param name="query">The failed query.</param>
    /// <param name="isInstalled">Whether the simulated computer has VB-CABLE.</param>
    /// <param name="state">The expected state.</param>
    /// <param name="finding">The expected remark.</param>
    [Theory]
    [InlineData(nameof(IWindowsDeviceSource.ListEndpoints), true, VbCableState.Unknown, EndpointsUnreadable)]
    [InlineData(nameof(IWindowsDeviceSource.ListSoundPackages), true, VbCableState.Usable, PackagesUnreadable)]
    [InlineData(nameof(IWindowsDeviceSource.ListSoundPackages), false, VbCableState.Unknown, PackagesUnreadable)]
    [InlineData(nameof(IWindowsDeviceSource.AreAudioServicesRunning), true, VbCableState.Usable, AudioServicesUnreadable)]
    [InlineData(nameof(IWindowsDeviceSource.IsRestartPending), true, VbCableState.Usable, SystemRestartUnreadable)]
    public void PartialFailureKeepsTheRest(string query, bool isInstalled, VbCableState state, VbCableFinding finding)
    {
        SimulatedWindows windows = isInstalled ? new() : Empty();
        windows.Fail(query, OtherError);
        VbCableDiagnosis diagnosis = windows.Diagnose();
        Assert.Equal(state, diagnosis.State);
        Assert.Equal([finding], diagnosis.Findings);
        if (state == VbCableState.Unknown) Assert.Equal(VbCableAction.InspectAgain, diagnosis.Action);
    }

    /// <summary>When everything fails, nothing may be claimed or recommended except another inspection.</summary>
    [Fact]
    public void CompleteFailureIsNotAbsence()
    {
        var windows = new SimulatedWindows();
        foreach (MethodInfo query in typeof(IWindowsDeviceSource).GetMethods()) windows.Fail(query.Name, OtherError);
        VbCableDiagnosis diagnosis = windows.Diagnose();
        Check(diagnosis, VbCableState.InspectionFailed, VbCableConfidence.Uncertain, VbCableAction.InspectAgain);
        Assert.Equal(Enum.GetValues<VbCableInspectionPart>(), diagnosis.Inventory!.Failures.Select(failure => failure.Part));
    }

    /// <summary>A device or an endpoint that disappears during the inspection must lower the reliability and never lead to an installation.</summary>
    [Fact]
    public void DisappearingDeviceIsNotAbsence()
    {
        SimulatedWindows device = Empty();
        device.Devices[Cable] = null;
        Check(device.Diagnose(), VbCableState.Unknown, VbCableConfidence.Uncertain, VbCableAction.InspectAgain);

        var endpoint = new SimulatedWindows { HasLostEndpoint = true };
        Check(endpoint.Diagnose(), VbCableState.Usable, VbCableConfidence.Likely, VbCableAction.None);
        endpoint.Endpoints.RemoveAt(0);
        Check(endpoint.Diagnose(), VbCableState.PlaybackEndpointMissing, VbCableConfidence.Uncertain, VbCableAction.InspectAgain);
    }

    /// <summary>Stopped audio services explain missing endpoints, so the driver must not be blamed.</summary>
    [Fact]
    public void StoppedAudioServicesExplainMissingEndpoints()
    {
        var windows = new SimulatedWindows { AreServicesRunning = false };
        windows.Endpoints.Clear();
        VbCableDiagnosis diagnosis = windows.Diagnose();
        Check(diagnosis, VbCableState.Unknown, VbCableConfidence.Uncertain, VbCableAction.InspectAgain);
        Assert.Contains(AudioServicesStopped, diagnosis.Findings);
    }

    /// <summary>An existing endpoint without a known device could be the missing one, so the statement must be uncertain. Old records without a device do not matter.</summary>
    [Fact]
    public void EndpointWithoutDeviceMakesAbsenceUncertain()
    {
        var windows = new SimulatedWindows();
        windows.Endpoints[0] = windows.Endpoints[0] with { DeviceInstanceId = null, State = WindowsEndpointState.Disabled };
        Check(windows.Diagnose(), VbCableState.PlaybackEndpointMissing, VbCableConfidence.Uncertain, VbCableAction.InspectAgain);
        windows.Endpoints[0] = windows.Endpoints[0] with { State = WindowsEndpointState.NotPresent };
        Check(windows.Diagnose(), VbCableState.PlaybackEndpointMissing, VbCableConfidence.Likely, VbCableAction.InspectAgain);
    }

    /// <summary>An architecture without a verified driver must be named. The package has a driver for Arm64, but none of the current version for x86.</summary>
    /// <param name="architecture">The architecture of Windows.</param>
    /// <param name="state">The expected state.</param>
    /// <param name="finding">The expected remark.</param>
    [Theory]
    [InlineData(Architecture.Arm64, VbCableState.Usable, ArchitectureNotVerified)]
    [InlineData(Architecture.X86, VbCableState.PossiblyIncompatible, ArchitectureNotSupported)]
    public void ArchitectureIsConsidered(Architecture architecture, VbCableState state, VbCableFinding finding)
    {
        VbCableDiagnosis diagnosis = VbCableEvaluator.Evaluate(SimulatedCable.Healthy with { Architecture = architecture });
        Assert.Equal(state, diagnosis.State);
        Assert.Equal([finding], diagnosis.Findings);
    }

    /// <summary>
    /// For every combination of incomplete and contradictory information, an installation may only be offered for a confirmed absence, and a repair only for a confirmed
    /// state. Prevents a future rule from turning a doubt into an offer.
    /// </summary>
    [Fact]
    public void DoubtNeverLeadsToAnOffer()
    {
        VbCableDevice?[] devices = [null, .. from isPresent in (bool[])[true, false] from problem in (int?[])[null, 0, 1, 10, 14, 22, 28, 52] from version in (string?[])[null, "1.0.3.5", "3.5.2.0"] select new VbCableDevice(isPresent, problem, version is null ? null : new(version), VbCableEvaluator.ExpectedProvider, null)];
        VbCableInspectionFailure[][] failures = [[], .. Enum.GetValues<VbCableInspectionPart>().Select(part => new[] { new VbCableInspectionFailure(part, false, "") })];
        int installations = 0;
        foreach (VbCableDevice? device in devices)
            foreach (VbCableInspectionFailure[] failure in failures)
                foreach (bool hasPackage in (bool[])[true, false])
                    foreach (bool hasChanged in (bool[])[true, false])
                    {
                        VbCableDiagnosis diagnosis = VbCableEvaluator.Evaluate(new() { Devices = device is null ? [] : [device], Packages = hasPackage ? [new(null)] : [], Failures = failure, HasChangedDuringInspection = hasChanged });
                        if (diagnosis.Confidence == VbCableConfidence.Uncertain || diagnosis.State is VbCableState.Unknown or VbCableState.AmbiguousIdentity or VbCableState.InspectionFailed or VbCableState.InsufficientPermissions)
                            Assert.DoesNotContain(diagnosis.Action, (VbCableAction[])[VbCableAction.OfferInstallation, VbCableAction.OfferRepair, VbCableAction.EnableDevice]);
                        if (diagnosis.Action != VbCableAction.OfferInstallation) continue;
                        installations++;
                        Assert.Equal((VbCableState.NotInstalled, VbCableConfidence.Confirmed, null, false, false), (diagnosis.State, diagnosis.Confidence, device, hasPackage, hasChanged));
                        Assert.DoesNotContain(failure, item => item.Part is VbCableInspectionPart.Devices or VbCableInspectionPart.Packages);
                    }

        Assert.Equal(4, installations); // No failure, or a failure of endpoints, services or the general restart.
    }

    /// <summary>
    /// The native imports of the inspection must be exactly these reading functions. A function that installs, enables, removes or configures anything cannot be
    /// added without changing this list.
    /// </summary>
    [Fact]
    public void OnlyReadingFunctionsAreImported()
    {
        string[] permitted =
        [
            "CM_Get_DevNode_PropertyW", "CM_Get_Device_ID_ListW", "CM_Get_Device_ID_List_SizeW", "CM_Locate_DevNodeW", "CloseServiceHandle", "OpenSCManagerW", "OpenServiceW", "QueryServiceStatus",
            "SetupDiBuildDriverInfoList", "SetupDiCreateDeviceInfoList", "SetupDiDestroyDeviceInfoList", "SetupDiEnumDriverInfoW", "SetupDiGetDriverInfoDetailW",
        ];
        MethodInfo[] imports = [.. typeof(DeviceQueryNative).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)];
        Assert.Equal(permitted, imports.Select(import => import.GetCustomAttribute<DllImportAttribute>()?.EntryPoint).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The sources of the inspection and of the tool must not contain a call that starts a process, writes the registry, opens a stream or changes an endpoint. This only
    /// finds known names, so it supports a review and does not replace it.
    /// </summary>
    [Fact]
    public void SourcesContainNoChangingCalls()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..");
        string[] files =
        [
            .. Directory.GetFiles(Path.Combine(root, "SmartQuietCinema.Core", "VirtualCable"), "*.cs"), .. Directory.GetFiles(Path.Combine(root, "SmartQuietCinema.Tools.VbCableDiagnostics"), "*.cs"),
            .. ((string[])["DeviceQueryNative.cs", "IWindowsDeviceSource.cs", "WindowsDeviceSource.cs", "WindowsVbCable.cs", "WindowsVbCableInspector.cs"]).Select(name => Path.Combine(root, "SmartQuietCinema.Platform.Windows", "Devices", name)),
        ];
        string[] forbidden = ["Process.Start", "ProcessStartInfo", "SetValue", "CreateSubKey", "DeleteSubKey", "DeleteValue", "writable", "AudioClient", "AudioSessionManager", "AudioEndpointVolume", ".Commit", "runas", "File.Delete", "File.Move", "HttpClient", "IPolicyConfig"];
        Assert.All(files, file => Assert.All(forbidden, call => Assert.DoesNotContain(call, File.ReadAllText(file), StringComparison.Ordinal)));
        Assert.DoesNotContain("new StreamWriter", string.Concat(files.Where(file => !file.EndsWith("Program.cs", StringComparison.Ordinal)).Select(File.ReadAllText)), StringComparison.Ordinal);
    }

    /// <summary>Repeated inspections of an unchanged system must give the same diagnosis.</summary>
    [Fact]
    public void RepeatedInspectionsAgree()
    {
        var windows = new SimulatedWindows { IsWaitingForRestart = true };
        string[] results = [.. Enumerable.Range(0, 5).Select(_ => Tools.VbCableDiagnostics.DiagnosticReport.ToJson(windows.Diagnose()))];
        Assert.Single(results.Distinct());
    }

    /// <summary>A canceled inspection must end between two queries and not return a partial inventory as a result.</summary>
    [Fact]
    public void CanceledInspectionThrows() => Assert.Throws<OperationCanceledException>(() => new WindowsVbCableInspector(new SimulatedWindows()).Inspect(new CancellationToken(canceled: true)));

    /// <summary>
    /// The report and the recorded details must contain no instance ID, no name of another manufacturer and no message of an error, because such a message can contain a
    /// path. Every report must state that nothing was changed.
    /// </summary>
    [Fact]
    public void ReportContainsNoPrivateInformation()
    {
        const string Secret = @"C:\Users\Somebody\secret";
        var windows = new SimulatedWindows { Devices = { [Other] = Device("PRIVATE_ID", provider: "Private Manufacturer") } };
        windows.Endpoints.AddRange(EndpointsOf(Other));
        windows.Errors[nameof(IWindowsDeviceSource.ListSoundPackages)] = new InvalidOperationException(Secret);
        VbCableDiagnosis diagnosis = windows.Diagnose();
        string text = Tools.VbCableDiagnostics.DiagnosticReport.ToText(diagnosis), json = Tools.VbCableDiagnostics.DiagnosticReport.ToJson(diagnosis);
        Assert.All((string[])[text, json], report => Assert.All((string[])[Secret, "Somebody", "PRIVATE_ID", "Private Manufacturer", "MEDIA"], secret => Assert.DoesNotContain(secret, report, StringComparison.OrdinalIgnoreCase)));
        Assert.Contains("No changes were made to the system", text);
        Assert.Contains("\"SystemChanged\": false", json);
        Assert.Contains("Not inspected: Packages (InvalidOperationException 0x", text);
    }

    /// <summary>The report must explain every state and every recommendation, also for a diagnosis without an inventory, and say that a failure is no absence.</summary>
    [Fact]
    public void ReportExplainsEveryState()
    {
        foreach (VbCableState state in Enum.GetValues<VbCableState>())
            foreach (VbCableAction action in Enum.GetValues<VbCableAction>())
                Assert.Contains($"{state} - ", Tools.VbCableDiagnostics.DiagnosticReport.ToText(new(state, VbCableConfidence.Uncertain, action, [], false)));
        Assert.All((VbCableState[])[VbCableState.Unknown, VbCableState.InspectionFailed, VbCableState.InsufficientPermissions], state => Assert.Contains("does not mean that VB-CABLE is missing", Tools.VbCableDiagnostics.DiagnosticReport.ToText(new(state, VbCableConfidence.Uncertain, VbCableAction.InspectAgain, [], false))));
    }

    /// <summary>Creates a system without VB-CABLE.</summary>
    /// <returns>The system.</returns>
    private static SimulatedWindows Empty()
    {
        var windows = new SimulatedWindows();
        windows.Devices.Clear();
        windows.Endpoints.Clear();
        windows.Packages.Clear();
        return windows;
    }

    /// <summary>Compares the conclusion.</summary>
    /// <param name="diagnosis">The diagnosis.</param>
    /// <param name="state">The expected state.</param>
    /// <param name="confidence">The expected reliability.</param>
    /// <param name="action">The expected recommendation.</param>
    private static void Check(VbCableDiagnosis diagnosis, VbCableState state, VbCableConfidence confidence, VbCableAction action) => Assert.Equal((state, confidence, action), (diagnosis.State, diagnosis.Confidence, diagnosis.Action));
}
