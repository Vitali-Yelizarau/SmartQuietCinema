namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// A bounded single-producer, single-consumer ring buffer of interleaved float frames.
    /// It preserves frame order and channel alignment and never grows beyond the capacity fixed at construction.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Concurrency contract: exactly one thread may call <see cref="Write"/> and exactly one other thread may call
    /// <see cref="Read"/> at a time. Neither side blocks or allocates. The producer publishes
    /// samples by advancing a 64-bit write counter after copying them, and the consumer releases space by advancing a
    /// 64-bit read counter, so each side only reads the other side's counter.
    /// </para>
    /// <para>
    /// Overflow policy: frames that do not fit are rejected and the number accepted is returned, so the producer can count
    /// the dropped frames. Already buffered audio is never overwritten, because moving the read position from the producer
    /// would break the single-writer ownership of each counter.
    /// </para>
    /// <para>
    /// Ownership: one instance belongs to one routing session. A new session must create a new instance, so buffered
    /// audio cannot leak between sessions.
    /// </para>
    /// </remarks>
    public sealed class InterleavedFrameFifo
    {
        private readonly float[] _samples;
        private readonly int _channels;
        private long _writtenFrames;
        private long _readFrames;

        /// <summary>Allocates the complete ring once.</summary>
        /// <param name="capacityFrames">Maximum buffered frames.</param>
        /// <param name="channels">Interleaved channels per frame.</param>
        public InterleavedFrameFifo(int capacityFrames, int channels)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacityFrames);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
            _channels = channels;
            CapacityFrames = capacityFrames;
            _samples = new float[checked(capacityFrames * channels)];
        }

        /// <summary>Gets the maximum number of buffered frames.</summary>
        public int CapacityFrames { get; }

        /// <summary>Gets the interleaved channel count.</summary>
        public int Channels => _channels;

        /// <summary>Gets a bounded occupancy snapshot for telemetry; concurrent third-party reads may combine different instants.</summary>
        public int OccupancyFrames => (int)Math.Clamp(Interlocked.Read(ref _writtenFrames) - Interlocked.Read(ref _readFrames), 0, CapacityFrames);

        /// <summary>
        /// Producer only. Copies as many whole frames as fit and rejects the remainder.
        /// </summary>
        /// <param name="samples">Complete interleaved frames to append.</param>
        /// <returns>The number of frames accepted; the caller accounts for any rejected frames.</returns>
        /// <exception cref="ArgumentException">Thrown when the span does not contain complete frames.</exception>
        public int Write(ReadOnlySpan<float> samples)
        {
            if (samples.Length % _channels != 0) throw new ArgumentException("The buffer must contain complete frames.", nameof(samples));
            long written = _writtenFrames;
            int free = CapacityFrames - (int)(written - Interlocked.Read(ref _readFrames));
            int frames = Math.Min(free, samples.Length / _channels);
            if (frames <= 0) return 0;

            CopyIn(samples[..(frames * _channels)], written);
            // Publish only after the samples are in place; the interlocked write is a full fence for the consumer.
            Interlocked.Exchange(ref _writtenFrames, written + frames);
            return frames;
        }

        /// <summary>
        /// Consumer only. Copies up to the requested whole frames in order and leaves the rest of the destination unchanged.
        /// </summary>
        /// <param name="destination">Space for complete interleaved frames.</param>
        /// <returns>The number of frames copied.</returns>
        /// <exception cref="ArgumentException">Thrown when the span does not contain complete frames.</exception>
        public int Read(Span<float> destination)
        {
            if (destination.Length % _channels != 0) throw new ArgumentException("The buffer must contain complete frames.", nameof(destination));
            long read = _readFrames;
            int available = (int)(Interlocked.Read(ref _writtenFrames) - read);
            int frames = Math.Min(available, destination.Length / _channels);
            if (frames <= 0) return 0;

            CopyOut(destination[..(frames * _channels)], read);
            // Release the space only after the samples were copied out.
            Interlocked.Exchange(ref _readFrames, read + frames);
            return frames;
        }

        /// <summary>Copies samples into the ring at the slot for an absolute frame counter, splitting at the wrap point.</summary>
        /// <param name="source">Complete frames that are known to fit.</param>
        /// <param name="startFrame">Absolute frame counter of the first frame.</param>
        private void CopyIn(ReadOnlySpan<float> source, long startFrame)
        {
            int offset = (int)(startFrame % CapacityFrames) * _channels;
            int first = Math.Min(source.Length, _samples.Length - offset);
            source[..first].CopyTo(_samples.AsSpan(offset));
            source[first..].CopyTo(_samples);
        }

        /// <summary>Copies samples out of the ring from the slot for an absolute frame counter, splitting at the wrap point.</summary>
        /// <param name="destination">Space for complete frames that are known to be available.</param>
        /// <param name="startFrame">Absolute frame counter of the first frame.</param>
        private void CopyOut(Span<float> destination, long startFrame)
        {
            int offset = (int)(startFrame % CapacityFrames) * _channels;
            int first = Math.Min(destination.Length, _samples.Length - offset);
            _samples.AsSpan(offset, first).CopyTo(destination);
            _samples.AsSpan(0, destination.Length - first).CopyTo(destination[first..]);
        }
    }
}
