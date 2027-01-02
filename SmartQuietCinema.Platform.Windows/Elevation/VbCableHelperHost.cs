using System.Runtime.Versioning;
using System.Security.Cryptography;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Platform.Windows.Elevation;

/// <summary>The surroundings of the helper. The tests replace them, so no test needs administrator rights or touches VB-CABLE.</summary>
/// <param name="Folder">The folder of the helper.</param>
/// <param name="ProductFolder">The folder where the setup of the manufacturer installs its programs.</param>
/// <param name="IsElevated">Whether the process has administrator rights.</param>
/// <param name="IsProtected">Checks a folder, see <see cref="ProtectedFolder"/>.</param>
/// <param name="IsInstallationRunning">Checks whether an installer of this application works.</param>
/// <param name="TryHold">Begins the only operation, or returns null.</param>
internal sealed record VbCableHelperEnvironment(string Folder, string ProductFolder, bool IsElevated, Func<string, bool> IsProtected, Func<bool> IsInstallationRunning, Func<IDisposable?> TryHold);

/// <summary>Executes one task with administrator rights. It trusts nothing from its caller: it inspects VB-CABLE itself and decides with the same rules as the application.</summary>
/// <remarks>
/// The consent comes from the click in the application and from the UAC dialog. The state of the processing belongs to the application, which has checked it before; the helper
/// can run for another administrator and does not know that user's recovery records. Default devices are returned by the application too, because they belong to its user.
/// </remarks>
/// <param name="environment">The surroundings.</param>
/// <param name="inspector">Inspects VB-CABLE.</param>
/// <param name="activation">Enables the components.</param>
/// <param name="program">Runs the program of the manufacturer.</param>
/// <param name="timeProvider">Measures the time limits.</param>
/// <param name="identity">The expected package, or null for the official one.</param>
[SupportedOSPlatform("windows")]
internal sealed class VbCableHelperHost(VbCableHelperEnvironment environment, IVbCableInspector inspector, VbCableActivationSequence activation, IVbCableSetupProgram program, TimeProvider timeProvider, VbCablePackageIdentity? identity = null)
{
    /// <summary>The folder for the extracted package below the folder of the helper, where it inherits the protection.</summary>
    internal const string PackageFolderName = "VbCablePackage";

    /// <summary>The setup needed about ten seconds in the experiments. The limit only ends the wait and never the setup.</summary>
    private static readonly TimeSpan SetupLimit = TimeSpan.FromMinutes(10);

    private readonly VbCablePackageIdentity _identity = identity ?? VbCablePackageIdentity.Official;
    private static readonly VbCableConditions Idle = new(new(AudioProcessingState.Off), ApplicationProcessingStatus.Empty, IsRecoveryChecked: true, IsOperationRunning: false);

    /// <summary>Executes a request.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The result.</returns>
    public async Task<VbCableHelperResult> RunAsync(VbCableHelperRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!environment.IsElevated) return new(VbCableHelperOutcome.NotElevated);
        if (!environment.IsProtected(environment.Folder)) return new(VbCableHelperOutcome.Unprotected);
        // The uninstaller holds the other lock itself while it orders the removal.
        if (request.Command != VbCableHelperCommand.Remove && environment.IsInstallationRunning()) return new(VbCableHelperOutcome.Busy);
        using IDisposable? operation = environment.TryHold();
        if (operation is null || program.IsRunning()) return new(VbCableHelperOutcome.Busy);

