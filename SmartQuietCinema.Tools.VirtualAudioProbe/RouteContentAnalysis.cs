using System.Text;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Tools.VirtualAudioProbe;

/// <summary>Classification of a change in alignment shift relative to the current anchor.</summary>
internal enum ShiftChangeKind
{
    /// <summary>The output fell behind by exactly the silence inserted between the windows; no source audio is missing.</summary>
    InsertedSilence,

    /// <summary>The output fell behind without inserted silence: source audio was repeated or overlapped.</summary>
    RepeatedAudio,

    /// <summary>The output moved ahead of the reference: source audio is missing.</summary>
    MissingAudio,

    /// <summary>The output fell behind by an amount different from the inserted silence: silence and loss or repetition combined.</summary>
    Mixed,
}

/// <summary>State of one sampled window.</summary>
internal enum ContentWindowState
{
    /// <summary>Both channels match the processed reference at one unique position.</summary>
    Matched,

    /// <summary>The window contains only silence; whether that silence is expected is decided per silent run.</summary>
    Silent,

    /// <summary>The window is partly silent and its remaining audio was verified at the shift of a neighboring matched window.</summary>
    Boundary,

    /// <summary>The window is partly silent and some of its remaining audio is too short to be compared.</summary>
    Unverified,

    /// <summary>The window matches several reference positions about equally well, so its position is unknown.</summary>
    Ambiguous,

    /// <summary>The window contains audio, or low-level noise in place of audio, that does not match the processed reference.</summary>
    Unmatched,
}

/// <summary>Outcome of the sampled content comparison.</summary>
internal enum ContentVerdict
{
    /// <summary>Too little or ambiguous evidence; neither a defect nor its absence is established.</summary>
    Inconclusive,

    /// <summary>At least one missing, repeated, replaced, or unrecognized span was found.</summary>
    DefectDetected,

    /// <summary>The sampled windows show no defect. This is sampled evidence, not full PCM integrity verification.</summary>
    NoDefectDetectedInSampledWindows,
}

/// <summary>Outcome of the comparison with the level profile of the processed reference.</summary>
internal enum ProcessingVerdict
{
    /// <summary>Too few windows, or the processed and dry references differ only by a nearly constant gain in this recording.</summary>
    InsufficientEvidence,

    /// <summary>At least one channel does not follow the processed level profile.</summary>
    Inconsistent,

    /// <summary>Both channels follow the processed level profile where it clearly differs from the dry signal.</summary>
    Consistent,
}

/// <summary>Position of a silent run relative to the matched windows.</summary>
internal enum SilenceLocation
{
    /// <summary>Before the first matched window.</summary>
    Leading,

    /// <summary>Between matched windows.</summary>
    Interior,

    /// <summary>After the last matched window. The recording cannot show whether audio was lost or the stream had already ended.</summary>
    Trailing,
}

/// <summary>One analysis window aligned against the processed and dry references.</summary>
/// <param name="Frame">First output frame of the window.</param>
/// <param name="State">The comparison result.</param>
/// <param name="Left">Left processed-reference match.</param>
/// <param name="Right">Right processed-reference match.</param>
/// <param name="LeftDry">Left dry-reference match.</param>
/// <param name="Shift">Processed reference frame minus output frame, for matched windows.</param>
/// <param name="LeftProcessedDb">Left level error against the processed reference.</param>
/// <param name="RightProcessedDb">Right level error against the processed reference.</param>
/// <param name="LeftDryDb">Left level error against the dry reference.</param>
/// <param name="RightDryDb">Right level error against the dry reference.</param>
internal sealed record ContentWindow(int Frame, ContentWindowState State, SequenceAlignment.Match Left, SequenceAlignment.Match Right, SequenceAlignment.Match LeftDry, int? Shift,
    double LeftProcessedDb, double RightProcessedDb, double LeftDryDb, double RightDryDb)
{
    /// <summary>Gets whether the window overlaps a run of exact digital silence; such windows never define the alignment shift.</summary>
    public bool TouchesSilence { get; init; }
}

/// <summary>A shift change relative to the anchor, with the silence found between the two windows that bracket it.</summary>
/// <param name="FromFrame">Output frame of the last matched window before the change was exposed.</param>
/// <param name="ToFrame">Output frame of the window that exposed the change.</param>
/// <param name="FromShift">The anchor: the shift expected if nothing was lost or repeated.</param>
/// <param name="ToShift">The measured shift.</param>
/// <param name="SilenceFrames">Exact digital silence between the windows.</param>
/// <param name="Kind">The classification.</param>
internal sealed record ShiftChange(int FromFrame, int ToFrame, int FromShift, int ToShift, int SilenceFrames, ShiftChangeKind Kind)
{
    /// <summary>Gets the change in frames; negative means the output fell behind the reference.</summary>
    public int Delta => ToShift - FromShift;
}

/// <summary>A silent run at a position where the reference contains audio and no shift change explains the silence.</summary>
/// <param name="Start">First silent output frame.</param>
/// <param name="Length">Length in frames.</param>
/// <param name="Location">Position relative to the matched windows.</param>
/// <param name="ReplacedFrames">Reference frames with audio at the aligned position.</param>
internal sealed record UncoveredSilence(int Start, int Length, SilenceLocation Location, int ReplacedFrames);

