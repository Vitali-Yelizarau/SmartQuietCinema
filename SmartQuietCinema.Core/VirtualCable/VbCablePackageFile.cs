namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>A downloaded package whose content is the examined one.</summary>
    /// <param name="Path">Where it is. The helper checks the content again and never trusts this check.</param>
    /// <param name="License">The unchanged text of the manufacturer with the license, which the user can read before the installation.</param>
    public sealed record VbCablePackageFile(string Path, string License);

    /// <summary>What identifies a package. The tests use their own one, because the package of the manufacturer is never a part of the repository.</summary>
    /// <param name="Length">The size in bytes.</param>
    /// <param name="Sha256">The SHA-256 of the file.</param>
    /// <param name="SetupSha256">The SHA-256 of the setup inside.</param>
    /// <param name="FileCount">The number of files inside.</param>
    public sealed record VbCablePackageIdentity(long Length, string Sha256, string SetupSha256, int FileCount)
    {
        /// <summary>The package of <see cref="VbCableOfficialPackage"/>.</summary>
        public static readonly VbCablePackageIdentity Official = new(VbCableOfficialPackage.Length, VbCableOfficialPackage.Sha256, VbCableOfficialPackage.SetupSha256, VbCableOfficialPackage.FileCount);
    }

    /// <summary>The only package that this version of the application can install. It was examined in Task #016.2, and a new one needs a new examination.</summary>
    public static class VbCableOfficialPackage
    {
        /// <summary>The name of the file on the page of the manufacturer.</summary>
        public const string FileName = "VBCABLE_Driver_Pack46.zip";

        /// <summary>The size in bytes.</summary>
        public const long Length = 1324680;

        /// <summary>The SHA-256 of the file. It decides, and it also fixes the signer and the version of everything inside.</summary>
        public const string Sha256 = "BC44E8974191A5A2427D6C979E2DAB08DBB09925F3F435DFA2F0BA3E45B6EB90";

        /// <summary>The setup for x64 inside the package. The manufacturer also copies it to the folder of the installed product.</summary>
        public const string SetupName = "VBCABLE_Setup_x64.exe";

        /// <summary>The SHA-256 of the setup.</summary>
        public const string SetupSha256 = "734C35DFA6D98F48782A451633CEB471166EC70D60482FD89A1123D0EE3C4F41";

        /// <summary>The text with the license.</summary>
        public const string LicenseName = "readme.txt";

        /// <summary>The number of files, all in the main folder of the archive.</summary>
        public const int FileCount = 31;

        /// <summary>The options of the silent installation. They are not documented by the manufacturer and worked with this package in the experiments C, F and I.</summary>
        public const string InstallOptions = "-i -h";

        /// <summary>The options of the silent removal, with the same limits, from experiment G.</summary>
        public const string RemoveOptions = "-u -h";

        /// <summary>The page of the manufacturer.</summary>
        public static readonly Uri Page = new("https://vb-audio.com/Cable/");

        /// <summary>The page with the conditions for private and professional use.</summary>
        public static readonly Uri LicensingPage = new("https://vb-audio.com/Services/licensing.htm");
    }
}
