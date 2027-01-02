using System.ComponentModel;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Platform.Windows.Devices;

/// <summary>Finds the disabled VB-CABLE device with the rules of the inspection and enables it with <c>CM_Enable_DevNode</c>.</summary>
/// <remarks>
/// It is responsible for the identity of the device and for the answer of Windows, not for the consent, the state of the application or the success. Windows offers no function
/// that compares the identity and enables the device in one step. Therefore the handle is opened first and the device is read again afterwards, so that only the decision
/// lies between the last check and the call.
/// </remarks>
/// <param name="source">The queries of Windows.</param>
/// <param name="control">The functions that change a device.</param>
internal sealed class WindowsVbCableDeviceEnabler(IWindowsDeviceSource source, IWindowsDeviceControl control) : IVbCableDeviceEnabler
{
    // Results of the Configuration Manager from cfgmgr32.h.
    private const uint Success = 0;
    private const uint NoSuchDevice = 0x0D;
    private const uint NeedsRestart = 0x22;

    private const uint GeneralFailure = 31; // ERROR_GEN_FAILURE, for results without an equivalent.

    // Problem codes of the Windows Device Manager from cfg.h.
    private const int NoProblem = 0;
    private const int Disabled = 22;

    private readonly WindowsVbCableInspector _inspector = new(source);

    /// <inheritdoc />
    public VbCableEnableReport Enable(Func<VbCableDiagnosis, bool> mayStart, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mayStart);
        VbCableDiagnosis diagnosis = VbCableEvaluator.Evaluate(_inspector.Inspect(cancellationToken, out string? instanceId));
        if (diagnosis.State != VbCableState.DeviceDisabled || instanceId is null || !VbCableEvaluator.IsExpectedProvider(diagnosis.Device?.Provider)) return new(diagnosis, VbCableTarget.NotSearched);

        uint result = control.Locate(instanceId, out uint node);
        if (result != Success) return new(diagnosis, result == NoSuchDevice ? VbCableTarget.Missing : VbCableTarget.Unreadable) { NativeError = ToError(result), NativeResult = (int)result };

        VbCableEnableReport report = Check(diagnosis, instanceId);
        if (report.Target != VbCableTarget.Confirmed || !mayStart(diagnosis)) return report;
        result = control.Enable(node);
        return report with { WasCalled = true, NativeError = ToError(result), NativeResult = (int)result };
    }

    /// <summary>Reads the device again and compares everything that makes it the right target.</summary>
    /// <param name="diagnosis">The diagnosis before.</param>
    /// <param name="instanceId">The instance ID from the same inspection.</param>
    /// <returns>The target, with the error of Windows if the device could not be read.</returns>
    private VbCableEnableReport Check(VbCableDiagnosis diagnosis, string instanceId)
    {
        try
        {
            WindowsDevice? device = source.ReadDevice(instanceId);
            if (device is not { IsPresent: true }) return new(diagnosis, VbCableTarget.Missing);
            if (!WindowsVbCableInspector.IsStandardCable(device) || !VbCableEvaluator.IsExpectedProvider(device.Provider)) return new(diagnosis, VbCableTarget.Changed);
            return new(diagnosis, device.ProblemCode switch { Disabled => VbCableTarget.Confirmed, NoProblem => VbCableTarget.AlreadyEnabled, _ => VbCableTarget.Changed });
        }
        catch (Win32Exception exception)
        {
            return new(diagnosis, VbCableTarget.Unreadable) { NativeResult = exception.NativeErrorCode };
        }
        catch (UnauthorizedAccessException)
        {
            return new(diagnosis, VbCableTarget.Unreadable) { NativeError = VbCableAttempt.AccessDeniedError };
        }
    }

    /// <summary>Converts a result of the Configuration Manager.</summary>
    /// <param name="result">The result.</param>
    /// <returns>The Win32 error, or null for a success.</returns>
    /// <remarks>Windows has no equivalent for a needed restart and would return the general failure, so the official code for this case is used.</remarks>
    private int? ToError(uint result) => result switch
    {
        Success => null,
        NeedsRestart => VbCableAttempt.RestartRequiredError,
        _ => control.ToWindowsError(result, GeneralFailure) is var error and not 0 ? (int)error : (int)GeneralFailure,
    };
}
