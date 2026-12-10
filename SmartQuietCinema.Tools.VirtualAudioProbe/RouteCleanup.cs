using System.Runtime.ExceptionServices;

namespace SmartQuietCinema.Tools.VirtualAudioProbe;

/// <summary>
/// Keeps the original route failure and runs every remaining cleanup step, reporting cleanup failures separately so they can never
/// replace the original exception or its stack trace.
/// </summary>
/// <remarks>
/// <c>try/finally</c> and <c>await using</c> let an exception thrown during cleanup replace the exception that was propagating. Here the
/// first failure passed to <see cref="Fail"/> stays primary; each cleanup step is attempted even after earlier steps failed; and
/// <see cref="ThrowIfFailed"/> rethrows the primary failure with its original stack trace. Without a primary failure, cleanup failures
/// are rethrown so they are not lost.
/// </remarks>
/// <param name="log">Destination of the cleanup failure lines.</param>
internal sealed class RouteCleanup(TextWriter log)
{
    private readonly List<Exception> _secondary = [];
    private ExceptionDispatchInfo? _primary;

    /// <summary>Gets the original failure, or null when the route itself did not fail.</summary>
    internal Exception? Primary => _primary?.SourceException;

    /// <summary>Gets the cleanup failures in the order they occurred.</summary>
    internal IReadOnlyList<Exception> Secondary => _secondary;

    /// <summary>Records the route failure; a later call is reported as a secondary failure and does not replace the first one.</summary>
    /// <param name="exception">The failure that ended the route.</param>
    internal void Fail(Exception exception)
    {
        if (_primary is null) _primary = ExceptionDispatchInfo.Capture(exception);
        else Record("route", exception);
    }

    /// <summary>Runs one synchronous cleanup step and reports its failure instead of throwing.</summary>
    /// <param name="step">A short description used in the report.</param>
    /// <param name="action">The cleanup step.</param>
    internal void Run(string step, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            Record(step, exception);
        }
    }

    /// <summary>Runs one asynchronous cleanup step and reports its failure instead of throwing.</summary>
    /// <param name="step">A short description used in the report.</param>
    /// <param name="action">The cleanup step.</param>
    /// <returns>A task that completes when the step ended.</returns>
    internal async Task RunAsync(string step, Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Record(step, exception);
        }
    }

    /// <summary>Reports a failure of an auxiliary worker (stimulus or verification stream) that is not itself an exception path.</summary>
    /// <param name="worker">The worker description.</param>
    /// <param name="exception">The failure the worker reported.</param>
    internal void ReportAuxiliary(string worker, Exception exception) => log.WriteLine($"Auxiliary stream failure ({worker}, 0x{exception.HResult:X8}): {exception.GetType().Name}: {exception.Message}");

    /// <summary>Reports and rethrows the original failure with its inner exceptions and stack trace, or the cleanup failures when the route itself did not fail.</summary>
    internal void ThrowIfFailed()
    {
        if (_primary is not null)
        {
            // The command-line handler prints only the message, so the cause and stack trace are written to the run output here.
            log.WriteLine($"Route failure, with {_secondary.Count} secondary failure(s) reported above: {_primary.SourceException}");
            _primary.Throw();
        }
        if (_secondary.Count == 1) ExceptionDispatchInfo.Throw(_secondary[0]);
        if (_secondary.Count > 1) throw new AggregateException("Several route cleanup steps failed.", _secondary);
    }

    /// <summary>Stores and reports one secondary failure.</summary>
    /// <param name="step">The failing step.</param>
    /// <param name="exception">Its exception.</param>
    private void Record(string step, Exception exception)
    {
        _secondary.Add(exception);
        log.WriteLine($"RouteCleanup: {step} failed (0x{exception.HResult:X8}): {exception.GetType().Name}: {exception.Message}");
    }
}
