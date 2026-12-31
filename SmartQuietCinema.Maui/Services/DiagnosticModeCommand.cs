namespace SmartQuietCinema.Maui.Services;

/// <summary>A wish to change the visibility of the diagnostic controls, from the command line, another start or the keyboard.</summary>
public enum DiagnosticModeCommand
{
    /// <summary>Nothing was asked for. The current mode stays.</summary>
    Keep,

    /// <summary>Show the controls. Repeating it changes nothing.</summary>
    Show,

    /// <summary>Hide the controls. Repeating it changes nothing.</summary>
    Hide,

    /// <summary>Change to the other mode. Only the keyboard uses it, because its result depends on the current mode.</summary>
    Toggle,
}
