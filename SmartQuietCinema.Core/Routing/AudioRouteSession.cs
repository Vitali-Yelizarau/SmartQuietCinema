using System.Runtime.ExceptionServices;
using SmartQuietCinema.Core.Interfaces;

namespace SmartQuietCinema.Core.Routing
{
    /// <summary>
    /// One explicitly configured processing route: capture packets are processed by the supplied DSP processor on the capture
    /// thread, buffered in a bounded FIFO, and copied into playback buffers on the playback thread.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ownership: the session owns the capture stream, the playback stream, and the FIFO it creates at start. Disposing the
    /// session stops and disposes both streams. The processor must be a fresh instance for this session, because it keeps
    /// continuous signal state. A session can be started once; repeated routing uses a new session, so no buffered audio or
    /// DSP state carries over.
    /// </para>
    /// <para>
    /// Threading: the capture callback only processes, writes to the FIFO, and updates counters; the playback callback only
    /// reads from the FIFO and updates counters. Neither takes the lifecycle lock, logs, or waits, so stopping cannot deadlock
    /// against a running callback. Calling <see cref="StartAsync"/>, <see cref="StopAsync"/>, or <see cref="DisposeAsync"/>
    /// from inside a callback is rejected, because the stop path waits for those callbacks to end.
    /// </para>
    /// <para>
    /// Buffering: playback submits silence until the FIFO holds <see cref="AudioRouteBufferOptions.PrefillFrames"/>. If a
    /// playback buffer runs out of processed audio, the remainder is silence, the underflow is counted, and priming restarts.
    /// When the FIFO is full, newly processed frames are dropped and counted; buffered audio is never overwritten.
    /// </para>
    /// <para>
    /// Clock drift: capture and playback endpoints can run on independent clocks with equal nominal rates. No drift
    /// compensation or resampling is performed. A faster capture clock raises occupancy until periodic overflow drops occur;
    /// a faster playback clock lowers it until periodic underflows and re-priming occur. Both are counted so long runs can
    /// measure the drift; the FIFO bounds latency and memory but is not a drift correction.
    /// </para>
    /// <para>
    /// Failures: a failure reported by either endpoint, or thrown by the processor in a callback, stops further routing,
    /// stops both endpoints on a thread-pool thread, sets <see cref="State"/> to <see cref="AudioRouteState.Faulted"/>, and
    /// completes <see cref="Completion"/> with the exception.
    /// </para>
    /// </remarks>
    public sealed class AudioRouteSession : IAsyncDisposable
    {
        [ThreadStatic] private static bool t_inCallback;

        private readonly IAudioRouteCapture _capture;
        private readonly IAudioRoutePlayback _playback;
        private readonly IAudioProcessor _processor;
        private readonly AudioRouteBufferOptions _options;
        private readonly SemaphoreSlim _lifecycle = new(1, 1);
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private InterleavedFrameFifo? _fifo;
        private float[] _processingBuffer = [];
        private int _channels;
        private int _sampleRate;
        private int _state;
        private int _accepting;
        private Exception? _fault;

        // Owned by the capture thread.
        private bool _inOverflow;
        // Owned by the playback thread.
        private bool _primed;

        private long _capturedFrames;
        private long _processedFrames;
        private long _enqueuedFrames;
        private long _overflowDroppedFrames;
        private long _overflowEvents;
        private long _captureDiscontinuities;
        private long _silentCapturePackets;
        private long _captureTimestampErrors;
        private long _renderedFrames;
        private long _primingSilenceFrames;
        private long _underflowSilenceFrames;
        private long _underflowEvents;
        private int _maximumOccupancyFrames;

        /// <summary>Creates a route over opened, not yet started streams.</summary>
        /// <param name="capture">The capture stream; ownership transfers to the session.</param>
        /// <param name="playback">The playback stream; ownership transfers to the session.</param>
        /// <param name="processor">A fresh processor instance for this session, for example <c>SmartQuietCinemaDspChain</c>.</param>
        /// <param name="options">FIFO sizes, or null for the defaults at the capture sample rate.</param>
        public AudioRouteSession(IAudioRouteCapture capture, IAudioRoutePlayback playback, IAudioProcessor processor, AudioRouteBufferOptions? options = null)
        {
            _capture = capture ?? throw new ArgumentNullException(nameof(capture));
            _playback = playback ?? throw new ArgumentNullException(nameof(playback));
            _processor = processor ?? throw new ArgumentNullException(nameof(processor));
            _options = options ?? AudioRouteBufferOptions.ForSampleRate(capture.Format.SampleRate);
            _options.Validate();
        }

