using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Tools.VbCableDiagnostics;

/// <summary>Formats a diagnosis. It adds no conclusion of its own and contains no device IDs, names, paths or information about other products.</summary>
public static class DiagnosticReport
{
    private const string NoChanges = "No changes were made to the system. The tool only reads.";
    private const string Unknown = "unknown";
    private const int LabelWidth = 24;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>Creates the report for the console.</summary>
    /// <param name="diagnosis">The diagnosis.</param>
    /// <returns>The lines, ended by a line break.</returns>
    public static string ToText(VbCableDiagnosis diagnosis)
    {
        ArgumentNullException.ThrowIfNull(diagnosis);
        VbCableInventory? inventory = diagnosis.Inventory;
        var text = new StringBuilder();
        text.AppendLine("VB-CABLE diagnostics (standard VB-CABLE of VB-Audio Software, recognized by its exact hardware ID)").AppendLine();
        Add("Overall state", $"{diagnosis.State} - {Describe(diagnosis.State)}");
        Add("Confidence", diagnosis.Confidence.ToString());
        Add("Recommended action", $"{diagnosis.Action} - {Describe(diagnosis.Action)}");
        Add("Usable for processing", diagnosis.IsUsableForProcessing ? "yes" : "no");
        text.AppendLine();
        Add("Devices", inventory is null ? Unknown : $"{inventory.Devices.Count(device => device.IsPresent)} present, {inventory.Devices.Count(device => !device.IsPresent)} earlier records");
        Add("Device problem code", diagnosis.Device?.ProblemCode is int problem ? problem == 0 ? "0 (none)" : problem.ToString() : Unknown);
        Add("Driver version", diagnosis.Device?.DriverVersion?.ToString() ?? Unknown);
        Add("Driver provider", diagnosis.Device?.Provider ?? Unknown);
        Add("Driver packages", inventory is null ? Unknown : inventory.Packages.Count == 0 ? "none found" : string.Join(", ", inventory.Packages.Select(package => package.Version?.ToString() ?? Unknown)));
        Add("CABLE Input", DescribeEndpoint(inventory, VbCableEndpointKind.Playback));
        Add("CABLE In 16ch", DescribeEndpoint(inventory, VbCableEndpointKind.LinePlayback));
        Add("CABLE Output", DescribeEndpoint(inventory, VbCableEndpointKind.Recording));
        Add("Audio services", inventory?.AreAudioServicesRunning is bool running ? running ? "running" : "not running" : Unknown);
        Add("Restart for the device", diagnosis.Device?.IsRestartRequired is bool restart ? restart ? "required (reported by Windows)" : "not required (reported by Windows)" : Unknown);
        Add("Restart in general", inventory?.IsSystemRestartPending is bool pending ? pending ? "pending, the reason is unknown" : "not pending" : Unknown);
        Add("Architecture", inventory?.Architecture.ToString() ?? Unknown);
        text.AppendLine().AppendLine(diagnosis.Findings.Count == 0 ? "Findings: none" : "Findings:");
        foreach (VbCableFinding finding in diagnosis.Findings) text.AppendLine($"  {finding}");
        foreach (VbCableInspectionFailure failure in inventory?.Failures ?? []) text.AppendLine($"  Not inspected: {failure.Part} ({failure.Detail})");
        return text.AppendLine().AppendLine(NoChanges).ToString();

        void Add(string label, string value) => text.AppendLine($"{(label + ":").PadRight(LabelWidth)}{value}");
    }

    /// <summary>Creates the report for scripts. The names of states and findings are stable.</summary>
    /// <param name="diagnosis">The diagnosis.</param>
    /// <returns>The JSON document.</returns>
    public static string ToJson(VbCableDiagnosis diagnosis)
    {
        ArgumentNullException.ThrowIfNull(diagnosis);
        return JsonSerializer.Serialize(new { Format = 1, diagnosis.State, diagnosis.Confidence, diagnosis.Action, diagnosis.IsUsableForProcessing, diagnosis.Findings, diagnosis.Inventory, SystemChanged = false }, Json);
    }

    /// <summary>Describes the endpoints of one kind.</summary>
    /// <param name="inventory">What the inspection found, or null.</param>
    /// <param name="kind">The kind.</param>
    /// <returns>The states, or that nothing is known.</returns>
    private static string DescribeEndpoint(VbCableInventory? inventory, VbCableEndpointKind kind)
    {
        if (inventory is null || inventory.Failures.Any(failure => failure.Part is VbCableInspectionPart.Endpoints or VbCableInspectionPart.Devices)) return Unknown;
        string[] states = [.. inventory.Endpoints.Where(endpoint => endpoint.Kind == kind).Select(endpoint => endpoint.State.ToString())];
        return states.Length == 0 ? "not found" : string.Join(", ", states);
    }

    /// <summary>Explains a state in one sentence.</summary>
    /// <param name="state">The state.</param>
    /// <returns>The explanation.</returns>
    private static string Describe(VbCableState state) => state switch
    {
        VbCableState.Usable => "the device, the driver and the endpoints work",
        VbCableState.NotInstalled => "neither a device nor a driver package exists",
        VbCableState.PackageWithoutDevice => "Windows keeps the driver package, but no device exists",
        VbCableState.DeviceDisabled => "the device is disabled, the driver is installed",
        VbCableState.DeviceProblem => "Windows reports a problem of the device",
        VbCableState.PlaybackEndpointMissing => "CABLE Input does not exist",
        VbCableState.RecordingEndpointMissing => "CABLE Output does not exist",
        VbCableState.EndpointDisabled => "an endpoint is disabled in the sound settings",
        VbCableState.IncompleteInstallation => "only remains, or a device without endpoints",
        VbCableState.PossiblyIncompatible => "the driver or the architecture was not verified",
        VbCableState.RestartRequired => "Windows reports that the device needs a restart",
        VbCableState.AmbiguousIdentity => "the findings do not identify one VB-CABLE",
        VbCableState.InsufficientPermissions => "Windows refused the access, this does not mean that VB-CABLE is missing",
        VbCableState.InspectionFailed => "the inspection failed, this does not mean that VB-CABLE is missing",
        _ => "the information is incomplete, this does not mean that VB-CABLE is missing",
    };

    /// <summary>Explains a recommendation in one sentence.</summary>
    /// <param name="action">The recommendation.</param>
    /// <returns>The explanation.</returns>
    private static string Describe(VbCableAction action) => action switch
    {
        VbCableAction.None => "nothing has to be done",
        VbCableAction.InspectAgain => "inspect again later, do not install or repair anything",
        VbCableAction.EnableDevice => "enable the device in the Device Manager, no installation is necessary",
        VbCableAction.EnableEndpoint => "enable the endpoint in the sound settings, no installation is necessary",
        VbCableAction.RestartWindows => "restart Windows when it suits you",
        VbCableAction.ReviewManually => "look at the findings, no automatic step is appropriate",
        VbCableAction.OfferInstallation => "VB-CABLE can be installed, if the user wants it",
        _ => "the setup of the manufacturer can be run again, if the user wants it",
    };
}