/// <summary>Correlation and level statistics for one span of constant shift.</summary>
internal sealed record ContentSegment(int FirstFrame, int LastFrame, int Windows, int Shift, double MinimumCorrelation, double ProcessedMedianDb, double ProcessedWithinFraction, double DryInterquartileDb);

/// <summary>Level evidence for one channel.</summary>
/// <param name="Windows">Matched windows with finite level errors.</param>
/// <param name="WithinFraction">Fraction of processed-reference level errors within the tolerance of their median.</param>
/// <param name="ReferenceGainSpreadDb">Interquartile range of the reference DSP gain (processed relative to dry) over the same windows.</param>
internal sealed record ChannelProcessing(int Windows, double WithinFraction, double ReferenceGainSpreadDb);

/// <summary>The complete result of one offline content analysis.</summary>
/// <param name="Windows">Every analysis window.</param>
/// <param name="SilentRuns">Runs of exact digital silence of at least the reporting length.</param>
/// <param name="ShiftChanges">Every shift change relative to the anchor.</param>
/// <param name="UncoveredSilences">Silent runs that replaced reference audio.</param>
/// <param name="Segments">Statistics for each span of constant shift.</param>
/// <param name="LatencyFrames">DSP lookahead of the processed reference.</param>
/// <param name="ProcessingChannels">Level evidence for the left and right channels.</param>
/// <param name="SampledFraction">Fraction of the recording's frames that lie inside an analysis window.</param>
internal sealed record ContentAnalysisResult(IReadOnlyList<ContentWindow> Windows, IReadOnlyList<(int Start, int Length)> SilentRuns, IReadOnlyList<ShiftChange> ShiftChanges,
    IReadOnlyList<UncoveredSilence> UncoveredSilences, IReadOnlyList<ContentSegment> Segments, int LatencyFrames, IReadOnlyList<ChannelProcessing> ProcessingChannels, double SampledFraction)
{
    private const int MinimumMatchedWindows = 4;
    private const int MinimumProcessingWindows = 8;
    private const double MinimumWithinFraction = 0.95;
    // Twice the ±3 dB level tolerance. When the middle half of the reference gains spans at least 6 dB, a dry signal leaves about a
    // quarter of its level errors 3 dB or more from their median, so it cannot also keep the required 95 % within the tolerance.
    private const double MinimumReferenceGainSpreadDb = 6.0;

    /// <summary>Gets the number of windows that contain audio or noise but do not match the reference.</summary>
    public int UnmatchedWindows => Count(ContentWindowState.Unmatched);

    /// <summary>Gets the content verdict. A detected defect takes precedence over missing evidence elsewhere in the recording.</summary>
    public ContentVerdict Verdict
    {
        get
        {
            if (UnmatchedWindows > 0 || UncoveredSilences.Count > 0 || ShiftChanges.Any(change => change.Kind != ShiftChangeKind.InsertedSilence)) return ContentVerdict.DefectDetected;
            bool insufficient = Count(ContentWindowState.Matched) < MinimumMatchedWindows || Count(ContentWindowState.Ambiguous) > 0 || Count(ContentWindowState.Unverified) > 0;
            return insufficient ? ContentVerdict.Inconclusive : ContentVerdict.NoDefectDetectedInSampledWindows;
        }
    }

    /// <summary>
    /// Gets the processing verdict from each channel separately, so a bypass of one channel cannot hide behind the other. Constant
    /// gain differences are allowed; the recording must cover levels where the DSP gain changes enough to rule out a dry signal.
    /// </summary>
    public ProcessingVerdict Processing
    {
        get
        {
            if (ProcessingChannels.Any(channel => channel.Windows < MinimumProcessingWindows)) return ProcessingVerdict.InsufficientEvidence;
            if (ProcessingChannels.Any(channel => channel.WithinFraction < MinimumWithinFraction)) return ProcessingVerdict.Inconsistent;
            return ProcessingChannels.All(channel => channel.ReferenceGainSpreadDb >= MinimumReferenceGainSpreadDb) ? ProcessingVerdict.Consistent : ProcessingVerdict.InsufficientEvidence;
        }
    }

    /// <summary>Counts the windows in one state.</summary>
    /// <param name="state">The state to count.</param>
    /// <returns>The number of windows.</returns>
    public int Count(ContentWindowState state) => Windows.Count(window => window.State == state);
}

