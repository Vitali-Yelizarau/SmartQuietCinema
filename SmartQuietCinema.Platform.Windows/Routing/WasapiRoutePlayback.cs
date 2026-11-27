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
    /// invalidation, is forwarded once to the failure handler unless a stop was already requested. Returning a buffer to NAudio
    /// means it was submitted to WASAPI, not that the device presented it.
    /// </remarks>
    public sealed class WasapiRoutePlayback : IAudioRoutePlayback
    {
        // Request four nominal engine periods of buffer space for render scheduling slack. This is a request, not a measured delay.
        private const int PlaybackLatencyMilliseconds = 40;

        private readonly MMDevice _device;
        private readonly WasapiPlayer _player;
        private readonly CallbackGate _gate = new();
        private readonly Lock _stopLock = new();
        private AudioRenderCallback? _fill;
        private Action<Exception>? _onFailure;
        private Task? _stopTask;
        private int _started;
        private int _stopRequested;
        private int _disposed;

        /// <summary>Builds, but does not start, a player for an already verified render endpoint.</summary>
        /// <param name="device">The playback endpoint; ownership transfers to this instance.</param>
        /// <param name="mixFormat">The endpoint's shared mix format, which the route must match exactly.</param>
        internal WasapiRoutePlayback(MMDevice device, AudioStreamFormat mixFormat)
        {
            _device = device ?? throw new ArgumentNullException(nameof(device));
            Format = mixFormat;
            _player = new WasapiPlayerBuilder().WithDevice(device).WithSharedMode().WithEventSync().WithLatency(PlaybackLatencyMilliseconds).Build();
        }

        /// <inheritdoc />
        public AudioStreamFormat Format { get; }

        /// <inheritdoc />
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
                _player.Init(new RenderProvider(this, Format.SampleRate, Format.Channels));
                _player.Play();
            }
            catch
            {
                Interlocked.Exchange(ref _stopRequested, 1);
                _player.PlaybackStopped -= OnPlaybackStopped;
                _gate.CloseAsync().GetAwaiter().GetResult();
                throw;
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
            try
            {
                _fill!(buffer);
            }
            finally
            {
                _gate.Exit();
            }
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
                    _onFailure?.Invoke(args.Exception ?? new InvalidOperationException("WASAPI playback ended unexpectedly."));
            }
            finally { _gate.Exit(); }
        }

        /// <summary>Adapts the player's pull model to the session's render callback in IEEE float frames.</summary>
        /// <param name="owner">The playback stream that forwards reads.</param>
        /// <param name="sampleRate">Frames per second.</param>
        /// <param name="channels">Interleaved channels.</param>
        private sealed class RenderProvider(WasapiRoutePlayback owner, int sampleRate, int channels) : WaveProvider32(sampleRate, channels)
        {
            /// <summary>Fills the complete request; a short read would make NAudio treat the source as ended.</summary>
            /// <param name="buffer">The requested float samples.</param>
            /// <returns>The full requested sample count.</returns>
            public override int Read(Span<float> buffer)
            {
                owner.Fill(buffer);
                return buffer.Length;
            }
        }
    }
}
