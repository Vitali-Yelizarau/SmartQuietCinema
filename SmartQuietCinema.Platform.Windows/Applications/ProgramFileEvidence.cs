using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SmartQuietCinema.Core.Models;

namespace SmartQuietCinema.Platform.Windows.Applications
{
    /// <summary>Reads what distinguishes the program in a file from another one that is installed at the same path later.</summary>
    /// <remarks>
    /// This protects against a mix-up, not against an attacker, who could change the output of an application without SmartQuietCinema as well. Programs that are
    /// signed only through a catalog of Windows have no publisher here. After their update the user has to decide, which is the safe direction.
    /// </remarks>
    internal static class ProgramFileEvidence
    {
        /// <summary>Reads the evidence. It uses no network.</summary>
        /// <param name="path">The executable.</param>
        /// <returns>The evidence. Unreadable parts are null and never count as a match.</returns>
        public static ApplicationEvidence Read(string path)
        {
            try
            {
                var file = new FileInfo(path);
                // Size and time change with every normal update. Reading the whole content of large programs would take too long.
                string? stamp = file.Exists ? string.Create(CultureInfo.InvariantCulture, $"{file.Length}-{file.LastWriteTimeUtc.Ticks}") : null;
                return new(stamp, ReadVerifiedPublisher(path), FileVersionInfo.GetVersionInfo(path).ProductName is { Length: > 0 } product ? product : null);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return new(null); }
        }

        /// <summary>Reads the signer, but only after Windows has confirmed the signature of the file.</summary>
        /// <param name="path">The executable.</param>
        /// <returns>The subject of the certificate, or null.</returns>
        private static string? ReadVerifiedPublisher(string path)
        {
            if (!IsSignatureValid(path)) return null;
            try
            {
#pragma warning disable SYSLIB0057 // X509CertificateLoader offers no replacement for the signer of a program file.
                using X509Certificate certificate = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
                return certificate.Subject;
            }
            catch (CryptographicException) { return null; }
        }

        /// <summary>Asks Windows to check the signature inside a file, without a window and without a request to a server.</summary>
        /// <param name="path">The executable.</param>
        /// <returns>Whether the content is unchanged and the certificate is trusted.</returns>
        private static bool IsSignatureValid(string path)
        {
            nint text = Marshal.StringToCoTaskMemUni(path), file = Marshal.AllocCoTaskMem(Marshal.SizeOf<FileInformation>());
            try
            {
                Marshal.StructureToPtr(new FileInformation { Size = Marshal.SizeOf<FileInformation>(), Path = text }, file, false);
                var data = new TrustData { Size = Marshal.SizeOf<TrustData>(), UserInterface = NoUserInterface, Union = FileChoice, File = file, Flags = NoRevocationCheck | CacheOnly };
                Guid action = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
                return WinVerifyTrust(NoWindow, ref action, ref data) == 0;
            }
            finally
            {
                Marshal.FreeCoTaskMem(file);
                Marshal.FreeCoTaskMem(text);
            }
        }

        private const int NoUserInterface = 2, FileChoice = 1, NoRevocationCheck = 0x10, CacheOnly = 0x1000; // WTD_* values of wintrust.h
        private static readonly nint NoWindow = -1; // INVALID_HANDLE_VALUE: there is no interactive user.

        /// <summary>The native <c>WINTRUST_FILE_INFO</c>.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct FileInformation
        {
            public int Size;
            public nint Path;
            public nint Handle;
            public nint KnownSubject;
        }

        /// <summary>The native <c>WINTRUST_DATA</c>. The state is not kept (WTD_STATEACTION_IGNORE), so nothing has to be closed.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData
        {
            public int Size;
            public nint PolicyCallbackData;
            public nint SipClientData;
            public int UserInterface;
            public int RevocationChecks;
            public int Union;
            public nint File;
            public int StateAction;
            public nint StateData;
            public nint UrlReference;
            public int Flags;
            public int UserInterfaceContext;
            public nint SignatureSettings;
        }

        [DllImport("wintrust.dll")]
        private static extern int WinVerifyTrust(nint window, ref Guid action, ref TrustData data);
    }
}