/// <summary>
/// Offline diagnostic analysis of a recorded HDA loopback (<c>hda.wav</c>) from <c>route-run --verify-output</c>.
/// It aligns short windows piecewise against the processed and the dry reference of the same deterministic stimulus and reports
/// temporal shifts, inserted silence, missing or repeated audio, per-channel correlation, and level errors.
/// </summary>
/// <remarks>
/// <para>
/// This is not an acceptance check and never changes the strict <see cref="RouteContent.Verify"/> criteria. The wide, re-anchoring
/// search exists to explain a failed run: every change of the alignment shift and every silent run is classified, so the analysis
/// exposes transport discontinuities instead of hiding them. The processed reference is the production DSP with fresh state applied
/// to the stimulus from its first sample, as in the original validation; the live DSP saw only the frames that were actually
/// captured, so small level differences after lost audio are expected.
/// </para>
/// <para>
/// Shifts are compared with an anchor, not with the previous window. The anchor moves only by inserted silence or by a reported
/// change, so several losses below the alignment tolerance accumulate until they are reported. Silence is expected only where the
/// aligned reference is silent too (before the stimulus and during the DSP lookahead) or where the output fell behind by its length.
/// </para>
/// <para>
/// Sampling limits: windows of 20 ms start every 50 ms, so the 30 ms between windows is not compared sample by sample. A loss and an
/// equal repetition within one such span cancel and are not detected. A total loss or repetition of at most
/// <see cref="SequenceAlignment.OffsetToleranceFrames"/> frames is not reported. Correlation uses every eighth sample of a window.
/// Ambiguous positions are searched only within the tracking margin of the best match.
/// </para>
/// </remarks>
internal static class RouteContentAnalysis
{
    private const int Channels = SequenceAlignment.Channels;
    private const int Tolerance = SequenceAlignment.OffsetToleranceFrames;
    private const int WindowMilliseconds = 20;
    private const int StepMilliseconds = 50;
    private const int TrackingMarginMilliseconds = 250;
    private const int ReferenceMarginSeconds = 2;
    private const int MillisecondsPerSecond = 1000;
    private const int SilentRunMinimumFrames = 96;
    private const double MaximumLevelSpreadDb = 3.0;
    // A second position whose correlation is this close to the best one makes the alignment ambiguous; the aperiodic stimulus stays far below.
    private const double AmbiguityCorrelationMargin = 0.05;
    private const double SilenceRms = 0.0005;
    private const ushort IeeeFloatTag = 3;
    private const ushort ExtensibleTag = 0xFFFE;
    private const int SubFormatOffset = 24;
    private static readonly Guid IeeeFloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");

    /// <summary>Analyzes one recording, writes the per-window CSV, and prints the summary; returns zero when the analysis ran.</summary>
    /// <param name="wavePath">Existing HDA loopback WAV, 48 kHz stereo IEEE float.</param>
    /// <param name="csvPath">New CSV path for per-window results.</param>
    /// <returns>Zero when the analysis completed; the analysis itself does not pass or fail the route.</returns>
    internal static int Run(string wavePath, string csvPath)
    {
        if (Path.Exists(csvPath)) throw new IOException("Supply an unused CSV path.");
        int rate = AudioStreamFormat.RouteFormat.SampleRate;
        ContentAnalysisResult result = Analyze(ReadStereoFloat(File.ReadAllBytes(wavePath), rate), rate);
        using (var csv = new StreamWriter(new FileStream(csvPath, FileMode.CreateNew))) WriteCsv(result, csv);
        Console.Write(FormatSummary(result, rate));
        return 0;
    }

    /// <summary>Aligns a whole interleaved stereo recording against freshly built processed and dry references.</summary>
    /// <param name="samples">Interleaved stereo output samples.</param>
    /// <param name="rate">Sample rate in Hertz.</param>
    /// <returns>Windows, shift changes, silent runs, and segment statistics.</returns>
    internal static ContentAnalysisResult Analyze(float[] samples, int rate)
    {
        int frames = samples.Length / Channels;
        float[][] processed = RouteContent.BuildReference(frames + ReferenceMarginSeconds * rate, out int latencyFrames);
        return Analyze(samples, rate, processed, latencyFrames);
    }

