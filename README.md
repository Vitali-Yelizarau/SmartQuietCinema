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
- **Capture flags:** NAudio 3.3.0 exposes WASAPI discontinuity, silent and timestamp-error flags. The route counts them separately and processes silent packets as zeros. It does not infer device-position or QPC continuity from flags.
- **Isolation:** each session has its own FIFO and DSP state. The DSP runs adaptive dynamics and its limiter, then the original-frame-guided transient controller. The 12 ms lookahead is retained live. Shutdown discards pending FIFO frames and the DSP tail.
- **Callback cost:** producer and consumer publish their own SPSC indices through atomic operations. Occupancy is a bounded snapshot for observers. Session scratch storage is allocated at startup. The DSP can allocate its format state on the first packet, and NAudio can allocate or grow a reusable buffer for silent packets.

The earlier 80–90 ms estimate combines 12 ms of DSP lookahead, the nominal 30 ms FIFO target, a 40 ms playback buffer request, and period scheduling. The engine's actual queue depth, FIFO occupancy and schedule determine the route delay. End-to-end latency has not yet been measured.

### Clock drift

Capture and playback can use independent clocks at the same nominal rate. At a relative error of 100 ppm, playback faster than capture consumes the nominal 30 ms prefill in about 300 s. Capture faster than playback consumes the 90 ms free space in about 900 s. These estimates assume the initial occupancy equals the target and the relative rate stays constant. Actual behavior depends on occupancy, packet size, scheduling, and underflow re-priming or overflow drops. The bounded FIFO has no drift compensation or adaptive resampling.

### Lifecycle and failures

- `StartAsync` validates formats, creates the FIFO, and starts playback with priming silence before capture. Any endpoint whose start was attempted is stopped on an initialization failure or cancellation. A canceled start completes `Completion` as canceled.
- `StopAsync` is idempotent. It closes each endpoint's forwarding gate, capture first, drains in-flight callbacks and awaits the native stream release. A late library notification can reach its internal handler but cannot forward PCM or a failure into the session after stop.
- A stream failure, including device invalidation, or a processor exception in a callback stops accepting audio immediately. Both streams are then stopped on a thread-pool thread, the state becomes `Faulted`, and `Completion` carries the exception. Endpoint stop and dispose errors are collected and rethrown.
- Lifecycle methods called from inside a callback are rejected, because stopping waits for those callbacks.
- `DisposeAsync` stops if needed and disposes both streams.
- Endpoint selection requires positive hardware ancestry on both sides. The laboratory accepts only an HDA codec as playback. The general policy recognizes HDA, USB and Bluetooth hardware IDs. Missing optional IDs above the immediate PnP parent can be crossed to find a positive match, while failed property reads and unresolved identities are rejected.

### Validation status

- **Confirmed by automated tests** (no devices): FIFO ordering, channel integrity, wraparound, bounds, concurrent producer/consumer, priming, underflow, overflow, capture flags, simulated independent clocks, start failures, cancellation, device-loss simulation, processor faults, disposal, repeated sessions without stale audio, format and endpoint rejection. Also routed output identical to the existing DSP order applied offline.
- **First guest run (December 9, 2026, BusyVcpu active): FAIL.** Frame counts were within tolerance and the HDA mix carried the DSP-processed stimulus, but six steady-window underflows inserted silence and three capture discontinuities were flagged. See [the route validation result](SmartQuietCinema.Driver.VirtualAudio/HYPER-V-VALIDATION.md#route-validation-result-december-9-2026). A deterministic shared-mode model (`SharedModeRouteModelTests`) documents the FIFO margin under regular scheduling: prefill minus one period remains after each read. The model does not establish the cause of the guest underflows.
- **Not yet validated:** real device removal, long-run drift, latency, and audible quality.
- MAUI integration and selection of the playback endpoint in the UI are not implemented.
