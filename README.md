# SmartQuietCinema

## User-mode audio routing session

The first end-to-end processing route is an explicitly configured user-mode session:

```
SmartQuietCinema virtual render endpoint
  -> WASAPI loopback capture (shared, event driven)
  -> existing DSP: AdaptiveDynamicsProcessor, then LookaheadTransientController guided by the original frames
  -> bounded processed-audio FIFO
  -> WASAPI playback on a separately selected render endpoint (shared, event driven)
```

### Components

| Project | Type | Responsibility |
| --- | --- | --- |
| Core | `AudioRouteSession` | Lifecycle, capture callback (process and enqueue), playback callback (dequeue or silence), counters. |
| Core | `InterleavedFrameFifo` | Bounded single-producer/single-consumer ring of interleaved float frames. |
| Core | `SmartQuietCinemaDspChain` | The existing processing order behind `IAudioProcessor`, with a preallocated original-frame copy. |
| Core | `AudioRouteRequirements`, `AudioStreamFormat`, `AudioRouteBufferOptions` | Endpoint pair rule, the supported format, and documented FIFO sizes. |
| Core | `IAudioRouteCapture`, `IAudioRoutePlayback` | Platform stream contracts used by the session and by deterministic test streams. |
| Platform.Windows | `WindowsAudioRouteFactory` | Resolves and validates both endpoints, checks mix formats, and creates the session. |
| Platform.Windows | `WasapiRouteCapture`, `WasapiRoutePlayback` | NAudio WASAPI streams with a callback gate that guarantees no callback after stop. |
| Platform.Windows | `Devices/EndpointIdentity` | PnP hardware ancestry checks, moved from the Probe so production code and the Probe share them. |

The DSP runs on the capture thread before the FIFO, as in the existing capture diagnostics. The playback callback only copies from the FIFO. Neither callback allocates, logs, waits, or takes the lifecycle lock.

### Endpoint and format rules

- Both endpoints are selected explicitly by opaque MMDevice ID. Friendly names are never used and no endpoint ID is hardcoded.
- The IDs must differ (case-insensitive), and both must be active render endpoints.
- The capture endpoint must have the `ROOT\SmartQuietCinemaVirtualAudio` adapter in its PnP ancestry; unresolved ancestry is rejected.
- The playback endpoint must not resolve to that adapter. Production allows any other render endpoint. The laboratory command additionally requires an HDA codec (`WindowsRoutePlaybackPolicy.RequireHdaCodec`).
- Both shared mix formats must be 48 kHz stereo IEEE float32 with front left/right order. Other formats are rejected, not converted.
- Default roles, volumes, mute states, and system routing are never changed.

### Buffering

Default sizes (`AudioRouteBufferOptions.ForSampleRate`) assume the 10 ms shared engine period observed on both lab endpoints:

| Setting | Default | Reason |
| --- | --- | --- |
| Prefill | 30 ms (1,440 frames) | Three periods absorb one or two late capture packets. It sets the nominal FIFO latency. |
| Capacity | 120 ms (5,760 frames) | Leaves 90 ms above the prefill for bursts and positive clock drift. Memory is fixed at start. |
| Processing chunk | 20 ms (960 frames) | A normal 10 ms packet is processed in one call; longer packets are split without allocation. |
| Capture WASAPI buffer | 100 ms | Bounds audio held by WASAPI if the capture thread is delayed; delivery stays per period. |
| Playback WASAPI buffer | 40 ms | Four periods of render headroom. |

- **Startup:** playback submits silence until the FIFO holds the prefill.
- **Underflow:** the remaining part of the playback buffer is silence, the event and frames are counted, and priming restarts.
- **Overflow:** frames that do not fit are dropped after processing and counted per episode. Buffered audio is never overwritten, so each counter keeps a single writer. The DSP still sees the uninterrupted capture timeline.
- **Capture flags:** WASAPI discontinuities are counted. Silent packets are processed as zeros.
- **Isolation:** every session creates its own FIFO and must use a fresh DSP instance, so no audio or signal state carries over between sessions. A session starts only once.

Expected added latency is about 12 ms DSP lookahead + 30 ms FIFO + up to 40 ms playback buffer + one capture period. This estimate is not measured.

### Clock drift

Capture and playback endpoints can use independent clocks with the same nominal rate. **No drift compensation or resampling is implemented.** A faster capture clock raises FIFO occupancy until periodic overflow drops occur. At 100 ppm the 90 ms headroom fills in about 15 minutes, followed by about one 10 ms drop every 100 s. A faster playback clock lowers occupancy until periodic underflows and re-priming occur at a similar rate. Both effects are counted, and a deterministic test simulates them. The bounded FIFO limits latency and memory but is not a drift solution. Adaptive resampling is deferred until measurements on real endpoints show it is needed.

### Lifecycle and failures

- `StartAsync` validates formats, creates the FIFO, and starts playback (silence while priming) before capture. If a later step fails or is canceled, already started streams are stopped before the exception propagates. A canceled start completes `Completion` as canceled.
- `StopAsync` stops capture first, then playback, and returns only when neither can run a callback. It is idempotent.
- A stream failure, including device invalidation, or a processor exception in a callback stops accepting audio immediately. Both streams are then stopped on a thread-pool thread, the state becomes `Faulted`, and `Completion` carries the exception. Endpoint stop and dispose errors are collected and rethrown.
- Lifecycle methods called from inside a callback are rejected, because stopping waits for those callbacks.
- `DisposeAsync` stops if needed and disposes both streams.

### Validation status

- **Confirmed by automated tests** (no devices): FIFO ordering, channel integrity, wraparound, bounds, concurrent producer/consumer, priming, underflow, overflow, capture flags, simulated independent clocks, start failures, cancellation, device-loss simulation, processor faults, disposal, repeated sessions without stale audio, format and endpoint rejection. Also routed output identical to the existing DSP order applied offline.
- **Not yet validated:** WASAPI behavior of the Windows streams, real device removal, long-run drift, latency, and audible quality. The laboratory entry point is `VirtualAudioProbe route-run`; see [the driver runbook](SmartQuietCinema.Driver.VirtualAudio/HYPER-V-VALIDATION.md#user-mode-route-session-laboratory-entry-point).
- MAUI integration and selection of the playback endpoint in the UI are not implemented.
