using System.Diagnostics;
using System.Runtime.Versioning;

namespace SmartQuietCinema.Maui.WinUI.SingleInstance;

/// <summary>
/// Receives the request of the installer to close this application, as if the user had closed the window: processing stops, the outputs are restored, and questions
/// stay possible.
/// </summary>
/// <remarks>
/// The event belongs to the current user and the current Windows session. It does not take part in the decision which process operates. Its name is fixed in the
/// script of the installer. An application without it, for example an older version, does not react, and the installer then asks the user to close it.
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed class CloseRequest : IDisposable
{
    private readonly EventWaitHandle? _event;
    private RegisteredWaitHandle? _registration;

    /// <summary>Creates the event.</summary>
    /// <param name="name">The common part of the object names, which is also the name of the gate.</param>
    public CloseRequest(string name)
    {
        try { _event = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Close", new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true }); }
        catch (Exception exception) when (exception is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException) { Debug.WriteLine($"[SmartQuietCinema] The installer cannot ask this application to close: {exception}"); }
    }

    /// <summary>Begins to react.</summary>
    /// <param name="close">Closes the window. It is called on another thread, once for each request.</param>
    public void Start(Action close)
    {
        if (_event is not null) _registration ??= ThreadPool.RegisterWaitForSingleObject(_event, (_, _) => close(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _registration?.Unregister(null);
        _event?.Dispose();
    }
}
