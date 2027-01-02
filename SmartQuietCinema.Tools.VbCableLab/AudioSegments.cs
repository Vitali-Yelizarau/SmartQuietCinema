// Compiled by Add-Type inside Windows PowerShell 5.1, so only C# 5 syntax is allowed.
using System;
using System.Collections.Generic;
using System.IO;

namespace SqcAudioSegments
{
    /// <summary>What one recorded channel contains, in milliseconds of 48 kHz audio unless named otherwise.</summary>
    public sealed class SegmentResult
    {
        public bool HasSignal;
        public double ExactMs, SpanMs, ExactPercent, InsertedMs, SkippedMs, RepeatedMs, RemainsMs, LongestInsertedMs;
        public int Insertions, Skips;
        public int[] InsertionStarts = new int[0];
    }

    /// <summary>Splits a recording into parts that equal the source sample by sample. It only reads files.</summary>
    /// <remarks>
    /// The analysis of the experiment itself works with blocks of 10 ms and cannot tell how much of a damaged block is missing. This class finds the
    /// exact limits, so inserted silence and skipped source can be given in frames. It changes neither the criteria nor the result of an experiment.
    /// </remarks>
    public static class SegmentAnalysis
    {
        private const double FramesPerMs = 48.0;
        private const int WindowFrames = 48;          // 1 ms. The source is aperiodic, so a window of this length has only one position.
        private const int NearFrames = 12000;         // The position is searched here first, 250 ms around the expected one.
        private const float EqualTolerance = 2e-5f;   // -94 dBFS, above the rounding of a 24-bit driver and about 70 dB below the signal.
        private const float SilenceLimit = 1e-6f;

        /// <summary>Evaluates one channel.</summary>
        public static SegmentResult Analyze(float[] recorded, float[] source)
        {
            var result = new SegmentResult();
            List<int[]> parts = Find(recorded, source);
            if (parts.Count == 0) return result;

            // The test signal begins with the lowest source position. Parts before it come from an earlier playback that the device still held.
            int first = 0;
            for (int i = 1; i < parts.Count; i++) if (parts[i][2] < parts[first][2]) first = i;
            int remains = 0, exact = 0, inserted = 0, skipped = 0, repeated = 0, longest = 0;
            for (int i = 0; i < first; i++) remains += parts[i][1] - parts[i][0];

            var starts = new List<int>();
            int progress = parts[first][2]; // The source position up to which everything was either recorded or counted as skipped.
            for (int i = first; i < parts.Count; i++)
            {
                int length = parts[i][1] - parts[i][0], from = parts[i][2], to = from + length;
                if (i > first)
                {
                    int gap = parts[i][0] - parts[i - 1][1];
                    if (gap > 0) { inserted += gap; starts.Add(parts[i - 1][1]); longest = Math.Max(longest, gap); }
                }
                if (from > progress) { skipped += from - progress; result.Skips++; }
                int old = Math.Max(0, Math.Min(to, progress) - from);
                repeated += old;
                exact += length - old;
                progress = Math.Max(progress, to);
            }

            int span = parts[parts.Count - 1][1] - parts[first][0];
            result.HasSignal = true;
            result.ExactMs = exact / FramesPerMs; result.SpanMs = span / FramesPerMs; result.ExactPercent = 100.0 * exact / span;
            result.InsertedMs = inserted / FramesPerMs; result.LongestInsertedMs = longest / FramesPerMs; result.Insertions = starts.Count; result.InsertionStarts = starts.ToArray();
            result.SkippedMs = skipped / FramesPerMs; result.RepeatedMs = repeated / FramesPerMs; result.RemainsMs = remains / FramesPerMs;
            return result;
        }

        /// <summary>Reads both channels of a stereo float32 WAV file. The experiment has already checked the format.</summary>
        public static float[][] ReadStereo(byte[] file)
        {
            int position = 12;
            while (position + 8 <= file.Length && System.Text.Encoding.ASCII.GetString(file, position, 4) != "data") position += 8 + BitConverter.ToInt32(file, position + 4);
            if (position + 8 > file.Length) throw new InvalidDataException("A recording contains no audio data.");
            int start = position + 8, frames = Math.Min(BitConverter.ToInt32(file, position + 4), file.Length - start) / 8;
            var channels = new[] { new float[frames], new float[frames] };
            for (int i = 0; i < frames; i++) { channels[0][i] = BitConverter.ToSingle(file, start + 8 * i); channels[1][i] = BitConverter.ToSingle(file, start + 8 * i + 4); }
            return channels;
        }

        /// <summary>Returns the equal parts as first recorded frame, end of the recorded frames and first source frame.</summary>
        private static List<int[]> Find(float[] x, float[] r)
        {
            var parts = new List<int[]>();
            int i = 0, expected = 0;
            while (i + WindowFrames <= x.Length)
            {
                if (IsQuiet(x, i)) { i++; continue; }
                int s = Search(x, i, r, Math.Max(0, expected - NearFrames), expected + NearFrames);
                if (s < 0) s = Search(x, i, r, 0, r.Length);
                if (s < 0) { i++; continue; }
                int end = i + WindowFrames, begin = i, limit = parts.Count > 0 ? parts[parts.Count - 1][1] : 0;
                while (end < x.Length && s + end - i < r.Length && Math.Abs(x[end] - r[s + end - i]) <= EqualTolerance) end++;
                while (begin > limit && s + begin - i > 0 && Math.Abs(x[begin - 1] - r[s + begin - i - 1]) <= EqualTolerance) begin--;
                parts.Add(new[] { begin, end, s + begin - i });
                expected = s + end - i;
                i = end;
            }
            return parts;
        }

        /// <summary>Tells whether the window contains only silence, which has no source position.</summary>
        private static bool IsQuiet(float[] x, int start)
        {
            for (int k = 0; k < WindowFrames; k++) if (Math.Abs(x[start + k]) > SilenceLimit) return false;
            return true;
        }

        /// <summary>Returns the first source position in the range where the whole window is equal, or -1.</summary>
        private static int Search(float[] x, int start, float[] r, int from, int to)
        {
            to = Math.Min(to, r.Length - WindowFrames);
            for (int s = from; s <= to; s++)
            {
                int k = 0;
                while (k < WindowFrames && Math.Abs(x[start + k] - r[s + k]) <= EqualTolerance) k++;
                if (k == WindowFrames) return s;
            }
            return -1;
        }
    }
}
