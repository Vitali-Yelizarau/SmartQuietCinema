using SmartQuietCinema.Core.DSP;
using static SmartQuietCinema.Tests.DspReferenceSignals;

namespace SmartQuietCinema.Tests
{
    /// <summary>
    /// Checks the production processing chain at 48 kHz stereo for constant correction intensities and for changes during playback.
    /// </summary>
    public sealed class CorrectionIntensityTests
    {
        private const int PacketFrames = 480;
        private const int LatencyFrames = 576;
        private const float PeakCeiling = 0.95f;

        /// <summary>Intensities whose settled levels must be ordered.</summary>
        private static readonly int[] OrderedPercents = [0, 10, 25, 50, 75, 90, 100];

        /// <summary>
        /// Evaluates the gain curve from -90 to 0 dBFS at all 101 intensities. The correction must grow with the intensity in both
        /// directions, a louder input must never become quieter than a softer one, 50 percent must equal the accepted curve exactly,
        /// and quiet levels up to -50 dBFS must never receive more gain than at 50 percent. Prevents simple scaling of the gain, which
        /// reverses the order of levels and boosts background noise.
        /// </summary>
        [Fact]
        public void CurveIsMonotonicAtEveryIntensity()
        {
            const double StepDb = 0.1;
            const double RoundingDb = 1e-9;
            var curve = new AdaptiveGainCurve();
            for (int percent = 0; percent <= 100; percent++)
            {
                double previousOutputDb = double.NegativeInfinity;
                for (int i = 0; i <= 900; i++)
                {
                    double levelDb = -90.0 + i * StepDb;
                    double accepted = curve.CalculateTargetGainDb(levelDb);
                    double gain = curve.CalculateTargetGainDb(levelDb, percent);

                    if (percent == 0) Assert.Equal(0.0, gain);
                    if (percent == 50) Assert.Equal(BitConverter.DoubleToInt64Bits(accepted), BitConverter.DoubleToInt64Bits(gain));
                    if (percent > 0) Assert.True(Math.Abs(gain) >= Math.Abs(curve.CalculateTargetGainDb(levelDb, percent - 1)) - RoundingDb, $"Weaker correction at {levelDb:F1} dBFS, {percent} %");
                    if (levelDb <= -50.0) Assert.True(gain <= accepted + RoundingDb, $"Background boosted at {levelDb:F1} dBFS, {percent} %");
                    Assert.True(levelDb + gain >= previousOutputDb - RoundingDb, $"Reversed output at {levelDb:F1} dBFS, {percent} %");
                    previousOutputDb = levelDb + gain;
                }
            }

            // The approved prototype points of the strongest curve.
            Assert.Equal(15.0, curve.CalculateTargetGainDb(-45.0, 100), 9);
            Assert.Equal(0.0, curve.CalculateTargetGainDb(-28.0, 100));
            Assert.Equal(0.0, curve.CalculateTargetGainDb(-24.0, 100));
            Assert.Equal(-22.0, curve.CalculateTargetGainDb(0.0, 100));
        }

        /// <summary>
        /// Runs a descending staircase of steady stereo levels through the real chain at all 101 intensities and measures the settled
        /// output. The gain must match the curve, so the detector, the limiter and the transient stage add nothing in the steady state,
        /// and the output levels must keep their order.
        /// </summary>
        [Fact]
        public void SettledChainFollowsCurveAtAllIntensities()
        {
            const double FirstLevelSeconds = 3.5; // Includes the release of the transient at the start.
            const double LevelSeconds = 1.6;
            const double MeasuredSeconds = 0.1;
            const double ToleranceDb = 0.02;
            double[] levels = [-1, -6, -10, -15, -20, -22, -25, -29, -35, -40, -45, -50, -60, -69, -75];
            // The trailing silence keeps the end of the aligned output out of the last measurement.
            float[] input = Join([.. levels.Select((level, i) => Square(i == 0 ? FirstLevelSeconds : LevelSeconds, level)), Constant(MeasuredSeconds, 0.0f)]);

            Parallel.For(0, 101, percent =>
            {
                float[] output = Run(input, percent);
                var curve = new AdaptiveGainCurve();
                double end = FirstLevelSeconds, louderOutputDb = double.PositiveInfinity;
                foreach (double level in levels)
                {
                    double outputDb = RmsDb(output, end - MeasuredSeconds, end);
                    Assert.InRange(outputDb - level - curve.CalculateTargetGainDb(level, percent), -ToleranceDb, ToleranceDb);
                    Assert.True(outputDb < louderOutputDb + ToleranceDb, $"Reversed output at {level} dBFS, {percent} %");
                    louderOutputDb = outputDb;
                    end += LevelSeconds;
                }
            });
        }

