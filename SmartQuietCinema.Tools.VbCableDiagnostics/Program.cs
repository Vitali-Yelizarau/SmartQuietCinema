using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Platform.Windows.Devices;
using SmartQuietCinema.Tools.VbCableDiagnostics;

// Reports the state of the standard VB-CABLE. The tool has no command that changes anything in the system. It does not start the application and does not use its
// log or its settings. The only file it can write is the report that the user names, and only if that file does not exist.
const int Usable = 0, NotUsable = 1, Undetermined = 2, WrongArguments = 3;
const string JsonOption = "--json";

if (args is not ([] or [JsonOption, _]))
{
    Console.Error.WriteLine($"Usage: SmartQuietCinema.Tools.VbCableDiagnostics [{JsonOption} <new file>]");
    return WrongArguments;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

try
{
    VbCableDiagnosis diagnosis = await WindowsVbCable.CreateDiagnostics(TimeProvider.System).DiagnoseAsync(cancellation.Token);
    Console.Write(DiagnosticReport.ToText(diagnosis));
    if (args is [_, string path])
    {
        // CreateNew fails for an existing file, so no evidence can be overwritten.
        await using var file = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write));
        await file.WriteAsync(DiagnosticReport.ToJson(diagnosis));
        Console.WriteLine("The JSON report was written to the file that you named.");
    }

    return diagnosis.State switch
    {
        VbCableState.Usable => Usable,
        VbCableState.Unknown or VbCableState.InspectionFailed or VbCableState.InsufficientPermissions => Undetermined,
        _ => NotUsable,
    };
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Canceled. Nothing was changed.");
    return Undetermined;
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
{
    Console.Error.WriteLine($"The JSON report was not written: {exception.Message}");
    return Undetermined;
}