        VbCableDiagnosis diagnosis = await new VbCableDiagnostics(inspector, timeProvider).DiagnoseAsync().ConfigureAwait(false);
        switch (request.Command)
        {
            case VbCableHelperCommand.Enable:
                return VbCableHelperResult.FromActivation(await activation.EnableAsync(new(VbCableConsentScope.Activation, VbCableAnswer.Accepted, diagnosis.State), () => Idle).ConfigureAwait(false));
            case VbCableHelperCommand.Install:
                VbCableDecision decision = VbCableDecisionPolicy.Decide(diagnosis, Idle, new(VbCableConsentScope.Installation, VbCableAnswer.Accepted, diagnosis.State));
                if (decision is not { Operation: VbCableOperation.Install, Authorization: VbCableAuthorization.Authorized }) return new(VbCableHelperOutcome.NotApplicable);
                return await InstallAsync(request.PackagePath!).ConfigureAwait(false);
            case VbCableHelperCommand.Remove:
                // Only a device that is certainly the standard VB-CABLE. Without one the driver package that stays in Windows is no reason to do anything.
                bool isPresent = diagnosis is { Confidence: VbCableConfidence.Confirmed or VbCableConfidence.Likely, Device: not null } && VbCableEvaluator.IsExpectedProvider(diagnosis.Device.Provider);
                return isPresent ? Remove() : new(VbCableHelperOutcome.NotApplicable);
            default:
                return new(VbCableHelperOutcome.NotApplicable);
        }
    }

    /// <summary>Verifies and extracts the package, and runs its setup.</summary>
    /// <param name="packagePath">The untrusted path.</param>
    /// <returns>The result.</returns>
    private async Task<VbCableHelperResult> InstallAsync(string packagePath)
    {
        string folder = Path.Combine(environment.Folder, PackageFolderName);
        try
        {
            using VbCablePackageReader? package = VbCablePackageReader.TryOpen(packagePath, _identity, out VbCablePackageProblem? problem);
            if (package is null) return Reject(problem!.Value);
            // The remains of an interrupted attempt. No setup runs now, so nothing uses them.
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            Directory.CreateDirectory(folder);
            package.Extract(folder);
            string setup = Path.Combine(folder, VbCableOfficialPackage.SetupName);
            if (!environment.IsProtected(folder)) return new(VbCableHelperOutcome.Unprotected);
            if (Verify(setup) is VbCablePackageProblem invalid) return Reject(invalid);

            VbCableHelperResult result = Describe(program.Run(setup, VbCableOfficialPackage.InstallOptions, SetupLimit));
            if (result.Outcome == VbCableHelperOutcome.SetupRunning) return result; // Its files are still in use.
            VbCableDiagnosis after = await new VbCableDiagnostics(inspector, timeProvider).DiagnoseAsync().ConfigureAwait(false);
            if (result.Outcome == VbCableHelperOutcome.SetupEnded && after.Device is not null) program.RecordOwnership(isInstalled: true);
            return result;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException) { return Reject(VbCablePackageProblem.Different); }
        finally { if (!program.IsRunning()) TryDelete(folder); }
    }

    /// <summary>Runs the program that the manufacturer has registered for the removal. It must be the examined one in a protected folder.</summary>
    /// <returns>The result.</returns>
    private VbCableHelperResult Remove()
    {
        string setup = Path.Combine(environment.ProductFolder, VbCableOfficialPackage.SetupName);
        if (!File.Exists(setup)) return Reject(VbCablePackageProblem.Missing);
        if (!environment.IsProtected(environment.ProductFolder)) return new(VbCableHelperOutcome.Unprotected);
        if (Verify(setup) is VbCablePackageProblem invalid) return Reject(invalid);
        VbCableHelperResult result = Describe(program.Run(setup, VbCableOfficialPackage.RemoveOptions, SetupLimit));
        if (result.Outcome == VbCableHelperOutcome.SetupEnded) program.RecordOwnership(isInstalled: false);
        return result;
    }

    /// <summary>Compares a setup with the examined one and checks its signature.</summary>
    /// <param name="path">The setup in a protected folder.</param>
    /// <returns>The problem, or null.</returns>
    private VbCablePackageProblem? Verify(string path)
    {
        using (FileStream file = File.OpenRead(path)) if (Convert.ToHexString(SHA256.HashData(file)) != _identity.SetupSha256) return VbCablePackageProblem.Different;
        return program.IsSigned(path) ? null : VbCablePackageProblem.SignatureInvalid;
    }

    /// <summary>Converts the end of the setup.</summary>
    /// <param name="run">What is known.</param>
    /// <returns>The result.</returns>
    private static VbCableHelperResult Describe(VbCableSetupRun run) => run switch
    {
        { StartError: int error } => new(VbCableHelperOutcome.SetupNotStarted, error & VbCableHelperResult.MaximumCode),
        { ExitCode: int code } => new(VbCableHelperOutcome.SetupEnded, code & VbCableHelperResult.MaximumCode),
        _ => new(VbCableHelperOutcome.SetupRunning),
    };

    /// <summary>Creates the result for a refused package.</summary>
    /// <param name="problem">The reason.</param>
    /// <returns>The result.</returns>
    private static VbCableHelperResult Reject(VbCablePackageProblem problem) => new(VbCableHelperOutcome.PackageRejected, (int)problem);

    /// <summary>Removes the extracted package. A file in use stays for the next start of the helper and for the uninstaller.</summary>
    /// <param name="folder">The own folder.</param>
    private static void TryDelete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }
}
