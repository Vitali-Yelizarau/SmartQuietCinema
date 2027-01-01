namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// Continues the unfinished restorations of <see cref="ApplicationRouting"/> after an event, and repeats that for a short time while an application has just
    /// started and the system does not answer for it yet.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It contains no background work of its own: a run ends after <see cref="RetryDelays"/> at the latest, and the next event begins a new one. Reasonable events
    /// are the start of SmartQuietCinema, the end of processing, a returned device and a new audio session.
    /// </para>
    /// <para>
    /// The lifecycle semaphore is free during the pauses, so a waiting run never delays the processing toggle or the closing of the window.
    /// </para>
    /// </remarks>
    /// <param name="routing">The restorations.</param>
    /// <param name="lifecycle">The lifecycle semaphore that protects <paramref name="routing"/>.</param>
    /// <param name="isProcessingOff">Checked under the semaphore before every attempt. During processing an application with its original output would bypass it.</param>
    /// <param name="time">The clock.</param>
    internal sealed class DeferredApplicationRecovery(ApplicationRouting routing, SemaphoreSlim lifecycle, Func<bool> isProcessingOff, TimeProvider time)
    {
        /// <summary>
        /// The pauses between the attempts of one run, together less than 16 seconds. The system answered 1.5 seconds after the start of the one examined
        /// application, which says nothing about others. The growing pauses therefore react quickly and still allow for a slow start.
        /// </summary>
        public static readonly IReadOnlyList<TimeSpan> RetryDelays = [.. new[] { 0.25, 0.5, 1, 2, 4, 8 }.Select(TimeSpan.FromSeconds)];

        /// <summary>Tries every unfinished restoration, and repeats it only while an application does not answer yet.</summary>
        /// <param name="cancellationToken">Ends the run, also during a pause. Nothing unfinished is lost.</param>
        /// <returns>A task that completes when no repetition is useful anymore. What still waits is listed in <see cref="ApplicationRouting.Pending"/>.</returns>
        public async Task RunAsync(CancellationToken cancellationToken)
        {
            for (int attempt = 0; ; attempt++)
            {
                await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (!isProcessingOff()) return;
                    await routing.RecoverAsync(cancellationToken).ConfigureAwait(false);
                    if (attempt == RetryDelays.Count || !routing.Pending.Any(pending => pending.Obstacle == ApplicationRestorationObstacle.NotAnswering)) return;
                }
                finally { lifecycle.Release(); }

                await Task.Delay(RetryDelays[attempt], time, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
