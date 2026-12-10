using System.Diagnostics;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>Kinds of diagnostic events recorded by <see cref="AudioRouteTelemetry"/>.</summary>
    /// <remarks>Field meanings per kind are listed in <see cref="AudioRouteTelemetryRecord"/>.</remarks>
    public enum AudioRouteTelemetryEvent
    {
        /// <summary>Session state changed. <c>Value</c> = new <see cref="AudioRouteState"/>.</summary>
        SessionState = 1,

        /// <summary>Platform capture callback entered. <c>Frames</c> = packet frames, <c>Flags</c> = <c>AudioCaptureFlags</c>, <c>Position</c> = device position in frames, <c>Qpc</c> = WASAPI packet QPC in 100 ns units.</summary>
        CaptureEnter = 2,

        /// <summary>Platform capture callback returned. <c>Frames</c> = packet frames.</summary>
        CaptureExit = 3,

        /// <summary>DSP processing of one capture slice started. <c>Frames</c> = slice frames.</summary>
        ProcessStart = 4,

        /// <summary>DSP processing of one capture slice completed. <c>Frames</c> = slice frames.</summary>
        ProcessEnd = 5,

        /// <summary>Processed frames offered to the FIFO. <c>Frames</c> = offered, <c>Value</c> = accepted, occupancy before and after.</summary>
        FifoWrite = 6,

        /// <summary>FIFO full. <c>Frames</c> = dropped processed frames.</summary>
        Overflow = 7,

        /// <summary>
        /// Platform render callback entered. <c>Frames</c> = requested frames. <c>Value</c> = endpoint padding and <c>Position</c> = endpoint
        /// buffer capacity, both derived values marked by <see cref="AudioRouteTelemetry.DerivedFlag"/>, or −1 with
        /// <see cref="AudioRouteTelemetry.DerivationUnavailableFlag"/> when the derivation assumptions do not hold.
        /// </summary>
        RenderEnter = 8,

        /// <summary>Platform render callback returned. <c>Frames</c> = delivered frames.</summary>
        RenderExit = 9,

        /// <summary>Frames copied from the FIFO into a render buffer. <c>Frames</c> = requested, <c>Value</c> = delivered, occupancy before and after.</summary>
        FifoRead = 10,

        /// <summary>A render buffer was filled with priming silence. <c>Frames</c> = silence frames, occupancy before.</summary>
        PrimingSilence = 11,

        /// <summary>Priming completed and audio release started. Occupancy before.</summary>
        Primed = 12,

        /// <summary>A render buffer ran out of processed audio; priming restarts. <c>Frames</c> = underflow silence frames, occupancy before and after.</summary>
        Underflow = 13,

        /// <summary>
        /// Render endpoint buffer capacity. <c>Frames</c> = capacity frames; <c>Flags</c> = <see cref="AudioRouteTelemetry.DerivedFlag"/> when it was
        /// derived from the initial full-buffer request rather than read from the audio client.
        /// </summary>
        RenderBufferCapacity = 14,

        /// <summary>Render stream configuration after initialization. <c>Frames</c> = latency in milliseconds reported by the player, <c>Value</c> = 1 when the IAudioClient3 low-latency path is active.</summary>
        RenderConfiguration = 15,
    }

    /// <summary>
    /// One fixed-size telemetry record (56 bytes). Unused integer fields are −1 where −1 cannot be a valid value, otherwise zero.
    /// </summary>
    /// <param name="Ticks"><see cref="Stopwatch.GetTimestamp"/> at the event, in units of 1/<see cref="Stopwatch.Frequency"/> seconds; on Windows this is QueryPerformanceCounter.</param>
    /// <param name="Sequence">Global reservation order, used to order events with equal timestamps.</param>
    /// <param name="Position">Event-specific 64-bit value: device position in frames, or derived buffer capacity.</param>
    /// <param name="Qpc">Original WASAPI packet QPC in 100 ns units, unchanged, or −1.</param>
    /// <param name="Event">Event kind.</param>
    /// <param name="Frames">Event-specific frame count.</param>
    /// <param name="Value">Event-specific value.</param>
    /// <param name="OccupancyBefore">FIFO occupancy in frames before the operation, or −1.</param>
    /// <param name="OccupancyAfter">FIFO occupancy in frames after the operation, or −1.</param>
    /// <param name="Flags">Event-specific flags.</param>
    public readonly record struct AudioRouteTelemetryRecord(long Ticks, long Sequence, long Position, long Qpc, AudioRouteTelemetryEvent Event, int Frames, int Value, int OccupancyBefore, int OccupancyAfter, int Flags);

    /// <summary>Exported telemetry with its completeness and timebase.</summary>
    /// <param name="Records">Published events ordered by timestamp, then reservation order. Equal timestamps imply no causal order.</param>
    /// <param name="Capacity">Configured record capacity.</param>
    /// <param name="DroppedRecords">Events rejected because the buffer was exhausted; nonzero means later events are missing.</param>
    /// <param name="Frequency">Ticks per second of <see cref="AudioRouteTelemetryRecord.Ticks"/>.</param>
    /// <param name="OriginTicks">Ticks when the recorder was created, the origin for relative times in reports.</param>
    public sealed record AudioRouteTelemetrySnapshot(IReadOnlyList<AudioRouteTelemetryRecord> Records, int Capacity, long DroppedRecords, long Frequency, long OriginTicks)
    {
        /// <summary>
        /// Gets the number of reserved slots whose record was never published, which happens only when a writer was still running
        /// (or was terminated) during export. Such slots are excluded from <see cref="Records"/>.
        /// </summary>
        public long UnpublishedRecords { get; init; }

        /// <summary>Gets the number of events that could not be recorded because recording itself failed (for example a failing test clock).</summary>
        public long FailedRecords { get; init; }

        /// <summary>Gets whether every recorded event was kept and published and no recording failed.</summary>
        public bool IsComplete => DroppedRecords == 0 && UnpublishedRecords == 0 && FailedRecords == 0;
    }

    /// <summary>
    /// Opt-in, bounded, lock-free diagnostic recorder for one routing session.
    /// </summary>
    /// <remarks>
    /// <para>
    /// All records are preallocated at construction. <see cref="Record"/> reserves a unique slot with one interlocked increment,
    /// writes a value-type record into it, and then publishes the slot with a release store of its commit flag: no allocation, lock,
    /// wait, I/O, or formatting. Concurrent writers never share a slot. When the buffer is full, the record is rejected and counted;
    /// the first <see cref="Capacity"/> reservations are kept.
    /// </para>
    /// <para>
    /// Timebase: every record carries <see cref="Stopwatch.GetTimestamp"/>, a monotonic system-wide counter shared by all threads
    /// (QueryPerformanceCounter counts on Windows). WASAPI packet QPC values are stored unchanged in their own 100 ns unit; analysis
    /// converts exactly between the two. Reservation order is not chronological across threads; export sorts by timestamp.
    /// </para>
    /// <para>
    /// <see cref="Export"/> copies only published records, with an acquire read of each commit flag, so a partially written record is
    /// never exported. Call it after every writer has stopped (see <see cref="AudioRouteSession.ExportTelemetry"/>); otherwise events
    /// still being written are reported as unpublished. Routing code records only when an instance was supplied, so the disabled
    /// path is a null check.
    /// </para>
    /// </remarks>
    public sealed class AudioRouteTelemetry
    {
        /// <summary>Default capacity: about 160 s of a 10 ms route at roughly 800 events per second, 7 MiB of 56-byte records plus 0.5 MiB of commit flags.</summary>
        public const int DefaultCapacity = 131072;

        /// <summary>Ticks per second assumed for an injected test clock, matching the common 10 MHz Windows Stopwatch frequency.</summary>
        public const long TestFrequency = 10_000_000;

        /// <summary>Flag on a render record whose capacity or padding is derived from NAudio request sizes rather than read from the audio client.</summary>
        public const int DerivedFlag = 1;

        /// <summary>Flag on a render record whose derived capacity or padding is unavailable because the derivation assumptions did not hold.</summary>
        public const int DerivationUnavailableFlag = 2;

        /// <summary>Flag on the render record of the initial full-buffer fill before the client started; it has no observed padding.</summary>
        public const int InitialFillFlag = 4;

        private readonly AudioRouteTelemetryRecord[] _records;
        private readonly int[] _committed;
        private readonly Func<long>? _clock;
        private long _reserved;
        private long _failed;

        /// <summary>Preallocates the record buffer and its commit flags, timestamped with <see cref="Stopwatch.GetTimestamp"/>.</summary>
        /// <param name="capacity">Maximum records kept.</param>
        public AudioRouteTelemetry(int capacity = DefaultCapacity) : this(capacity, null) { }

        /// <summary>Test infrastructure only: preallocates the buffers and timestamps records with an injected clock.</summary>
        /// <param name="capacity">Maximum records kept.</param>
        /// <param name="clock">Test clock in ticks of <see cref="TestFrequency"/>, or null for <see cref="Stopwatch.GetTimestamp"/>.</param>
        internal AudioRouteTelemetry(int capacity, Func<long>? clock)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
            _records = new AudioRouteTelemetryRecord[capacity];
            _committed = new int[capacity];
            _clock = clock;
            OriginTicks = clock is null ? Stopwatch.GetTimestamp() : SafeOrigin(clock);
        }

        /// <summary>Gets the configured capacity.</summary>
        public int Capacity => _records.Length;

        /// <summary>Gets the creation time in ticks.</summary>
        public long OriginTicks { get; }

        /// <summary>Gets the number of records rejected so far because the buffer was full.</summary>
        public long DroppedRecords => Math.Max(0, Interlocked.Read(ref _reserved) - _records.Length);

        /// <summary>
        /// Records one event without allocating, locking, blocking, or throwing. A failure of the recording itself is counted in
        /// <see cref="AudioRouteTelemetrySnapshot.FailedRecords"/> instead of propagating, so diagnostics can never interrupt routing,
        /// state transitions, shutdown, or callback gate release.
        /// </summary>
        /// <param name="kind">Event kind.</param>
        /// <param name="frames">Event-specific frame count.</param>
        /// <param name="value">Event-specific value.</param>
        /// <param name="occupancyBefore">FIFO occupancy before, or −1.</param>
        /// <param name="occupancyAfter">FIFO occupancy after, or −1.</param>
        /// <param name="flags">Event-specific flags.</param>
        /// <param name="position">Event-specific 64-bit value, or −1.</param>
        /// <param name="qpc">Original WASAPI QPC in 100 ns units, or −1.</param>
        public void Record(AudioRouteTelemetryEvent kind, int frames = 0, int value = 0, int occupancyBefore = -1, int occupancyAfter = -1, int flags = 0, long position = -1, long qpc = -1)
        {
            try
            {
                long ticks = _clock is null ? Stopwatch.GetTimestamp() : _clock();
                long slot = Reserve();
                if (slot < 0) return;
                Publish(slot, new(ticks, slot, position, qpc, kind, frames, value, occupancyBefore, occupancyAfter, flags));
            }
            catch (Exception)
            {
                // Only an injected test clock can throw here; the event is lost and reported, routing continues.
                Interlocked.Increment(ref _failed);
            }
        }

        /// <summary>Copies the published events in time order. Call only after all recording threads have stopped.</summary>
        /// <returns>The snapshot with dropped and unpublished counts.</returns>
        public AudioRouteTelemetrySnapshot Export()
        {
            long reserved = Interlocked.Read(ref _reserved);
            int count = (int)Math.Min(reserved, _records.Length);
            var records = new List<AudioRouteTelemetryRecord>(count);
            for (int slot = 0; slot < count; slot++)
            {
                // The acquire read pairs with the writer's release store, so a committed slot is fully written.
                if (Volatile.Read(ref _committed[slot]) == 1) records.Add(_records[slot]);
            }
            // Equal timestamps keep reservation order only to make the export deterministic; they carry no causal meaning.
            records.Sort(static (a, b) => a.Ticks != b.Ticks ? a.Ticks.CompareTo(b.Ticks) : a.Sequence.CompareTo(b.Sequence));
            return new(records, _records.Length, Math.Max(0, reserved - _records.Length), _clock is null ? Stopwatch.Frequency : TestFrequency, OriginTicks)
            {
                UnpublishedRecords = count - records.Count,
                FailedRecords = Interlocked.Read(ref _failed),
            };
        }

        /// <summary>Reserves a unique slot, or returns −1 and counts the drop when the buffer is full.</summary>
        /// <returns>The slot index, or −1.</returns>
        internal long Reserve()
        {
            long slot = Interlocked.Increment(ref _reserved) - 1;
            return slot < _records.Length ? slot : -1;
        }

        /// <summary>Writes a record into a reserved slot and publishes it with a release store of the commit flag.</summary>
        /// <param name="slot">A slot returned by <see cref="Reserve"/>.</param>
        /// <param name="record">The complete record.</param>
        internal void Publish(long slot, AudioRouteTelemetryRecord record)
        {
            _records[slot] = record;
            Volatile.Write(ref _committed[slot], 1);
        }

        /// <summary>Reads a test clock for the origin, counting a failure and using zero instead of throwing from the constructor.</summary>
        /// <param name="clock">The injected test clock.</param>
        /// <returns>The origin ticks.</returns>
        private long SafeOrigin(Func<long> clock)
        {
            try
            {
                return clock();
            }
            catch (Exception)
            {
                Interlocked.Increment(ref _failed);
                return 0;
            }
        }
    }
}
