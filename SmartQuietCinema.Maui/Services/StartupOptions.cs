namespace SmartQuietCinema.Maui.Services;

/// <summary>The options of one application start. They come only from the command line and are never stored.</summary>
/// <param name="DiagnosticCommand">What the start asks for: showing or hiding the controls of the diagnostic capture, or neither.</param>
public sealed record StartupOptions(DiagnosticModeCommand DiagnosticCommand)
{
    /// <summary>The argument that shows the diagnostic controls. It works the same way in Debug and Release builds.</summary>
    public const string DiagnosticArgument = "-Debug";

    /// <summary>The argument that hides the diagnostic controls of a running instance. A new instance starts without them anyway.</summary>
    public const string NormalArgument = "-NoDebug";

    /// <summary>Gets whether a new instance shows the diagnostic controls.</summary>
    public bool IsDiagnosticMode => DiagnosticCommand == DiagnosticModeCommand.Show;

    /// <summary>Reads the options from the command line. Unknown arguments are ignored, so they can neither change a mode nor prevent the start.</summary>
    /// <param name="arguments">The arguments without the program name.</param>
    /// <returns>The options.</returns>
    /// <remarks>
    /// The whole argument has to match, ignoring case. A similar argument such as <c>-DebugLog</c> or <c>Debug</c> therefore has no effect. If both arguments
    /// are given, regardless of their order, they cancel each other: a running instance keeps its mode, and a new one starts normally.
    /// </remarks>
    public static StartupOptions Parse(IReadOnlyCollection<string> arguments)
    {
        bool isShown = arguments.Contains(DiagnosticArgument, StringComparer.OrdinalIgnoreCase);
        bool isHidden = arguments.Contains(NormalArgument, StringComparer.OrdinalIgnoreCase);
        return new(isShown == isHidden ? DiagnosticModeCommand.Keep : isShown ? DiagnosticModeCommand.Show : DiagnosticModeCommand.Hide);
    }
}
