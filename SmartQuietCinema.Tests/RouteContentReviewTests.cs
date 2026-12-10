using SmartQuietCinema.Tools.VirtualAudioProbe;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Regression tests for the independent review findings on the offline analyzer: boundary losses and cumulative shifts (P2-05), and
/// dry audio classified as DSP output (P2-06). They prevent a positive result that the sampled evidence does not support.
/// </summary>
public sealed class RouteContentReviewTests
{
    private const int Rate = 48000;
    private const int Channels = 2;
    private const int ReferenceFrames = 192_000;
    private const int OutputFrames = 96_000;
    private const int ExcerptStart = 12_000;
    private const int StepFrames = 2400;
    private const int WindowFrames = 960;
    private static readonly Lazy<(float[][] Processed, int Latency)> Reference = new(() => (RouteContent.BuildReference(ReferenceFrames, out int latency), latency));

    /// <summary>Review case 1: the silence of the DSP lookahead at the start of the reference is expected and is not a defect.</summary>
    [Fact]
    public void LookaheadSilenceIsExpected()
    {
        Assert.Equal(576, Reference.Value.Latency);
        ContentAnalysisResult result = Analyze(Excerpt(0));
        Assert.Contains((0, 576), result.SilentRuns);
        Assert.Empty(result.UncoveredSilences);
        Assert.Equal(ContentVerdict.NoDefectDetectedInSampledWindows, result.Verdict);
    }

    /// <summary>Review case 2: a clean excerpt from the middle of the reference has no defect.</summary>
    [Fact]
    public void CleanExcerptHasNoDefect()
    {
        ContentAnalysisResult result = Analyze(Excerpt(ExcerptStart));
        Assert.Empty(result.ShiftChanges);
        Assert.Equal(result.Windows.Count, result.Count(ContentWindowState.Matched));
        Assert.Equal(ContentVerdict.NoDefectDetectedInSampledWindows, result.Verdict);
    }

    /// <summary>Review cases 3 and 4: silence replacing the first or last 12,000 frames is a defect although no matched window brackets it.</summary>
    [Theory]
    [InlineData(0, nameof(SilenceLocation.Leading))]
    [InlineData(OutputFrames - 12_000, nameof(SilenceLocation.Trailing))]
    public void SilenceAtTheRecordingBoundaryIsDetected(int start, string location)
    {
        float[] samples = Excerpt(ExcerptStart);
        Array.Clear(samples, start * Channels, 12_000 * Channels);
        ContentAnalysisResult result = Analyze(samples);
        UncoveredSilence silence = Assert.Single(result.UncoveredSilences);
        Assert.Equal((start, 12_000, Enum.Parse<SilenceLocation>(location), 12_000), (silence.Start, silence.Length, silence.Location, silence.ReplacedFrames));
        Assert.Equal(ContentVerdict.DefectDetected, result.Verdict);
    }

    /// <summary>
    /// Review case 5: six losses of two frames are each below the alignment tolerance but add up to twelve frames. Comparison with a
    /// stable anchor reports the accumulated loss; comparison of adjacent windows missed all of it.
    /// </summary>
    [Fact]
    public void CumulativeSmallLossesAreDetected()
    {
        const int LossPeriodFrames = 14_400;
        var samples = new float[OutputFrames * Channels];
        for (int frame = 0; frame < OutputFrames; frame++) Copy(samples, frame, ExcerptStart + frame + 2 * (frame / LossPeriodFrames));
        ContentAnalysisResult result = Analyze(samples);
        Assert.All(result.ShiftChanges, change => Assert.Equal(ShiftChangeKind.MissingAudio, change.Kind));
        Assert.Equal(12, result.ShiftChanges.Sum(change => change.Delta));
        Assert.Equal(ContentVerdict.DefectDetected, result.Verdict);
    }

