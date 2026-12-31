using System.Collections.Concurrent;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Runs asynchronous test code on one thread, like the UI thread of the application. Code that relies on that thread for its consistency is tested
/// under the same conditions without a window.
/// </summary>
internal sealed class SerialContext : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

    /// <summary>Runs a test on the calling thread until it ends, together with everything that is posted meanwhile.</summary>
    /// <param name="testAsync">The test.</param>
    public static void Run(Func<Task> testAsync)
    {
        SynchronizationContext? previous = Current;
        var context = new SerialContext();
        SetSynchronizationContext(context);
        try
        {
            Task test = testAsync();
            _ = test.ContinueWith(_ => context._queue.CompleteAdding(), TaskScheduler.Default);
            foreach ((SendOrPostCallback callback, object? state) in context._queue.GetConsumingEnumerable()) callback(state);
            test.GetAwaiter().GetResult();
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }

    /// <summary>Queues work for the thread. Work that arrives after the end of the test is dropped, like messages for a closed window.</summary>
    public override void Post(SendOrPostCallback d, object? state)
    {
        try { _queue.Add((d, state)); }
        catch (InvalidOperationException) { }
    }
}
