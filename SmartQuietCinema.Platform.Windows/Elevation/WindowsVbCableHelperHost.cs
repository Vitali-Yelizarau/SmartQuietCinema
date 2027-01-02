using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Platform.Windows.Devices;
using SmartQuietCinema.Platform.Windows.Maintenance;

namespace SmartQuietCinema.Platform.Windows.Elevation;

/// <summary>Connects <see cref="VbCableHelperHost"/> with this computer. Only the helper program uses it.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsVbCableHelperHost
{
    private static readonly string ProductFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VB", "CABLE");

    /// <summary>Executes a request.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The result.</returns>
    public static Task<VbCableHelperResult> RunAsync(VbCableHelperRequest request)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var environment = new VbCableHelperEnvironment(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), ProductFolder, new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator), ProtectedFolder.IsProtected,
            () => MaintenanceLock.IsHeld(MaintenanceLock.InstallationName), () => MaintenanceLock.TryHold(MaintenanceLock.DeviceName));
        var host = new VbCableHelperHost(environment, new WindowsVbCableInspector(new WindowsDeviceSource()), WindowsVbCableActivation.Create(TimeProvider.System), new WindowsVbCableSetupProgram(), TimeProvider.System);
        return host.RunAsync(request);
    }

    /// <summary>Tells the uninstaller whether VB-CABLE exists and who installed it. It only reads.</summary>
    /// <returns>The facts.</returns>
    public static async Task<UserDataState> ExamineVbCableAsync()
    {
        VbCableDiagnosis diagnosis = await WindowsVbCable.CreateDiagnostics(TimeProvider.System).DiagnoseAsync().ConfigureAwait(false);
        if (diagnosis.Device is null || !VbCableEvaluator.IsExpectedProvider(diagnosis.Device.Provider)) return UserDataState.None;
        using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? key = machine.OpenSubKey(WindowsVbCableSetupProgram.ProductKey);
        return UserDataState.VbCable | (key?.GetValue(WindowsVbCableSetupProgram.OwnershipValue) is 1 ? UserDataState.VbCableOwned : UserDataState.None);
    }
}
