using System.Runtime.InteropServices;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>Draws the conclusion from an inspection. It depends only on the inventory, so the same inventory always gives the same diagnosis.</summary>
    /// <remarks>
    /// The rules are ordered: a doubt about the information comes before any statement about the driver, and the cause comes before its consequences, for example
    /// a disabled device before its missing endpoints. An absence is only stated when everything that could prove a presence was read.
    /// </remarks>
    public static class VbCableEvaluator
    {
        /// <summary>The provider in every driver package of the manufacturer.</summary>
        public const string ExpectedProvider = "VB-Audio Software";

        // Problem codes of the Windows Device Manager from cfg.h.
        private const int NoProblem = 0;
        private const int NotConfigured = 1;
        private const int NeedsRestart = 14;
        private const int ReinstallRequired = 18;
        private const int Disabled = 22;
        private const int FailedInstallation = 28;

        /// <summary>Checks the provider of a driver. An unknown one is never trusted.</summary>
        /// <param name="provider">The provider, or null when it is unknown.</param>
        /// <returns>Whether the driver comes from the manufacturer of VB-CABLE.</returns>
        public static bool IsExpectedProvider(string? provider) => string.Equals(provider, ExpectedProvider, StringComparison.OrdinalIgnoreCase);

        /// <summary>Evaluates an inventory.</summary>
        /// <param name="inventory">What the inspection found.</param>
        /// <returns>The diagnosis.</returns>
        public static VbCableDiagnosis Evaluate(VbCableInventory inventory)
        {
            ArgumentNullException.ThrowIfNull(inventory);
            VbCableDevice[] present = [.. inventory.Devices.Where(device => device.IsPresent)];
            SortedSet<VbCableFinding> findings = [.. FindGeneral(inventory)];
            if (present.Length > 1) findings.Add(VbCableFinding.SeveralDevices);
            VbCableDevice? device = present.Length == 1 ? present[0] : null;
            if (device is not null) findings.UnionWith([.. FindDevice(device), .. FindPackages(inventory, device), .. FindEndpoints(inventory)]);

            (VbCableState state, VbCableConfidence confidence, VbCableAction action) = Decide(inventory, device, findings);
            return new(state, confidence, action, [.. findings], IsUsableForProcessing(inventory, device)) { Device = device, Inventory = inventory };
        }

        /// <summary>Creates the diagnosis for an inspection that did not end in time. It says nothing about the driver.</summary>
        /// <returns>The diagnosis.</returns>
        public static VbCableDiagnosis CreateTimeout() => new(VbCableState.InspectionFailed, VbCableConfidence.Uncertain, VbCableAction.InspectAgain, [VbCableFinding.TimedOut], false);

        /// <summary>
        /// Checks that a diagnosis is the conclusion of its own inventory, so that a mixed or manually composed one cannot authorize anything. A diagnosis without an
        /// inventory can only state that the inspection failed.
        /// </summary>
        /// <param name="diagnosis">The diagnosis.</param>
        /// <returns>Whether it is free of contradictions.</returns>
        public static bool IsConsistent(VbCableDiagnosis diagnosis)
        {
            ArgumentNullException.ThrowIfNull(diagnosis);
            if (diagnosis.Inventory is null) return diagnosis is { State: VbCableState.InspectionFailed, IsUsableForProcessing: false };
            VbCableDiagnosis expected = Evaluate(diagnosis.Inventory);
            return (expected.State, expected.Confidence, expected.Action, expected.IsUsableForProcessing) == (diagnosis.State, diagnosis.Confidence, diagnosis.Action, diagnosis.IsUsableForProcessing)
                && expected.Findings.SequenceEqual(diagnosis.Findings);
        }

        /// <summary>Selects the overall state, its confidence and the recommendation.</summary>
        /// <param name="inventory">What the inspection found.</param>
        /// <param name="device">The only present device, or null.</param>
        /// <param name="findings">All facts and doubts.</param>
        /// <returns>The conclusion.</returns>
        private static (VbCableState State, VbCableConfidence Confidence, VbCableAction Action) Decide(VbCableInventory inventory, VbCableDevice? device, SortedSet<VbCableFinding> findings)
        {
            VbCableInspectionFailure? unreadable = inventory.Failures.FirstOrDefault(failure => failure.Part == VbCableInspectionPart.Devices);
            if (unreadable is not null) return (unreadable.IsAccessDenied ? VbCableState.InsufficientPermissions : VbCableState.InspectionFailed, VbCableConfidence.Uncertain, VbCableAction.InspectAgain);
            if (findings.Contains(VbCableFinding.SeveralDevices) || findings.Contains(VbCableFinding.UnexpectedProvider)) return (VbCableState.AmbiguousIdentity, VbCableConfidence.Confirmed, VbCableAction.ReviewManually);
            if (device is null) return DecideWithoutDevice(inventory, findings);

            VbCableConfidence deviceConfidence = inventory.HasChangedDuringInspection ? VbCableConfidence.Likely : VbCableConfidence.Confirmed;
            if (findings.Contains(VbCableFinding.DeviceStatusUnknown)) return (VbCableState.Unknown, VbCableConfidence.Uncertain, VbCableAction.InspectAgain);
            if (findings.Contains(VbCableFinding.DeviceDisabled)) return (VbCableState.DeviceDisabled, deviceConfidence, VbCableAction.EnableDevice);
            if (findings.Contains(VbCableFinding.DeviceRestartRequired)) return (VbCableState.RestartRequired, deviceConfidence, VbCableAction.RestartWindows);
            if (findings.Contains(VbCableFinding.DeviceProblem))
                return (VbCableState.DeviceProblem, deviceConfidence, device.ProblemCode is NotConfigured or ReinstallRequired or FailedInstallation ? VbCableAction.OfferRepair : VbCableAction.ReviewManually);
            if (findings.Contains(VbCableFinding.DriverOlderThanVerified) || findings.Contains(VbCableFinding.ArchitectureNotSupported)) return (VbCableState.PossiblyIncompatible, VbCableConfidence.Likely, VbCableAction.ReviewManually);
            if (findings.Contains(VbCableFinding.DriverVersionUnknown)) return (VbCableState.PossiblyIncompatible, VbCableConfidence.Uncertain, VbCableAction.ReviewManually);
            return DecideByEndpoints(inventory, findings);
        }

        /// <summary>Decides when no device is present. Only completely read lists of devices and packages prove that VB-CABLE is not installed.</summary>
        /// <param name="inventory">What the inspection found.</param>
        /// <param name="findings">All facts and doubts.</param>
        /// <returns>The conclusion.</returns>
        private static (VbCableState State, VbCableConfidence Confidence, VbCableAction Action) DecideWithoutDevice(VbCableInventory inventory, SortedSet<VbCableFinding> findings)
        {
            if (inventory.HasChangedDuringInspection || findings.Contains(VbCableFinding.PackagesUnreadable)) return (VbCableState.Unknown, VbCableConfidence.Uncertain, VbCableAction.InspectAgain);
            if (inventory.Packages.Count > 0) return (VbCableState.PackageWithoutDevice, VbCableConfidence.Confirmed, VbCableAction.OfferRepair);
            // A record of a removed device without a package can remain after an installation that was removed normally, so this is no proof of a damage.
            if (inventory.Devices.Count > 0) return (VbCableState.IncompleteInstallation, VbCableConfidence.Likely, VbCableAction.ReviewManually);
            return (VbCableState.NotInstalled, VbCableConfidence.Confirmed, VbCableAction.OfferInstallation);
        }

        /// <summary>Decides for a working device with a suitable driver. Missing endpoints prove nothing while the audio services do not run.</summary>
        /// <param name="inventory">What the inspection found.</param>
        /// <param name="findings">All facts and doubts.</param>
        /// <returns>The conclusion.</returns>
        private static (VbCableState State, VbCableConfidence Confidence, VbCableAction Action) DecideByEndpoints(VbCableInventory inventory, SortedSet<VbCableFinding> findings)
        {
            if (findings.Contains(VbCableFinding.EndpointsUnreadable) || findings.Contains(VbCableFinding.AudioServicesStopped)) return (VbCableState.Unknown, VbCableConfidence.Uncertain, VbCableAction.InspectAgain);
            if (findings.Contains(VbCableFinding.SeveralPlaybackEndpoints) || findings.Contains(VbCableFinding.SeveralRecordingEndpoints)) return (VbCableState.AmbiguousIdentity, VbCableConfidence.Confirmed, VbCableAction.ReviewManually);

            bool isPlaybackMissing = findings.Contains(VbCableFinding.PlaybackMissing), isRecordingMissing = findings.Contains(VbCableFinding.RecordingMissing);
            if (isPlaybackMissing || isRecordingMissing)
            {
                // Windows creates the endpoints some time after the device, so their absence can be temporary after a start or an installation.
                VbCableConfidence confidence = inventory.HasChangedDuringInspection || inventory.UnattributedEndpointCount > 0 || inventory.AreAudioServicesRunning is null ? VbCableConfidence.Uncertain : VbCableConfidence.Likely;
                return (isPlaybackMissing && isRecordingMissing ? VbCableState.IncompleteInstallation : isPlaybackMissing ? VbCableState.PlaybackEndpointMissing : VbCableState.RecordingEndpointMissing, confidence, VbCableAction.InspectAgain);
            }

            bool isCertain = !inventory.HasChangedDuringInspection && !findings.Contains(VbCableFinding.ProviderUnknown);
            // Processing records CABLE Input in loopback and never opens CABLE Output, so a disabled CABLE Output stays a fact and is no defect.
            if (findings.Contains(VbCableFinding.PlaybackDisabled)) return (VbCableState.EndpointDisabled, isCertain ? VbCableConfidence.Confirmed : VbCableConfidence.Likely, VbCableAction.EnableEndpoint);
            return (VbCableState.Usable, isCertain ? VbCableConfidence.Confirmed : VbCableConfidence.Likely, VbCableAction.None);
        }

        /// <summary>
        /// Applies the same conditions as <see cref="VirtualEndpointSelector"/>, except the sample format and recording applications, which change while the
        /// computer is used. The provider is not a condition of the processing either.
        /// </summary>
        /// <param name="inventory">What the inspection found.</param>
        /// <param name="device">The only present device, or null.</param>
        /// <returns>Whether processing could use the device.</returns>
        private static bool IsUsableForProcessing(VbCableInventory inventory, VbCableDevice? device)
            => device is { ProblemCode: NoProblem } && device.DriverVersion >= VirtualEndpointSelector.MinimumVbCableDriverVersion
                && inventory.Endpoints.Count(endpoint => endpoint is { Kind: VbCableEndpointKind.Playback, State: VbCableEndpointState.Active }) == 1;

        /// <summary>Collects the findings that do not depend on a present device.</summary>
        /// <param name="inventory">What the inspection found.</param>
        /// <returns>The findings.</returns>
        private static IEnumerable<VbCableFinding> FindGeneral(VbCableInventory inventory)
        {
            foreach (VbCableInspectionFailure failure in inventory.Failures)
            {
                yield return failure.Part switch
                {
                    VbCableInspectionPart.Devices => VbCableFinding.DevicesUnreadable,
                    VbCableInspectionPart.Endpoints => VbCableFinding.EndpointsUnreadable,
                    VbCableInspectionPart.Packages => VbCableFinding.PackagesUnreadable,
                    VbCableInspectionPart.AudioServices => VbCableFinding.AudioServicesUnreadable,
                    _ => VbCableFinding.SystemRestartUnreadable,
                };
                if (failure.IsAccessDenied) yield return VbCableFinding.AccessDenied;
            }

            if (inventory.HasChangedDuringInspection) yield return VbCableFinding.ChangedDuringInspection;
            if (inventory.AreAudioServicesRunning == false) yield return VbCableFinding.AudioServicesStopped;
            if (inventory.IsSystemRestartPending == true) yield return VbCableFinding.UnattributedRestartPending;
            if (inventory.UnattributedEndpointCount > 0) yield return VbCableFinding.UnattributedEndpoints;
            if (inventory.OtherProductCount > 0) yield return VbCableFinding.OtherProductsPresent;
            if (inventory.StaleEndpointCount > 0 || inventory.Devices.Any(device => !device.IsPresent)) yield return VbCableFinding.StaleRecords;
            // The package of the manufacturer contains current drivers for x64 and Arm64 only. The project has verified x64.
            if (inventory.Architecture != Architecture.X64) yield return inventory.Architecture == Architecture.Arm64 ? VbCableFinding.ArchitectureNotVerified : VbCableFinding.ArchitectureNotSupported;
        }

        /// <summary>Collects the findings about the present device and its driver.</summary>
        /// <param name="device">The device.</param>
        /// <returns>The findings.</returns>
        private static IEnumerable<VbCableFinding> FindDevice(VbCableDevice device)
        {
            if (device.Provider is null) yield return VbCableFinding.ProviderUnknown;
            else if (!IsExpectedProvider(device.Provider)) yield return VbCableFinding.UnexpectedProvider;

            if (device.ProblemCode is null) yield return VbCableFinding.DeviceStatusUnknown;
            else if (device.ProblemCode == Disabled) yield return VbCableFinding.DeviceDisabled;
            else if (device.ProblemCode is not (NoProblem or NeedsRestart)) yield return VbCableFinding.DeviceProblem;
            if (device.ProblemCode == NeedsRestart || device.IsRestartRequired == true) yield return VbCableFinding.DeviceRestartRequired;

            if (device.DriverVersion is null) yield return VbCableFinding.DriverVersionUnknown;
            else if (device.DriverVersion < VirtualEndpointSelector.MinimumVbCableDriverVersion) yield return VbCableFinding.DriverOlderThanVerified;
            else if (device.DriverVersion > VirtualEndpointSelector.MinimumVbCableDriverVersion) yield return VbCableFinding.DriverNewerThanVerified;
        }

        /// <summary>Compares the installed driver with the packages that Windows keeps. A difference is no reason for an upgrade.</summary>
        /// <param name="inventory">What the inspection found.</param>
        /// <param name="device">The present device.</param>
        /// <returns>The findings.</returns>
        private static IEnumerable<VbCableFinding> FindPackages(VbCableInventory inventory, VbCableDevice device)
        {
            if (inventory.Failures.Any(failure => failure.Part == VbCableInspectionPart.Packages)) yield break;
            if (inventory.Packages.Count == 0) yield return VbCableFinding.PackageMissing;
            else if (device.DriverVersion is not null && inventory.Packages.Any(package => package.Version is not null && package.Version != device.DriverVersion)) yield return VbCableFinding.PackageVersionDiffers;
        }

        /// <summary>Collects the findings about the endpoints of the present device. Nothing is stated about endpoints that could not be read.</summary>
        /// <param name="inventory">What the inspection found.</param>
        /// <returns>The findings.</returns>
        private static IEnumerable<VbCableFinding> FindEndpoints(VbCableInventory inventory)
        {
            if (inventory.Failures.Any(failure => failure.Part == VbCableInspectionPart.Endpoints)) yield break;
            VbCableEndpointState[] playback = [.. Existing(VbCableEndpointKind.Playback)], recording = [.. Existing(VbCableEndpointKind.Recording)], line = [.. Existing(VbCableEndpointKind.LinePlayback)];

            if (playback.Length > 1) yield return VbCableFinding.SeveralPlaybackEndpoints;
            else if (playback.Length == 0) yield return VbCableFinding.PlaybackMissing;
            else if (playback[0] == VbCableEndpointState.Disabled) yield return VbCableFinding.PlaybackDisabled;

            if (recording.Length > 1) yield return VbCableFinding.SeveralRecordingEndpoints;
            else if (recording.Length == 0) yield return VbCableFinding.RecordingMissing;
            else if (recording[0] == VbCableEndpointState.Disabled) yield return VbCableFinding.RecordingDisabled;

            if (!line.Contains(VbCableEndpointState.Active)) yield return VbCableFinding.LinePlaybackUnavailable;

            // VB-CABLE has no connector, so an unplugged endpoint cannot be used and counts as missing.
            IEnumerable<VbCableEndpointState> Existing(VbCableEndpointKind kind) => inventory.Endpoints.Where(endpoint => endpoint.Kind == kind && endpoint.State is (VbCableEndpointState.Active or VbCableEndpointState.Disabled)).Select(endpoint => endpoint.State);
        }
    }
}
