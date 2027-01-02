using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Starts the small helper with administrator rights for one task. The application itself never gets these rights.</summary>
    public interface IVbCableHelper
    {
        /// <summary>Checks whether the helper exists and is protected. It only reads.</summary>
        /// <returns>The obstacle, or null.</returns>
        VbCableHelperProblem? FindProblem();

        /// <summary>Shows the UAC dialog of Windows, runs the task and waits for its end.</summary>
        /// <param name="request">The task.</param>
        /// <param name="onStarted">Called when the user has agreed and the helper runs.</param>
        /// <returns>The report. There is no time limit, because the user can take any time for the dialog, and nothing can be undone afterwards.</returns>
        Task<VbCableHelperReport> RunAsync(VbCableHelperRequest request, Action onStarted);
    }

    /// <summary>Finds and checks the package of the manufacturer that the user has downloaded.</summary>
    public interface IVbCablePackageSource
    {
        /// <summary>Looks in the usual folders for exactly the examined package. It never downloads, extracts or starts anything.</summary>
        /// <param name="cancellationToken">Ends the search.</param>
        /// <returns>The package, or null.</returns>
        VbCablePackageFile? Find(CancellationToken cancellationToken);
    }
}
