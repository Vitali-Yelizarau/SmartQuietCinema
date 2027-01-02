using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>
    /// Explains in the application log why VB-CABLE cannot be used. The list of outputs contains only active endpoints, so it cannot tell a missing driver from a
    /// disabled one.
    /// </summary>
    /// <param name="diagnostics">Runs the inspection.</param>
    /// <param name="log">The application log. It receives no names, IDs or versions of other devices.</param>
    public sealed class VbCableLog(VbCableDiagnostics diagnostics, IDiagnosticLog log)
    {
        private const string UnknownVersion = "-";
        private readonly Lock _lock = new();
        private (VbCableState, VbCableConfidence, Version?)? _last;

        /// <summary>Inspects the system in the background and records the result, unless the last entry says the same.</summary>
        /// <returns>The end of the work. It never fails, so the caller does not have to wait for it.</returns>
        public async Task<VbCableDiagnosis?> ExplainAsync()
        {
            try
            {
                VbCableDiagnosis diagnosis = await diagnostics.DiagnoseAsync().ConfigureAwait(false);
                var current = (diagnosis.State, diagnosis.Confidence, diagnosis.Device?.DriverVersion);
                lock (_lock)
                {
                    if (_last == current) return diagnosis;
                    _last = current;
                }

                log.Write(LogEvents.VbCableInspected, diagnosis.State, diagnosis.Confidence, diagnosis.Device?.DriverVersion?.ToString() ?? UnknownVersion);
                return diagnosis;
            }
            catch (Exception exception)
            {
                log.Write(LogEvents.OperationFailed, exception, LogOperation.VbCableInspection);
                return null;
            }
        }
    }
}
