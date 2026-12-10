using SmartQuietCinema.Core.Routing;
using SmartQuietCinema.Tools.VirtualAudioProbe;

namespace SmartQuietCinema.Tests;

/// <summary>
/// Checks the offline piecewise alignment used to explain route content failures. Each test builds a synthetic recording from the
/// production DSP reference with one known transport defect and verifies that the defect is classified and never reported as
/// defect-free content.
/// </summary>
public sealed class RouteContentAnalysisTests
{
    private const int Rate = 48000;
    private const int Channels = 2;
    private const int ReferenceSeconds = 8;
    private const int LeadingSilenceFrames = Rate / 10;
    private const int RecordingFrames = 5 * Rate;
    private const int EditFrame = 2 * Rate + 1234;
    private const int PacketFrames = 480;
    private static readonly Lazy<(float[][] Processed, int Latency)> Reference = new(() => (RouteContent.BuildReference(ReferenceSeconds * Rate, out int latency), latency));

    /// <summary>A clean, delayed processed recording is preserved, consistent, and has no shift change. Prevents false defect reports.</summary>
    [Fact]
    public void CleanProcessedSignalIsPreservedAndConsistent()
    {
        ContentAnalysisResult result = Analyze(Processed());
        Assert.Empty(result.ShiftChanges);
        Assert.Empty(result.UncoveredSilences);
        Assert.Equal(0, result.UnmatchedWindows);
        Assert.Equal(ContentVerdict.NoDefectDetectedInSampledWindows, result.Verdict);
        Assert.Equal(ProcessingVerdict.Consistent, result.Processing);
    }

    /// <summary>
    /// The dry stimulus, aligned like processed output, still correlates but violates the processed level profile. Prevents an
    /// unprocessed pass-through from being reported as consistent DSP output.
    /// </summary>
    [Fact]
    public void UnprocessedSignalIsNotConsistentWithProcessing()
    {
        var samples = new float[(LeadingSilenceFrames + RecordingFrames) * Channels];
        int latency = Reference.Value.Latency;
        for (int frame = 0; frame < RecordingFrames; frame++)
            for (int channel = 0; channel < Channels; channel++) samples[(LeadingSilenceFrames + frame) * Channels + channel] = frame < latency ? 0f : RouteContent.StimulusSample(frame - latency, Rate, channel);
        Assert.Equal(ProcessingVerdict.Inconsistent, Analyze(samples).Processing);
    }

    /// <summary>Inserted underflow silence is classified as such, preserving content, with the exact cumulative shift.</summary>
    [Fact]
    public void InsertedSilenceIsClassifiedAndPreservesContent()
    {
        const int SilenceFrames = 1440;
        ContentAnalysisResult result = Analyze(Edit(Processed(), EditFrame, insert: SilenceFrames));
        ShiftChange change = Assert.Single(result.ShiftChanges);
        Assert.Equal(ShiftChangeKind.InsertedSilence, change.Kind);
        Assert.Equal(-SilenceFrames, change.Delta);
        Assert.Equal(SilenceFrames, change.SilenceFrames);
        Assert.Equal(ContentVerdict.NoDefectDetectedInSampledWindows, result.Verdict);
    }

    /// <summary>A lost packet moves the output ahead of the reference and makes the content not preserved.</summary>
    [Fact]
    public void MissingFramesAreNotReportedAsPreserved()
    {
        ContentAnalysisResult result = Analyze(Edit(Processed(), EditFrame, remove: PacketFrames));
        ShiftChange change = Assert.Single(result.ShiftChanges);
        Assert.Equal(ShiftChangeKind.MissingAudio, change.Kind);
        Assert.Equal(PacketFrames, change.Delta);
        Assert.Equal(ContentVerdict.DefectDetected, result.Verdict);
    }

    /// <summary>A repeated packet without silence is classified as repeated audio and makes the content not preserved.</summary>
    [Fact]
    public void DuplicatedFramesAreNotReportedAsPreserved()
    {
        ContentAnalysisResult result = Analyze(Edit(Processed(), EditFrame, duplicate: PacketFrames));
        ShiftChange change = Assert.Single(result.ShiftChanges);
        Assert.Equal(ShiftChangeKind.RepeatedAudio, change.Kind);
        Assert.Equal(-PacketFrames, change.Delta);
        Assert.Equal(ContentVerdict.DefectDetected, result.Verdict);
    }

