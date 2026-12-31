using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;

namespace SmartQuietCinema.Maui.WinUI.SingleInstance;

/// <summary>Brings the native main window to the user.</summary>
internal static partial class NativeWindowActivator
{
    /// <summary>Win32 command SW_RESTORE: shows a minimized window as it was before, normal or maximized.</summary>
    private const int RestoreCommand = 9;

    /// <summary>Win32 value ASFW_ANY: every process may set the foreground window, until the user acts again.</summary>
    private const uint AnyProcess = uint.MaxValue;

    /// <summary>
    /// Restores a minimized window and brings it to the foreground. A maximized window stays maximized, also if it was minimized meanwhile. Must
    /// be called on the thread of the window.
    /// </summary>
    /// <param name="window">The main window.</param>
    /// <remarks>
    /// Windows can refuse the foreground, for example while the user works in another window. It then highlights the taskbar button instead. The
    /// restore method of <see cref="OverlappedPresenter"/> is not used: it returned a window that was maximized before to its normal size.
    /// </remarks>
    public static void BringToFront(Microsoft.UI.Xaml.Window window)
    {
        try
        {
            nint handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            if (window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }) ShowWindow(handle, RestoreCommand);

            window.Activate();
            SetForegroundWindow(handle);
        }
        catch (Exception exception)
        {
            // The window can close before this call runs. Activation is a convenience and must never end the application with its audio.
            Debug.WriteLine($"[SmartQuietCinema] Activating the window failed: {exception}");
        }
    }

    /// <summary>
    /// Lets the running instance bring its window to the foreground instead of this process. Windows normally gives this right only to the program
    /// that the user started, which is this one.
    /// </summary>
    /// <remarks>
    /// The permission cannot be limited to the running instance, because the synchronization objects do not name its process. If this process has
    /// no right to pass on, the call has no effect and Windows highlights the taskbar button of the window instead.
    /// </remarks>
    public static void PassForegroundRight() => AllowSetForegroundWindow(AnyProcess);

    /// <summary>Changes how a window is shown.</summary>
    /// <param name="window">The window handle.</param>
    /// <param name="command">The Win32 show command.</param>
    /// <returns>Whether the window was visible before.</returns>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint window, int command);

    /// <summary>Asks Windows to make a window the foreground window. Activating a WinUI window alone does not raise it above other applications.</summary>
    /// <param name="window">The window handle.</param>
    /// <returns>Whether the window came to the foreground.</returns>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    /// <summary>Lets another process set the foreground window.</summary>
    /// <param name="processId">The process, or <see cref="AnyProcess"/>.</param>
    /// <returns>Whether this process had the right itself.</returns>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);
}
