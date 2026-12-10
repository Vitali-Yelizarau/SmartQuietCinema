using System.Globalization;
using System.Text;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>Observations that coincide with an underflow. They describe timing, not proven causes.</summary>
    [Flags]
    public enum UnderflowIndicators
    {
        /// <summary>No indicator applies.</summary>
        None = 0,

        /// <summary>The last capture packet (or FIFO write) known to precede the FIFO read decision arrived more than 1.5 engine periods before it.</summary>
        CaptureGap = 1,

        /// <summary>The render callback containing the underflow started more than 1.5 engine periods after the previous one.</summary>
        RenderGap = 2,

        /// <summary>A DSP slice in the preceding window took longer than one engine period.</summary>
        SlowProcessing = 4,

        /// <summary>A capture packet in the preceding window was flagged as a discontinuity or timestamp error.</summary>
        CaptureFlagged = 8,

        /// <summary>The last capture packet had a valid packet QPC-to-callback delay longer than 1.5 engine periods.</summary>
        DelayedDelivery = 16,
    }

    /// <summary>Validity of a packet QPC-to-callback delay.</summary>
    public enum DeliveryStatus
    {
        /// <summary>Both timestamps are present and the delay is plausible.</summary>
        Valid,

        /// <summary>The packet has no QPC value (zero or negative) and no timestamp-error flag, or the record is not a capture packet.</summary>
        Unavailable,

        /// <summary>WASAPI flagged the packet timestamp as unreliable (<c>AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR</c>), whatever QPC value it carries.</summary>
        TimestampError,

        /// <summary>The callback appears to start before the packet was captured, which is physically impossible.</summary>
        Negative,

        /// <summary>The delay exceeds the plausibility limit, indicating an inconsistent timestamp.</summary>
        Implausible,
    }

    /// <summary>Statistics of a series of intervals in milliseconds.</summary>
    /// <param name="Count">Number of intervals.</param>
    /// <param name="Median">Median in milliseconds.</param>
    /// <param name="P99">99th percentile in milliseconds.</param>
    /// <param name="Maximum">Maximum in milliseconds.</param>
    public readonly record struct IntervalStatistics(int Count, double Median, double P99, double Maximum)
    {
        /// <summary>Computes statistics from unsorted values.</summary>
        /// <param name="values">Interval values in milliseconds.</param>
        /// <returns>The statistics, all zero for an empty series.</returns>
        public static IntervalStatistics From(IEnumerable<double> values)
        {
            const double P99Fraction = 0.99;
            double[] sorted = values.Order().ToArray();
            if (sorted.Length == 0) return default;
            return new(sorted.Length, sorted[sorted.Length / 2], sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * P99Fraction))], sorted[^1]);
        }
    }

    /// <summary>
    /// The reconstructed event timeline around one underflow. Times are milliseconds; unobserved values are null. Capture-side times
    /// are measured from the FIFO read of the underflowing callback, which is recorded immediately after the read returned; the underflow
    /// record is written later.
    /// </summary>
    /// <param name="TimeMilliseconds">Underflow time relative to the telemetry origin.</param>
    /// <param name="RequestedFrames">Frames requested by the render callback that underflowed, or null if its FIFO read is missing.</param>
    /// <param name="DeliveredFrames">Processed frames that callback received before running out, or null.</param>
    /// <param name="OccupancyBeforeFrames">FIFO occupancy immediately before that read, or null.</param>
    /// <param name="UnderflowSilenceFrames">Silence frames inserted by the underflow itself.</param>
    /// <param name="ReprimeSilenceFrames">Priming silence observed afterwards until priming completed or the records ended.</param>
    /// <param name="TimeToReprimedMilliseconds">Time from the underflow to the completion of re-priming, if observed.</param>
    /// <param name="SinceLastCaptureMilliseconds">Time from the last capture packet arrival (or FIFO write when no packet events exist) that strictly precedes the FIFO read decision.</param>
    /// <param name="UntilNextCaptureMilliseconds">Time from the FIFO read decision to the next capture packet or FIFO write that strictly follows it.</param>
    /// <param name="SincePreviousRenderMilliseconds">Interval between the start of this render callback and the previous one.</param>
    /// <param name="LastPacketPosition">Device position of the last capture packet, if recorded.</param>
    /// <param name="LastPacketFlags">Flags of the last capture packet, if recorded.</param>
    /// <param name="LastPacketDeliveryMilliseconds">Valid packet QPC-to-callback delay of the last capture packet, or null.</param>
    /// <param name="LastPacketDeliveryStatus">Validity of that delay, or null when no capture packet was recorded.</param>
    /// <param name="LastProcessingMilliseconds">Duration of the last completed DSP slice before the underflow.</param>
    /// <param name="MaximumProcessingMilliseconds">Longest DSP slice that started in the preceding window.</param>
    /// <param name="FlaggedPacketsInWindow">Capture packets with discontinuity or timestamp-error flags in the preceding window.</param>
    /// <param name="Indicators">Timing observations that coincide with the underflow.</param>
    /// <param name="Missing">Essential observations that are absent; an empty list means the timeline is complete.</param>
    /// <param name="CaptureOrderAmbiguous">
    /// Whether a capture packet (or FIFO write) has the same timestamp as the FIFO read decision. Different threads recorded them, so
    /// their order is unknown and the packet is counted neither before nor after the decision.
    /// </param>
    public sealed record UnderflowTimeline(double TimeMilliseconds, int? RequestedFrames, int? DeliveredFrames, int? OccupancyBeforeFrames, int UnderflowSilenceFrames, int ReprimeSilenceFrames,
        double? TimeToReprimedMilliseconds, double? SinceLastCaptureMilliseconds, double? UntilNextCaptureMilliseconds, double? SincePreviousRenderMilliseconds, long? LastPacketPosition,
        int? LastPacketFlags, double? LastPacketDeliveryMilliseconds, DeliveryStatus? LastPacketDeliveryStatus, double? LastProcessingMilliseconds, double? MaximumProcessingMilliseconds,
        int FlaggedPacketsInWindow, UnderflowIndicators Indicators, IReadOnlyList<string> Missing, bool CaptureOrderAmbiguous = false)
    {
        /// <summary>Gets whether every essential observation for this underflow is present.</summary>
        public bool IsComplete => Missing.Count == 0;

        /// <summary>Gets the silence observed for this underflow and its re-priming; a lower bound when re-priming completion is missing.</summary>
        public int InsertedSilenceFrames => UnderflowSilenceFrames + ReprimeSilenceFrames;
    }

    /// <summary>Summary of a telemetry snapshot and the reconstructed timeline of every underflow.</summary>
    /// <param name="Snapshot">The analyzed telemetry.</param>
    /// <param name="CapturePacketEventsAvailable">Whether platform capture packet events were recorded; otherwise FIFO writes stand in for arrival.</param>
    /// <param name="CaptureIntervals">Intervals between capture packet arrivals (or FIFO writes).</param>
    /// <param name="CaptureDelivery">Valid packet QPC-to-callback delays.</param>
    /// <param name="DeliveryStatusCounts">Number of capture packets per delivery validity status.</param>
    /// <param name="RenderIntervals">Intervals between render callback starts.</param>
    /// <param name="Processing">DSP slice durations.</param>
    /// <param name="RenderBufferFrames">Derived endpoint buffer capacity, or null when unavailable.</param>
    /// <param name="MinimumPaddingFrames">Lowest derived endpoint padding at a render callback after start, or null when unavailable.</param>
    /// <param name="DerivedRenderMetricsNote">Why the derived render metrics are available or unavailable.</param>
    /// <param name="Underflows">One timeline per underflow, in time order.</param>
    public sealed record AudioRouteTelemetryReport(AudioRouteTelemetrySnapshot Snapshot, bool CapturePacketEventsAvailable, IntervalStatistics CaptureIntervals, IntervalStatistics CaptureDelivery,
        IReadOnlyDictionary<DeliveryStatus, int> DeliveryStatusCounts, IntervalStatistics RenderIntervals, IntervalStatistics Processing, int? RenderBufferFrames, int? MinimumPaddingFrames,
        string DerivedRenderMetricsNote, IReadOnlyList<UnderflowTimeline> Underflows);

    /// <summary>
    /// Reconstructs the event timeline around each FIFO underflow from exported telemetry.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Render-thread events (render entry and exit, FIFO reads, underflows, priming) are grouped into callbacks by their sequence numbers:
    /// one thread reserves slots in program order, so sequence order is exact within that thread, and each event belongs to the last
    /// preceding render entry unless an event of another callback intervenes (then the entry is missing). Equal timestamps never move an
    /// event into a later callback. Events of different threads are compared only by timestamp; equal cross-thread timestamps are ambiguous, and the
    /// analysis never relies on reservation order across threads.
    /// </para>
    /// <para>
    /// The indicators report which timing anomalies coincide with an underflow. Temporal coincidence is not causation; several
    /// indicators can apply at once, and none may apply when the cause was not observable. When platform capture packet events are
    /// absent, FIFO writes stand in for packet arrival and packet fields stay null. Missing essential records are listed per timeline.
    /// </para>
    /// <para>
    /// The packet QPC-to-callback delay is the time from the engine's capture timestamp of a packet to the entry of its user-mode
    /// callback. It includes WASAPI event signaling, thread scheduling, and earlier packets drained in the same wake, and it is not
    /// equivalent to driver scheduling latency.
    /// </para>
    /// </remarks>
    public static class AudioRouteTelemetryAnalysis
    {
        /// <summary>Upper bound for a plausible packet QPC-to-callback delay; larger values indicate an inconsistent timestamp.</summary>
        public const double MaximumPlausibleDeliveryMilliseconds = 10_000.0;

        private const double IndicatorPeriodFactor = 1.5;
        private const int PrecedingWindowPeriods = 3;
        private const double MillisecondsPerSecond = 1000.0;
        private const long HundredNanosecondsPerSecond = 10_000_000;
        private const double HundredNanosecondsPerMillisecond = 10_000.0;
        private const int TimestampErrorFlag = (int)AudioCaptureFlags.TimestampError;
        private const int FlaggedCaptureMask = (int)AudioCaptureFlags.Discontinuity | TimestampErrorFlag;

        /// <summary>
        /// Converts Stopwatch ticks to 100 ns units exactly. Both are QueryPerformanceCounter-based on Windows (WASAPI QPC is the counter
        /// converted to 100 ns), so the result is comparable to a packet QPC. A 128-bit intermediate avoids overflow and rounding.
        /// </summary>
        /// <param name="ticks">Stopwatch ticks.</param>
        /// <param name="frequency">Stopwatch ticks per second.</param>
        /// <returns>The same instant in 100 ns units, truncated toward zero.</returns>
        /// <exception cref="OverflowException">Thrown when the result does not fit in 64 bits, which a real counter cannot reach.</exception>
        public static long TicksToHundredNanoseconds(long ticks, long frequency)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frequency);
            return checked((long)((Int128)ticks * HundredNanosecondsPerSecond / frequency));
        }

        /// <summary>Computes the packet QPC-to-callback delay of a capture packet record and classifies its validity without clamping.</summary>
        /// <param name="packet">A <see cref="AudioRouteTelemetryEvent.CaptureEnter"/> record.</param>
        /// <param name="frequency">Stopwatch ticks per second of the record.</param>
        /// <param name="milliseconds">The delay, set even for negative, implausible or timestamp-error values so they can be reported; NaN without a QPC.</param>
        /// <returns>The validity status. <see cref="DeliveryStatus.TimestampError"/> takes precedence over a missing or zero QPC.</returns>
        /// <remarks>
        /// The conversion and the subtraction both use 128-bit integers, so extreme tick or QPC values cannot overflow or lose precision;
        /// only the final millisecond value is rounded to a double.
        /// </remarks>
        public static DeliveryStatus GetDelivery(AudioRouteTelemetryRecord packet, long frequency, out double milliseconds)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frequency);
            milliseconds = double.NaN;
            if (packet.Event != AudioRouteTelemetryEvent.CaptureEnter) return DeliveryStatus.Unavailable;
            bool timestampError = (packet.Flags & TimestampErrorFlag) != 0;
            if (packet.Qpc <= 0) return timestampError ? DeliveryStatus.TimestampError : DeliveryStatus.Unavailable;
            Int128 delay = (Int128)packet.Ticks * HundredNanosecondsPerSecond / frequency - packet.Qpc;
            milliseconds = (double)delay / HundredNanosecondsPerMillisecond;
            if (timestampError) return DeliveryStatus.TimestampError;
            if (delay < 0) return DeliveryStatus.Negative;
            return milliseconds > MaximumPlausibleDeliveryMilliseconds ? DeliveryStatus.Implausible : DeliveryStatus.Valid;
        }

        /// <summary>Analyzes a snapshot.</summary>
        /// <param name="snapshot">Telemetry exported after the session stopped.</param>
        /// <param name="periodMilliseconds">Nominal engine period used for indicators and the preceding window.</param>
        /// <returns>The report.</returns>
        public static AudioRouteTelemetryReport Analyze(AudioRouteTelemetrySnapshot snapshot, double periodMilliseconds = 10.0)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            var records = snapshot.Records;
            // Local converters from tick differences; differences stay small, so double precision is sufficient here.
            double ToMs(long ticks) => (ticks - snapshot.OriginTicks) * MillisecondsPerSecond / snapshot.Frequency;
            double Span(long from, long to) => (to - from) * MillisecondsPerSecond / snapshot.Frequency;

            var packets = records.Where(r => r.Event == AudioRouteTelemetryEvent.CaptureEnter).ToList();
            bool packetEvents = packets.Count > 0;
            var arrivals = packetEvents ? packets : records.Where(r => r.Event == AudioRouteTelemetryEvent.FifoWrite).ToList();
            var renders = records.Where(r => r.Event == AudioRouteTelemetryEvent.RenderEnter).ToList();
            var processing = PairProcessing(records);
            var statusCounts = Enum.GetValues<DeliveryStatus>().ToDictionary(status => status, _ => 0);
            var delivery = new List<double>();
            foreach (var packet in packets)
            {
                DeliveryStatus status = GetDelivery(packet, snapshot.Frequency, out double ms);
                statusCounts[status]++;
                if (status == DeliveryStatus.Valid) delivery.Add(ms);
            }

            var underflows = new List<UnderflowTimeline>();
            double window = periodMilliseconds * PrecedingWindowPeriods;
            double threshold = periodMilliseconds * IndicatorPeriodFactor;
            // One render thread records these events, so sequence order is its program order.
            var renderThread = records.Where(r => IsRenderThreadEvent(r.Event)).OrderBy(r => r.Sequence).ToList();
            for (int index = 0; index < renderThread.Count; index++)
            {
                var underflow = renderThread[index];
                if (underflow.Event != AudioRouteTelemetryEvent.Underflow) continue;
                var missing = new List<string>();
                if (!snapshot.IsComplete) missing.Add("snapshot incomplete (dropped, unpublished or failed records)");

                (var read, var renderStart, var previousRender) = FindCallback(renderThread, index);
                if (read.Event == 0) missing.Add("FIFO read of the underflowing callback");
                if (renders.Count > 0 && renderStart.Event == 0) missing.Add("render callback entry");
                // Capture activity is related to the FIFO read decision, not to the underflow record written after it.
                long decision = read.Event == 0 ? underflow.Ticks : read.Ticks;
                var lastArrival = arrivals.LastOrDefault(r => r.Ticks < decision);
                var nextArrival = arrivals.FirstOrDefault(r => r.Ticks > decision);
                bool ambiguous = arrivals.Any(r => r.Ticks == decision);
                if (lastArrival.Event == 0 && !ambiguous) missing.Add(packetEvents ? "capture packet before the FIFO read decision" : "FIFO write before the FIFO read decision");
                var lastPacket = packets.LastOrDefault(r => r.Ticks < decision);
                var lastSlice = processing.LastOrDefault(p => p.End < decision);
                var windowSlices = processing.Where(p => p.Start < decision && Span(p.Start, decision) <= window).ToList();
                int flagged = packets.Count(p => p.Ticks < decision && Span(p.Ticks, decision) <= window && (p.Flags & FlaggedCaptureMask) != 0);
                (int reprime, long? primedAt) = Reprime(renderThread, index);
                if (primedAt is null) missing.Add("completion of re-priming");

                double? sinceCapture = lastArrival.Event == 0 ? null : Span(lastArrival.Ticks, decision);
                double? sinceRender = renderStart.Event == 0 || previousRender.Event == 0 ? null : Span(previousRender.Ticks, renderStart.Ticks);
                DeliveryStatus? lastStatus = null;
                double? lastDelivery = null;
                if (lastPacket.Event != 0)
                {
                    lastStatus = GetDelivery(lastPacket, snapshot.Frequency, out double ms);
                    if (lastStatus == DeliveryStatus.Valid) lastDelivery = ms;
                }
                double? maxSlice = windowSlices.Count == 0 ? null : windowSlices.Max(p => Span(p.Start, p.End));
                var indicators = UnderflowIndicators.None;
                if (sinceCapture > threshold && !ambiguous) indicators |= UnderflowIndicators.CaptureGap;
                if (sinceRender > threshold) indicators |= UnderflowIndicators.RenderGap;
                if (maxSlice > periodMilliseconds) indicators |= UnderflowIndicators.SlowProcessing;
                if (flagged > 0) indicators |= UnderflowIndicators.CaptureFlagged;
                if (lastDelivery > threshold) indicators |= UnderflowIndicators.DelayedDelivery;

                bool readValid = read.Event != 0;
                underflows.Add(new(ToMs(underflow.Ticks), readValid ? read.Frames : null, readValid ? read.Value : null, readValid && read.OccupancyBefore >= 0 ? read.OccupancyBefore : null,
                    underflow.Frames, reprime, primedAt is long primed ? Span(underflow.Ticks, primed) : null, sinceCapture, nextArrival.Event == 0 ? null : Span(decision, nextArrival.Ticks),
                    sinceRender, lastPacket.Event == 0 ? null : lastPacket.Position, lastPacket.Event == 0 ? null : lastPacket.Flags, lastDelivery, lastStatus,
                    lastSlice.End == 0 ? null : Span(lastSlice.Start, lastSlice.End), maxSlice, flagged, indicators, missing, ambiguous));
            }

            (int? capacity, int? padding, string note) = DerivedRenderMetrics(records, renders);
            if (!snapshot.IsComplete && capacity is not null) note += "; telemetry is incomplete, so these estimates cover only the retained event prefix";
            return new(snapshot, packetEvents, IntervalStatistics.From(Intervals(arrivals, Span)), IntervalStatistics.From(delivery), statusCounts, IntervalStatistics.From(Intervals(renders, Span)),
                IntervalStatistics.From(processing.Select(p => Span(p.Start, p.End))), capacity, padding, note, underflows);
        }

        /// <summary>Formats a concise text summary for evidence archives, marking unavailable and derived values explicitly.</summary>
        /// <param name="report">The analysis report.</param>
        /// <returns>The summary text.</returns>
        public static string Format(AudioRouteTelemetryReport report)
        {
            ArgumentNullException.ThrowIfNull(report);
            var text = new StringBuilder();
            var s = report.Snapshot;
            text.AppendLine(Invariant($"Telemetry: records={s.Records.Count}, capacity={s.Capacity}, dropped={s.DroppedRecords}, unpublished={s.UnpublishedRecords}, failed={s.FailedRecords}, complete={s.IsComplete}, frequency={s.Frequency} Hz, origin_ticks={s.OriginTicks}"));
            if (!s.IsComplete) text.AppendLine("WARNING: telemetry is truncated, partially published or recording failed; statistics cover only the retained events and the analysis below is incomplete.");
            if (!report.CapturePacketEventsAvailable) text.AppendLine("Capture packet events: unavailable; FIFO writes are used as arrival times and packet fields are n/a.");
            text.AppendLine(Invariant($"Capture arrival interval ms: {Describe(report.CaptureIntervals)}"));
            text.AppendLine(Invariant($"Packet QPC-to-callback delay ms (valid only): {Describe(report.CaptureDelivery)}; status counts: {string.Join(", ", report.DeliveryStatusCounts.Select(pair => $"{pair.Key}={pair.Value}"))}"));
            text.AppendLine("  The delay spans engine capture timestamp to user-mode callback entry (signaling, scheduling, earlier packets in the same wake); it is not driver scheduling latency.");
            text.AppendLine(Invariant($"Render callback interval ms: {Describe(report.RenderIntervals)}"));
            text.AppendLine(Invariant($"DSP slice duration ms: {Describe(report.Processing)}"));
            text.AppendLine(Invariant($"Render buffer capacity frames (derived): {Value(report.RenderBufferFrames)}; minimum padding frames (derived): {Value(report.MinimumPaddingFrames)}; {report.DerivedRenderMetricsNote}"));
            text.AppendLine(Invariant($"Underflows: {report.Underflows.Count}, complete timelines: {report.Underflows.Count(u => u.IsComplete)}"));
            foreach (var u in report.Underflows)
            {
                text.AppendLine(Invariant($"  t={u.TimeMilliseconds:F3} ms: requested={Value(u.RequestedFrames)}, delivered={Value(u.DeliveredFrames)}, occupancy_before={Value(u.OccupancyBeforeFrames)}, inserted_silence={u.InsertedSilenceFrames}{(u.TimeToReprimedMilliseconds is null ? " (lower bound)" : "")} (underflow {u.UnderflowSilenceFrames} + reprime {u.ReprimeSilenceFrames}), reprimed_after={Ms(u.TimeToReprimedMilliseconds)}, since_capture={Ms(u.SinceLastCaptureMilliseconds)}, until_next_capture={Ms(u.UntilNextCaptureMilliseconds)}, render_interval={Ms(u.SincePreviousRenderMilliseconds)}, last_position={Value(u.LastPacketPosition)}, last_flags={Value(u.LastPacketFlags)}, last_delivery={Ms(u.LastPacketDeliveryMilliseconds)} ({u.LastPacketDeliveryStatus?.ToString() ?? "n/a"}), last_dsp={Ms(u.LastProcessingMilliseconds)}, max_dsp_window={Ms(u.MaximumProcessingMilliseconds)}, flagged_packets_window={u.FlaggedPacketsInWindow}, indicators={u.Indicators}"));
                if (u.CaptureOrderAmbiguous) text.AppendLine("    AMBIGUOUS: a capture event has the same timestamp as the FIFO read decision; its order is unknown.");
                if (!u.IsComplete) text.AppendLine(Invariant($"    INCOMPLETE: missing {string.Join("; ", u.Missing)}"));
            }
            text.AppendLine("Indicators describe coincident timing anomalies, not established causes. n/a = not observed.");
            return text.ToString();
        }

        /// <summary>
        /// Returns the derived render buffer capacity and minimum padding only when the NAudio 3.3.0 derivation assumptions held: a
        /// capacity record explicitly marked as derived exists, the shared-mode configuration was recorded without the low-latency path,
        /// and no render record reported the derivation as unavailable. The initial fill has no observed padding and is excluded.
        /// </summary>
        /// <param name="records">All records in timestamp order.</param>
        /// <param name="renders">The render entry records.</param>
        /// <returns>The capacity and minimum padding, or nulls, with the reason.</returns>
        private static (int? Capacity, int? Padding, string Note) DerivedRenderMetrics(IReadOnlyList<AudioRouteTelemetryRecord> records, List<AudioRouteTelemetryRecord> renders)
        {
            var capacity = records.FirstOrDefault(r => r.Event == AudioRouteTelemetryEvent.RenderBufferCapacity);
            var configuration = records.FirstOrDefault(r => r.Event == AudioRouteTelemetryEvent.RenderConfiguration);
            if (capacity.Event == 0) return (null, null, "unavailable: no render capacity record");
            if ((capacity.Flags & AudioRouteTelemetry.DerivationUnavailableFlag) != 0 || renders.Any(r => (r.Flags & AudioRouteTelemetry.DerivationUnavailableFlag) != 0))
                return (null, null, "unavailable: derivation assumptions did not hold (low latency active or a request exceeded the first request)");
            if ((capacity.Flags & AudioRouteTelemetry.DerivedFlag) == 0) return (null, null, "unavailable: the capacity record has no derived provenance flag");
            if (configuration.Event == 0) return (null, null, "unavailable: render configuration not recorded, so the low-latency state is unknown");
            if (configuration.Value != 0) return (null, null, "unavailable: IAudioClient3 low-latency path active");
            var paddings = renders.Where(r => (r.Flags & AudioRouteTelemetry.DerivedFlag) != 0 && (r.Flags & AudioRouteTelemetry.InitialFillFlag) == 0 && r.Value >= 0).Select(r => r.Value).ToList();
            return (capacity.Frames, paddings.Count == 0 ? null : paddings.Min(), "derived from NAudio 3.3.0 request sizes");
        }

        /// <summary>Pairs each DSP start with the next end; both come from the capture thread, so timestamp order is program order.</summary>
        private static List<(long Start, long End)> PairProcessing(IReadOnlyList<AudioRouteTelemetryRecord> records)
        {
            var slices = new List<(long, long)>();
            long? start = null;
            foreach (var record in records)
            {
                if (record.Event == AudioRouteTelemetryEvent.ProcessStart) start = record.Ticks;
                else if (record.Event == AudioRouteTelemetryEvent.ProcessEnd && start is long begin)
                {
                    slices.Add((begin, record.Ticks));
                    start = null;
                }
            }
            return slices;
        }

        /// <summary>Sums priming silence after an underflow until priming completes, walking render-thread events in program order.</summary>
        /// <param name="renderThread">Render-thread events in sequence order.</param>
        /// <param name="underflowIndex">Index of the underflow in that list.</param>
        /// <returns>The priming silence and the time priming completed, or null when it was not observed.</returns>
        private static (int Silence, long? PrimedAt) Reprime(List<AudioRouteTelemetryRecord> renderThread, int underflowIndex)
        {
            int silence = 0;
            for (int index = underflowIndex + 1; index < renderThread.Count; index++)
            {
                var record = renderThread[index];
                if (record.Event == AudioRouteTelemetryEvent.PrimingSilence) silence += record.Frames;
                else if (record.Event == AudioRouteTelemetryEvent.Primed) return (silence, record.Ticks);
                else if (record.Event == AudioRouteTelemetryEvent.Underflow) break;
            }
            return (silence, null);
        }

        /// <summary>
        /// Finds the FIFO read, render entry and previous render entry of the callback that contains an underflow. The walk goes back in
        /// render-thread program order and stops at the first render entry. One callback records at most an entry, a primed transition,
        /// one FIFO read and one underflow in that order, so any other event met first belongs to an earlier callback and means that the
        /// entry was not recorded.
        /// </summary>
        /// <param name="renderThread">Render-thread events in sequence order.</param>
        /// <param name="underflowIndex">Index of the underflow in that list.</param>
        /// <returns>The read, entry and previous entry; a default record (event 0) for each one not found.</returns>
        private static (AudioRouteTelemetryRecord Read, AudioRouteTelemetryRecord Entry, AudioRouteTelemetryRecord Previous) FindCallback(List<AudioRouteTelemetryRecord> renderThread, int underflowIndex)
        {
            AudioRouteTelemetryRecord read = default, entry = default;
            int i = underflowIndex - 1;
            for (; i >= 0; i--)
            {
                var record = renderThread[i];
                if (record.Event == AudioRouteTelemetryEvent.FifoRead && read.Event == 0) read = record;
                else if (record.Event == AudioRouteTelemetryEvent.RenderEnter) { entry = record; break; }
                else if (record.Event != AudioRouteTelemetryEvent.Primed) break;
            }
            if (entry.Event == 0) return (read, default, default);
            for (i--; i >= 0; i--) if (renderThread[i].Event == AudioRouteTelemetryEvent.RenderEnter) return (read, entry, renderThread[i]);
            return (read, entry, default);
        }

        /// <summary>Returns whether the render thread records an event kind inside a render callback.</summary>
        /// <param name="kind">The event kind.</param>
        /// <returns>True for render entry and exit, FIFO reads, underflows and priming events.</returns>
        private static bool IsRenderThreadEvent(AudioRouteTelemetryEvent kind) => kind is AudioRouteTelemetryEvent.RenderEnter or AudioRouteTelemetryEvent.RenderExit or AudioRouteTelemetryEvent.FifoRead
            or AudioRouteTelemetryEvent.Underflow or AudioRouteTelemetryEvent.PrimingSilence or AudioRouteTelemetryEvent.Primed;

        /// <summary>Returns the intervals between consecutive records in milliseconds.</summary>
        private static IEnumerable<double> Intervals(List<AudioRouteTelemetryRecord> series, Func<long, long, double> span)
        {
            for (int i = 1; i < series.Count; i++) yield return span(series[i - 1].Ticks, series[i].Ticks);
        }

        /// <summary>Formats statistics compactly.</summary>
        private static string Describe(IntervalStatistics s) => s.Count == 0 ? "no data" : Invariant($"count={s.Count}, median={s.Median:F3}, p99={s.P99:F3}, max={s.Maximum:F3}");

        /// <summary>Formats an optional duration.</summary>
        private static string Ms(double? value) => value is double v ? v.ToString("F3", CultureInfo.InvariantCulture) : "n/a";

        /// <summary>Formats an optional integer.</summary>
        private static string Value(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "n/a";

        /// <summary>Formats invariantly.</summary>
        private static string Invariant(FormattableString value) => FormattableString.Invariant(value);
    }
}
