using System.ComponentModel;
using System.Runtime.InteropServices;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>Finds the disabled CABLE Input with the rules of the inspection and enables it. No other endpoint can be reached through this class.</summary>
/// <remarks>
/// CABLE Input is the only playback endpoint with the form factor of speakers below the only present device with the exact hardware ID of VB-CABLE. Names and stored
/// identifiers are never used. CABLE Output and CABLE In 16ch keep their state.
/// </remarks>
/// <param name="source">The queries of Windows.</param>
/// <param name="control">The function that enables an endpoint.</param>
internal sealed class WindowsVbCableInputEnabler(IWindowsDeviceSource source, IWindowsEndpointControl control) : IVbCableDeviceEnabler
{
    private const int NotSupported = 50; // ERROR_NOT_SUPPORTED, when this Windows version does not offer the function.
    private const int NoProblem = 0;
    private const int Win32Facility = 0x0007; // FACILITY_WIN32: the lower half of such an HRESULT is a Win32 error.

    private readonly WindowsVbCableInspector _inspector = new(source);

    /// <inheritdoc />
    public VbCableEnableReport Enable(Func<VbCableDiagnosis, bool> mayStart, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mayStart);
        VbCableDiagnosis diagnosis = VbCableEvaluator.Evaluate(_inspector.Inspect(cancellationToken, out string? instanceId));
        if (diagnosis.State != VbCableState.EndpointDisabled || instanceId is null || !VbCableEvaluator.IsExpectedProvider(diagnosis.Device?.Provider)) return new(diagnosis, VbCableTarget.NotSearched);

        VbCableEnableReport report = Find(diagnosis, instanceId, out string? endpointId);
        if (report.Target != VbCableTarget.Confirmed || !mayStart(diagnosis)) return report;
        int result;
        try { result = control.Enable(endpointId!); }
        // The component was not reached, so Windows was not called.
        catch (PlatformNotSupportedException) { return report with { NativeError = NotSupported, NativeResult = NotSupported }; }
        catch (COMException exception) { result = exception.HResult; }
        return report with { WasCalled = true, NativeError = ToError(result), NativeResult = result };
    }

    /// <summary>Reads the device and its endpoints again and finds the only possible target.</summary>
    /// <param name="diagnosis">The diagnosis before.</param>
    /// <param name="instanceId">The instance ID of the device from the same inspection.</param>
    /// <param name="endpointId">The ID of CABLE Input, or null.</param>
    /// <returns>The target.</returns>
    private VbCableEnableReport Find(VbCableDiagnosis diagnosis, string instanceId, out string? endpointId)
    {
        endpointId = null;
        try
        {
            WindowsDevice? device = source.ReadDevice(instanceId);
            if (device is not { IsPresent: true }) return new(diagnosis, VbCableTarget.Missing);
            if (!WindowsVbCableInspector.IsStandardCable(device) || !VbCableEvaluator.IsExpectedProvider(device.Provider) || device.ProblemCode != NoProblem) return new(diagnosis, VbCableTarget.Changed);

            WindowsEndpoint[] inputs = [.. source.ListEndpoints(out _).Where(endpoint => endpoint is { IsPlayback: true, FormFactor: WindowsVbCableInspector.SpeakersFormFactor, State: not WindowsEndpointState.NotPresent }
                && string.Equals(endpoint.DeviceInstanceId, instanceId, StringComparison.OrdinalIgnoreCase))];
            if (inputs.Length == 0) return new(diagnosis, VbCableTarget.Missing);
            if (inputs is not [{ Id: string id, State: WindowsEndpointState state }]) return new(diagnosis, VbCableTarget.Changed);
            if (state != WindowsEndpointState.Disabled) return new(diagnosis, state == WindowsEndpointState.Active ? VbCableTarget.AlreadyEnabled : VbCableTarget.Changed);
            endpointId = id;
            return new(diagnosis, VbCableTarget.Confirmed);
        }
        catch (Exception exception) when (exception is Win32Exception or COMException or UnauthorizedAccessException)
        {
            return new(diagnosis, VbCableTarget.Unreadable) { NativeResult = exception is Win32Exception native ? native.NativeErrorCode : exception.HResult };
        }
    }

    /// <summary>Converts an HRESULT.</summary>
    /// <param name="result">The HRESULT.</param>
    /// <returns>The Win32 error if it contains one, the unchanged value of any other failure, or null for a success.</returns>
    private static int? ToError(int result)
    {
        const int FacilityShift = 16, FacilityMask = 0x1FFF, CodeMask = 0xFFFF;
        if (result >= 0) return null;
        return ((result >> FacilityShift) & FacilityMask) == Win32Facility ? result & CodeMask : result;
    }
}