        /// <summary>
        /// Compares speech-like, music-like and noise signals across intensities. Quiet speech must become steadily louder and loud
        /// noise steadily softer, while normal speech stays within a small range. Uses varying signals, which the staircase does not cover.
        /// </summary>
        /// <param name="kind">The type of the signal.</param>
        /// <param name="levelDb">The RMS input level in dBFS.</param>
        /// <param name="direction">1 if the output must rise with the intensity, -1 if it must fall, 0 if it must stay close.</param>
        [Theory]
        [InlineData("speech", -45, 1)]
        [InlineData("speech", -38, 1)]
        [InlineData("speech", -26, 0)]
        [InlineData("noise", -18, -1)]
        [InlineData("noise", -10, -1)]
        [InlineData("tone", -8, -1)]
        public void IntensityMovesQuietAndLoudSignalsInOppositeDirections(string kind, double levelDb, int direction)
        {
            const double MinimumStepDb = 0.1;
            const double NormalRangeDb = 2.5;
            float[] input = kind switch { "speech" => Speech(4.0, levelDb, 41), "noise" => Noise(4.0, levelDb, 42), _ => Tone(4.0, levelDb) };
            double[] outputs = [.. OrderedPercents.Select(percent => RmsDb(Run(input, percent), 2.0, 3.9))];

            // Without correction only the limiter may lower the level, and only if the input exceeds its ceiling.
            double limitedDb = input.Max(Math.Abs) > PeakCeiling ? 1.0 : 0.0;
            Assert.InRange(outputs[0] - RmsDb(input, 2.0, 3.9), -limitedDb - 1e-6, 1e-6);
            for (int i = 1; i < outputs.Length; i++)
            {
                if (direction == 0) Assert.InRange(outputs[i] - outputs[0], -NormalRangeDb, NormalRangeDb);
                else Assert.True(direction * (outputs[i] - outputs[i - 1]) > MinimumStepDb, $"{kind} {levelDb} dBFS: {string.Join(" / ", outputs.Select(value => value.ToString("F2")))}");
            }
        }

        /// <summary>
        /// Processes background noise around the noise floor. Above 50 percent it must not become louder than at 50 percent, and noise
        /// below the floor must keep its level at every intensity.
        /// </summary>
        /// <param name="levelDb">The RMS level of the noise in dBFS.</param>
        [Theory]
        [InlineData(-80)]
        [InlineData(-65)]
        [InlineData(-60)]
        [InlineData(-56)]
        public void HighIntensityDoesNotRaiseBackgroundNoise(double levelDb)
        {
            const double ToleranceDb = 0.01;
            float[] input = Noise(3.0, levelDb, 43);
            double accepted = RmsDb(Run(input, 50), 1.5, 2.9);
            foreach (int percent in new[] { 60, 75, 100 }) Assert.InRange(RmsDb(Run(input, percent), 1.5, 2.9), accepted - ToleranceDb, accepted + ToleranceDb);
            if (levelDb == -80) Assert.Equal(RmsDb(input, 1.5, 2.9), accepted, 2);
        }

        /// <summary>
        /// Processes signals below the limiter ceiling at zero percent. The output must be the input delayed by the existing lookahead,
        /// bit for bit, including tiny values and channels with different content.
        /// </summary>
        /// <param name="signal">The name of the reference input.</param>
        [Theory]
        [InlineData("whisper from the first frame")]
        [InlineData("silence and quiet starts")]
        [InlineData("different stereo channels")]
        public void ZeroIntensityDelaysInputWithoutChangingIt(string signal)
        {
            float[] input = Create(signal);
            Assert.True(input.Max(Math.Abs) <= PeakCeiling);

            float[] output = Run(input, 0, align: false);

            const int LatencySamples = LatencyFrames * Channels;
            Assert.All(output.Take(LatencySamples), sample => Assert.Equal(0.0f, sample));
            Assert.True(output.AsSpan(LatencySamples).SequenceEqual(input.AsSpan(0, input.Length - LatencySamples)));
        }

