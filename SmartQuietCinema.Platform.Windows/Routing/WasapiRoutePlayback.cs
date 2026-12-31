using NAudio.CoreAudioApi;
using NAudio.Wave;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Platform.Windows.Routing
{
    /// <summary>
    /// Shared-mode, event-driven WASAPI playback on one explicitly selected render endpoint for a routing session.
    /// </summary>
    /// <remarks>
    /// The instance owns the <see cref="MMDevice"/> and the NAudio player. The player pulls float frames from a provider whose
    /// read callback forwards to the session; after stop or before start the provider returns silence. The provider always
    /// returns the full requested length, because a short read would end NAudio playback. A player failure, including device
    /// invalidation, is forwarded once to the failure handler unless a stop was already requested. It is always an
    /// <see cref="AudioRoutePlaybackException"/>, so the application can tell a lost output from every other failure. Returning a
    /// buffer to NAudio means it was submitted to WASAPI, not that the device presented it.
    /// <para>
    /// The application stream always has the internal route format. In standard shared mode NAudio 3.3.0 initializes the client with
    /// that format and the <c>AUTOCONVERTPCM</c> and <c>SRC_DEFAULT_QUALITY</c> flags, so the Windows audio engine converts the sample
    /// rate and channel count to the endpoint mix format. All frame counts here, including the endpoint buffer size, are route frames.
    /// Low-latency and exclusive modes do not resample and must not be enabled for this stream.
    /// </para>
    /// </remarks>
    public sealed class WasapiRoutePlayback : IAudioRoutePlayback
    {
        // Request four nominal engine periods of buffer space for render scheduling slack. This is a request, not a measured delay.
        private const int PlaybackLatencyMilliseconds = 40;

        private readonly MMDevice _device;
        private readonly WasapiPlayer _player;
        private readonly CallbackGate _gate = new();
        private readonly AudioRouteTelemetry? _telemetry;
        // Render-thread only: endpoint buffer capacity derived from the first forwarded request, or zero before it.
        private int _bufferFrames;
        // Render-thread only after start: set when the derivation of capacity and padding cannot be trusted.
        private bool _derivationUnavailable;
        private readonly Lock _stopLock = new();
        private AudioRenderCallback? _fill;
        private Action<Exception>? _onFailure;
        private Task? _stopTask;
        private int _started;
        private int _stopRequested;
        private int _disposed;

        /// <summary>Builds, but does not start, a player for an already verified render endpoint.</summary>
        /// <param name="device">The playback endpoint; ownership transfers to this instance.</param>
        /// <param name="telemetry">Opt-in recorder for render requests, derived buffer capacity and padding, or null.</param>
        /// <exception cref="AudioRoutePlaybackException">Thrown when Windows cannot create an audio client for the endpoint.</exception>
        internal WasapiRoutePlayback(MMDevice device, AudioRouteTelemetry? telemetry = null)
        {
            _device = device ?? throw new ArgumentNullException(nameof(device));
            _telemetry = telemetry;
            try { _player = new WasapiPlayerBuilder().WithDevice(device).WithSharedMode().WithEventSync().WithLatency(PlaybackLatencyMilliseconds).Build(); }
            catch (Exception exception) { throw new AudioRoutePlaybackException(exception); }
        }

        /// <inheritdoc />
        public AudioStreamFormat Format => AudioStreamFormat.RouteFormat;

        /// <inheritdoc />
        /// <exception cref="AudioRoutePlaybackException">Thrown when the endpoint does not accept or start the stream.</exception>
        public void Start(AudioRenderCallback fill, Action<Exception> onFailure)
        {
            ArgumentNullException.ThrowIfNull(fill);
            ArgumentNullException.ThrowIfNull(onFailure);
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
            if (Volatile.Read(ref _stopRequested) != 0) throw new InvalidOperationException("The playback stream has already been stopped.");
            if (Interlocked.Exchange(ref _started, 1) == 1) throw new InvalidOperationException("The playback stream has already been started.");

            _fill = fill;
            _onFailure = onFailure;
            _player.PlaybackStopped += OnPlaybackStopped;
            _gate.Open();
            try
            {
                _player.Init(new RouteRenderProvider(Fill));
                if (_telemetry is not null)
                {
                    // Recorded before Play starts the render thread, which then owns the derivation state.
                    _derivationUnavailable = _player.LowLatencyActive;
                    _telemetry.Record(AudioRouteTelemetryEvent.RenderConfiguration, _player.LatencyMilliseconds, _player.LowLatencyActive ? 1 : 0);
                }
                _player.Play();
            }
            catch (Exception exception)
            {
                Interlocked.Exchange(ref _stopRequested, 1);
                _player.PlaybackStopped -= OnPlaybackStopped;
                _gate.CloseAsync().GetAwaiter().GetResult();
                throw new AudioRoutePlaybackException(exception);
            }
        }

        /// <inheritdoc />
        public Task StopAsync()
        {
            Interlocked.Exchange(ref _stopRequested, 1);
            lock (_stopLock) return _stopTask ??= StopCoreAsync();
        }

        /// <summary>Stops forwarding and playback, then releases the player and the device.</summary>
        /// <returns>A task that completes when native resources are released.</returns>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            try
            {
                await StopAsync().ConfigureAwait(false);
            }
            finally
            {
                _device.Dispose();
            }
        }

        /// <summary>Closes and drains forwarded callbacks before releasing the native AudioClient.</summary>
        /// <returns>A task that completes after the library's stop and dispose operation.</returns>
        private async Task StopCoreAsync()
        {
            await _gate.CloseAsync().ConfigureAwait(false);
            _player.PlaybackStopped -= OnPlaybackStopped;
            await _player.DisposeAsync().ConfigureAwait(false);
        }

        /// <summary>Fills one render buffer through the session, or with silence when forwarding is closed.</summary>
        /// <param name="buffer">The float samples requested by the player.</param>
        private void Fill(Span<float> buffer)
        {
            if (!_gate.TryEnter())
            {
                buffer.Clear();
                return;
            }
            int frames = buffer.Length / Format.Channels;
            AudioRouteTelemetry? telemetry = _telemetry;
            try
            {
                // Recording never throws, and it sits inside the try so the gate is released even if that guarantee changed.
                if (telemetry is not null) RecordRenderEnter(telemetry, frames);
                _fill!(buffer);
            }
            finally
            {
                telemetry?.Record(AudioRouteTelemetryEvent.RenderExit, frames);
                _gate.Exit();
            }
        }

        /// <summary>
        /// Records one render request with the endpoint buffer capacity and padding derived from NAudio 3.3.0 behavior, or marks them
        /// unavailable when the derivation assumptions do not hold.
        /// </summary>
        /// <param name="telemetry">The enabled recorder.</param>
        /// <param name="frames">Frames requested by the player.</param>
        /// <remarks>
        /// <c>WasapiPlayer</c> does not expose its <c>AudioClient</c>. In NAudio tag v3.3.0, <c>Init</c> never reads the provider and wraps
        /// nothing in standard shared mode; <c>Play</c> from Stopped starts <c>PlayThread</c>, whose first <c>FillBuffer</c> requests
        /// <c>AudioClient.BufferSize</c> frames before <c>Client.Start()</c>; later wakes request <c>BufferSize − CurrentPadding</c> frames; and
        /// <c>WaveProvider32</c> forwards each request in one call. The forwarding gate opens before <c>Init</c>, so the first forwarded request
        /// is the capacity. The derivation is rejected when the low-latency path is active or a later request exceeds the first one.
        /// The initial fill happens before the client starts, so its padding is recorded as unavailable with
        /// <see cref="AudioRouteTelemetry.InitialFillFlag"/> instead of a derived zero.
        /// </remarks>
        private void RecordRenderEnter(AudioRouteTelemetry telemetry, int frames)
        {
            const int Unavailable = -1;
            if (_bufferFrames == 0)
            {
                _bufferFrames = frames;
                int capacityFlags = _derivationUnavailable ? AudioRouteTelemetry.DerivationUnavailableFlag : AudioRouteTelemetry.DerivedFlag;
                telemetry.Record(AudioRouteTelemetryEvent.RenderBufferCapacity, frames, flags: capacityFlags);
                telemetry.Record(AudioRouteTelemetryEvent.RenderEnter, frames, Unavailable, flags: AudioRouteTelemetry.InitialFillFlag | (_derivationUnavailable ? AudioRouteTelemetry.DerivationUnavailableFlag : 0));
                return;
            }
            if (frames > _bufferFrames) _derivationUnavailable = true;

            if (_derivationUnavailable) telemetry.Record(AudioRouteTelemetryEvent.RenderEnter, frames, Unavailable, flags: AudioRouteTelemetry.DerivationUnavailableFlag);
            else telemetry.Record(AudioRouteTelemetryEvent.RenderEnter, frames, _bufferFrames - frames, flags: AudioRouteTelemetry.DerivedFlag, position: _bufferFrames);
        }

        /// <summary>Reports a playback failure that was not caused by a requested stop.</summary>
        /// <param name="sender">The player.</param>
        /// <param name="args">The stop reason.</param>
        private void OnPlaybackStopped(object? sender, StoppedEventArgs args)
        {
            if (!_gate.TryEnter()) return;
            try
            {
                if (Volatile.Read(ref _stopRequested) == 0)
                    _onFailure?.Invoke(new AudioRoutePlaybackException(args.Exception ?? new InvalidOperationException("WASAPI playback ended unexpectedly.")));
            }
            finally { _gate.Exit(); }
        }
    }
}
