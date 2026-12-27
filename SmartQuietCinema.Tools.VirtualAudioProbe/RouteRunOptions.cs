using System.Globalization;

namespace SmartQuietCinema.Tools.VirtualAudioProbe;

/// <summary>Validated command-line options of one <c>route-run</c>.</summary>
/// <param name="CaptureId">The virtual render endpoint ID.</param>
/// <param name="PlaybackId">The HDA render endpoint ID.</param>
/// <param name="Seconds">Steady-state duration after settling.</param>
/// <param name="Stimulus">Whether to render the deterministic stimulus into the virtual endpoint.</param>
/// <param name="VerifyOutput">Whether to capture and check the HDA loopback.</param>
/// <param name="Telemetry">Whether to record route telemetry.</param>
/// <param name="RenderWarmupMilliseconds">Diagnostic playback warm-up with silence before the original startup sequence, or zero for none.</param>
/// <param name="EvidenceDirectory">An existing evidence directory, or null.</param>
internal sealed record RouteRunOptions(string CaptureId, string PlaybackId, int Seconds, bool Stimulus, bool VerifyOutput, bool Telemetry, int RenderWarmupMilliseconds, string? EvidenceDirectory)
{
    internal const string RenderWarmupOption = "--render-warmup-ms";
    // Covers several multiples of the roughly 3.5 s startup transient while keeping a maximum-length run below the 120 s child timeout of the VMware runner.
    internal const int MaximumRenderWarmupMilliseconds = 30_000;
    private const int MinimumSeconds = 1;
    private const int MaximumSeconds = 60;
    // Command, capture ID, playback ID, and seconds precede the optional flags.
    private const int RequiredArguments = 4;

    internal static readonly string Usage = $"Usage: VirtualAudioProbe route-run <virtual-render-id> <HDA-render-id> <{MinimumSeconds}-{MaximumSeconds} seconds> [--stimulus [{RenderWarmupOption} <0-{MaximumRenderWarmupMilliseconds}>] [--verify-output [--telemetry] [--evidence <existing-directory>]]] (--telemetry requires --evidence)";

    /// <summary>Parses the complete command line and enforces the option dependencies.</summary>
    /// <param name="args">The command line starting with <c>route-run</c>.</param>
    /// <returns>The options, or null for incorrect usage.</returns>
    internal static RouteRunOptions? Parse(string[] args)
    {
        if (args.Length < RequiredArguments || !int.TryParse(args[3], out int seconds) || seconds is < MinimumSeconds or > MaximumSeconds) return null;
        int evidenceIndex = Array.IndexOf(args, "--evidence");
        bool hasEvidence = evidenceIndex >= RequiredArguments && evidenceIndex == args.Length - 2;
        List<string> flags = [.. args[RequiredArguments..(hasEvidence ? evidenceIndex : args.Length)]];

        int warmup = 0, warmupIndex = flags.IndexOf(RenderWarmupOption);
        if (warmupIndex >= 0)
        {
            if (warmupIndex + 1 == flags.Count || !int.TryParse(flags[warmupIndex + 1], NumberStyles.None, CultureInfo.InvariantCulture, out warmup) || warmup > MaximumRenderWarmupMilliseconds) return null;
            flags.RemoveRange(warmupIndex, 2);
        }

        bool stimulus = flags.Contains("--stimulus"), verifyOutput = flags.Contains("--verify-output"), telemetry = flags.Contains("--telemetry");
        if (flags.Any(option => option is not ("--stimulus" or "--verify-output" or "--telemetry")) || (verifyOutput && !stimulus) || (warmupIndex >= 0 && !stimulus) ||
            (hasEvidence && (!verifyOutput || !Directory.Exists(args[evidenceIndex + 1]))) || (telemetry && !hasEvidence)) return null;
        return new(args[1], args[2], seconds, stimulus, verifyOutput, telemetry, warmup, hasEvidence ? Path.GetFullPath(args[evidenceIndex + 1]) : null);
    }
}
