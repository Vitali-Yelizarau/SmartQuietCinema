using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Reads what the system knows about the standard VB-CABLE.</summary>
    /// <remarks>
    /// An implementation only reads. It never installs, enables, restarts or changes a device, a driver, a setting or a file, never opens an audio stream and never
    /// asks for higher rights. It blocks the calling thread, so it must not be called from the thread of the user interface or from an audio callback.
    /// </remarks>
    public interface IVbCableInspector
    {
        /// <summary>Inspects the system once.</summary>
        /// <param name="cancellationToken">Ends the inspection between two queries. A running query of the system cannot be interrupted.</param>
        /// <returns>The findings. A failed part is listed in <see cref="VbCableInventory.Failures"/> and does not throw.</returns>
        /// <exception cref="OperationCanceledException">The inspection was canceled.</exception>
        VbCableInventory Inspect(CancellationToken cancellationToken);
    }
}