    /// <summary>Aligns a recording against an explicit processed reference; the dry reference is the stimulus itself.</summary>
    /// <param name="samples">Interleaved stereo output samples.</param>
    /// <param name="rate">Sample rate in Hertz.</param>
    /// <param name="processed">Per-channel processed reference.</param>
    /// <param name="latencyFrames">Lookahead delay of the processed reference.</param>
    /// <returns>The analysis result.</returns>
    internal static ContentAnalysisResult Analyze(float[] samples, int rate, float[][] processed, int latencyFrames)
    {
        int frames = samples.Length / Channels;
        float[] dryLeft = new float[processed[0].Length];
        for (int frame = 0; frame < dryLeft.Length; frame++) dryLeft[frame] = RouteContent.StimulusSample(frame, rate, 0);
        List<(int Start, int Length)> silentRuns = FindSilentRuns(samples);
        int window = rate * WindowMilliseconds / MillisecondsPerSecond, step = rate * StepMilliseconds / MillisecondsPerSecond, margin = rate * TrackingMarginMilliseconds / MillisecondsPerSecond;
        var windows = new List<ContentWindow>();
        int? shift = null, dryShift = null;
        for (int frame = 0; frame + window <= frames; frame += step)
        {
            ReadOnlySpan<float> block = samples.AsSpan(frame * Channels, window * Channels);
            bool touchesSilence = silentRuns.Any(run => run.Start < frame + window && run.Start + run.Length > frame);
            var left = Locate(block, 0, processed[0], frame, shift, margin);
            var right = Locate(block, 1, processed[1], frame, shift, margin);
            var leftDry = Locate(block, 0, dryLeft, frame, dryShift, margin);
            if (leftDry.Frame is int d) dryShift = d - frame;
            var state = ContentWindowState.Unmatched;
            int? windowShift = null;
            double leftProcessed = double.NaN, leftDryDb = double.NaN, rightProcessed = double.NaN, rightDryDb = double.NaN;
            if (left.Frame is int l && right.Frame is int r && Math.Abs(l - r) <= Tolerance)
            {
                if (IsAmbiguous(block, 0, processed[0], left, margin) || IsAmbiguous(block, 1, processed[1], right, margin)) state = ContentWindowState.Ambiguous;
                else
                {
                    state = ContentWindowState.Matched;
                    windowShift = l - frame;
                    if (!touchesSilence) shift = windowShift;
                    (leftProcessed, leftDryDb) = RouteContent.MeasureLevels(block, 0, processed[0], l, latencyFrames, rate);
                    (rightProcessed, rightDryDb) = RouteContent.MeasureLevels(block, 1, processed[1], r, latencyFrames, rate);
                }
            }
            windows.Add(new(frame, state, left, right, leftDry, windowShift, leftProcessed, rightProcessed, leftDryDb, rightDryDb) { TouchesSilence = touchesSilence });
        }
        ResolveSilence(windows, samples, processed, silentRuns, window);

        // A window that overlaps silence could be aligned to either side of it, so only the others define shifts and levels.
        var tracked = windows.Where(w => w.State == ContentWindowState.Matched && !w.TouchesSilence).ToList();
        var changes = new List<ShiftChange>();
        var uncovered = new List<UncoveredSilence>();
        var segments = new List<List<ContentWindow>>();
        int anchor = 0;
        for (int index = 0; index < tracked.Count; index++)
        {
            ContentWindow current = tracked[index];
            if (index == 0)
            {
                anchor = current.Shift!.Value;
                AddUncovered(silentRuns.Where(run => run.Start < current.Frame), SilenceLocation.Leading, anchor, processed, uncovered);
                segments.Add([current]);
                continue;
            }
            ContentWindow previous = tracked[index - 1];
            var between = silentRuns.Where(run => run.Start > previous.Frame && run.Start < current.Frame).ToList();
            int silence = between.Sum(run => run.Length), delta = current.Shift!.Value - anchor;
            if (Math.Abs(delta) > Tolerance)
            {
                ShiftChangeKind kind = Classify(delta, silence);
                changes.Add(new(previous.Frame, current.Frame, anchor, current.Shift.Value, silence, kind));
                segments.Add([]);
                // Inserted silence moves the anchor by exactly its length, so a residual of a few frames still counts toward later drift.
                anchor = kind == ShiftChangeKind.InsertedSilence ? anchor - silence : current.Shift.Value;
            }
            else AddUncovered(between, SilenceLocation.Interior, anchor, processed, uncovered);
            segments[^1].Add(current);
        }
        if (tracked.Count > 0) AddUncovered(silentRuns.Where(run => run.Start > tracked[^1].Frame), SilenceLocation.Trailing, anchor, processed, uncovered);

        ChannelProcessing[] channels = [MeasureProcessing(tracked.Select(w => (w.LeftProcessedDb, w.LeftDryDb))), MeasureProcessing(tracked.Select(w => (w.RightProcessedDb, w.RightDryDb)))];
        return new(windows, silentRuns, changes, uncovered, segments.Select(Summarize).ToList(), latencyFrames, channels, frames == 0 ? 0 : windows.Count * (double)window / frames);
    }

    /// <summary>
    /// Decides the state of every window that overlaps silence or has too little level to correlate, using the shifts of the nearest
    /// matched windows. Overlapping a silent run never explains a window by itself: its remaining audio must match the reference.
    /// </summary>
    /// <param name="windows">All windows; entries are replaced with their final state.</param>
    /// <param name="samples">Interleaved output samples.</param>
    /// <param name="processed">Per-channel processed reference.</param>
    /// <param name="silentRuns">Runs of exact digital silence.</param>
    /// <param name="window">Window length in frames.</param>
    private static void ResolveSilence(List<ContentWindow> windows, float[] samples, float[][] processed, List<(int Start, int Length)> silentRuns, int window)
    {
        for (int index = 0; index < windows.Count; index++)
        {
            ContentWindow w = windows[index];
            int?[] shifts = [NearestShift(windows, index, -1), NearestShift(windows, index, 1)];
            if (w.TouchesSilence) windows[index] = w with { State = ResolveBoundary(w, samples, processed, silentRuns, window, shifts) };
            else if (w.State == ContentWindowState.Unmatched && IsSilent(samples.AsSpan(w.Frame * Channels, window * Channels)))
            {
                // Low-level noise counts as silence only where the reference has no audio either, or when nothing could be aligned at all.
                bool aligned = shifts.Any(shift => shift is not null);
                bool expected = shifts.Any(shift => shift is int s && CountReferenceAudio(processed, w.Frame + s, window) <= Tolerance);
                if (!aligned || expected) windows[index] = w with { State = ContentWindowState.Silent };
            }
        }
    }

