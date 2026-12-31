using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using SmartQuietCinema.Maui.Services;
using Windows.System;
using Windows.UI.Core;

namespace SmartQuietCinema.Maui.WinUI
{
    /// <summary>
    /// Passes the keys of the main window to <see cref="DiagnosticShortcut"/>. A keyboard accelerator of WinUI would be shorter, but it does not tell a held key
    /// from a pressed one, so holding the shortcut would change the mode again and again.
    /// </summary>
    internal static class DiagnosticShortcutInput
    {
        /// <summary>
        /// Starts to observe the content of the window. The preview event reaches the root before the focused control, so the shortcut works with every
        /// control and the control does not react to it as well. A dialog is not part of this content and keeps its keys.
        /// </summary>
        /// <param name="content">The root element of the window.</param>
        /// <param name="shortcut">Receives the keys.</param>
        public static void Attach(UIElement content, DiagnosticShortcut shortcut)
            => content.PreviewKeyDown += (_, args) => args.Handled |= shortcut.OnKeyDown((int)args.Key, GetModifiers(), args.KeyStatus.WasKeyDown);

        /// <summary>Reads the modifier keys at the time of the current input message.</summary>
        /// <returns>The keys that are held down.</returns>
        private static ShortcutModifiers GetModifiers()
            => (IsDown(VirtualKey.Control) ? ShortcutModifiers.Control : 0) | (IsDown(VirtualKey.Shift) ? ShortcutModifiers.Shift : 0)
             | (IsDown(VirtualKey.Menu) ? ShortcutModifiers.Alt : 0) | (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows) ? ShortcutModifiers.Windows : 0);

        /// <summary>Checks one key.</summary>
        /// <param name="key">The key.</param>
        /// <returns>Whether it is held down.</returns>
        private static bool IsDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
    }
}
