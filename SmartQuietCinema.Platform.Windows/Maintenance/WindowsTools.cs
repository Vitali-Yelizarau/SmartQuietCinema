using System.Diagnostics;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Platform.Windows.Maintenance;

/// <summary>Opens parts of Windows with its own programs. Their full paths are used, so no file beside the application can replace them.</summary>
public sealed class WindowsTools : IWindowsTools
{
    /// <summary>An immediate restart. Without "/f" and without a delay, which would imply it, Windows ends no program by force.</summary>
    private const string RestartArguments = "/r /t 0";

    /// <inheritdoc />
    public void Restart() => Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), RestartArguments) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();

    /// <inheritdoc />
    public void OpenDeviceManager() => Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "devmgmt.msc")) { UseShellExecute = true })?.Dispose();
}