        /// <summary>Gets the current lifecycle state.</summary>
        public AudioRouteState State => (AudioRouteState)Volatile.Read(ref _state);

        /// <summary>Gets the first failure that ended the session, if any.</summary>
        public Exception? Fault => Volatile.Read(ref _fault);

        /// <summary>
        /// Completes when the session has stopped: successfully after a normal stop, as canceled after a canceled start,
        /// and with the failure after a start failure or an endpoint failure.
        /// </summary>
        public Task Completion => _completion.Task;

        /// <summary>Gets the FIFO sizes used by this session.</summary>
        public AudioRouteBufferOptions Options => _options;

        /// <summary>
        /// Validates both stream formats, creates this session's FIFO, and starts playback (which submits silence while priming)
        /// followed by capture. On any failure, already started streams are stopped before the exception propagates.
        /// </summary>
        /// <param name="cancellationToken">Cancels the start between steps; started streams are stopped.</param>
        /// <returns>A task that completes when both streams are running.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the session was already started or is called from a callback.</exception>
        /// <exception cref="NotSupportedException">Thrown when a stream format is not the supported route format.</exception>
        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfInCallback();
            await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (State != AudioRouteState.Created) throw new InvalidOperationException($"A routing session can be started once; its state is {State}.");
                SetState(AudioRouteState.Starting);
                bool playbackStarted = false, captureStarted = false;
                try
                {
                    AudioRouteRequirements.EnsureSupportedFormats(_capture.Format, _playback.Format);
                    cancellationToken.ThrowIfCancellationRequested();
                    _channels = _capture.Format.Channels;
                    _sampleRate = _capture.Format.SampleRate;
                    _fifo = new InterleavedFrameFifo(_options.CapacityFrames, _channels);
                    _processingBuffer = new float[checked(_options.ProcessingChunkFrames * _channels)];
                    Volatile.Write(ref _accepting, 1);
                    playbackStarted = true;
                    _playback.Start(Render, OnEndpointFailure);
                    ThrowIfEndpointFailed();
                    cancellationToken.ThrowIfCancellationRequested();
                    captureStarted = true;
                    _capture.Start(Capture, OnEndpointFailure);
                    ThrowIfEndpointFailed();
                    cancellationToken.ThrowIfCancellationRequested();
                    SetState(AudioRouteState.Running);
                }
                catch (Exception exception)
                {
                    Volatile.Write(ref _accepting, 0);
                    var errors = new List<Exception>();
                    if (captureStarted) await StopEndpointAsync(_capture.StopAsync, errors).ConfigureAwait(false);
                    if (playbackStarted) await StopEndpointAsync(_playback.StopAsync, errors).ConfigureAwait(false);
                    if (exception is OperationCanceledException && errors.Count == 0)
                    {
                        SetState(AudioRouteState.Stopped);
                        _completion.TrySetCanceled(cancellationToken);
                    }
                    else
                    {
                        Exception failure = errors.Count == 0 ? exception : new AggregateException(errors.Prepend(exception));
                        Interlocked.CompareExchange(ref _fault, failure, null);
                        SetState(AudioRouteState.Faulted);
                        _completion.TrySetException(failure);
                    }
                    throw;
                }
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>
        /// Stops capture first, so no new audio enters, then playback, and waits until neither can run a callback.
        /// Calling it again, or after a failure already stopped the session, has no further effect.
        /// </summary>
        /// <returns>A task that completes when both streams are stopped.</returns>
        /// <exception cref="InvalidOperationException">Thrown when called from a callback.</exception>
        /// <exception cref="Exception">Rethrows an exception raised while stopping an endpoint.</exception>
        public Task StopAsync()
        {
            ThrowIfInCallback();
            return StopCoreAsync();
        }

        /// <summary>Returns the current counters.</summary>
        /// <returns>A statistics snapshot.</returns>
        public AudioRouteStatistics GetStatistics()
        {
            InterleavedFrameFifo? fifo = Volatile.Read(ref _fifo);
            return new(State, Interlocked.Read(ref _capturedFrames), Interlocked.Read(ref _processedFrames), Interlocked.Read(ref _enqueuedFrames), Interlocked.Read(ref _overflowDroppedFrames),
                Interlocked.Read(ref _overflowEvents), Interlocked.Read(ref _captureDiscontinuities), Interlocked.Read(ref _silentCapturePackets), Interlocked.Read(ref _captureTimestampErrors), Interlocked.Read(ref _renderedFrames),
                Interlocked.Read(ref _primingSilenceFrames), Interlocked.Read(ref _underflowSilenceFrames), Interlocked.Read(ref _underflowEvents), fifo?.OccupancyFrames ?? 0,
                Volatile.Read(ref _maximumOccupancyFrames), _options.CapacityFrames, _options.PrefillFrames);
        }