        /// <summary>
        /// Processes a single excessive peak at zero percent. Only the existing limiter may act: it must hold the ceiling, leave everything
        /// before the peak unchanged and recover, and no transient attenuation may be added.
        /// </summary>
        [Fact]
        public void ZeroIntensityKeepsOnlyPeakProtection()
        {
            const double PeakSeconds = 1.0;
            const float Peak = 1.9f;
            float[] input = Tone(3.0, -12);
            int peakSample = FrameCount(PeakSeconds) * Channels;
            input[peakSample] = Peak;

            float[] output = Run(input, 0);

            Assert.True(output.AsSpan(0, peakSample).SequenceEqual(input.AsSpan(0, peakSample)));
            Assert.Equal(PeakCeiling, output[peakSample], 5);
            // A limiter gain of one half recovers with a 100 ms time constant, so nothing remains after two seconds.
            Assert.Equal(RmsDb(input, 2.5, 2.9), RmsDb(output, 2.5, 2.9), 3);
        }

        /// <summary>
        /// Sends peaks far above full scale and invalid samples through every intensity and through random slider movement. The output must
        /// stay finite and never exceed the limiter ceiling, so a strong boost cannot bypass peak protection.
        /// </summary>
        [Fact]
        public void PeakCeilingHoldsAtEveryIntensityAndDuringChanges()
        {
            float[] whisper = Mix(Noise(4.0, -60, 44), Speech(4.0, -45, 45));
            for (int i = 0; i < 6; i++) AddImpact(whisper, 0.3 + 0.55 * i, 1.5f, 0.05, (uint)(50 + i));
            foreach (float[] input in new[] { Create("peaks above full scale"), Create("isolated and repeated impacts"), whisper })
            {
                foreach (int percent in OrderedPercents) AssertSafe(Run(input, percent));
                var random = new Random(1);
                AssertSafe(Run(input, 50, (_, intensity) => intensity.Percent = random.Next(101)));
            }

            static void AssertSafe(float[] output) => Assert.All(output, sample => Assert.True(Math.Abs(sample) <= PeakCeiling, $"Sample {sample}"));
        }

        /// <summary>
        /// Processes digital silence and values near the smallest float with a moving slider, also directly after loud audio. Silence must
        /// stay exactly silent and no result may be invalid.
        /// </summary>
        [Fact]
        public void SilenceStaysSilentWhileIntensityChanges()
        {
            float[] input = Join(Noise(0.5, -8, 46), new float[SampleRate * Channels], Constant(0.5, 1e-41f), Constant(0.5, float.Epsilon));
            var random = new Random(2);

            float[] output = Run(input, 100, (_, intensity) => intensity.Percent = random.Next(101));

            Assert.All(output[(FrameCount(0.5) * Channels)..(FrameCount(1.5) * Channels)], sample => Assert.Equal(0.0f, sample));
            Assert.All(output[(FrameCount(1.5) * Channels)..], sample => Assert.InRange(sample, 0.0f, 1e-39f));
        }

        /// <summary>
        /// Compares the gain of both channels in every frame while the slider moves. Both channels must receive the same gain, and a silent
        /// channel must stay silent, so the correction cannot shift the stereo image.
        /// </summary>
        [Fact]
        public void ChannelsKeepTheirBalance()
        {
            const float MeasurableAmplitude = 1e-4f;
            const double RelativeTolerance = 1e-6;
            float[] input = Create("different stereo channels");
            int[] positions = [100, 0, 75, 20, 100, 50];

            float[] output = Run(input, 0, (packet, intensity) => { if (packet % 25 == 0) intensity.Percent = positions[packet / 25 % positions.Length]; });

            int compared = 0;
            for (int i = 0; i < output.Length - LatencyFrames * Channels; i += Channels)
            {
                if (input[i] == 0.0f) Assert.Equal(0.0f, output[i]);
                if (Math.Abs(input[i]) < MeasurableAmplitude || Math.Abs(input[i + 1]) < MeasurableAmplitude) continue;
                double left = output[i] / (double)input[i], right = output[i + 1] / (double)input[i + 1];
                Assert.InRange(left / right, 1.0 - RelativeTolerance, 1.0 + RelativeTolerance);
                compared++;
            }
            Assert.True(compared > SampleRate);
        }

