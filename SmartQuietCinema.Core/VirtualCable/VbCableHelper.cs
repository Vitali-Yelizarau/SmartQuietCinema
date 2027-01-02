using System.Diagnostics.CodeAnalysis;

namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>The fixed tasks of the helper with administrator rights. It accepts nothing else, and no task has a target that the caller chooses.</summary>
    public enum VbCableHelperCommand
    {
        /// <summary>Enables the disabled device and then CABLE Input if necessary.</summary>
        Enable,

        /// <summary>Installs the verified package of the manufacturer.</summary>
        Install,

        /// <summary>Removes VB-CABLE with the program that the manufacturer registered. Only the uninstaller uses it.</summary>
        Remove,
    }

    /// <summary>What the helper says about its task. The application never takes it for a proof of success.</summary>
    public enum VbCableHelperOutcome
    {
        /// <summary>The functions of Windows were called and reported no error.</summary>
        Completed = 1,

        /// <summary>Nothing was called, because the state found by the helper does not need or does not permit the task.</summary>
        NotApplicable = 2,

        /// <summary>Windows reported an error for the call. The code is the error.</summary>
        NativeError = 3,

        /// <summary>The program of the manufacturer ended. The code is its exit code, which proves nothing.</summary>
        SetupEnded = 4,

        /// <summary>The program of the manufacturer still runs after the time limit. It is never ended.</summary>
        SetupRunning = 5,

        /// <summary>The program of the manufacturer could not be started. The code is the error.</summary>
        SetupNotStarted = 6,

        /// <summary>The package is missing, changed, or has no valid signature. The code is a <see cref="VbCablePackageProblem"/>.</summary>
        PackageRejected = 7,

        /// <summary>The helper is in a folder that users without administrator rights can change.</summary>
        Unprotected = 8,

        /// <summary>Another operation of an installer or of the helper is running.</summary>
        Busy = 9,

        /// <summary>A call did not return in time, so its effect is not known.</summary>
        Inconclusive = 10,

        /// <summary>Windows needs a restart for the device.</summary>
        RestartRequired = 11,

        /// <summary>The helper was started without administrator rights.</summary>
        NotElevated = 12,
    }

    /// <summary>Why a package of the manufacturer is not used.</summary>
    public enum VbCablePackageProblem
    {
        /// <summary>The file does not exist or cannot be read.</summary>
        Missing = 1,

        /// <summary>It is not exactly the package that was examined for this version of the application.</summary>
        Different = 2,

        /// <summary>The signature of the setup is not valid on this computer.</summary>
        SignatureInvalid = 3,

        /// <summary>The path does not lead to a local drive.</summary>
        LocationRefused = 4,
    }

    /// <summary>The result that the helper returns as its exit code. An exit code needs no file and no channel that another program could write to.</summary>
    /// <param name="Outcome">The outcome.</param>
    /// <param name="Code">The additional code, limited to <see cref="MaximumCode"/>.</param>
    /// <remarks>
    /// Layout of the 32 bits: the constant 5 in the upper four, the outcome in the next four, and the additional code in the lower 24. The constant separates a result from every
    /// other end, for example a crash of .NET (0xE0434352), an access violation (0xC0000005) or a process that was ended with the code 1.
    /// </remarks>
    public readonly record struct VbCableHelperResult(VbCableHelperOutcome Outcome, int Code = 0)
    {
        /// <summary>The largest additional code. A larger one is an HRESULT or an unusual exit code; its lower part is kept for the log.</summary>
        public const int MaximumCode = 0xFFFFFF;

        private const int Signature = 5, SignatureShift = 28, OutcomeShift = 24, OutcomeMask = 0xF;

        /// <summary>Converts the result for the end of the process.</summary>
        /// <returns>The exit code.</returns>
        public int ToExitCode() => Signature << SignatureShift | ((int)Outcome & OutcomeMask) << OutcomeShift | Code & MaximumCode;

        /// <summary>Reads an exit code.</summary>
        /// <param name="exitCode">The exit code.</param>
        /// <returns>The result, or null when the helper ended in another way, so that nothing is known.</returns>
        public static VbCableHelperResult? FromExitCode(int exitCode)
        {
            var outcome = (VbCableHelperOutcome)(exitCode >> OutcomeShift & OutcomeMask);
            return exitCode >>> SignatureShift == Signature && Enum.IsDefined(outcome) ? new(outcome, exitCode & MaximumCode) : null;
        }

        /// <summary>Summarizes an activation inside the helper.</summary>
        /// <param name="result">The activation.</param>
        /// <returns>The result.</returns>
        public static VbCableHelperResult FromActivation(VbCableActivationResult result)
        {
            ArgumentNullException.ThrowIfNull(result);
            return result.Status switch
            {
                VbCableActivationStatus.RestartRequired => new(VbCableHelperOutcome.RestartRequired),
                VbCableActivationStatus.Inconclusive => new(VbCableHelperOutcome.Inconclusive),
                VbCableActivationStatus.AlreadyRunning => new(VbCableHelperOutcome.Busy),
                _ when result.Result.Attempt.NativeError is int error => new(VbCableHelperOutcome.NativeError, error & MaximumCode),
                _ when result.Result.Attempt.WasStarted => new(VbCableHelperOutcome.Completed),
                _ => new(VbCableHelperOutcome.NotApplicable),
            };
        }
    }

    /// <summary>The command line of the helper, shared by both sides.</summary>
    /// <param name="Command">The task.</param>
    /// <param name="PackagePath">Where the package of the manufacturer is. Only for an installation, and only as untrusted data: the helper compares its content with a constant.</param>
    public sealed record VbCableHelperRequest(VbCableHelperCommand Command, string? PackagePath = null)
    {
        private const string EnableArgument = "vbcable-enable", InstallArgument = "vbcable-install", RemoveArgument = "vbcable-remove";

        /// <summary>Converts the request.</summary>
        /// <returns>The arguments.</returns>
        public IReadOnlyList<string> ToArguments() => Command switch
        {
            VbCableHelperCommand.Enable => [EnableArgument],
            VbCableHelperCommand.Install => [InstallArgument, PackagePath ?? throw new InvalidOperationException("An installation needs a package.")],
            _ => [RemoveArgument],
        };

        /// <summary>Reads a request. Everything that is not exactly one of the fixed forms is refused.</summary>
        /// <param name="arguments">The arguments.</param>
        /// <param name="request">The request, or null.</param>
        /// <returns>Whether the arguments are valid.</returns>
        public static bool TryParse(IReadOnlyList<string> arguments, [NotNullWhen(true)] out VbCableHelperRequest? request)
        {
            request = arguments switch
            {
                [EnableArgument] => new(VbCableHelperCommand.Enable),
                [InstallArgument, { Length: > 0 } path] => new(VbCableHelperCommand.Install, path),
                [RemoveArgument] => new(VbCableHelperCommand.Remove),
                _ => null,
            };
            return request is not null;
        }
    }

    /// <summary>Why the helper cannot be used.</summary>
    public enum VbCableHelperProblem
    {
        /// <summary>The helper does not exist beside the application, as in a development build.</summary>
        Missing,

        /// <summary>Other programs of the user could replace the helper, as in every portable copy. It gets no administrator rights then.</summary>
        Unprotected,
    }

    /// <summary>What is known after an attempt to run the helper.</summary>
    /// <param name="Result">The result, or null when there is none.</param>
    /// <param name="StartError">The Win32 error when Windows did not start the helper. <see cref="VbCableAttempt.CancelledError"/> is the declined UAC dialog.</param>
    public sealed record VbCableHelperReport(VbCableHelperResult? Result, int? StartError = null);
}
