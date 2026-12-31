namespace SmartQuietCinema.Maui.Services;

/// <summary>
/// Recognizes the keyboard shortcut Ctrl+Shift+D, which changes the diagnostic mode. It only receives keys that WinUI delivers to the main window, so it neither
/// sees nor blocks the input of other applications.
/// </summary>
/// <param name="mode">The mode to change.</param>
public sealed class DiagnosticShortcut(DiagnosticMode mode)
{
    /// <summary>
    /// The virtual key code of the letter D. Windows assigns it to the same physical key in the Latin and the Cyrillic layouts of the supported languages, so
    /// the shortcut does not depend on the character that the key would type.
    /// </summary>
    public const int LetterKey = 0x44;

    /// <summary>Handles a pressed key.</summary>
    /// <param name="key">The virtual key code.</param>
    /// <param name="modifiers">The modifier keys that are held down.</param>
    /// <param name="isRepeated">Whether the key was already down, so Windows only repeats it.</param>
    /// <returns>Whether the key belongs to the shortcut, so nothing else should react to it. This includes repetitions, which change nothing.</returns>
    public bool OnKeyDown(int key, ShortcutModifiers modifiers, bool isRepeated)
    {
        if (key != LetterKey || modifiers != (ShortcutModifiers.Control | ShortcutModifiers.Shift)) return false;

        if (!isRepeated) _ = mode.RequestAsync(DiagnosticModeCommand.Toggle);
        return true;
    }
}

/// <summary>The modifier keys of a keyboard shortcut. Alt and the Windows key exclude other shortcuts and AltGr, which Windows reports as Ctrl+Alt.</summary>
[Flags]
public enum ShortcutModifiers
{
    /// <summary>No modifier key.</summary>
    None = 0,

    /// <summary>One of the Ctrl keys.</summary>
    Control = 1,

    /// <summary>One of the Shift keys.</summary>
    Shift = 2,

    /// <summary>One of the Alt keys.</summary>
    Alt = 4,

    /// <summary>One of the Windows keys.</summary>
    Windows = 8,
}