        /// <summary>
        /// Stops the session if needed and disposes both streams. Endpoint disposal is attempted even if stopping failed.
        /// </summary>
        /// <returns>A task that completes when all resources are released.</returns>
        public async ValueTask DisposeAsync()
        {
            ThrowIfInCallback();
            var errors = new List<Exception>();
            try
            {
                await StopCoreAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }

            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (State == AudioRouteState.Disposed) return;
                await DisposeEndpointAsync(_capture, errors).ConfigureAwait(false);
                await DisposeEndpointAsync(_playback, errors).ConfigureAwait(false);
                SetState(AudioRouteState.Disposed);
            }
            finally
            {
                _lifecycle.Release();
            }

            if (errors.Count == 1) throw errors[0];
            if (errors.Count > 1) throw new AggregateException(errors);
        }

        /// <summary>
        /// Processes one capture packet in preallocated slices and enqueues the result, counting discontinuities and drops.
        /// Any exception is reported as a session failure instead of escaping into the platform capture thread.
        /// </summary>
        /// <param name="samples">The captured packet.</param>
        /// <param name="flags">Platform packet conditions.</param>
        private void Capture(ReadOnlySpan<float> samples, AudioCaptureFlags flags)
        {
            if (Volatile.Read(ref _accepting) == 0) return;
            t_inCallback = true;
            try
            {
                if (samples.Length % _channels != 0) throw new InvalidDataException("A capture packet did not contain complete frames.");
                if ((flags & AudioCaptureFlags.Discontinuity) != 0) Interlocked.Increment(ref _captureDiscontinuities);
                if ((flags & AudioCaptureFlags.TimestampError) != 0) Interlocked.Increment(ref _captureTimestampErrors);
                bool silent = (flags & AudioCaptureFlags.Silent) != 0;
                if (silent) Interlocked.Increment(ref _silentCapturePackets);
                Interlocked.Add(ref _capturedFrames, samples.Length / _channels);

                InterleavedFrameFifo fifo = _fifo!;
                for (int offset = 0; offset < samples.Length; offset += _processingBuffer.Length)
                {
                    Span<float> block = _processingBuffer.AsSpan(0, Math.Min(_processingBuffer.Length, samples.Length - offset));
                    // WASAPI requires the contents of a silent packet to be ignored; the DSP still advances through it.
                    if (silent) block.Clear();
                    else samples.Slice(offset, block.Length).CopyTo(block);

                    int frames = block.Length / _channels;
                    _processor.Process(block, _channels, _sampleRate);
                    Interlocked.Add(ref _processedFrames, frames);

                    // Drops happen after processing, so the DSP state follows the uninterrupted capture timeline.
                    int accepted = fifo.Write(block);
                    Interlocked.Add(ref _enqueuedFrames, accepted);
                    if (accepted < frames)
                    {
                        Interlocked.Add(ref _overflowDroppedFrames, frames - accepted);
                        if (!_inOverflow) Interlocked.Increment(ref _overflowEvents);
                        _inOverflow = true;
                    }
                    else _inOverflow = false;

                    int occupancy = fifo.OccupancyFrames;
                    if (occupancy > _maximumOccupancyFrames) Volatile.Write(ref _maximumOccupancyFrames, occupancy);
                }
            }
            catch (Exception exception)
            {
                OnEndpointFailure(exception);
            }
            finally
            {
                t_inCallback = false;
            }
        }

        /// <summary>
        /// Fills one playback buffer from the FIFO, submitting silence while priming, after an underflow, after a failure, or after stop.
        /// </summary>
        /// <param name="destination">The playback buffer to fill completely.</param>
        private void Render(Span<float> destination)
        {
            t_inCallback = true;
            try
            {
                InterleavedFrameFifo? fifo = _fifo;
                if (Volatile.Read(ref _accepting) == 0 || fifo is null)
                {
                    destination.Clear();
                    return;
                }

                // Playback buffers hold whole frames; clear any trailing partial frame defensively.
                int usable = destination.Length - destination.Length % _channels;
                destination[usable..].Clear();
                int frames = usable / _channels;
                if (!_primed)
                {
                    if (fifo.OccupancyFrames < _options.PrefillFrames)
                    {
                        destination.Clear();
                        Interlocked.Add(ref _primingSilenceFrames, frames);
                        return;
                    }
                    _primed = true;
                }

                int read = fifo.Read(destination[..usable]);
                Interlocked.Add(ref _renderedFrames, read);
                if (read < frames)
                {
                    destination[(read * _channels)..usable].Clear();
                    Interlocked.Add(ref _underflowSilenceFrames, frames - read);
                    Interlocked.Increment(ref _underflowEvents);
                    // Rebuild the prefill level instead of alternating between single packets and silence.
                    _primed = false;
                }
            }
            catch (Exception exception)
            {
                destination.Clear();
                OnEndpointFailure(exception);
            }
            finally
            {
                t_inCallback = false;
            }
        }

