using System.IO.Compression;
using System.Security.Cryptography;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Platform.Windows.Devices;
using SmartQuietCinema.Platform.Windows.Elevation;

namespace SmartQuietCinema.Tests;

/// <summary>Checks the helper with administrator rights in a temporary folder: its protocol, its refusals, and the use of the vendor setup. No program is started and no right is requested.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class VbCableHelperTests : IDisposable
{
    private const string Setup = VbCableOfficialPackage.SetupName;
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"SmartQuietCinema.Tests.{Guid.NewGuid():N}");
    private readonly VbCableInputActivationTests.Fixture _system = new();
    private readonly Program _program = new();
    private string? _package;
    private bool _isElevated = true, _isProtected = true, _isInstalling, _isHeld;

    /// <summary>Removes the temporary folder.</summary>
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }

    /// <summary>Every result must survive the way through the exit code.</summary>
    [Fact]
    public void ResultsSurviveTheExitCode()
    {
        foreach (VbCableHelperOutcome outcome in Enum.GetValues<VbCableHelperOutcome>())
            foreach (int code in new[] { 0, 1, 5, 1223, 3010, VbCableHelperResult.MaximumCode })
                Assert.Equal(new(outcome, code), VbCableHelperResult.FromExitCode(new VbCableHelperResult(outcome, code).ToExitCode()));
    }

    /// <summary>A crash, a terminated process, a vendor code or an ordinary error must never be taken for a result of the helper.</summary>
    /// <param name="exitCode">The exit code.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(1223)]
    [InlineData(3010)]
    [InlineData(-1)]
    [InlineData(unchecked((int)0xE0434352))]
    [InlineData(unchecked((int)0xC0000005))]
    [InlineData(0x50000000)]
    [InlineData(0x5F000000)]
    public void OtherExitCodesAreNoResults(int exitCode) => Assert.Null(VbCableHelperResult.FromExitCode(exitCode));

    /// <summary>The helper must accept nothing but the fixed requests, so a caller cannot pass a program, options, a device or a registry key.</summary>
    /// <param name="arguments">The arguments, separated by a vertical bar.</param>
    [Theory]
    [InlineData("")]
    [InlineData("vbcable-enable|device")]
    [InlineData("vbcable-install")]
    [InlineData("vbcable-install|")]
    [InlineData("vbcable-install|a.zip|-x")]
    [InlineData("vbcable-remove|now")]
    [InlineData("VBCABLE-ENABLE")]
    [InlineData("run|cmd.exe")]
    public void OtherArgumentsAreRefused(string arguments) => Assert.False(VbCableHelperRequest.TryParse(arguments.Split('|'), out _));

    /// <summary>Both sides must understand the same command line.</summary>
    [Fact]
    public void RequestsSurviveTheCommandLine()
    {
        foreach (VbCableHelperRequest request in new VbCableHelperRequest[] { new(VbCableHelperCommand.Enable), new(VbCableHelperCommand.Install, @"C:\a b\c.zip"), new(VbCableHelperCommand.Remove) })
        {
            Assert.True(VbCableHelperRequest.TryParse(request.ToArguments(), out VbCableHelperRequest? parsed));
            Assert.Equal(request, parsed);
        }
    }

    /// <summary>The helper must refuse every task without rights, from a folder that the user can change, beside an installer, and beside another operation.</summary>
    /// <param name="obstacle">The obstacle.</param>
    /// <param name="expected">The result.</param>
    [Theory]
    [InlineData("rights", VbCableHelperOutcome.NotElevated)]
    [InlineData("folder", VbCableHelperOutcome.Unprotected)]
    [InlineData("installer", VbCableHelperOutcome.Busy)]
    [InlineData("operation", VbCableHelperOutcome.Busy)]
    [InlineData("setup", VbCableHelperOutcome.Busy)]
    public async Task ObstaclesPreventEveryCall(string obstacle, VbCableHelperOutcome expected)
    {
        _isElevated = obstacle != "rights";
        _isProtected = obstacle != "folder";
        _isInstalling = obstacle == "installer";
        _isHeld = obstacle == "operation";
        _program.IsSetupRunning = obstacle == "setup";
        _system.DisableDevice(isInputDisabled: true);
        Assert.Equal(expected, (await CreateHost().RunAsync(new(VbCableHelperCommand.Enable))).Outcome);
        Assert.Equal((0, 0), (_system.DeviceCalls, _system.Endpoints.Count));
    }

    /// <summary>The helper must enable both components for one task, and report a state that needs nothing without a call.</summary>
    [Fact]
    public async Task EnableUsesTheSequence()
    {
        Assert.Equal(VbCableHelperOutcome.NotApplicable, (await CreateHost().RunAsync(new(VbCableHelperCommand.Enable))).Outcome);
        _system.DisableDevice(isInputDisabled: true);
        Assert.Equal(VbCableHelperOutcome.Completed, (await CreateHost().RunAsync(new(VbCableHelperCommand.Enable))).Outcome);
        Assert.Equal((1, 1), (_system.DeviceCalls, _system.Endpoints.Count));
    }

    /// <summary>A missing VB-CABLE must be installed from the verified copy in the protected folder with the fixed options, and the copy must disappear.</summary>
    [Fact]
    public async Task InstallationUsesTheVerifiedCopy()
    {
        Remove();
        _program.OnRun = Restore;
        VbCableHelperResult result = await CreateHost().RunAsync(new(VbCableHelperCommand.Install, CreatePackage()));
        Assert.Equal(new(VbCableHelperOutcome.SetupEnded, 0), result);
        Assert.Equal([(Path.Combine(_root, VbCableHelperHost.PackageFolderName, Setup), "-i -h")], _program.Runs);
        Assert.True(_program.IsOwned);
        Assert.False(Directory.Exists(Path.Combine(_root, VbCableHelperHost.PackageFolderName)));
    }

    /// <summary>An installation without an effect must not be recorded as the own one.</summary>
    [Fact]
    public async Task InstallationWithoutADeviceIsNotOwned()
    {
        Remove();
        Assert.Equal(VbCableHelperOutcome.SetupEnded, (await CreateHost().RunAsync(new(VbCableHelperCommand.Install, CreatePackage()))).Outcome);
        Assert.Null(_program.IsOwned);
    }

    /// <summary>A present VB-CABLE, working or disabled, must never be installed again, whatever the caller wants.</summary>
    /// <param name="isDisabled">Whether the device is disabled.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PresentCableIsNeverInstalledAgain(bool isDisabled)
    {
        if (isDisabled) _system.DisableDevice(isInputDisabled: false);
        Assert.Equal(VbCableHelperOutcome.NotApplicable, (await CreateHost().RunAsync(new(VbCableHelperCommand.Install, CreatePackage()))).Outcome);
        Assert.Empty(_program.Runs);
    }

    /// <summary>A package that is missing, changed, on another computer, or without a valid signature must never be started.</summary>
    /// <param name="defect">The defect.</param>
    /// <param name="expected">The reason.</param>
    [Theory]
    [InlineData("missing", VbCablePackageProblem.Missing)]
    [InlineData("changed", VbCablePackageProblem.Different)]
    [InlineData("other setup", VbCablePackageProblem.Different)]
    [InlineData("network", VbCablePackageProblem.LocationRefused)]
    [InlineData("relative", VbCablePackageProblem.LocationRefused)]
    [InlineData("unsigned", VbCablePackageProblem.SignatureInvalid)]
    public async Task InvalidPackagesAreNeverStarted(string defect, VbCablePackageProblem expected)
    {
        Remove();
        string path = CreatePackage();
        VbCablePackageIdentity identity = Identify(path);
        switch (defect)
        {
            case "missing": path += ".zip"; break;
            case "changed": byte[] content = File.ReadAllBytes(path); content[40] ^= 1; File.WriteAllBytes(path, content); break;
            case "other setup": identity = identity with { SetupSha256 = new('0', 64) }; break;
            case "network": path = @"\\computer\share\" + VbCableOfficialPackage.FileName; break;
            case "relative": path = VbCableOfficialPackage.FileName; break;
            case "unsigned": _program.IsSignatureValid = false; break;
        }

        Assert.Equal(new(VbCableHelperOutcome.PackageRejected, (int)expected), await CreateHost(identity).RunAsync(new(VbCableHelperCommand.Install, path)));
        Assert.Empty(_program.Runs);
    }

    /// <summary>A setup that still runs after the limit must stay untouched together with its files.</summary>
    [Fact]
    public async Task RunningSetupKeepsItsFiles()
    {
        Remove();
        _program.Result = new(null, null);
        _program.OnRun = () => _program.IsSetupRunning = true;
        Assert.Equal(VbCableHelperOutcome.SetupRunning, (await CreateHost().RunAsync(new(VbCableHelperCommand.Install, CreatePackage()))).Outcome);
        Assert.True(File.Exists(Path.Combine(_root, VbCableHelperHost.PackageFolderName, Setup)));
        Assert.Null(_program.IsOwned);
    }

    /// <summary>A start that Windows refused and the exit code of the manufacturer must stay separate results, also for the same number.</summary>
    [Fact]
    public async Task StartErrorIsNoExitCode()
    {
        Remove();
        _program.Result = new(1223, null);
        Assert.Equal(new(VbCableHelperOutcome.SetupNotStarted, 1223), await CreateHost().RunAsync(new(VbCableHelperCommand.Install, CreatePackage())));
        _program.Result = new(null, 1223);
        Assert.Equal(new(VbCableHelperOutcome.SetupEnded, 1223), await CreateHost().RunAsync(new(VbCableHelperCommand.Install, CreatePackage())));
    }

    /// <summary>A removal must use only the examined program in the folder of the manufacturer, also while the uninstaller holds its lock.</summary>
    [Fact]
    public async Task RemovalUsesTheInstalledProgram()
    {
        _isInstalling = true;
        string folder = Path.Combine(_root, "product");
        Directory.CreateDirectory(folder);
        Assert.Equal(new(VbCableHelperOutcome.PackageRejected, (int)VbCablePackageProblem.Missing), await CreateHost().RunAsync(new(VbCableHelperCommand.Remove)));
        File.WriteAllText(Path.Combine(folder, Setup), "something else");
        Assert.Equal(new(VbCableHelperOutcome.PackageRejected, (int)VbCablePackageProblem.Different), await CreateHost().RunAsync(new(VbCableHelperCommand.Remove)));
        File.WriteAllText(Path.Combine(folder, Setup), "setup");
        Assert.Equal(new(VbCableHelperOutcome.SetupEnded, 0), await CreateHost().RunAsync(new(VbCableHelperCommand.Remove)));
        Assert.Equal([(Path.Combine(folder, Setup), "-u -h")], _program.Runs);
        Assert.False(_program.IsOwned);
    }

    /// <summary>A driver package without a device is the normal state after a removal and must cause no action.</summary>
    [Fact]
    public async Task RemainingPackageIsNeverRemoved()
    {
        _system.Windows.Devices.Clear();
        _system.Windows.Endpoints.Clear();
        Assert.Equal(VbCableHelperOutcome.NotApplicable, (await CreateHost().RunAsync(new(VbCableHelperCommand.Remove))).Outcome);
        Assert.Empty(_program.Runs);
    }

    /// <summary>The search must find exactly the examined package under any number that a browser adds, and read its license.</summary>
    [Fact]
    public void DownloadedPackageIsFoundByItsContent()
    {
        string path = CreatePackage();
        VbCablePackageIdentity identity = Identify(path);
        string folder = Path.Combine(_root, "downloads");
        Directory.CreateDirectory(folder);
        var source = new WindowsVbCablePackageSource(folder, identity);
        Assert.Null(source.Find(CancellationToken.None));
        File.WriteAllBytes(Path.Combine(folder, VbCableOfficialPackage.FileName), new byte[identity.Length]);
        Assert.Null(source.Find(CancellationToken.None));
        string copy = Path.Combine(folder, "VBCABLE_Driver_Pack46 (1).zip");
        File.Copy(path, copy);
        Assert.Equal(new(copy, "license"), source.Find(CancellationToken.None));
    }

    /// <summary>A folder of the user must never count as protected, and an installed program of Windows must.</summary>
    [Fact]
    public void OnlyProgramFoldersAreProtected()
    {
        Directory.CreateDirectory(_root);
        Assert.False(ProtectedFolder.IsProtected(_root));
        Assert.False(ProtectedFolder.IsProtected(Path.Combine(_root, "missing")));
        Assert.True(ProtectedFolder.IsProtected(Path.Combine(Environment.SystemDirectory, "drivers", "etc")));
    }

    /// <summary>Removes the simulated VB-CABLE.</summary>
    private void Remove()
    {
        _system.Windows.Devices.Clear();
        _system.Windows.Endpoints.Clear();
        _system.Windows.Packages.Clear();
    }

    /// <summary>Lets the simulated VB-CABLE appear.</summary>
    private void Restore()
    {
        _system.Windows.Devices[SimulatedWindows.Cable] = SimulatedWindows.Device();
        _system.Windows.Endpoints.AddRange(SimulatedWindows.EndpointsOf(SimulatedWindows.Cable));
    }

    /// <summary>Creates a small package with the structure of the official one, once for each test.</summary>
    /// <returns>Its path.</returns>
    private string CreatePackage()
    {
        if (_package is not null) return _package;
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, $"{Guid.NewGuid():N}.zip");
        using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach ((string name, string content) in new[] { (Setup, "setup"), (VbCableOfficialPackage.LicenseName, "license") })
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(content);
        }

        return _package = path;
    }

    /// <summary>Describes a package of the test.</summary>
    /// <param name="path">The package.</param>
    /// <returns>The identity.</returns>
    private static VbCablePackageIdentity Identify(string path) => new(new FileInfo(path).Length, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), Convert.ToHexString(SHA256.HashData("setup"u8)), 2);

    /// <summary>Creates the helper.</summary>
    /// <param name="identity">The expected package, or null for the last created one.</param>
    /// <returns>The helper.</returns>
    private VbCableHelperHost CreateHost(VbCablePackageIdentity? identity = null)
    {
        // The removal needs no package, only the hash of the installed setup.
        identity ??= Identify(_package ?? CreatePackage());
        var environment = new VbCableHelperEnvironment(_root, Path.Combine(_root, "product"), _isElevated, _ => _isProtected, () => _isInstalling, () => _isHeld ? null : new MemoryStream());
        return new(environment, new WindowsVbCableInspector(_system.Windows), _system.Sequence, _program, TimeProvider.System, identity);
    }

    /// <summary>A program of the manufacturer that is never started.</summary>
    private sealed class Program : IVbCableSetupProgram
    {
        public List<(string Path, string Options)> Runs { get; } = [];
        public Action? OnRun { get; set; }
        public VbCableSetupRun Result { get; set; } = new(null, 0);
        public bool IsSignatureValid { get; set; } = true;
        public bool IsSetupRunning { get; set; }
        public bool? IsOwned { get; private set; }

        /// <inheritdoc />
        public bool IsSigned(string path) => IsSignatureValid;

        /// <inheritdoc />
        public bool IsRunning() => IsSetupRunning;

        /// <inheritdoc />
        public VbCableSetupRun Run(string path, string options, TimeSpan limit)
        {
            Runs.Add((path, options));
            OnRun?.Invoke();
            return Result;
        }

        /// <inheritdoc />
        public void RecordOwnership(bool isInstalled) => IsOwned = isInstalled;
    }
}