    /// <summary>Verifies the audio next to the silent runs inside one window.</summary>
    /// <param name="w">The window, which overlaps at least one silent run.</param>
    /// <param name="samples">Interleaved output samples.</param>
    /// <param name="processed">Per-channel processed reference.</param>
    /// <param name="silentRuns">Runs of exact digital silence in time order.</param>
    /// <param name="window">Window length in frames.</param>
    /// <param name="shifts">Shifts of the nearest matched windows before and after, or null.</param>
    /// <returns>Silent for a fully silent window, Unmatched if any audio fails, Unverified if any is too short, or the confirmed state.</returns>
    /// <remarks>
    /// A remainder shorter than the minimum correlation length is extended away from the silence into the adjacent unsampled audio.
    /// Audio enclosed by two silent runs or by the end of the recording cannot be extended and stays unverified.
    /// </remarks>
    private static ContentWindowState ResolveBoundary(ContentWindow w, float[] samples, float[][] processed, List<(int Start, int Length)> silentRuns, int window, int?[] shifts)
    {
        const int MinimumFrames = SequenceAlignment.MinimumWindowFrames;
        int windowEnd = w.Frame + window, audioStart = 0;
        bool hasAudio = false, unverified = false;
        // Walk the audio between consecutive silent runs; the end of the recording closes the last span.
        foreach ((int runStart, int runLength) in silentRuns.Append((samples.Length / Channels, 0)))
        {
            int start = Math.Max(audioStart, w.Frame), end = Math.Min(runStart, windowEnd);
            if (end > start)
            {
                hasAudio = true;
                if (end - start < MinimumFrames)
                {
                    if (start == audioStart) end = Math.Min(runStart, start + MinimumFrames);
                    else start = Math.Max(audioStart, end - MinimumFrames);
                }
                if (end - start < MinimumFrames) unverified = true;
                else if (!MatchesAny(samples.AsSpan(start * Channels, (end - start) * Channels), processed, start, shifts)) return ContentWindowState.Unmatched;
            }
            audioStart = runStart + runLength;
            if (audioStart >= windowEnd) break;
        }
        if (!hasAudio) return ContentWindowState.Silent;
        if (unverified) return ContentWindowState.Unverified;
        return w.State == ContentWindowState.Unmatched ? ContentWindowState.Boundary : w.State;
    }

    /// <summary>Returns the shift of the nearest matched window that does not overlap silence, in one direction.</summary>
    /// <param name="windows">All windows.</param>
    /// <param name="index">The window to start from.</param>
    /// <param name="direction">-1 for earlier windows or 1 for later ones.</param>
    /// <returns>The shift, or null when there is none.</returns>
    private static int? NearestShift(List<ContentWindow> windows, int index, int direction)
    {
        for (int i = index + direction; i >= 0 && i < windows.Count; i += direction) if (windows[i].State == ContentWindowState.Matched && !windows[i].TouchesSilence) return windows[i].Shift;
        return null;
    }

    /// <summary>Returns whether both channels of a span match the reference at one of the expected shifts within the tolerance.</summary>
    /// <param name="span">Interleaved output samples.</param>
    /// <param name="processed">Per-channel processed reference.</param>
    /// <param name="frame">Output frame of the first sample.</param>
    /// <param name="shifts">Candidate shifts; null entries are ignored.</param>
    /// <returns>True when both channels match at the same candidate.</returns>
    private static bool MatchesAny(ReadOnlySpan<float> span, float[][] processed, int frame, int?[] shifts)
    {
        foreach (int? candidate in shifts)
        {
            if (candidate is not int shift) continue;
            int expected = frame + shift;
            if (SequenceAlignment.Find(span, 0, processed[0], expected - Tolerance, expected + Tolerance).Frame is not null &&
                SequenceAlignment.Find(span, 1, processed[1], expected - Tolerance, expected + Tolerance).Frame is not null) return true;
        }
        return false;
    }

    /// <summary>Returns whether another position within the tracking margin matches almost as well as the best one, as for periodic content.</summary>
    /// <param name="block">Interleaved window samples.</param>
    /// <param name="channel">Channel index.</param>
    /// <param name="reference">Reference of that channel.</param>
    /// <param name="best">The accepted match.</param>
    /// <param name="margin">Search distance in frames on both sides.</param>
    /// <returns>True when the position is not unique.</returns>
    private static bool IsAmbiguous(ReadOnlySpan<float> block, int channel, float[] reference, SequenceAlignment.Match best, int margin)
    {
        // Positions closer than half a window belong to the correlation peak of the best match itself.
        int frame = best.Frame!.Value, exclusion = block.Length / Channels / 2;
        var before = SequenceAlignment.Find(block, channel, reference, frame - margin, frame - exclusion);
        var after = SequenceAlignment.Find(block, channel, reference, frame + exclusion, frame + margin);
        double limit = best.Correlation - AmbiguityCorrelationMargin;
        return before.Frame is not null && before.Correlation >= limit || after.Frame is not null && after.Correlation >= limit;
    }

    /// <summary>Adds the silent runs that lie where the aligned reference contains audio; silence of the reference itself is expected.</summary>
    /// <param name="runs">Silent runs that no shift change explains.</param>
    /// <param name="location">Their position relative to the matched windows.</param>
    /// <param name="shift">Shift that maps output frames to reference frames.</param>
    /// <param name="processed">Per-channel processed reference.</param>
    /// <param name="uncovered">Receives the runs that replaced audio.</param>
    private static void AddUncovered(IEnumerable<(int Start, int Length)> runs, SilenceLocation location, int shift, float[][] processed, List<UncoveredSilence> uncovered)
    {
        foreach ((int start, int length) in runs)
        {
            int replaced = CountReferenceAudio(processed, start + shift, length);
            if (replaced > Tolerance) uncovered.Add(new(start, length, location, replaced));
        }
    }

    /// <summary>
    /// Counts reference frames with audio in a range. Frames before the reference precede the stimulus and are silent; frames after its
    /// end are unknown and counted as audio, so missing reference coverage never excuses silence.
    /// </summary>
    /// <param name="processed">Per-channel processed reference.</param>
    /// <param name="start">First reference frame, possibly negative.</param>
    /// <param name="length">Number of frames.</param>
    /// <returns>The number of frames with audio.</returns>
    private static int CountReferenceAudio(float[][] processed, int start, int length)
    {
        int count = 0;
        for (int frame = Math.Max(0, start); frame < start + length; frame++) if (frame >= processed[0].Length || processed[0][frame] != 0f || processed[1][frame] != 0f) count++;
        return count;
    }

