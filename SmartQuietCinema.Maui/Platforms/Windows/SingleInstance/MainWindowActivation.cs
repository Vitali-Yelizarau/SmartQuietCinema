namespace SmartQuietCinema.Maui.WinUI.SingleInstance;

/// <summary>
/// Passes activation requests from other processes to the main window. A request that arrives before the window exists is kept until then, and
/// requests are ignored once the window is closing.
/// </summary>
/// <remarks>
/// Requests arrive on a pool thread. They must never wait for the user interface: a busy window would otherwise block that thread and delay the
/// end of the application, which waits for running requests.
/// </remarks>
internal sealed class MainWindowActivation
{
    private readonly Lock _lock = new();

    /// <summary>Schedules the activation of the window on its own thread, or null while there is no window.</summary>
    private Action? _scheduleActivation;

    private bool _isRequested;
    private bool _isClosed;

    /// <summary>Requests the activation of the main window. Can be called from any thread and returns without waiting for the window.</summary>
    public void Request()
    {
        Action? schedule;
        lock (_lock)
        {
            if (_isClosed) return;
            schedule = _scheduleActivation;
            _isRequested = schedule is null;
        }

        schedule?.Invoke();
    }

    /// <summary>Connects the main window and handles a request that arrived before it existed.</summary>
    /// <param name="scheduleActivation">Schedules the activation on the thread of the window and returns immediately.</param>
    public void Attach(Action scheduleActivation)
    {
        ArgumentNullException.ThrowIfNull(scheduleActivation);

        bool isRequested;
        lock (_lock)
        {
            if (_isClosed) return;
            _scheduleActivation = scheduleActivation;
            isRequested = _isRequested;
            _isRequested = false;
        }

        if (isRequested) scheduleActivation();
    }

    /// <summary>Ignores all further requests, because the window is closing.</summary>
    public void Close()
    {
        lock (_lock)
        {
            _isClosed = true;
            _scheduleActivation = null;
        }
    }
}
