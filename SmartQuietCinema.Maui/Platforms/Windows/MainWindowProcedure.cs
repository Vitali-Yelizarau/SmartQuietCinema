using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SmartQuietCinema.Maui.Services;

namespace SmartQuietCinema.Maui.WinUI
{
    /// <summary>
    /// Enforces the size limits of the main window and ignores the requests to maximize it, where MAUI does not do this completely. Limits set through MAUI are
    /// converted to physical pixels only once, so they are wrong after the window moved to a monitor with another scaling. The title bar that MAUI draws
    /// disables its button for a window that cannot be maximized, but still maximizes it after a double click.
    /// </summary>
    /// <remarks>
    /// The window procedure is extended with the documented subclassing functions of Windows. All other messages are passed on unchanged. The members must be
    /// used on the thread of the window, and the application has only one main window.
    /// </remarks>
    internal static unsafe partial class MainWindowProcedure
    {
        /// <summary>Win32 message WM_GETMINMAXINFO: Windows asks for the size limits before every change of the size or the scaling.</summary>
        private const uint SizeLimitsMessage = 0x0024;

        /// <summary>Win32 message WM_NCLBUTTONDBLCLK: double click outside the client area. The first parameter names the part of the window.</summary>
        private const uint DoubleClickMessage = 0x00A3;

        /// <summary>Win32 value HTCAPTION: the title bar.</summary>
        private const nuint TitleBar = 2;

        /// <summary>Win32 message WM_SYSCOMMAND: a command of the window menu, the title bar or the keyboard.</summary>
        private const uint SystemCommandMessage = 0x0112;

        /// <summary>Win32 command SC_MAXIMIZE.</summary>
        private const nuint MaximizeCommand = 0xF030;

        /// <summary>Windows uses the four lowest bits of a system command itself, so they must be ignored.</summary>
        private const nuint SystemCommandMask = 0xFFF0;

        /// <summary>Identifies the extension of this class among others of the same window.</summary>
        private const nuint SubclassId = 1;

        /// <summary>The dots per inch at which one device-independent pixel is one physical pixel.</summary>
        private const double DefaultDpi = 96;

        /// <summary>The current limits in device-independent pixels.</summary>
        private static WindowLimits _limits;

        /// <summary>Extends the window. Must be called once. Windows removes the extension together with the window.</summary>
        /// <param name="window">The native window.</param>
        /// <param name="limits">The limits until the first layout.</param>
        public static void Attach(Microsoft.UI.Xaml.Window window, WindowLimits limits)
        {
            _limits = limits;
            // Without the extension the window can be too small for its content, which then scrolls, and WindowSizer reverts a maximized window.
            if (!SetWindowSubclass(WinRT.Interop.WindowNative.GetWindowHandle(window), &OnMessage, SubclassId, 0)) Debug.WriteLine("[SmartQuietCinema] The window procedure could not be extended.");
        }

        /// <summary>Replaces the limits. They apply to the next change of the size and do not resize the window themselves.</summary>
        /// <param name="limits">The limits in device-independent pixels.</param>
        public static void SetLimits(WindowLimits limits) => _limits = limits;

        /// <summary>Handles the messages of the window before WinUI does.</summary>
        /// <param name="window">The window handle.</param>
        /// <param name="message">The message.</param>
        /// <param name="wParam">The first parameter.</param>
        /// <param name="lParam">The second parameter.</param>
        /// <param name="subclassId">The identifier of this extension.</param>
        /// <param name="data">Unused.</param>
        /// <returns>Zero for an ignored request, otherwise the result of the original window procedure.</returns>
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static nint OnMessage(nint window, uint message, nuint wParam, nint lParam, nuint subclassId, nuint data)
        {
            bool isIgnored = message == DoubleClickMessage && wParam == TitleBar || message == SystemCommandMessage && (wParam & SystemCommandMask) == MaximizeCommand;
            if (isIgnored) return 0;

            nint result = DefSubclassProc(window, message, wParam, lParam);
            // WinUI fills in its own limits first. While the scaling changes, Windows already reports the new one here.
            if (message == SizeLimitsMessage && _limits.MaximumWidth > 0) ApplyLimits((MinMaxInfo*)lParam, GetDpiForWindow(window) / DefaultDpi);
            return result;
        }

        /// <summary>Writes the limits for the current scaling.</summary>
        /// <param name="info">The structure of the message.</param>
        /// <param name="scale">The physical pixels per device-independent pixel.</param>
        private static void ApplyLimits(MinMaxInfo* info, double scale)
        {
            WindowLimits pixels = _limits.ToPixels(scale);
            (info->MinimumTrackWidth, info->MinimumTrackHeight) = ((int)pixels.MinimumWidth, (int)pixels.MinimumHeight);
            (info->MaximumTrackWidth, info->MaximumTrackHeight) = ((int)pixels.MaximumWidth, (int)pixels.MaximumHeight);
        }

        /// <summary>Win32 structure MINMAXINFO: five pairs of 32-bit integers in physical pixels.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo
        {
            /// <summary>Reserved by Windows.</summary>
            public int ReservedX, ReservedY;

            /// <summary>Size and position of a maximized window. They stay unchanged.</summary>
            public int MaximizedWidth, MaximizedHeight, MaximizedLeft, MaximizedTop;

            /// <summary>The smallest size.</summary>
            public int MinimumTrackWidth, MinimumTrackHeight;

            /// <summary>The largest size.</summary>
            public int MaximumTrackWidth, MaximumTrackHeight;
        }

        /// <summary>Gets the current scaling of a window.</summary>
        /// <param name="window">The window handle.</param>
        /// <returns>The dots per inch. <see cref="DefaultDpi"/> means 100 percent.</returns>
        [LibraryImport("user32.dll")]
        private static partial uint GetDpiForWindow(nint window);

        /// <summary>Installs an extension of the window procedure.</summary>
        /// <param name="window">The window handle.</param>
        /// <param name="procedure">The function that receives the messages.</param>
        /// <param name="id">The identifier of the extension.</param>
        /// <param name="data">A value passed to the function.</param>
        /// <returns>Whether the extension was installed.</returns>
        [LibraryImport("comctl32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetWindowSubclass(nint window, delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nuint, nuint, nint> procedure, nuint id, nuint data);

        /// <summary>Passes a message to the original window procedure.</summary>
        /// <param name="window">The window handle.</param>
        /// <param name="message">The message.</param>
        /// <param name="wParam">The first parameter.</param>
        /// <param name="lParam">The second parameter.</param>
        /// <returns>The result of the message.</returns>
        [LibraryImport("comctl32.dll")]
        private static partial nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
    }
}
