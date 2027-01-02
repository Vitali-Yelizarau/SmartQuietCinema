using System.Globalization;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Platform.Windows.Elevation;
using SmartQuietCinema.Platform.Windows.Maintenance;

namespace SmartQuietCinema.Helper;

/// <summary>
/// Runs one fixed task and ends. The tasks for VB-CABLE need administrator rights, the tasks for the data of the user do not. It is no service, stays nowhere, shows no window and
/// answers only with its exit code.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description><c>vbcable-enable</c>, <c>vbcable-install "package.zip"</c> and <c>vbcable-remove</c>: see <see cref="VbCableHelperRequest"/>. The exit code is a <see cref="VbCableHelperResult"/>.</description></item>
/// <item><description><c>data-status [format]</c>, <c>data-backup [version]</c>, <c>data-delete-settings</c> and <c>data-delete-logs</c> for the installer: see <see cref="UserDataMaintenance"/>. The exit code is <see cref="DataResult"/> plus the state or an error.</description></item>
/// </list>
/// Everything else ends with <see cref="InvalidArguments"/> and does nothing.
/// </remarks>
public static class Program
{
    /// <summary>The exit code for unknown arguments.</summary>
    public const int InvalidArguments = 2;

    /// <summary>The marker in the exit code of a data task, which separates it from a crash. The script of the installer uses the same value.</summary>
    public const int DataResult = 0x60000000;

    /// <summary>The flag in the exit code of a data task that did not succeed.</summary>
    public const int DataFailed = 0x00010000;

    /// <summary>Runs the task.</summary>
    /// <param name="arguments">The task.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> Main(string[] arguments)
    {
        if (VbCableHelperRequest.TryParse(arguments, out VbCableHelperRequest? request)) return (await WindowsVbCableHelperHost.RunAsync(request)).ToExitCode();
        var data = new UserDataMaintenance(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), TimeProvider.System);
        switch (arguments)
        {
            case ["data-status", string format] when int.TryParse(format, NumberStyles.None, CultureInfo.InvariantCulture, out int recoveryFormat):
                UserDataState state = await WindowsVbCableHelperHost.ExamineVbCableAsync();
                return DataResult | (int)(state | (WindowsSessionUser.IsCurrentUser() ? data.Examine(recoveryFormat) : UserDataState.OtherUser));
            case ["data-backup", string version]: return Change(() => data.Backup(version));
            case ["data-delete-settings"]: return Change(data.DeleteSettings);
            case ["data-delete-logs"]: return Change(data.DeleteLogs);
            default: return InvalidArguments;
        }
    }

    /// <summary>Runs a task that changes data. It does nothing when the user at the screen is another one, because the folder would be the wrong one.</summary>
    /// <param name="change">The task.</param>
    /// <returns>The exit code.</returns>
    private static int Change(Func<bool> change) => DataResult | (WindowsSessionUser.IsCurrentUser() && change() ? 0 : DataFailed);
}
