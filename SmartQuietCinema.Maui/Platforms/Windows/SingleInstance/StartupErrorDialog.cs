using System.Runtime.InteropServices;

namespace SmartQuietCinema.Maui.WinUI.SingleInstance;

/// <summary>Shows an error before the user interface of the application exists.</summary>
internal static partial class StartupErrorDialog
{
    /// <summary>Win32 flag MB_ICONERROR: shows the error symbol. The default button is OK.</summary>
    private const uint ErrorIcon = 0x10;

    /// <summary>Win32 flag MB_SETFOREGROUND: shows the message in front of other windows, because there is no window that could own it.</summary>
    private const uint Foreground = 0x10000;

    /// <summary>Shows the message and waits until the user closes it.</summary>
    /// <param name="title">The window title.</param>
    /// <param name="message">The message.</param>
    public static void Show(string title, string message) => MessageBox(0, message, title, ErrorIcon | Foreground);

    /// <summary>Shows a modal message of the operating system, which needs neither XAML nor a running dispatcher.</summary>
    /// <param name="owner">The owner window, or zero.</param>
    /// <param name="text">The message.</param>
    /// <param name="caption">The window title.</param>
    /// <param name="type">The combined flags.</param>
    /// <returns>The selected button, or zero if the message could not be shown.</returns>
    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint owner, string text, string caption, uint type);
}
