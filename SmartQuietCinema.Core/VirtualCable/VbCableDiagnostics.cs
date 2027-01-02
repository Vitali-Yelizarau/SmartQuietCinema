using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>
    /// Runs inspections away from the calling thread and limits their time. It changes nothing in the system, so it can be repeated at any time. It is meant for a
    /// start, a changed device and a request of the user, not for every refresh of a window.
    /// </summary>
    /// <param name="inspector">Reads the system.</param>
    /// <param name="timeProvider">Measures the time limit.</param>
    /// <param name="timeout">The time limit, or null for <see cref="DefaultTimeout"/>.</param>
    public sealed class VbCableDiagnostics(IVbCableInspector inspector, TimeProvider timeProvider, TimeSpan? timeout = null)
    {
        /// <summary>
        /// The time limit of one inspection. An inspection normally takes less than a second. The limit is much longer, because the first list of driver packages
        /// after a start of Windows has to be read from the disk.
        /// </summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

        private readonly IVbCableInspector _inspector = inspector ?? throw new ArgumentNullException(nameof(inspector));
        private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        private readonly TimeSpan _timeout = timeout ?? DefaultTimeout;
        private readonly Lock _lock = new();
        private Task<VbCableDiagnosis>? _running;

        /// <summary>Inspects the system and evaluates the result.</summary>
        /// <param name="cancellationToken">Ends the wait of this caller.</param>
        /// <returns>The diagnosis. A failed or too long inspection gives <see cref="VbCableState.InspectionFailed"/> and never an absence.</returns>
        /// <exception cref="OperationCanceledException">The caller canceled.</exception>
        /// <remarks>
        /// Simultaneous callers share one inspection. A query of Windows cannot be interrupted, so an inspection that hangs keeps its thread; the next callers wait
        /// for the same one with their own time limit instead of blocking further threads.
        /// </remarks>
        public async Task<VbCableDiagnosis> DiagnoseAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task<VbCableDiagnosis> running;
            lock (_lock) running = _running is { IsCompleted: false } ? _running : _running = Task.Run(Inspect, CancellationToken.None);

            try
            {
                return await running.WaitAsync(_timeout, _timeProvider, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return VbCableEvaluator.CreateTimeout();
            }
        }

        /// <summary>Performs one inspection with its own time limit. An unexpected error becomes a failure of all parts that the state depends on.</summary>
        /// <returns>The diagnosis. It never fails, because nobody may be left to observe the error.</returns>
        private VbCableDiagnosis Inspect()
        {
            using var limit = new CancellationTokenSource(_timeout, _timeProvider);
            try
            {
                return VbCableEvaluator.Evaluate(_inspector.Inspect(limit.Token));
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested)
            {
                return VbCableEvaluator.CreateTimeout();
            }
            catch (Exception exception)
            {
                string detail = $"{exception.GetType().Name} 0x{exception.HResult:X8}";
                return VbCableEvaluator.Evaluate(new() { Failures = [.. Enum.GetValues<VbCableInspectionPart>().Select(part => new VbCableInspectionFailure(part, exception is UnauthorizedAccessException, detail))] });
            }
        }
    }
}
