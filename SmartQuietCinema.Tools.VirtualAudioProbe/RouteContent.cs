using SmartQuietCinema.Core.DSP;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Tools.VirtualAudioProbe;

/// <summary>Checks HDA loopback content against an offline reference of the same deterministic stimulus after the production DSP.</summary>
internal static class RouteContent
{
    private const int Channels = SequenceAlignment.Channels;
    private const int WindowMilliseconds = 20;
    private const int WindowStepMilliseconds = 250;
    private const int TrackingMarginMilliseconds = 20;
    private const int FirstSearchMarginSeconds = 1;
    private const int MillisecondsPerSecond = 1000;
    private const int MinimumWindows = 4;
    private const double MinimumMatchedFraction = 0.95;
    private const int LevelDurationSeconds = 1;
    private const float QuietScale = 0.25f;
    private const float LoudScale = 8f;
    private const double MaximumLevelSpreadDb = 3.0;
    private const double MinimumDryRejectionDb = 6.0;

    /// <summary>Builds channel-local reference arrays using the real pipeline with fresh state and its normal lookahead.</summary>
    /// <param name="frames">Length of both reference channels.</param>
    /// <param name="latencyFrames">The initialized chain's lookahead delay, used to align dry level measurements.</param>
    internal static float[][] BuildReference(int frames, out int latencyFrames)
    {
        int rate = AudioStreamFormat.RouteFormat.SampleRate;
        int chunkSamples = AudioRouteBufferOptions.ForSampleRate(rate).ProcessingChunkFrames * Channels;
        var chain = new SmartQuietCinemaDspChain(chunkSamples);
        var interleaved = new float[checked(frames * Channels)];
        FillStimulus(interleaved, 0, rate);
        chain.Process(interleaved, Channels, rate);
        latencyFrames = chain.LatencyFrames;
        float[][] reference = [new float[frames], new float[frames]];
        for (int frame = 0; frame < frames; frame++)
            for (int channel = 0; channel < Channels; channel++) reference[channel][frame] = interleaved[frame * Channels + channel];
        return reference;
    }

    /// <summary>Generates the same two aperiodic voices on one interleaved timeline and permits any provider read length.</summary>
    internal static void FillStimulus(Span<float> destination, long startSample, int sampleRate)
    {
        for (int sample = 0; sample < destination.Length; sample++)
        {
            long index = startSample + sample;
            destination[sample] = StimulusSample(index / Channels, sampleRate, (int)(index % Channels));
        }
    }

    /// <summary>Alternates quiet and loud source levels so a constant-gain bypass cannot satisfy the DSP envelope check.</summary>
    internal static float StimulusSample(long frame, int rate, int channel)
        => SequenceAlignment.Sample(frame, rate, channel) * (frame / (LevelDurationSeconds * rate) % 2 == 0 ? QuietScale : LoudScale);