        /// <summary>
        /// Records the first failure, stops accepting audio immediately, and stops the session on a thread-pool thread.
        /// It never waits, because it can run on a platform callback thread that the stop path must join.
        /// </summary>
        /// <param name="exception">The endpoint or processing failure.</param>
        private void OnEndpointFailure(Exception exception)
        {
            Volatile.Write(ref _accepting, 0);
            if (Interlocked.CompareExchange(ref _fault, exception, null) is null) _ = Task.Run(StopAfterFailureAsync);
        }

        /// <summary>Runs the stop path after a failure; stop errors are added to <see cref="Completion"/> rather than lost.</summary>
        /// <returns>A task that completes when the stop attempt ends.</returns>
        private async Task StopAfterFailureAsync()
        {
            try
            {
                await StopCoreAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _completion.TrySetException(exception);
            }
        }

        /// <summary>Stops a running session once, records stop errors, and completes <see cref="Completion"/>.</summary>
        /// <returns>A task that completes when both streams are stopped.</returns>
        private async Task StopCoreAsync()
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                if (State == AudioRouteState.Created)
                {
                    SetState(AudioRouteState.Stopped);
                    _completion.TrySetResult();
                    return;
                }
                if (State != AudioRouteState.Running) return;

                SetState(AudioRouteState.Stopping);
                Volatile.Write(ref _accepting, 0);
                var errors = new List<Exception>();
                await StopEndpointAsync(_capture.StopAsync, errors).ConfigureAwait(false);
                await StopEndpointAsync(_playback.StopAsync, errors).ConfigureAwait(false);

                Exception? fault = Fault;
                if (fault is null && errors.Count == 0)
                {
                    SetState(AudioRouteState.Stopped);
                    _completion.TrySetResult();
                    return;
                }

                SetState(AudioRouteState.Faulted);
                _completion.TrySetException(fault is null ? errors : errors.Prepend(fault));
                if (errors.Count == 1) throw errors[0];
                if (errors.Count > 1) throw new AggregateException(errors);
            }
            finally
            {
                _lifecycle.Release();
            }
        }

        /// <summary>Stops one endpoint and collects its exception so the other endpoint is still stopped.</summary>
        /// <param name="stop">The endpoint's stop operation.</param>
        /// <param name="errors">Collected stop failures.</param>
        /// <returns>A task that completes when the stop attempt ends.</returns>
        private static async Task StopEndpointAsync(Func<Task> stop, List<Exception> errors)
        {
            try
            {
                await stop().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
        }

        /// <summary>Disposes one endpoint and collects its exception so the other endpoint is still disposed.</summary>
        /// <param name="endpoint">The stream to dispose.</param>
        /// <param name="errors">Collected disposal failures.</param>
        /// <returns>A task that completes when the disposal attempt ends.</returns>
        private static async Task DisposeEndpointAsync(IAsyncDisposable endpoint, List<Exception> errors)
        {
            try
            {
                await endpoint.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
        }

        /// <summary>Publishes a new lifecycle state to other threads.</summary>
        /// <param name="state">The new state.</param>
        private void SetState(AudioRouteState state) => Volatile.Write(ref _state, (int)state);

        /// <summary>Stops initialization if a worker reported failure synchronously during its start.</summary>
        private void ThrowIfEndpointFailed()
        {
            if (Fault is Exception failure) ExceptionDispatchInfo.Throw(failure);
        }

        /// <summary>Rejects lifecycle calls from a session callback, which would wait for that same callback to end.</summary>
        /// <exception cref="InvalidOperationException">Thrown on a callback thread.</exception>
        private static void ThrowIfInCallback()
        {
            if (t_inCallback) throw new InvalidOperationException("Routing lifecycle methods cannot be called from an audio callback.");
        }
    }
}