    /// <summary>
    /// Silence that replaces audio of the same length leaves the shift unchanged; it must be reported as replaced audio rather than
    /// hidden, and the content is not preserved.
    /// </summary>
    [Fact]
    public void SilenceReplacingAudioIsReported()
    {
        float[] samples = Processed();
        Array.Clear(samples, (LeadingSilenceFrames + EditFrame) * Channels, 960 * Channels);
        ContentAnalysisResult result = Analyze(samples);
        Assert.Empty(result.ShiftChanges);
        Assert.Single(result.UncoveredSilences);
        Assert.Equal(ContentVerdict.DefectDetected, result.Verdict);
    }

    /// <summary>Silence combined with a loss of a different length is classified as mixed, not as inserted silence.</summary>
    [Fact]
    public void SilenceWithAdditionalLossIsMixed()
    {
        float[] samples = Edit(Edit(Processed(), EditFrame, insert: 1440), EditFrame + 1440 + 100, duplicate: PacketFrames);
        ShiftChange change = Assert.Single(Analyze(samples).ShiftChanges);
        Assert.Equal(ShiftChangeKind.Mixed, change.Kind);
    }

    /// <summary>Several defects produce separate shift changes whose sum equals the net frame change.</summary>
    [Fact]
    public void MultipleCumulativeShiftsAreAccounted()
    {
        float[] samples = Edit(Edit(Edit(Processed(), Rate, insert: 1440), 2 * Rate, remove: PacketFrames), 3 * Rate, insert: 960);
        ContentAnalysisResult result = Analyze(samples);
        Assert.Equal([ShiftChangeKind.InsertedSilence, ShiftChangeKind.MissingAudio, ShiftChangeKind.InsertedSilence], result.ShiftChanges.Select(change => change.Kind));
        Assert.Equal(-1440 + PacketFrames - 960, result.ShiftChanges.Sum(change => change.Delta));
        Assert.Equal(ContentVerdict.DefectDetected, result.Verdict);
    }

    /// <summary>
    /// A level error on half of the recording, as from a wrong DSP gain, keeps the content defect-free but breaks processing
    /// consistency. Prevents correlation alone from validating DSP output.
    /// </summary>
    [Fact]
    public void IncorrectDspOutputIsNotConsistent()
    {
        const float WrongGain = 0.3f;
        float[] samples = Processed();
        for (int index = (LeadingSilenceFrames + RecordingFrames / 2) * Channels; index < samples.Length; index++) samples[index] *= WrongGain;
        ContentAnalysisResult result = Analyze(samples);
        Assert.Equal(ContentVerdict.NoDefectDetectedInSampledWindows, result.Verdict);
        Assert.Equal(ProcessingVerdict.Inconsistent, result.Processing);
    }

    /// <summary>
    /// Documents the alignment tolerance: a 2-frame loss is within the ±3-frame tolerance and not detected, while an 8-frame loss is.
    /// </summary>
    [Theory]
    [InlineData(2, 0)]
    [InlineData(8, 1)]
    public void AlignmentToleranceBoundsDetectableLoss(int removedFrames, int expectedChanges)
    {
        Assert.Equal(expectedChanges, Analyze(Edit(Processed(), EditFrame, remove: removedFrames)).ShiftChanges.Count);
    }

    /// <summary>Classification rules for every combination of shift change and inserted silence.</summary>
    [Theory]
    [InlineData(-1440, 1440, nameof(ShiftChangeKind.InsertedSilence))]
    [InlineData(-1442, 1440, nameof(ShiftChangeKind.InsertedSilence))]
    [InlineData(-480, 0, nameof(ShiftChangeKind.RepeatedAudio))]
    [InlineData(480, 0, nameof(ShiftChangeKind.MissingAudio))]
    [InlineData(480, 960, nameof(ShiftChangeKind.MissingAudio))]
    [InlineData(-1920, 1440, nameof(ShiftChangeKind.Mixed))]
    public void ClassifiesShiftChanges(int delta, int silence, string expected) => Assert.Equal(Enum.Parse<ShiftChangeKind>(expected), RouteContentAnalysis.Classify(delta, silence));

