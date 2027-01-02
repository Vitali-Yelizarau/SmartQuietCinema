using System.Runtime.ExceptionServices;

namespace SmartQuietCinema.Maui.Services;

/// <summary>Prepares callbacks that run on the thread of the user interface without an event of a control, for example after a notification of another thread.</summary>
public static class UserInterfaceCallback
{
    /// <summary>
    /// Makes sure that an exception of a callback reaches the handling of fatal errors. WinUI ends the process for an exception in a callback of its dispatcher queue without raising
    /// its event for unhandled exceptions, so nothing would be recorded or restored.
    /// </summary>
    /// <param name="callback">The callback.</param>
    /// <returns>The callback that forwards its exception.</returns>
    /// <remarks>
    /// The exception is thrown again through the synchronization context of the thread, as the runtime does it for a method with "async void". WinUI reports it from there. It is not
    /// handled by this: the application still ends.
    /// </remarks>
    public static Action Observe(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return () =>
        {
            try { callback(); }
            catch (Exception exception) when (SynchronizationContext.Current is not null)
            {
                ExceptionDispatchInfo error = ExceptionDispatchInfo.Capture(exception);
                SynchronizationContext.Current!.Post(_ => error.Throw(), null);
            }
        };
    }
}
