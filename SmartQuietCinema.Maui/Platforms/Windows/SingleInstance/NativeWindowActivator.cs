using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;

namespace SmartQuietCinema.Maui.WinUI.SingleInstance;

/// <summary>Brings the native main window to the user.</summary>
internal static partial class NativeWindowActivator
{
    /// <summary>Win32 command SW_RESTORE: shows a minimized window as it was before, normal or maximized.</summary>
    private const int RestoreCommand = 9;

    /// <summary>Win32 flag FLASHW_TRAY: flashes the taskbar button and leaves the window itself unchanged.</summary>
    private const uint FlashTaskbarButton = 2;

    /// <summary>How often the taskbar button flashes before it stays highlighted. More flashes would be a distraction.</summary>
    private const uint AttentionFlashes = 3;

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

    /// <summary>
    /// Highlights the taskbar button until the user opens the window. It neither activates the window nor takes the focus, so it does not interrupt
    /// a film or a game. Has no visible effect while the window is in the foreground. Must be called on the thread of the window.
    /// </summary>
    /// <param name="window">The main window.</param>
    public static void RequestAttention(Microsoft.UI.Xaml.Window window)
    {
        try
        {
            nint handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            if (GetForegroundWindow() == handle) return;
            var flash = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = handle, Flags = FlashTaskbarButton, Count = AttentionFlashes };
            FlashWindowEx(in flash);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[SmartQuietCinema] Highlighting the taskbar button failed: {exception}");
        }
    }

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

    /// <summary>Gets the window the user currently works with.</summary>
    /// <returns>The window handle, or zero when no window is in the foreground.</returns>
    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    /// <summary>Flashes a window or its taskbar button without activating the window.</summary>
    /// <param name="info">The window and the kind of flashing.</param>
    /// <returns>Whether the window was active before.</returns>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlashWindowEx(in FlashInfo info);

    /// <summary>Win32 structure FLASHWINFO.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        /// <summary>The size of this structure in bytes.</summary>
        public uint Size;

        /// <summary>The window handle.</summary>
        public nint Window;

        /// <summary>The kind of flashing.</summary>
        public uint Flags;

        /// <summary>The number of flashes.</summary>
        public uint Count;

        /// <summary>The time between two flashes in milliseconds. Zero is the cursor blink rate of the user.</summary>
        public uint Timeout;
    }
}
