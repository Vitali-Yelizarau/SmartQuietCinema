using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Platform.Windows.Elevation;

/// <summary>Starts the helper beside the application with the UAC dialog of Windows.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsVbCableHelper : IVbCableHelper
{
    /// <summary>The file name of the helper.</summary>
    public const string FileName = "SmartQuietCinema.Helper.exe";

    private static string HelperPath => Path.Combine(AppContext.BaseDirectory, FileName);

    /// <inheritdoc />
    public VbCableHelperProblem? FindProblem() => !File.Exists(HelperPath) ? VbCableHelperProblem.Missing : ProtectedFolder.IsProtected(AppContext.BaseDirectory) ? null : VbCableHelperProblem.Unprotected;

    /// <inheritdoc />
    public bool IsOperationRunning() => MaintenanceLock.IsHeld(MaintenanceLock.DeviceName) || new WindowsVbCableSetupProgram().IsRunning();

    /// <inheritdoc />
    public Task<VbCableHelperReport> RunAsync(VbCableHelperRequest request, Action onStarted) => Task.Run(async () =>
    {
        // Windows shows the dialog only for a start through the shell. The call returns when the user has answered.
        var start = new ProcessStartInfo(HelperPath) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = AppContext.BaseDirectory };
        foreach (string argument in request.ToArguments()) start.ArgumentList.Add(argument);
        try
        {
            using Process? process = Process.Start(start);
            if (process is null) return new VbCableHelperReport(null);
            onStarted();
            await process.WaitForExitAsync().ConfigureAwait(false);
            return new(VbCableHelperResult.FromExitCode(process.ExitCode));
        }
        catch (Win32Exception exception) { return new(null, exception.NativeErrorCode); }
    });
}
