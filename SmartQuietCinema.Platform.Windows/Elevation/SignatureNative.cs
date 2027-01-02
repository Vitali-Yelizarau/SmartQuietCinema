using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SmartQuietCinema.Platform.Windows.Elevation;

/// <summary>Checks the Authenticode signature of a file with the documented function <c>WinVerifyTrust</c>. It changes no file and shows no window.</summary>
/// <remarks>Windows can download a missing root certificate of its own trusted list for this check, as for every other signed file.</remarks>
[SupportedOSPlatform("windows")]
internal static class SignatureNative
{
    private const uint NoInterface = 2; // WTD_UI_NONE
    private const uint CheckChain = 1; // WTD_REVOKE_WHOLECHAIN
    private const uint FileChoice = 1; // WTD_CHOICE_FILE
    private const uint Verify = 1, Close = 2; // WTD_STATEACTION_VERIFY and WTD_STATEACTION_CLOSE
    private const uint ExcludeRoot = 0x80; // WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT
    private const int RevocationOffline = unchecked((int)0x80092013), RevocationUnknown = unchecked((int)0x80092012), NotRevocable = unchecked((int)0x800B010E); // CRYPT_E_REVOCATION_OFFLINE, CRYPT_E_NO_REVOCATION_CHECK, CERT_E_REVOCATION_FAILURE
    private static readonly Guid GenericVerify = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
    private static readonly nint NoWindow = -1;

    /// <summary>Checks a file.</summary>
    /// <param name="path">The full path.</param>
    /// <returns>Whether the signature is valid and the signer is trusted. Without a connection the revocation cannot be checked; then the chain itself still has to be valid.</returns>
    public static bool IsValid(string path)
    {
        int result = Check(path, CheckChain, ExcludeRoot);
        return result is RevocationOffline or RevocationUnknown or NotRevocable ? Check(path, 0, 0) == 0 : result == 0;
    }

    /// <summary>Calls the function once and releases its state.</summary>
    /// <param name="path">The file.</param>
    /// <param name="revocation">What is checked for a revocation.</param>
    /// <param name="flags">Additional flags.</param>
    /// <returns>The result, 0 for a valid signature.</returns>
    private static int Check(string path, uint revocation, uint flags)
    {
        nint name = Marshal.StringToHGlobalUni(path), file = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
        try
        {
            Marshal.StructureToPtr(new FileInfo { Size = (uint)Marshal.SizeOf<FileInfo>(), Path = name }, file, false);
            var data = new TrustData { Size = (uint)Marshal.SizeOf<TrustData>(), UserInterface = NoInterface, Revocation = revocation, Choice = FileChoice, File = file, StateAction = Verify, Flags = flags };
            Guid action = GenericVerify;
            int result = WinVerifyTrust(NoWindow, in action, ref data);
            data.StateAction = Close;
            _ = WinVerifyTrust(NoWindow, in action, ref data);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(file);
            Marshal.FreeHGlobal(name);
        }
    }

    /// <summary>The native <c>WinVerifyTrust</c>.</summary>
    [DllImport("wintrust.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(nint window, in Guid action, ref TrustData data);

    /// <summary>The native <c>WINTRUST_FILE_INFO</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfo
    {
        public uint Size;
        public nint Path;
        public nint Handle;
        public nint KnownSubject;
    }

    /// <summary>The native <c>WINTRUST_DATA</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public nint PolicyData;
        public nint SipData;
        public uint UserInterface;
        public uint Revocation;
        public uint Choice;
        public nint File;
        public uint StateAction;
        public nint State;
        public nint UrlReference;
        public uint Flags;
        public uint Context;
        public nint SignatureSettings;
    }
}
