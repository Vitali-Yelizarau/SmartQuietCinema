using System.ComponentModel;
using SmartQuietCinema.Core.Diagnostics;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Maui.Services;

/// <summary>
/// Decides whether the user interface shows the controls of the diagnostic capture. The command line, a later start and the keyboard all use
/// <see cref="RequestAsync"/>, so every change follows the same rules. Showing the controls starts nothing, and neither direction touches the audio processing,
/// the routing or a setting.
/// </summary>
/// <param name="isEnabled">Whether the application was started in the diagnostic mode.</param>
/// <param name="log">Receives every change, or null.</param>
/// <remarks>
/// <para>The mode ends with the process and is never stored, so the next start without the argument shows the normal window again.</para>
/// <para>
/// A capture must never continue without the controls that stop it. Hiding therefore stops an active capture first, waits for its end, and is given up if the
/// capture could not be stopped. All members must be used on the UI thread, which makes locks unnecessary.
/// </para>
/// </remarks>
public sealed class DiagnosticMode(bool isEnabled, IDiagnosticLog? log = null) : INotifyPropertyChanged
{
    private Func<Task<bool>> _stopCapture = () => Task.FromResult(true);
    private Func<bool> _isBlocked = () => false;

    /// <summary>The mode that was requested last. It differs from the current one while a capture is being stopped or a dialog is open.</summary>
    private bool _isWanted = isEnabled;

    private bool _isChanging;

    /// <summary>Occurs when the controls appeared or disappeared after the start.</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Gets whether the diagnostic controls are visible.</summary>
    public bool IsEnabled { get; private set; } = isEnabled;

    /// <summary>Connects the mode with the rest of the application. Must be called before the first request.</summary>
    /// <param name="stopCapture">Stops an active capture and returns whether none can be active anymore. It must report errors itself instead of throwing them.</param>
    /// <param name="isBlocked">Returns whether the mode must not change now, because a dialog waits for a decision or the application closes.</param>
    public void Connect(Func<Task<bool>> stopCapture, Func<bool> isBlocked) => (_stopCapture, _isBlocked) = (stopCapture, isBlocked);

    /// <summary>Requests a mode.</summary>
    /// <param name="command">The requested change. <see cref="DiagnosticModeCommand.Keep"/> does nothing.</param>
    /// <returns>A task that completes when the request is done, given up or postponed. A request during a running change returns immediately and is done by that change.</returns>
    /// <remarks>
    /// While a dialog is open, an explicit request waits for its end. The keyboard is ignored then: the user is answering a question, and a change that
    /// follows much later would be a surprise. If several requests arrive while a capture is being stopped, the last one counts.
    /// </remarks>
    public Task RequestAsync(DiagnosticModeCommand command)
    {
        if (command == DiagnosticModeCommand.Keep || command == DiagnosticModeCommand.Toggle && _isBlocked()) return Task.CompletedTask;

        _isWanted = command switch
        {
            DiagnosticModeCommand.Show => true,
            DiagnosticModeCommand.Hide => false,
            _ => !_isWanted,
        };
        return ApplyAsync();
    }

    /// <summary>Continues with a request that waited for the end of a dialog.</summary>
    /// <returns>A task that completes when the request is done or given up.</returns>
    public Task ContinueAsync() => ApplyAsync();

    /// <summary>
    /// Changes the mode until it is the requested one. Only one call works at a time; the others return immediately, because the loop checks the latest
    /// request again after every waiting time.
    /// </summary>
    /// <returns>A task that completes when nothing is left to do.</returns>
    private async Task ApplyAsync()
    {
        if (_isChanging) return;

        _isChanging = true;
        try
        {
            while (_isWanted != IsEnabled && !_isBlocked())
            {
                if (!_isWanted)
                {
                    if (!await _stopCapture())
                    {
                        // The controls stay, because they show the error.
                        _isWanted = true;
                        return;
                    }

                    // The request can have been withdrawn, or a dialog can have opened meanwhile.
                    if (_isWanted || _isBlocked()) continue;
                }

                IsEnabled = _isWanted;
                log?.Write(IsEnabled ? LogEvents.DiagnosticModeEnabled : LogEvents.DiagnosticModeDisabled);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
            }
        }
        finally
        {
            _isChanging = false;
        }
    }
}
