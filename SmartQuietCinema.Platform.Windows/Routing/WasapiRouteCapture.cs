using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.Routing;

namespace SmartQuietCinema.Platform.Windows.Routing
{
    /// <summary>
    /// Shared-mode, event-driven WASAPI loopback capture of one render endpoint for a routing session.
    /// </summary>
    /// <remarks>
    /// The instance owns the <see cref="MMDevice"/> and the NAudio recorder. Packets are forwarded on the NAudio capture thread
    /// directly over the WASAPI buffer for nonsilent packets. NAudio can allocate its reusable silence buffer on demand. A recorder failure, including device invalidation, is
    /// forwarded once to the failure handler unless a stop was already requested. Stopping closes a <see cref="CallbackGate"/>
    /// first, so no packet is forwarded after <see cref="StopAsync"/> completes.
    /// </remarks>
    public sealed class WasapiRouteCapture : IAudioRouteCapture
    {
        // WASAPI shared buffer length requested from the engine. Delivery is event driven per engine period (10 ms on the lab
        // endpoints), so this bounds how much audio can wait inside WASAPI if the capture thread is delayed; it is not added latency.
        private const int CaptureBufferMilliseconds = 100;

        private readonly MMDevice _device;
        private readonly WasapiRecorder _recorder;
        private readonly CallbackGate _gate = new();
        private readonly AudioRouteTelemetry? _telemetry;
        private readonly Lock _stopLock = new();
        private AudioCaptureCallback? _onSamples;
        private Action<Exception>? _onFailure;
        private Task? _stopTask;
        private int _started;
        private int _stopRequested;
        private int _disposed;

        /// <summary>Builds, but does not start, a loopback recorder for an already verified render endpoint.</summary>
        /// <param name="device">The render endpoint to capture; ownership transfers to this instance.</param>
        /// <param name="telemetry">Opt-in recorder for packet arrival, frames, device position, QPC and flags, or null.</param>
        internal WasapiRouteCapture(MMDevice device, AudioRouteTelemetry? telemetry = null)
        {
            _device = device ?? throw new ArgumentNullException(nameof(device));
            _telemetry = telemetry;
            _recorder = new WasapiRecorderBuilder().WithDevice(device).WithLoopbackCapture().WithSharedMode().WithEventSync().WithBufferLength(CaptureBufferMilliseconds).Build();
            try { Format = WasapiStreamFormat.ToRouteFormat(_recorder.WaveFormat); }
            catch { _recorder.Dispose(); throw; }
        }

        /// <inheritdoc />
        public AudioStreamFormat Format { get; }

        /// <inheritdoc />
        public void Start(AudioCaptureCallback onSamples, Action<Exception> onFailure)
        {
            ArgumentNullException.ThrowIfNull(onSamples);
            ArgumentNullException.ThrowIfNull(onFailure);
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
            if (Volatile.Read(ref _stopRequested) != 0) throw new InvalidOperationException("The capture stream has already been stopped.");
            if (Interlocked.Exchange(ref _started, 1) == 1) throw new InvalidOperationException("The capture stream has already been started.");

            _onSamples = onSamples;
            _onFailure = onFailure;
            _recorder.DataAvailable += OnDataAvailable;
            _recorder.RecordingStopped += OnRecordingStopped;
            _gate.Open();
            try
            {
                _recorder.StartRecording();
            }
            catch
            {
                Interlocked.Exchange(ref _stopRequested, 1);
                _recorder.DataAvailable -= OnDataAvailable;
                _recorder.RecordingStopped -= OnRecordingStopped;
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

        /// <summary>Stops forwarding and capture, then releases the recorder and the device.</summary>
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
            _recorder.DataAvailable -= OnDataAvailable;
            _recorder.RecordingStopped -= OnRecordingStopped;
            await _recorder.DisposeAsync().ConfigureAwait(false);
        }

        /// <summary>Forwards one WASAPI packet as float samples with its discontinuity and silence flags.</summary>
        /// <param name="buffer">The packet bytes, valid only during this call.</param>
        /// <param name="flags">WASAPI buffer flags.</param>
        /// <param name="devicePosition">Device position in frames; unused by routing.</param>
        /// <param name="qpcPosition">Capture time in 100 ns units; unused by routing.</param>
        private void OnDataAvailable(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
        {
            if (!_gate.TryEnter()) return;
            try
            {
                if (buffer.Length % Format.BlockAlign != 0) throw new InvalidDataException("WASAPI returned an incomplete capture frame.");
                var routeFlags = AudioCaptureFlags.None;
                if ((flags & AudioClientBufferFlags.DataDiscontinuity) != 0) routeFlags |= AudioCaptureFlags.Discontinuity;
                if ((flags & AudioClientBufferFlags.Silent) != 0) routeFlags |= AudioCaptureFlags.Silent;
                if ((flags & AudioClientBufferFlags.TimestampError) != 0) routeFlags |= AudioCaptureFlags.TimestampError;
                // Arrival time, frames, the original device position and the original WASAPI QPC (100 ns units) of this packet.
                _telemetry?.Record(AudioRouteTelemetryEvent.CaptureEnter, buffer.Length / Format.BlockAlign, flags: (int)routeFlags, position: devicePosition, qpc: qpcPosition);
                _onSamples!(MemoryMarshal.Cast<byte, float>(buffer), routeFlags);
            }
            finally
            {
                _telemetry?.Record(AudioRouteTelemetryEvent.CaptureExit, buffer.Length / Format.BlockAlign);
                _gate.Exit();
            }
        }

        /// <summary>Reports a capture failure that was not caused by a requested stop.</summary>
        /// <param name="sender">The recorder.</param>
        /// <param name="args">The stop reason.</param>
        private void OnRecordingStopped(object? sender, StoppedEventArgs args)
        {
            if (!_gate.TryEnter()) return;
            try
            {
                if (Volatile.Read(ref _stopRequested) == 0)
                    _onFailure?.Invoke(args.Exception ?? new InvalidOperationException("WASAPI capture ended unexpectedly."));
            }
            finally { _gate.Exit(); }
        }
    }
}