        /// <summary>
        /// Measures the peak of strong impacts after a whisper. Each impact, isolated or repeated, must become softer with every higher
        /// intensity, and the whisper between them louder, so more boost cannot make sudden sounds louder.
        /// </summary>
        [Fact]
        public void StrongImpactsBecomeSofterWithIntensity()
        {
            double[] times = [1.0, 2.5, 2.75, 3.1];
            float[] input = Mix(Noise(4.5, -60, 47), Speech(4.5, -42, 48));
            for (int i = 0; i < times.Length; i++) AddImpact(input, times[i], 0.9f, 0.05, (uint)(60 + i));
            float[][] outputs = [.. OrderedPercents.Select(percent => Run(input, percent))];

            foreach (double time in times)
            {
                double[] peaks = [.. outputs.Select(output => PeakDb(output, time, time + 0.05))];
                for (int i = 1; i < peaks.Length; i++) Assert.True(peaks[i] < peaks[i - 1], $"Impact at {time} s: {string.Join(" / ", peaks.Select(value => value.ToString("F1")))}");
            }

            double[] whisper = [.. outputs.Select(output => RmsDb(output, 0.5, 0.95))];
            for (int i = 1; i < whisper.Length; i++) Assert.True(whisper[i] > whisper[i - 1]);
        }

        /// <summary>
        /// Measures a whisper after an impact. From 600 ms after the impact the whisper must again be louder at a higher intensity, so
        /// deeper transient attenuation does not hide the following words. The first moments after the impact are deliberately not
        /// compared: there the deeper attenuation is audible at high intensities.
        /// </summary>
        [Fact]
        public void WhisperRecoversAfterImpact()
        {
            const double ImpactSeconds = 1.5;
            float[] input = Mix(Noise(3.0, -62, 49), Speech(3.0, -42, 50));
            AddImpact(input, ImpactSeconds, 0.9f, 0.03, 61);

            double[] levels = [.. OrderedPercents.Select(percent => RmsDb(Run(input, percent), ImpactSeconds + 0.6, ImpactSeconds + 1.2))];

            for (int i = 1; i < levels.Length; i++) Assert.True(levels[i] > levels[i - 1], string.Join(" / ", levels.Select(value => value.ToString("F1"))));
        }

        /// <summary>
        /// Moves the slider over the full range and changes the direction halfway. The intensity must move at 100 percent per 300 ms,
        /// continue from the value reached so far, stop exactly at the target, and start a new session without a transition.
        /// </summary>
        [Fact]
        public void TransitionIsLinearAndRetargetsFromCurrentValue()
        {
            const double RangeSeconds = 0.3;
            var intensity = new CorrectionIntensity { Percent = 80 };
            var chain = new SmartQuietCinemaDspChain(PacketFrames * Channels, intensity);
            Assert.Null(chain.CurrentIntensityPercent);
            Advance(1.0 / SampleRate);
            Assert.Equal(80.0, chain.CurrentIntensityPercent);

            intensity.Percent = 0;
            Advance(RangeSeconds);
            Assert.Equal(0.0, chain.CurrentIntensityPercent);

            intensity.Percent = 100;
            Advance(RangeSeconds / 2);
            Assert.Equal(50.0, chain.CurrentIntensityPercent!.Value, 6);

            intensity.Percent = 20;
            Advance(RangeSeconds / 10);
            Assert.Equal(40.0, chain.CurrentIntensityPercent!.Value, 6);

            intensity.Percent = 50;
            Advance(RangeSeconds);
            Assert.Equal(50.0, chain.CurrentIntensityPercent);

            void Advance(double seconds) => chain.Process(new float[FrameCount(seconds) * Channels], Channels, SampleRate);
        }