    /// <summary>
    /// Malformed WAV files are rejected with a diagnostic error (P2-07): the review case of a five-byte data chunk (one float and one
    /// extra byte), a truncated format chunk, data beyond the RIFF boundary, a missing padding byte, an unsupported extensible subtype,
    /// and a non-finite sample. A valid extensible float file, as written by NAudio for the Probe, is accepted.
    /// </summary>
    [Theory]
    [InlineData("valid", null)]
    [InlineData("five-byte-data", "whole number")]
    [InlineData("short-fmt", "at least 16")]
    [InlineData("data-beyond-riff", "Truncated 'data'")]
    [InlineData("truncated-file", "truncated file")]
    [InlineData("pcm-subtype", "subtype")]
    [InlineData("nan", "Non-finite")]
    public void MalformedWaveFilesAreRejected(string variant, string? error)
    {
        byte[] file = Wave(variant);
        if (error is null)
        {
            Assert.Equal([0.25f, -0.5f], RouteContentAnalysis.ReadStereoFloat(file, Rate));
            return;
        }
        Exception thrown = Assert.ThrowsAny<Exception>(() => RouteContentAnalysis.ReadStereoFloat(file, Rate));
        Assert.True(thrown is InvalidDataException or NotSupportedException);
        Assert.Contains(error, thrown.Message);
    }

    /// <summary>Builds a WAVE_FORMAT_EXTENSIBLE float file with a fact chunk (as NAudio writes) and applies one defect.</summary>
    private static byte[] Wave(string variant)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(0); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(variant == "short-fmt" ? 14 : 40);
        w.Write((ushort)0xFFFE); w.Write((ushort)2); w.Write(Rate); w.Write(Rate * 8); w.Write((ushort)8); w.Write((ushort)32);
        if (variant != "short-fmt")
        {
            w.Write((ushort)22); w.Write((ushort)32); w.Write(3);
            w.Write(new Guid(variant == "pcm-subtype" ? "00000001-0000-0010-8000-00aa00389b71" : "00000003-0000-0010-8000-00aa00389b71").ToByteArray());
        }
        w.Write("fact"u8); w.Write(4); w.Write(1);
        w.Write("data"u8);
        if (variant == "five-byte-data") { w.Write(5); w.Write(0.25f); w.Write((byte)7); w.Write((byte)0); }
        else { w.Write(variant == "data-beyond-riff" ? 16 : 8); w.Write(0.25f); w.Write(variant == "nan" ? float.NaN : -0.5f); }
        byte[] bytes = ms.ToArray();
        BitConverter.GetBytes(bytes.Length - 8 + (variant == "truncated-file" ? 100 : 0)).CopyTo(bytes, 4);
        return bytes;
    }

    /// <summary>Builds the clean recording: leading silence before the stimulus, then the processed reference from its start.</summary>
    private static float[] Processed()
    {
        var (processed, _) = Reference.Value;
        var samples = new float[(LeadingSilenceFrames + RecordingFrames) * Channels];
        for (int frame = 0; frame < RecordingFrames; frame++)
            for (int channel = 0; channel < Channels; channel++) samples[(LeadingSilenceFrames + frame) * Channels + channel] = processed[channel][frame];
        return samples;
    }

    /// <summary>Applies one transport defect at a recording frame (after the leading silence) and keeps the total length.</summary>
    private static float[] Edit(float[] samples, int frame, int insert = 0, int remove = 0, int duplicate = 0)
    {
        int at = (LeadingSilenceFrames + frame) * Channels;
        var list = new List<float>(samples);
        if (insert > 0) list.InsertRange(at, new float[insert * Channels]);
        if (remove > 0) list.RemoveRange(at, remove * Channels);
        if (duplicate > 0) list.InsertRange(at, list.GetRange(at, duplicate * Channels));
        // Keep the recording length: trim the end after insertions, pad the end with silence after removals.
        if (list.Count > samples.Length) list.RemoveRange(samples.Length, list.Count - samples.Length);
        while (list.Count < samples.Length) list.Add(0f);
        return list.ToArray();
    }

    /// <summary>Runs the analyzer against the shared processed reference.</summary>
    private static ContentAnalysisResult Analyze(float[] samples) => RouteContentAnalysis.Analyze(samples, Rate, Reference.Value.Processed, Reference.Value.Latency);
}
