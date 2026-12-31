using System.Diagnostics;
using System.Runtime.Versioning;
using SmartQuietCinema.Maui.Services;

namespace SmartQuietCinema.Maui.WinUI.SingleInstance;

/// <summary>
/// Lets a later start with a diagnostic argument ask the running instance to show or hide the diagnostic controls. It accompanies the activation request
/// of <see cref="SingleInstanceGate"/> and takes no part in the decision which process operates.
/// </summary>
/// <remarks>
/// <para>
/// There is one named event of the current user and the current Windows session for each direction. The later start sets one of them immediately before
/// it sends the activation request, and the running instance reads both when it shows its window. Everything else stays in the gate, whose three objects and
/// their meaning are unchanged.
/// </para>
/// <para>
/// A running version that does not know an event only shows its window, and Windows deletes the event together with the later start. If the running
/// instance ends before it reads the request, the later start operates itself, already in the requested mode.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed class DiagnosticModeRequest : IDisposable
{
    /// <summary>The events, or null if Windows refused them. Diagnostic controls are a convenience and must not prevent a start.</summary>
    private readonly EventWaitHandle? _shown, _hidden;

    /// <summary>Opens the events. Every process must do this before it enters the gate, so an owner that receives a request always has the events.</summary>
    /// <param name="name">The common part of the object names, which is also the name of the gate.</param>
    public DiagnosticModeRequest(string name) => (_shown, _hidden) = (Open(name + ".Diagnostics"), Open(name + ".NoDiagnostics"));

    /// <summary>Asks the running instance for a mode. The activation request must follow. An older request that was not read yet is withdrawn.</summary>
    /// <param name="command">The requested mode. Only <see cref="DiagnosticModeCommand.Show"/> and <see cref="DiagnosticModeCommand.Hide"/> are sent.</param>
    public void Send(DiagnosticModeCommand command)
    {
        if (command is not (DiagnosticModeCommand.Show or DiagnosticModeCommand.Hide)) return;

        (EventWaitHandle? requested, EventWaitHandle? withdrawn) = command == DiagnosticModeCommand.Show ? (_shown, _hidden) : (_hidden, _shown);
        withdrawn?.Reset();
        requested?.Set();
    }

    /// <summary>Takes the request that was sent since the last call.</summary>
    /// <returns>The request. If two starts asked for opposite modes at the same moment, neither counts.</returns>
    public DiagnosticModeCommand Take()
    {
        bool isShown = _shown?.WaitOne(TimeSpan.Zero) == true, isHidden = _hidden?.WaitOne(TimeSpan.Zero) == true;
        return isShown == isHidden ? DiagnosticModeCommand.Keep : isShown ? DiagnosticModeCommand.Show : DiagnosticModeCommand.Hide;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _shown?.Dispose();
        _hidden?.Dispose();
    }

    /// <summary>Opens or creates one event.</summary>
    /// <param name="name">The name of the event.</param>
    /// <returns>The event, or null if Windows refused it.</returns>
    private static EventWaitHandle? Open(string name)
    {
        try
        {
            return new EventWaitHandle(false, EventResetMode.AutoReset, name, new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true });
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException)
        {
            Debug.WriteLine($"[SmartQuietCinema] The diagnostic mode of a running instance cannot be requested: {exception}");
            return null;
        }
    }
}