        /// <summary>
        /// Moves the slider at random every 10 ms during steady audio and measures the gain of every frame. No frame may change the gain by
        /// more than 0.01 dB, which excludes clicks from slider events.
        /// </summary>
        /// <param name="levelDb">The constant input level in dBFS.</param>
        [Theory]
        [InlineData(-45)]
        [InlineData(-38)]
        [InlineData(-10)]
        [InlineData(-3)]
        public void RapidSliderMovementChangesGainSmoothly(double levelDb)
        {
            const double MaximumStepDb = 0.01;
            const int SettlePackets = 350;
            float[] input = Square(7.0, levelDb);
            var random = new Random(3);

            float[] output = Run(input, 50, (packet, intensity) => { if (packet >= SettlePackets) intensity.Percent = packet % 40 < 20 ? random.Next(101) : packet % 2 * 100; });

            double minimum = double.MaxValue, maximum = double.MinValue, previous = GainDb(input, output, SettlePackets * PacketFrames - 1);
            for (int frame = SettlePackets * PacketFrames; frame < input.Length / Channels - LatencyFrames; frame++)
            {
                double gain = GainDb(input, output, frame);
                Assert.InRange(gain - previous, -MaximumStepDb, MaximumStepDb);
                minimum = Math.Min(minimum, gain);
                maximum = Math.Max(maximum, gain);
                previous = gain;
            }
            // The test must not pass because the slider had no effect.
            Assert.True(maximum - minimum > 1.0);
        }

        /// <summary>
        /// Moves the slider in large jumps during steady loud audio. The gain must move from the old to the new settled value without a
        /// dip, because an extra attenuation would mean that the change itself was taken for a sudden loud sound.
        /// </summary>
        /// <param name="from">The settled intensity before the jump.</param>
        /// <param name="to">The new intensity.</param>
        [Theory]
        [InlineData(100, 25)]
        [InlineData(100, 0)]
        [InlineData(50, 0)]
        [InlineData(0, 100)]
        [InlineData(0, 50)]
        public void SliderJumpDuringLoudAudioCausesNoTransient(int from, int to)
        {
            const double RoundingDb = 1e-5;
            const double SettleSeconds = 5.0;
            float[] input = Square(7.0, -4);
            int jumpPacket = FrameCount(SettleSeconds) / PacketFrames;

            float[] output = Run(input, from, (packet, intensity) => { if (packet == jumpPacket) intensity.Percent = to; });

            int direction = Math.Sign(from - to);
            double previous = GainDb(input, output, FrameCount(SettleSeconds) - LatencyFrames);
            for (int frame = FrameCount(SettleSeconds) - LatencyFrames; frame < input.Length / Channels - LatencyFrames; frame++)
            {
                double gain = GainDb(input, output, frame);
                Assert.True(direction * (gain - previous) >= -RoundingDb, $"Frame {frame}: {previous:F4} to {gain:F4} dB");
                previous = gain;
            }
            Assert.Equal(new AdaptiveGainCurve().CalculateTargetGainDb(-4, to), previous, 1);
        }

        /// <summary>
        /// Moves the slider in large jumps during steady loud noise, whose peaks rise far above its RMS level. The transient stage must
        /// stay as inactive as before the jump. If it detected transients in the processed signal, lowering the intensity would raise
        /// those peaks quickly enough to start an attenuation that is audible as a dip.
        /// </summary>
        /// <param name="from">The settled intensity before the jump.</param>
        /// <param name="to">The new intensity.</param>
        [Theory]
        [InlineData(100, 25)]
        [InlineData(100, 0)]
        [InlineData(50, 0)]
        [InlineData(0, 100)]
        public void SliderJumpDuringLoudNoiseKeepsTransientStageInactive(int from, int to)
        {
            const double InactiveDb = -0.01;
            const double SettleSeconds = 5.0;
            float[] samples = Noise(7.0, -6, 51);
            var intensity = new CorrectionIntensity { Percent = from };
            var chain = new SmartQuietCinemaDspChain(PacketFrames * Channels, intensity);
            for (int frame = 0; frame < samples.Length / Channels; frame += PacketFrames)
            {
                if (frame == FrameCount(SettleSeconds)) intensity.Percent = to;
                chain.Process(samples.AsSpan(frame * Channels, PacketFrames * Channels), Channels, SampleRate);
                if (frame >= FrameCount(SettleSeconds) - PacketFrames) Assert.True(chain.CurrentTransientReductionDb > InactiveDb, $"{chain.CurrentTransientReductionDb:F2} dB at frame {frame}");
            }
        }