    /// <summary>Summarizes the level evidence of one channel.</summary>
    /// <param name="levels">Level errors in dB against the processed and the dry reference, per matched window.</param>
    /// <returns>The channel evidence.</returns>
    /// <remarks>The dry error minus the processed error cancels the output level and leaves the gain of the reference DSP in that window.</remarks>
    private static ChannelProcessing MeasureProcessing(IEnumerable<(double Processed, double Dry)> levels)
    {
        var finite = levels.Where(level => double.IsFinite(level.Processed) && double.IsFinite(level.Dry)).ToList();
        double[] errors = finite.Select(level => level.Processed).Order().ToArray(), gains = finite.Select(level => level.Dry - level.Processed).Order().ToArray();
        return new(errors.Length, errors.Length == 0 ? 0 : WithinFraction(errors), InterquartileRange(gains));
    }

    /// <summary>Classifies a shift change from its size and the silence inserted between its windows.</summary>
    /// <param name="delta">Shift change in frames; negative means the output fell behind.</param>
    /// <param name="silence">Exact digital silence between the windows, in frames.</param>
    /// <returns>The classification.</returns>
    internal static ShiftChangeKind Classify(int delta, int silence)
    {
        if (delta > 0) return ShiftChangeKind.MissingAudio;
        if (silence == 0) return ShiftChangeKind.RepeatedAudio;
        return Math.Abs(-delta - silence) <= SequenceAlignment.OffsetToleranceFrames ? ShiftChangeKind.InsertedSilence : ShiftChangeKind.Mixed;
    }

    /// <summary>Formats the human-readable summary printed by the command.</summary>
    /// <param name="result">The analysis result.</param>
    /// <param name="rate">Sample rate in Hertz.</param>
    /// <returns>The summary text.</returns>
    internal static string FormatSummary(ContentAnalysisResult result, int rate)
    {
        var text = new StringBuilder();
        text.AppendLine($"Windows: total={result.Windows.Count}, {string.Join(", ", Enum.GetValues<ContentWindowState>().Select(state => $"{Name(state)}={result.Count(state)}"))}; DSP lookahead={result.LatencyFrames} frames");
        text.AppendLine($"Silent runs >= {SilentRunMinimumFrames} frames: {result.SilentRuns.Count}");
        foreach (var run in result.SilentRuns) text.AppendLine(FormattableString.Invariant($"  silence at frame {run.Start} ({run.Start / (double)rate:F3} s), {run.Length} frames ({run.Length * 1000.0 / rate:F1} ms)"));
        text.AppendLine("Processed-reference shift changes relative to the anchor (reference frame minus output frame):");
        foreach (var change in result.ShiftChanges)
            text.AppendLine(FormattableString.Invariant($"  between {change.FromFrame / (double)rate:F3} s and {change.ToFrame / (double)rate:F3} s: shift {change.FromShift} -> {change.ToShift} ({change.Delta:+#;-#;0} frames, {change.Delta * 1000.0 / rate:+0.0;-0.0} ms); silence in between {change.SilenceFrames} frames; {change.Kind}"));
        if (result.ShiftChanges.Count > 0) text.AppendLine($"  cumulative shift change: {result.ShiftChanges.Sum(change => change.Delta)} frames");
        foreach (var run in result.UncoveredSilences)
        {
            string meaning = run.Location == SilenceLocation.Trailing ? "lost audio and an earlier end of the stream cannot be distinguished" : "audio replaced by silence";
            text.AppendLine(FormattableString.Invariant($"  {Name(run.Location)} silence at {run.Start / (double)rate:F3} s ({run.Length} frames) where the reference has {run.ReplacedFrames} frames of audio: {meaning}"));
        }
        for (int index = 0; index < result.Segments.Count; index++)
        {
            var s = result.Segments[index];
            text.AppendLine(FormattableString.Invariant($"Segment {index + 1}: {s.FirstFrame / (double)rate:F3}-{s.LastFrame / (double)rate:F3} s, windows={s.Windows}, shift={s.Shift}, min corr={s.MinimumCorrelation:F3}, processed error median={s.ProcessedMedianDb:F2} dB, within +/-{MaximumLevelSpreadDb} dB={s.ProcessedWithinFraction:P0}, dry error IQR={s.DryInterquartileDb:F2} dB"));
        }
        for (int channel = 0; channel < result.ProcessingChannels.Count; channel++)
        {
            var c = result.ProcessingChannels[channel];
            text.AppendLine(FormattableString.Invariant($"Processing, {(channel == 0 ? "left" : "right")}: windows={c.Windows}, within +/-{MaximumLevelSpreadDb} dB={c.WithinFraction:P1}, reference DSP gain IQR={c.ReferenceGainSpreadDb:F2} dB"));
        }
        text.AppendLine($"Content: {result.Verdict}; processing: {result.Processing}");
        text.AppendLine(FormattableString.Invariant($"Diagnostic only, sampled evidence and not full PCM integrity verification: {WindowMilliseconds} ms windows every {StepMilliseconds} ms cover {result.SampledFraction:P0} of the recording. A total loss or repetition of at most {Tolerance} frames and changes that cancel between two windows are not detected."));
        return text.ToString();
    }

