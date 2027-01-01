// Small replacements for the few MAUI types that MainPageViewModel.cs uses, so the tests can run the real view model without a window. Their namespaces and names
// are those of MAUI. They contain only what the view model needs.
using System.Windows.Input;

namespace Microsoft.Maui.ApplicationModel
{
    /// <summary>Replaces the access of MAUI to the thread of the user interface.</summary>
    internal static class MainThread
    {
        /// <summary>The simulated thread of the user interface. Only the tests of one class set it, and these do not run at the same time.</summary>
        public static SynchronizationContext? Context { get; set; }

        /// <summary>Runs an action later on the simulated thread. It is dropped without one, as after the end of the application.</summary>
        /// <param name="action">The action.</param>
        public static void BeginInvokeOnMainThread(Action action) => Context?.Post(_ => action(), null);
    }

    /// <summary>Replaces the part of MAUI that opens addresses. Nothing is opened in a test.</summary>
    internal sealed class Launcher
    {
        /// <summary>Gets the only launcher.</summary>
        public static Launcher Default { get; } = new();

        /// <summary>Gets the requested addresses in order.</summary>
        public List<Uri> Opened { get; } = [];

        /// <summary>Records an address.</summary>
        /// <param name="uri">The address.</param>
        /// <returns>True, as after a success.</returns>
        public Task<bool> OpenAsync(Uri uri)
        {
            Opened.Add(uri);
            return Task.FromResult(true);
        }
    }
}

namespace Microsoft.Maui.Controls
{
    /// <summary>Replaces the command of MAUI.</summary>
    /// <param name="execute">The action.</param>
    /// <param name="canExecute">Whether the action is available, or null if it always is.</param>
    public class Command(Action<object?> execute, Func<object?, bool>? canExecute = null) : ICommand
    {
        /// <summary>Creates a command without a parameter.</summary>
        /// <param name="execute">The action.</param>
        /// <param name="canExecute">Whether the action is available, or null if it always is.</param>
        public Command(Action execute, Func<bool>? canExecute = null) : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

        /// <inheritdoc />
        public event EventHandler? CanExecuteChanged;

        /// <inheritdoc />
        public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) != false;

        /// <inheritdoc />
        public void Execute(object? parameter) => execute(parameter);

        /// <summary>Asks the buttons to check the availability again.</summary>
        public void ChangeCanExecute() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Replaces the command of MAUI with a typed parameter.</summary>
    /// <typeparam name="T">The type of the parameter.</typeparam>
    /// <param name="execute">The action.</param>
    public sealed class Command<T>(Action<T?> execute) : Command(parameter => execute((T?)parameter));
}