        /// <summary>
        /// Compares the detection signal at 50 percent with the one produced while the intensity jumps. Both must be identical and equal the
        /// processed peaks of 50 percent, so transient detection cannot depend on the intensity for any input.
        /// </summary>
        [Fact]
        public void TransientDetectionSignalDoesNotDependOnIntensity()
        {
            foreach (string name in new[] { "isolated and repeated impacts", "peaks above full scale", "different stereo channels", "silence and quiet starts" })
            {
                float[] accepted = Create(name), changing = Create(name);
                int frames = accepted.Length / Channels;
                float[] acceptedPeaks = new float[frames], changingPeaks = new float[frames];
                var random = new Random(4);
                double[] intensities = new double[frames];
                for (int frame = 0; frame < frames; frame++) intensities[frame] = frame % PacketFrames == 0 ? random.Next(101) : intensities[frame - 1];

                new AdaptiveDynamicsProcessor().Process(accepted, Channels, SampleRate, default, acceptedPeaks);
                new AdaptiveDynamicsProcessor().Process(changing, Channels, SampleRate, intensities, changingPeaks);

                Assert.Equal(acceptedPeaks, changingPeaks);
                for (int frame = 0; frame < frames; frame++) Assert.Equal(Math.Max(Math.Abs(accepted[frame * Channels]), Math.Abs(accepted[frame * Channels + 1])), acceptedPeaks[frame]);
            }
        }

        /// <summary>
        /// Moves the slider away from 50 percent and back during varied audio. The output before the move must be identical to constant
        /// 50 percent, and after the return it must converge to it, which shows that no detector, delay or envelope was reset.
        /// </summary>
        [Fact]
        public void ReturningToHalfIntensityConvergesToAcceptedProcessing()
        {
            const double ToleranceDb = 0.01;
            float[] input = Create("isolated and repeated impacts");
            float[] accepted = Run(input, 50);
            int leave = FrameCount(0.6) / PacketFrames, back = FrameCount(1.5) / PacketFrames;

            float[] moved = Run(input, 50, (packet, intensity) => { if (packet == leave) intensity.Percent = 100; if (packet == back) intensity.Percent = 50; });

            int unchangedSamples = (leave * PacketFrames - LatencyFrames) * Channels;
            Assert.True(moved.AsSpan(0, unchangedSamples).SequenceEqual(accepted.AsSpan(0, unchangedSamples)));
            Assert.False(moved.AsSpan(unchangedSamples).SequenceEqual(accepted.AsSpan(unchangedSamples)));
            Assert.InRange(RmsDb(moved, 3.5, 3.9) - RmsDb(accepted, 3.5, 3.9), -ToleranceDb, ToleranceDb);
        }

        /// <summary>
        /// Processes the same input in one block and in uneven packets at a constant high intensity. Both outputs must be identical, so
        /// the packet size of Windows cannot influence the sound.
        /// </summary>
        [Fact]
        public void PacketSizeDoesNotInfluenceConstantIntensity()
        {
            float[] input = Create("isolated and repeated impacts");
            Assert.Equal(Run(input, 100, packetFrames: input.Length / Channels), Run(input, 100, packetFrames: 211));
        }