    /// <summary>Writes one CSV row per window.</summary>
    /// <param name="result">The analysis result.</param>
    /// <param name="csv">The destination.</param>
    private static void WriteCsv(ContentAnalysisResult result, TextWriter csv)
    {
        csv.WriteLine("output_frame,state,left_processed_frame,right_processed_frame,left_processed_corr,right_processed_corr,processed_shift,left_dry_frame,left_dry_corr,left_processed_error_db,right_processed_error_db,left_dry_error_db,right_dry_error_db");
        foreach (var w in result.Windows)
            csv.WriteLine(FormattableString.Invariant($"{w.Frame},{Name(w.State)},{w.Left.Frame},{w.Right.Frame},{w.Left.Correlation:F4},{w.Right.Correlation:F4},{w.Shift},{w.LeftDry.Frame},{w.LeftDry.Correlation:F4},{w.LeftProcessedDb:F3},{w.RightProcessedDb:F3},{w.LeftDryDb:F3},{w.RightDryDb:F3}"));
    }

    /// <summary>Returns the lower-case report name of an enumeration value.</summary>
    private static string Name(Enum value) => value.ToString().ToLowerInvariant();

    /// <summary>Searches near the previous shift first and falls back to the whole reference, so a jump is found rather than missed.</summary>
    /// <returns>The best match, or an unmatched result for silent or unrelated content.</returns>
    private static SequenceAlignment.Match Locate(ReadOnlySpan<float> block, int channel, float[] reference, int frame, int? shift, int margin)
    {
        if (shift is int known)
        {
            var near = SequenceAlignment.Find(block, channel, reference, frame + known - margin, frame + known + margin);
            if (near.Frame is not null) return near;
        }
        return SequenceAlignment.Find(block, channel, reference, 0, reference.Length);
    }

    /// <summary>Computes correlation and level statistics for one span of constant shift.</summary>
    /// <param name="segment">Matched windows of the span.</param>
    /// <returns>The segment statistics.</returns>
    private static ContentSegment Summarize(List<ContentWindow> segment)
    {
        double[] processed = segment.SelectMany(w => new[] { w.LeftProcessedDb, w.RightProcessedDb }).Where(double.IsFinite).Order().ToArray();
        double[] dry = segment.SelectMany(w => new[] { w.LeftDryDb, w.RightDryDb }).Where(double.IsFinite).Order().ToArray();
        double median = processed.Length == 0 ? double.NaN : processed[processed.Length / 2];
        return new(segment[0].Frame, segment[^1].Frame, segment.Count, segment[0].Shift!.Value, segment.Min(w => Math.Min(w.Left.Correlation, w.Right.Correlation)), median,
            processed.Length == 0 ? 0 : WithinFraction(processed), InterquartileRange(dry));
    }

    /// <summary>Returns the distance between the first and third quartile.</summary>
    /// <param name="sorted">Sorted, finite values.</param>
    /// <returns>The interquartile range, or NaN for fewer than four values.</returns>
    private static double InterquartileRange(double[] sorted) => sorted.Length < 4 ? double.NaN : sorted[sorted.Length * 3 / 4] - sorted[sorted.Length / 4];

    /// <summary>Returns the fraction of sorted level errors within the spread tolerance of their median.</summary>
    /// <param name="sorted">Sorted, finite level errors in dB.</param>
    /// <returns>The fraction between zero and one.</returns>
    private static double WithinFraction(double[] sorted)
    {
        double median = sorted[sorted.Length / 2];
        return sorted.Count(error => Math.Abs(error - median) <= MaximumLevelSpreadDb) / (double)sorted.Length;
    }

    /// <summary>Reports whether a window has no usable signal for correlation.</summary>
    private static bool IsSilent(ReadOnlySpan<float> block)
    {
        double power = 0;
        foreach (float sample in block) power += sample * sample;
        return Math.Sqrt(power / block.Length) < SilenceRms;
    }

    /// <summary>Finds runs where both channels are exactly zero, the form of route priming and underflow silence.</summary>
    internal static List<(int Start, int Length)> FindSilentRuns(float[] samples)
    {
        var runs = new List<(int, int)>();
        int start = -1, frames = samples.Length / Channels;
        for (int frame = 0; frame <= frames; frame++)
        {
            bool zero = frame < frames && samples[frame * Channels] == 0f && samples[frame * Channels + 1] == 0f;
            if (zero && start < 0) start = frame;
            if (!zero && start >= 0)
            {
                if (frame - start >= SilentRunMinimumFrames) runs.Add((start, frame - start));
                start = -1;
            }
        }
        return runs;
    }

