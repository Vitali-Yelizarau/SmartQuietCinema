using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SmartQuietCinema.Core.DSP;

namespace SmartQuietCinema.Tests
{
    /// <summary>
    /// Compares the processing chain with output recorded from the implementation that existed before the correction intensity.
    /// </summary>
    /// <remarks>
    /// The hashes were recorded at commit 59d2e8a, before any DSP file was changed. They describe the processing accepted by the
    /// project owner. Never replace them with values from a later implementation: a mismatch means that the default sound changed.
    /// </remarks>
    public sealed class CorrectionIntensityBaselineTests
    {
        private const int MaximumSliceSamples = 1920;

        /// <summary>
        /// Processes each reference input at 50 percent intensity, in packets that do not match the slice size. Every output sample
        /// must be identical to the recorded output, from the first frame on, so the default sound cannot change unnoticed.
        /// </summary>
        /// <param name="signal">The name of the reference input.</param>
        /// <param name="expectedSha256">The hash of the recorded 32-bit floating-point output.</param>
        [Theory]
        [InlineData("whisper from the first frame", "BDCB0C59CD2112E915F07ED1F39988DA9A1C1CC1FE49C65900683F25FD1F5E68")]
        [InlineData("steady levels", "1BCB3D43FCF986AA1AFBC2850F901BBDF78058C3E0DBF6F4846ECD2BDD5C7154")]
        [InlineData("silence and quiet starts", "35518170D2858FA37A302C217327C2A0DE5F47DC8D9C3CB89BFF9E0763706027")]
        [InlineData("isolated and repeated impacts", "673ABFC51218D931A49659EF9140AA7590AB9C154EC6C14C8E42238BD51F2E24")]
        [InlineData("different stereo channels", "6EF5BDC6CBDD5C70796878668D29399B3485C8BBB805632006BABCD7958DD973")]
        [InlineData("peaks above full scale", "AA96F43273E06F39AC7A759A23D325600F0286DD1E181CC33A2699A88C540649")]
        public void HalfIntensityReproducesRecordedOutput(string signal, string expectedSha256)
        {
            const int PacketSamples = 333 * DspReferenceSignals.Channels;
            float[] samples = DspReferenceSignals.Create(signal);
            var chain = new SmartQuietCinemaDspChain(MaximumSliceSamples, new CorrectionIntensity { Percent = 50 });
            for (int offset = 0; offset < samples.Length; offset += PacketSamples)
                chain.Process(samples.AsSpan(offset, Math.Min(PacketSamples, samples.Length - offset)), DspReferenceSignals.Channels, DspReferenceSignals.SampleRate);

            Assert.Equal(expectedSha256, Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(samples.AsSpan()))));
        }
    }
}