        /// <summary>
        /// Changes the intensity before every packet and counts managed allocations after the first packet. The audio callback must not
        /// allocate, because a garbage collection could interrupt playback.
        /// </summary>
        [Fact]
        public void ChangingIntensityDoesNotAllocate()
        {
            const int PacketSamples = PacketFrames * Channels;
            float[] samples = Create("isolated and repeated impacts");
            var intensity = new CorrectionIntensity();
            var chain = new SmartQuietCinemaDspChain(PacketSamples, intensity);
            chain.Process(samples.AsSpan(0, PacketSamples), Channels, SampleRate);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int offset = PacketSamples; offset < samples.Length; offset += PacketSamples)
            {
                intensity.Percent = offset / PacketSamples * 37 % 101;
                chain.Process(samples.AsSpan(offset, PacketSamples), Channels, SampleRate);
            }

            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        /// <summary>
        /// Assigns values outside the range to the shared intensity. They must be limited, because the gain curve accepts only 0 to 100 percent.
        /// </summary>
        [Fact]
        public void SharedIntensityLimitsValues()
        {
            var intensity = new CorrectionIntensity();
            Assert.Equal(50, intensity.Percent);
            intensity.Percent = int.MaxValue;
            Assert.Equal(100, intensity.Percent);
            intensity.Percent = -1;
            Assert.Equal(0, intensity.Percent);
            Assert.Throws<ArgumentOutOfRangeException>(() => new AdaptiveGainCurve().CalculateTargetGainDb(-40, 100.5));
            Assert.Throws<ArgumentOutOfRangeException>(() => new AdaptiveGainCurve().CalculateTargetGainDb(-40, double.NaN));
        }

        /// <summary>Processes a signal with a fresh chain in packets, optionally moving the slider before each packet.</summary>
        /// <param name="input">Interleaved stereo input, which stays unchanged.</param>
        /// <param name="percent">The intensity at the start of the session.</param>
        /// <param name="beforePacket">Receives the packet number and the shared intensity.</param>
        /// <param name="packetFrames">Frames per packet.</param>
        /// <param name="align">Whether to remove the lookahead delay, which leaves silence at the end.</param>
        /// <returns>The processed samples.</returns>
        private static float[] Run(float[] input, int percent, Action<int, CorrectionIntensity>? beforePacket = null, int packetFrames = PacketFrames, bool align = true)
        {
            const int SliceSamples = 1920;
            var intensity = new CorrectionIntensity { Percent = percent };
            var chain = new SmartQuietCinemaDspChain(SliceSamples, intensity);
            var output = (float[])input.Clone();
            for (int packet = 0, offset = 0; offset < output.Length; packet++, offset += packetFrames * Channels)
            {
                beforePacket?.Invoke(packet, intensity);
                chain.Process(output.AsSpan(offset, Math.Min(packetFrames * Channels, output.Length - offset)), Channels, SampleRate);
            }

            Assert.Equal(LatencyFrames, chain.LatencyFrames);
            return align ? [.. output.AsSpan(LatencyFrames * Channels), .. new float[LatencyFrames * Channels]] : output;
        }

        /// <summary>Calculates the RMS level of both channels in a time window.</summary>
        /// <param name="samples">Interleaved stereo samples.</param>
        /// <param name="start">Start of the window in seconds.</param>
        /// <param name="end">End of the window in seconds.</param>
        /// <returns>The level in dBFS.</returns>
        private static double RmsDb(float[] samples, double start, double end)
        {
            Span<float> window = samples.AsSpan(FrameCount(start) * Channels, FrameCount(end - start) * Channels);
            double sum = 0.0;
            foreach (float sample in window) sum += (double)sample * sample;
            return 10.0 * Math.Log10(sum / window.Length);
        }

        /// <summary>Finds the largest absolute sample in a time window.</summary>
        /// <param name="samples">Interleaved stereo samples.</param>
        /// <param name="start">Start of the window in seconds.</param>
        /// <param name="end">End of the window in seconds.</param>
        /// <returns>The peak in dBFS.</returns>
        private static double PeakDb(float[] samples, double start, double end) =>
            20.0 * Math.Log10(samples.Skip(FrameCount(start) * Channels).Take(FrameCount(end - start) * Channels).Max(Math.Abs));

        /// <summary>Calculates the applied gain of one frame from its first channel.</summary>
        /// <param name="input">The unprocessed samples.</param>
        /// <param name="output">The aligned output.</param>
        /// <param name="frame">The frame number.</param>
        /// <returns>The gain in decibels.</returns>
        private static double GainDb(float[] input, float[] output, int frame) => 20.0 * Math.Log10(output[frame * Channels] / (double)input[frame * Channels]);
    }
}
