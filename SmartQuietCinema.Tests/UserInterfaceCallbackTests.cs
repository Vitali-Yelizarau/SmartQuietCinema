using SmartQuietCinema.Maui.Services;

namespace SmartQuietCinema.Tests;

/// <summary>Checks that an error of a dispatcher callback is not lost for the handling of fatal errors.</summary>
public sealed class UserInterfaceCallbackTests
{
    /// <summary>
    /// An exception must leave the callback and be thrown again unchanged through the synchronization context, where WinUI reports it. Prevents a process that ends without a log
    /// entry, a restoration and a message, which the simulation with a real window has shown.
    /// </summary>
    [Fact]
    public void ErrorIsForwardedToTheSynchronizationContext() => OnContext(new RecordingContext(), context =>
    {
        var error = new InvalidOperationException("Failed.");
        UserInterfaceCallback.Observe(() => throw error)();
        Assert.Same(error, Assert.Throws<InvalidOperationException>(Assert.Single(((RecordingContext)context!).Posted)));
    });

    /// <summary>A callback without an error must run at once and only once.</summary>
    [Fact]
    public void CallbackRunsAtOnce() => OnContext(new RecordingContext(), context =>
    {
        int calls = 0;
        UserInterfaceCallback.Observe(() => calls++)();
        Assert.Equal(1, calls);
        Assert.Empty(((RecordingContext)context!).Posted);
    });

    /// <summary>Without a synchronization context the exception must not be hidden.</summary>
    [Fact]
    public void ErrorWithoutAContextIsNotHidden() => OnContext(null, _ => Assert.Throws<InvalidOperationException>(UserInterfaceCallback.Observe(() => throw new InvalidOperationException())));

    /// <summary>Runs a check with a synchronization context and restores the previous one.</summary>
    /// <param name="context">The context, or null.</param>
    /// <param name="check">The check.</param>
    private static void OnContext(SynchronizationContext? context, Action<SynchronizationContext?> check)
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try { check(context); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    /// <summary>Keeps posted work, so a test decides when it runs.</summary>
    private sealed class RecordingContext : SynchronizationContext
    {
        /// <summary>Gets the posted work.</summary>
        public List<Action> Posted { get; } = [];

        /// <inheritdoc />
        public override void Post(SendOrPostCallback callback, object? state) => Posted.Add(() => callback(state));
    }
}