    /// <summary>Aligns both channels and checks their steady-window signal and dynamics while allowing constant gain and DC differences.</summary>
    internal static bool Verify(ReadOnlySpan<float> samples, float[][] reference, int latencyFrames, int expectedStartFrame, TextWriter report)
    {
        int rate = AudioStreamFormat.RouteFormat.SampleRate;
        int window = rate * WindowMilliseconds / MillisecondsPerSecond;
        int step = rate * WindowStepMilliseconds / MillisecondsPerSecond;
        int narrow = rate * TrackingMarginMilliseconds / MillisecondsPerSecond;
        int matched = 0, total = 0;
        int? anchor = null;
        var processedErrors = new[] { new List<double>(), new List<double>() };
        var dryErrors = new[] { new List<double>(), new List<double>() };
        report.WriteLine("steady_frame,left_reference,right_reference,left_correlation,right_correlation,matched,left_processed_error_db,right_processed_error_db,left_dry_error_db,right_dry_error_db");
        for (int frame = 0; frame + window <= samples.Length / Channels; frame += step)
        {
            var block = samples.Slice(frame * Channels, window * Channels);
            int expected = (anchor ?? expectedStartFrame) + frame;
            int margin = anchor.HasValue ? narrow : FirstSearchMarginSeconds * rate;
            var left = SequenceAlignment.Find(block, 0, reference[0], expected - margin, expected + margin);
            var right = SequenceAlignment.Find(block, 1, reference[1], expected - margin, expected + margin);
            bool matches = left.Frame is int l && right.Frame is int r && Math.Abs(l - r) <= SequenceAlignment.OffsetToleranceFrames;
            total++;
            string levels = ",,,,";
            if (matches)
            {
                matched++;
                anchor ??= left.Frame!.Value - frame;
                int leftFrame = left.Frame!.Value, rightFrame = right.Frame!.Value;
                (double processedLeft, double dryLeft) = MeasureLevels(block, 0, reference[0], leftFrame, latencyFrames, rate);
                (double processedRight, double dryRight) = MeasureLevels(block, 1, reference[1], rightFrame, latencyFrames, rate);
                processedErrors[0].Add(processedLeft);
                processedErrors[1].Add(processedRight);
                dryErrors[0].Add(dryLeft);
                dryErrors[1].Add(dryRight);
                levels = FormattableString.Invariant($",{processedLeft:F3},{processedRight:F3},{dryLeft:F3},{dryRight:F3}");
            }
            report.WriteLine(FormattableString.Invariant($"{frame},{left.Frame},{right.Frame},{left.Correlation:F6},{right.Correlation:F6},{matches}{levels}"));
        }
        return total >= MinimumWindows && matched >= total * MinimumMatchedFraction &&
            Enumerable.Range(0, Channels).All(channel => HasDspEnvelope(processedErrors[channel], dryErrors[channel]));
    }

    /// <summary>Measures centered level relative to the processed reference and the same dry source frames to distinguish a constant-gain bypass.</summary>
    internal static (double Processed, double Dry) MeasureLevels(ReadOnlySpan<float> block, int channel, float[] reference, int offset, int latencyFrames, int rate)
    {
        int frames = block.Length / Channels;
        // The reference begins with the pipeline's explicit lookahead silence. Find the corresponding dry input frame.
        int sourceOffset = offset - latencyFrames;
        double sum = 0, power = 0, referenceSum = 0, referencePower = 0, drySum = 0, dryPower = 0;
        for (int i = 0; i < frames; i++)
        {
            double sample = block[i * Channels + channel], expected = reference[offset + i];
            double dry = sourceOffset + i < 0 ? 0 : StimulusSample(sourceOffset + i, rate, channel);
            sum += sample;
            power += sample * sample;
            referenceSum += expected;
            referencePower += expected * expected;
            drySum += dry;
            dryPower += dry * dry;
        }
        double variance = power - sum * sum / frames;
        return (DecibelsFromPowerRatio(variance / (referencePower - referenceSum * referenceSum / frames)),
            DecibelsFromPowerRatio(variance / (dryPower - drySum * drySum / frames)));
    }

    /// <summary>Converts the measured-to-expected power ratio to decibels.</summary>
    private static double DecibelsFromPowerRatio(double ratio) => 10 * Math.Log10(ratio);

    /// <summary>Allows an arbitrary constant playback gain while requiring the expected level-dependent gain correction.</summary>
    private static bool HasDspEnvelope(List<double> processedErrors, List<double> dryErrors)
    {
        if (processedErrors.Any(error => !double.IsFinite(error)) || dryErrors.Any(error => !double.IsFinite(error))) return false;
        processedErrors.Sort();
        dryErrors.Sort();
        double median = processedErrors[processedErrors.Count / 2];
        return processedErrors.Count(error => Math.Abs(error - median) <= MaximumLevelSpreadDb) >= processedErrors.Count * MinimumMatchedFraction &&
            dryErrors[dryErrors.Count * 3 / 4] - dryErrors[dryErrors.Count / 4] >= MinimumDryRejectionDb;
    }
}