    /// <summary>
    /// Unrelated audio next to genuinely inserted silence is a defect even when every window that contains it also overlaps the
    /// silence, both for a remainder long enough to compare and for a short one that is extended into the following audio. The same
    /// recording with correct audio next to the silence has no defect.
    /// </summary>
    [Theory]
    [InlineData(400, 560, true)]
    [InlineData(800, 300, true)]
    [InlineData(400, 0, false)]
    [InlineData(800, 0, false)]
    public void AudioNextToInsertedSilenceIsVerified(int silenceFrames, int wrongFrames, bool defect)
    {
        const int SilenceStart = 10 * StepFrames;
        var samples = new float[OutputFrames * Channels];
        for (int frame = 0; frame < OutputFrames; frame++)
        {
            int afterSilence = frame - SilenceStart - silenceFrames;
            if (frame >= SilenceStart && afterSilence < 0) continue;
            // Wrong audio comes from a distant part of the same reference, so it has a plausible level and spectrum.
            int source = ExcerptStart + (frame < SilenceStart ? frame : frame - silenceFrames);
            Copy(samples, frame, afterSilence >= 0 && afterSilence < wrongFrames ? source + 50_000 : source);
        }
        ContentAnalysisResult result = Analyze(samples);
        Assert.Equal(ShiftChangeKind.InsertedSilence, Assert.Single(result.ShiftChanges).Kind);
        Assert.Equal(defect ? ContentVerdict.DefectDetected : ContentVerdict.NoDefectDetectedInSampledWindows, result.Verdict);
    }

    /// <summary>Audio too short to compare between two silent runs is reported as unverified, which makes the result inconclusive.</summary>
    [Fact]
    public void IsolatedShortAudioIsInconclusive()
    {
        const int GapStart = 10 * StepFrames, SilenceFrames = 300, AudioFrames = 200;
        var samples = new float[OutputFrames * Channels];
        for (int frame = 0; frame < OutputFrames; frame++)
        {
            int offset = frame - GapStart;
            if (offset is >= 0 and < SilenceFrames or >= SilenceFrames + AudioFrames and < 2 * SilenceFrames + AudioFrames) continue;
            Copy(samples, frame, ExcerptStart + frame - (offset < 0 ? 0 : offset < SilenceFrames + AudioFrames ? SilenceFrames : 2 * SilenceFrames));
        }
        ContentAnalysisResult result = Analyze(samples);
        Assert.Equal(1, result.Count(ContentWindowState.Unverified));
        Assert.Equal(ContentVerdict.Inconclusive, result.Verdict);
    }

    /// <summary>Low-level noise instead of digital silence does not hide replaced audio.</summary>
    [Fact]
    public void LowLevelNoiseReplacingAudioIsDetected()
    {
        const float NoiseAmplitude = 0.0001f;
        float[] samples = Excerpt(ExcerptStart);
        for (int index = 10 * StepFrames * Channels; index < 12 * StepFrames * Channels; index++) samples[index] = index % 4 < 2 ? NoiseAmplitude : -NoiseAmplitude;
        ContentAnalysisResult result = Analyze(samples);
        Assert.Equal(2, result.UnmatchedWindows);
        Assert.Equal(ContentVerdict.DefectDetected, result.Verdict);
    }

    /// <summary>A periodic reference matches at several positions, so losses of whole periods are invisible and the result is inconclusive.</summary>
    [Fact]
    public void PeriodicContentIsAmbiguous()
    {
        const int PeriodFrames = 4800;
        float[][] periodic = Reference.Value.Processed.Select(channel => Enumerable.Range(0, ReferenceFrames).Select(frame => channel[ExcerptStart + frame % PeriodFrames]).ToArray()).ToArray();
        var samples = new float[OutputFrames * Channels];
        for (int index = 0; index < samples.Length; index++) samples[index] = periodic[index % Channels][index / Channels];
        ContentAnalysisResult result = RouteContentAnalysis.Analyze(samples, Rate, periodic, Reference.Value.Latency);
        Assert.Equal(result.Windows.Count, result.Count(ContentWindowState.Ambiguous));
        Assert.Equal(ContentVerdict.Inconclusive, result.Verdict);
    }

    /// <summary>A recording with fewer than four matched windows is inconclusive instead of free of defects.</summary>
    [Fact]
    public void ShortOrSilentRecordingIsInconclusive()
    {
        Assert.Equal(ContentVerdict.Inconclusive, Analyze(Excerpt(ExcerptStart)[..(2 * StepFrames * Channels)]).Verdict);
        Assert.Equal(ContentVerdict.Inconclusive, Analyze(new float[OutputFrames * Channels]).Verdict);
        Assert.Equal(ContentVerdict.Inconclusive, Analyze([]).Verdict);
    }

    /// <summary>A packet lost or repeated entirely between two sampled windows still changes the shift of all later windows and is detected.</summary>
    [Theory]
    [InlineData(480, nameof(ShiftChangeKind.MissingAudio))]
    [InlineData(-480, nameof(ShiftChangeKind.RepeatedAudio))]
    public void UncompensatedChangeBetweenWindowsIsDetected(int skippedFrames, string kind)
    {
        const int Change = 10 * StepFrames + WindowFrames + 600;
        var samples = new float[OutputFrames * Channels];
        for (int frame = 0; frame < OutputFrames; frame++) Copy(samples, frame, ExcerptStart + frame + (frame < Change ? 0 : skippedFrames));
        ContentAnalysisResult result = Analyze(samples);
        Assert.Equal(Enum.Parse<ShiftChangeKind>(kind), Assert.Single(result.ShiftChanges).Kind);
        Assert.Equal(ContentVerdict.DefectDetected, result.Verdict);
    }

