using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;
using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Platform.Windows.Elevation;

/// <summary>What is known about a started program of the manufacturer.</summary>
/// <param name="StartError">The Win32 error when it was not started.</param>
/// <param name="ExitCode">The exit code, or null while it runs.</param>
internal readonly record struct VbCableSetupRun(int? StartError, int? ExitCode);

/// <summary>Everything around the program of the manufacturer that a test has to replace.</summary>
internal interface IVbCableSetupProgram
{
    /// <summary>Checks the signature of a file.</summary>
    /// <param name="path">The file.</param>
    /// <returns>Whether it is valid.</returns>
    bool IsSigned(string path);

    /// <summary>Checks whether a setup of the manufacturer runs, also one that somebody else has started.</summary>
    /// <returns>Whether one runs.</returns>
    bool IsRunning();

    /// <summary>Starts a verified program and waits for its end. It is never ended, also not after the limit.</summary>
    /// <param name="path">The program.</param>
    /// <param name="options">The fixed options.</param>
    /// <param name="limit">How long to wait.</param>
    /// <returns>What is known.</returns>
    VbCableSetupRun Run(string path, string options, TimeSpan limit);

    /// <summary>Remembers for the uninstaller that VB-CABLE was installed by this application, or forgets it after a removal.</summary>
    /// <param name="isInstalled">Whether it was installed.</param>
    void RecordOwnership(bool isInstalled);
}

/// <summary>Starts the program of the manufacturer on this computer. Only the helper uses it.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsVbCableSetupProgram : IVbCableSetupProgram
{
    /// <summary>The key of this product and the value that says that its helper installed VB-CABLE. The uninstaller removes the key.</summary>
    internal const string ProductKey = @"SOFTWARE\SmartQuietCinema", OwnershipValue = "InstalledVbCable";

    /// <inheritdoc />
    public bool IsSigned(string path) => SignatureNative.IsValid(path);

    /// <inheritdoc />
    public bool IsRunning()
    {
        Process[] processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(VbCableOfficialPackage.SetupName));
        foreach (Process process in processes) process.Dispose();
        return processes.Length > 0;
    }

    /// <inheritdoc />
    public VbCableSetupRun Run(string path, string options, TimeSpan limit)
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(path, options) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! });
            if (process is null) return new(null, null);
            return process.WaitForExit(limit) ? new(null, process.ExitCode) : new(null, null);
        }
        catch (Win32Exception exception) { return new(exception.NativeErrorCode, null); }
    }

    /// <inheritdoc />
    public void RecordOwnership(bool isInstalled)
    {
        using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey key = machine.CreateSubKey(ProductKey);
        if (isInstalled) key.SetValue(OwnershipValue, 1, RegistryValueKind.DWord);
        else key.DeleteValue(OwnershipValue, throwOnMissingValue: false);
    }
}
