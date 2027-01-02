using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Enables the disabled device of the standard VB-CABLE. This is the only contract that changes a device.</summary>
    /// <remarks>
    /// The caller cannot name a device. The implementation finds it again by itself, so it needs no stored identifier, and a later helper with administrator rights can
    /// implement the same contract without trusting a value from its caller. It never installs, removes or disables anything and never touches an endpoint, a default device
    /// or the registry. It blocks the calling thread, so it must not be called from the thread of the user interface.
    /// </remarks>
    public interface IVbCableDeviceEnabler
    {
        /// <summary>Finds the only disabled VB-CABLE device, asks for permission and calls the system at most once.</summary>
        /// <param name="mayStart">
        /// Decides with the fresh diagnosis. It is called at most once, as the last step directly before the call, and only for a confirmed target. The system is called only if
        /// it returns true.
        /// </param>
        /// <param name="cancellationToken">Ends the search. It has no influence after <paramref name="mayStart"/> has returned true.</param>
        /// <returns>What was found and what the system answered.</returns>
        /// <exception cref="OperationCanceledException">The search was canceled. Nothing was changed.</exception>
        VbCableEnableReport Enable(Func<VbCableDiagnosis, bool> mayStart, CancellationToken cancellationToken);
    }
}