    /// <summary>
    /// Reads an interleaved stereo IEEE float WAV at the route rate and rejects malformed or unsupported files with a diagnostic
    /// message. The RIFF chunks are parsed directly because the evidence files use <c>WAVE_FORMAT_EXTENSIBLE</c>, whose float subtype
    /// must be checked explicitly.
    /// </summary>
    /// <param name="file">The complete WAV file contents.</param>
    /// <param name="rate">The required sample rate in Hertz.</param>
    /// <returns>Interleaved samples.</returns>
    /// <exception cref="InvalidDataException">Thrown for truncated or inconsistent RIFF structure, partial frames, or non-finite samples.</exception>
    /// <exception cref="NotSupportedException">Thrown for a valid file in another format, channel count, rate, or subtype.</exception>
    /// <remarks>All size arithmetic uses 64-bit values, so a declared chunk size near 4 GiB cannot overflow past the RIFF boundary checks.</remarks>
    internal static float[] ReadStereoFloat(byte[] file, int rate)
    {
        const int HeaderBytes = 12, ChunkHeaderBytes = 8, RiffSizeOffset = 4;
        if (file.Length < HeaderBytes || Encoding.ASCII.GetString(file, 0, 4) != "RIFF" || Encoding.ASCII.GetString(file, 8, 4) != "WAVE") throw new InvalidDataException("Not a RIFF WAVE file.");
        long riffEnd = ChunkHeaderBytes + (long)BitConverter.ToUInt32(file, RiffSizeOffset);
        if (riffEnd > file.Length) throw new InvalidDataException($"The RIFF chunk declares {riffEnd} bytes but the file has {file.Length}: truncated file.");
        bool formatValid = false;
        for (long offset = HeaderBytes; offset < riffEnd;)
        {
            if (offset + ChunkHeaderBytes > riffEnd) throw new InvalidDataException($"Truncated chunk header at byte {offset}.");
            string id = Encoding.ASCII.GetString(file, (int)offset, 4);
            long size = BitConverter.ToUInt32(file, (int)offset + 4), body = offset + ChunkHeaderBytes;
            if (body + size > riffEnd) throw new InvalidDataException($"Truncated '{id}' chunk: {size} bytes declared, {riffEnd - body} available inside the RIFF chunk.");
            // RIFF chunks are word aligned: an odd-sized chunk is followed by one padding byte that must lie inside the RIFF chunk.
            long next = body + size + (size & 1);
            if (next > riffEnd) throw new InvalidDataException($"The odd-sized '{id}' chunk has no RIFF padding byte.");
            if (id == "fmt ")
            {
                if (formatValid) throw new InvalidDataException("Duplicate format chunk.");
                ValidateFormat(file, (int)body, (int)size, rate);
                formatValid = true;
            }
            else if (id == "data")
            {
                if (!formatValid) throw new InvalidDataException("The data chunk precedes the format chunk.");
                if (size % (Channels * sizeof(float)) != 0) throw new InvalidDataException($"The data chunk ({size} bytes) is not a whole number of {Channels * sizeof(float)}-byte stereo float frames.");
                var samples = new float[size / sizeof(float)];
                Buffer.BlockCopy(file, (int)body, samples, 0, (int)size);
                for (int index = 0; index < samples.Length; index++) if (!float.IsFinite(samples[index])) throw new InvalidDataException($"Non-finite sample at index {index}.");
                return samples;
            }
            offset = next;
        }
        throw new InvalidDataException("No data chunk.");
    }

    /// <summary>Validates a format chunk: IEEE float (plain or extensible with the float subtype), stereo, the route rate, 32 bits, and consistent derived fields.</summary>
    /// <param name="file">The complete WAV file contents.</param>
    /// <param name="body">Offset of the chunk body.</param>
    /// <param name="size">Size of the chunk body in bytes.</param>
    /// <param name="rate">The required sample rate in Hertz.</param>
    private static void ValidateFormat(byte[] file, int body, int size, int rate)
    {
        const int MinimumFormatBytes = 16, ExtensibleFormatBytes = 40, ExtensionSizeOffset = 16, ValidBitsOffset = 18, MinimumExtensionBytes = 22, BitsPerSample = 32;
        if (size < MinimumFormatBytes) throw new InvalidDataException($"The format chunk has {size} bytes; at least {MinimumFormatBytes} are required.");
        ushort tag = BitConverter.ToUInt16(file, body), channels = BitConverter.ToUInt16(file, body + 2), blockAlign = BitConverter.ToUInt16(file, body + 12), bits = BitConverter.ToUInt16(file, body + 14);
        uint sampleRate = BitConverter.ToUInt32(file, body + 4), byteRate = BitConverter.ToUInt32(file, body + 8);
        if (tag == ExtensibleTag)
        {
            if (size < ExtensibleFormatBytes || BitConverter.ToUInt16(file, body + ExtensionSizeOffset) < MinimumExtensionBytes) throw new InvalidDataException("The WAVE_FORMAT_EXTENSIBLE format chunk is truncated.");
            var subtype = new Guid(file.AsSpan(body + SubFormatOffset, 16));
            if (subtype != IeeeFloatSubtype) throw new NotSupportedException($"Unsupported WAVE_FORMAT_EXTENSIBLE subtype {subtype}; IEEE float is required.");
            if (BitConverter.ToUInt16(file, body + ValidBitsOffset) != BitsPerSample) throw new NotSupportedException("Only 32 valid bits per float sample are supported.");
        }
        else if (tag != IeeeFloatTag) throw new NotSupportedException($"Unsupported format tag 0x{tag:X4}; IEEE float is required.");
        if (channels != Channels || sampleRate != rate || bits != BitsPerSample) throw new NotSupportedException($"Expected {rate} Hz, {Channels} channels, {BitsPerSample}-bit float; found {sampleRate} Hz, {channels} channels, {bits} bits.");
        if (blockAlign != Channels * sizeof(float) || byteRate != (uint)rate * blockAlign) throw new InvalidDataException($"Inconsistent format chunk: block align {blockAlign}, byte rate {byteRate}.");
    }
}