    /// <summary>
    /// A packet replaced by a repetition of the previous one between two sampled windows leaves every sampled frame intact. The
    /// analyzer cannot see it, so the positive result names its sampled scope and the summary states the limit and the coverage.
    /// </summary>
    [Fact]
    public void CompensatedChangeBetweenWindowsIsOnlyQualified()
    {
        const int Change = 10 * StepFrames + WindowFrames + 600, PacketFrames = 480;
        float[] samples = Excerpt(ExcerptStart);
        Array.Copy(samples, (Change - PacketFrames) * Channels, samples, Change * Channels, PacketFrames * Channels);
        ContentAnalysisResult result = Analyze(samples);
        Assert.Equal(ContentVerdict.NoDefectDetectedInSampledWindows, result.Verdict);
        Assert.Equal(0.4, result.SampledFraction, 2);
        string summary = RouteContentAnalysis.FormatSummary(result, Rate);
        Assert.Contains("not full PCM integrity verification", summary);
        Assert.Contains("changes that cancel between two windows are not detected", summary);
    }

    /// <summary>
    /// The exact review case: 450 ms of quiet, unprocessed stimulus has a nearly constant level error against the processed reference.
    /// Processed and dry audio cannot be told apart there, so the analyzer reports insufficient evidence instead of consistency.
    /// </summary>
    [Fact]
    public void QuietDryExcerptIsNotConfirmedAsProcessed()
    {
        const int DryFrames = 21_600, SourceFrame = 24_000;
        var samples = new float[DryFrames * Channels];
        RouteContent.FillStimulus(samples, SourceFrame * Channels, Rate);
        ContentAnalysisResult result = RouteContentAnalysis.Analyze(samples, Rate);
        Assert.All(result.ProcessingChannels, channel => Assert.Equal((9, 1.0), (channel.Windows, channel.WithinFraction)));
        Assert.Equal(ProcessingVerdict.InsufficientEvidence, result.Processing);
    }

    /// <summary>
    /// With quiet and loud content, processed output is consistent even with a different constant gain per channel, while a DSP bypass
    /// of both channels or of only one channel is inconsistent.
    /// </summary>
    [Theory]
    [InlineData(false, false, nameof(ProcessingVerdict.Consistent))]
    [InlineData(true, false, nameof(ProcessingVerdict.Inconsistent))]
    [InlineData(false, true, nameof(ProcessingVerdict.Inconsistent))]
    [InlineData(true, true, nameof(ProcessingVerdict.Inconsistent))]
    public void BypassIsDetectedPerChannel(bool leftDry, bool rightDry, string expected)
    {
        const float LeftGain = 0.5f, RightGain = 1.5f;
        float[] samples = Excerpt(ExcerptStart);
        for (int index = 0; index < samples.Length; index++)
        {
            int channel = index % Channels;
            if (channel == 0 ? leftDry : rightDry) samples[index] = RouteContent.StimulusSample(ExcerptStart - Reference.Value.Latency + index / Channels, Rate, channel);
            samples[index] *= channel == 0 ? LeftGain : RightGain;
        }
        ContentAnalysisResult result = Analyze(samples);
        Assert.Equal(Enum.Parse<ProcessingVerdict>(expected), result.Processing);
        Assert.Equal(ContentVerdict.NoDefectDetectedInSampledWindows, result.Verdict);
    }

    /// <summary>Returns two seconds of clean processed output starting at a reference frame.</summary>
    private static float[] Excerpt(int start)
    {
        var samples = new float[OutputFrames * Channels];
        for (int frame = 0; frame < OutputFrames; frame++) Copy(samples, frame, start + frame);
        return samples;
    }

    /// <summary>Copies one stereo reference frame into the output.</summary>
    private static void Copy(float[] samples, int frame, int source)
    {
        for (int channel = 0; channel < Channels; channel++) samples[frame * Channels + channel] = Reference.Value.Processed[channel][source];
    }

    /// <summary>Runs the analyzer against the shared processed reference.</summary>
    private static ContentAnalysisResult Analyze(float[] samples) => RouteContentAnalysis.Analyze(samples, Rate, Reference.Value.Processed, Reference.Value.Latency);
}
