# SmartQuietCinema

## User-mode audio routing session

The first end-to-end processing route is an explicitly configured user-mode session:

```
render endpoint of a virtual audio device: SmartQuietCinema, or CABLE Input of VB-CABLE
  -> WASAPI loopback capture (shared, event driven)
  -> existing DSP: AdaptiveDynamicsProcessor, then LookaheadTransientController guided by the original frames
  -> bounded processed-audio FIFO
  -> WASAPI playback on a separately selected render endpoint (shared, event driven)
```

### Components

| Project | Type | Responsibility |
| --- | --- | --- |
| Core | `AudioProcessingController` | Turns the MAUI processing toggle into one new `AudioRouteSession` per activation, moves the Windows default outputs to it, reports state and failures, and undoes both on stop, failure and shutdown. |
| Core | `VirtualEndpointSelector`, `VirtualAudioEndpoint` | Choice of the [virtual audio device](#virtual-audio-devices) and the reasons for rejecting it. |
| Core | `DefaultRenderRouting`, `RoutingRecoveryState` | Takeover, verification, restoration and crash recovery of the Console and Multimedia default outputs. |
| Core | `AudioRouteSession` | Lifecycle, capture callback (process and enqueue), playback callback (dequeue or silence), counters. |
| Core | `InterleavedFrameFifo` | Bounded single-producer/single-consumer ring of interleaved float frames. |
| Core | `SmartQuietCinemaDspChain` | The existing processing order behind `IAudioProcessor`, with a preallocated original-frame copy and smooth intensity transitions. |
| Core | `CorrectionIntensity` | The [correction intensity](#correction-intensity) shared by the slider and the DSP of the running session. |
| Core | `AudioRouteRequirements`, `AudioStreamFormat`, `AudioRouteBufferOptions` | Endpoint pair rule, the supported format, and documented FIFO sizes. |
| Core | `IAudioRouteCapture`, `IAudioRoutePlayback` | Platform stream contracts used by the session and by deterministic test streams. |
| Platform.Windows | `WindowsAudioRouteFactory` | Resolves and validates both endpoints, checks mix formats, and creates the session. |
| Platform.Windows | `WasapiRouteCapture`, `WasapiRoutePlayback` | NAudio WASAPI streams with a callback gate that guarantees no callback after stop. |
| Platform.Windows | `WindowsDefaultRenderEndpoints`, `PolicyConfigClient` | Reads the default outputs through MMDevice and changes them through the undocumented `IPolicyConfig`. |
| Platform.Windows | `WindowsRoutingRecoveryStore` | Atomic recovery file and the ownership lock between application instances. |
| Platform.Windows | `Devices/EndpointIdentity` | PnP hardware ancestry checks and the VB-CABLE driver version, shared by production code and the Probe. |
| Platform.Windows | `Devices/VirtualEndpointReader` | Reads form factor, driver version and mix format of virtual endpoints, and the applications that record from VB-CABLE. |

The DSP runs on the capture thread before the FIFO, as in the existing capture diagnostics. The playback callback only copies from the FIFO. Neither callback allocates, logs, waits, or takes the lifecycle lock.

### Endpoint and format rules

- Both endpoints are addressed by opaque MMDevice ID. Friendly names are never used to identify a device and no endpoint ID is hardcoded.
- The IDs must differ (case-insensitive), and both must be active render endpoints.
- The capture endpoint must belong to a supported [virtual audio device](#virtual-audio-devices); unresolved ancestry is rejected.
- The playback endpoint must have HDA, USB or Bluetooth hardware in its PnP ancestry and no virtual adapter, which prevents a feedback route. The laboratory command additionally requires an HDA codec (`WindowsRoutePlaybackPolicy.RequireHdaCodec`).
- The internal route format is 48 kHz stereo IEEE float32 with front left/right order. The virtual endpoint's shared mix format, the DSP, the FIFO, and the application playback stream all use it; another capture format is rejected, not converted.
- The physical output can have another shared mix format. The application stream is still opened at 48 kHz stereo, and the Windows shared-mode audio engine converts it (`AUTOCONVERTPCM` with `SRC_DEFAULT_QUALITY`, requested by NAudio 3.3.0). The user does not change the device's sample rate. An output that refuses the stream ends the start with `AudioRoutePlaybackException`. On December 29, 2026 the project owner confirmed playback through a 44100 Hz stereo Bluetooth output by listening. Other rates and multichannel outputs have not been verified on real devices yet.
- The laboratory policy `RequireHdaCodec` still requires the output mix format to equal the route format, because its measurements compare recorded output frames with route frames.
- The route itself never changes default roles, volumes, mute states or per-application routing. Only the MAUI processing toggle changes default outputs; see [automatic Windows routing](#automatic-windows-routing).

### Virtual audio devices

Applications play to a virtual device, and the route captures what they play through WASAPI loopback of its render endpoint. Two devices are supported. When both are present, the first one is used:

| Priority | Device | Identification |
| --- | --- | --- |
| 1 | SmartQuietCinema virtual audio driver | Hardware ID `ROOT\SmartQuietCinemaVirtualAudio` |
| 2 | Standard VB-Audio VB-CABLE, endpoint CABLE Input | Hardware ID `VBAudioVACWDM`, render endpoint, form factor `Speakers`, driver version 3.5.2.0 or later |

- The form factor separates CABLE Input from CABLE In 16ch, which has the same hardware ID. The driver version is read from `DEVPKEY_Device_DriverVersion` of the adapter. An older or unreadable version is rejected.
- The choice is made once per activation. A running route never moves to another device: if its device disappears, processing ends and the default outputs are restored.
- Two usable endpoints of the preferred device are rejected as ambiguous. An ambiguous or unusable preferred device does not fall back to the other one, because the user would not notice it.
- No endpoint of either device is offered as a physical output, also when it is not the one in use.
- The virtual endpoint must have the route format (48 kHz stereo). Its driver settings are never changed. The application cannot read the VB-CABLE latency and does not check it.
- CABLE Output is not opened by the application. It is only asked for its audio sessions.

**Protection of other VB-CABLE users.** Everything played to CABLE Input can be recorded from CABLE Output by any application. Before an activation takes the routing ownership, starts a stream or changes a default output, the application looks for active recording sessions on CABLE Output. If there is one, processing stays off and the message names the process. If the check itself fails, processing stays off as well.

Limitations of this protection:

- VB-CABLE cannot be reserved. An application that starts to record from CABLE Output after the activation receives the system sound, and running recordings are not monitored.
- Applications that open the driver through kernel streaming, for example some ASIO software, have no audio session and are not detected.
- Opened but stopped recordings do not count. They can continue after the activation.
- An application that already plays to CABLE Input is not treated as a conflict, because it cannot be told from an application that still uses the endpoint after an earlier activation. Its sound is processed and played on the selected output.
- If CABLE Output is the default recording device, applications that use the default microphone record the system sound. The application does not change recording devices.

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

### Correction intensity

One slider from 0 to 100 percent sets how strongly the DSP boosts quiet audio, attenuates loud audio and suppresses sudden peaks. It does not change any Windows or device volume. The gain is interpolated linearly in decibels between three reference points:

| Parameter | 0% | 50% (default) | 100% |
| --- | --- | --- | --- |
| Maximum quiet boost | 0 dB | 12 dB at -50 dBFS | 15 dB at -45 dBFS |
| Quiet boost ends | - | -30 dBFS | -28 dBFS |
| Attenuation starts | - | -20 dBFS | -24 dBFS |
| Maximum attenuation | 0 dB | 18 dB | 22 dB |
| Maximum transient attenuation | 0 dB | 12 dB | 16 dB |

- **50 percent** is the processing accepted before the slider was connected. `CorrectionIntensityBaselineTests` compares it bit for bit with output recorded from the earlier implementation. The capture diagnostics, the Offline Audio Test Bench and the Probe always use it.
- **0 percent** outputs the input with the 12 ms lookahead delay. The sample peak limiter still holds the 0.95 ceiling. Processing and Windows routing stay active.
- **100 percent** is the strongest prototype setting. The project owner accepted it unchanged by subjective listening on December 29, 2026.
- **Unchanged at every intensity:** detectors, all attack, hold and release times, the lookahead, the limiter, the -70 dBFS noise floor and the 3 dB limit of the supplemental quiet gain. Input levels up to -50 dBFS never receive more steady gain than at 50 percent.
- **Transient detection** uses the frame peak that 50 percent would have produced. The intensity therefore changes only the depth of an attenuation, and moving the slider cannot be mistaken for a sudden sound.
- **Changes during playback:** the slider writes one integer that the audio thread reads once per slice. The chain moves to it linearly at 300 ms for the full range and continues from the value reached so far if the slider moves again. No stream, FIFO, delay or envelope is reset, and the callback neither locks nor allocates.
- **Storage:** the selected value is stored once the slider has rested for about 500 ms, and when the window closes. A missing or invalid value means 50 percent.

Limitations:

- Above 50 percent, background noise between -50 and -28 dBFS becomes louder, because its level cannot be told from a whisper.
- A weak impact after a whisper is only partly detected as a transient and can become louder above 50 percent. Strong impacts become softer.
- At high intensities a whisper is softer than at 50 percent for a moment directly after a strong impact, because the attenuation is deeper.

### Automatic Windows routing

The processing toggle moves the Windows **Console** and **Multimedia** default outputs to the virtual endpoint and returns them afterwards. The Communications role is read for verification and never written; `RoutedRenderRole` has no value for it. Capture endpoints and the per-application volume mixer are not touched. Applications assigned to a fixed output there keep that output and bypass processing. A possible solution is recorded as [a future requirement](APPLICATION-ROUTING-REQUIREMENTS.md) and is not implemented.

- **Activation:** take the routing ownership, start the route, read the original output of each role, store the recovery state, switch both roles, and verify all three roles through MMDevice. The toggle reports processing as active only after that. A failure at any step restores the changed roles and releases the route.
- **Deactivation, route failure and closing the window:** restore each role to its own original output, verify it, then stop the route. A role is restored only while it still names the virtual endpoint. Any other output is treated as the user's choice and kept.
- **Verification:** a successful HRESULT is not trusted. A requested change must become visible within one second, otherwise it counts as failed.
- **Original output missing:** no replacement is guessed. The role stays on the virtual endpoint, the application says so, and the recovery state is kept. The next activation keeps the same original output, also when it uses the other virtual device. Restoration is tried again on the next deactivation, when the application closes, and at the next application start.
- **Crash recovery:** `%LOCALAPPDATA%\SmartQuietCinema\Routing\routing-recovery.json` is written to a temporary file, flushed and renamed before the first role changes. It holds the original output and a pending flag per role, the virtual endpoint and the owning process. The next application start restores pending roles before it offers the toggle. An unusable file is renamed to `routing-recovery.invalid-<time>.json` and reported; no output is changed from it.
- **Several instances:** the open handle of `routing-recovery.lock` is the ownership. A second instance cannot activate processing or run the recovery meanwhile. Windows closes the handle when the process ends, also after a crash. The [single application instance](#single-application-instance) does not replace this lease, because application versions without that rule do not take part in it.
- **Manual fallback:** if Windows rejects the switch, processing stays off and the application names the alternative: select the virtual endpoint in the Windows sound settings, then turn processing on. Roles that already name the virtual endpoint need no change. They are not restored either, and the application says that sound stays silent after processing is turned off.

Limitations:

- `IPolicyConfig` is undocumented. Microsoft documents reading the default endpoints, not setting them, and any Windows update can break the interface. It is isolated in `PolicyConfigClient`. An unknown layout under another interface ID is rejected before any call.
- Closing the window waits at most five seconds for the audio devices. If Windows ends the process earlier, for example at sign-out, the restoration happens at the next application start. No watchdog process exists, so sound is silent until then.
- After a crash, the recovery cannot distinguish a role that the application switched from one that the user moved to the virtual endpoint manually afterwards. It restores both.
- A device that is unplugged or added while processing is active is not monitored.

### Validation status

- **Confirmed by automated tests** (no devices): FIFO ordering, channel integrity, wraparound, bounds, concurrent producer/consumer, priming, underflow, overflow, capture flags, simulated independent clocks, start failures, cancellation, device-loss simulation, processor faults, disposal, repeated sessions without stale audio, format and endpoint rejection. Also routed output identical to the existing DSP order applied offline.
- **First guest run (December 9, 2026, BusyVcpu active): FAIL.** Frame counts were within tolerance and the HDA mix carried the DSP-processed stimulus, but six steady-window underflows inserted silence and three capture discontinuities were flagged. See [the route validation result](SmartQuietCinema.Driver.VirtualAudio/HYPER-V-VALIDATION.md#route-validation-result-december-9-2026). A deterministic shared-mode model (`SharedModeRouteModelTests`) documents the FIFO margin under regular scheduling: prefill minus one period remains after each read. The model does not establish the cause of the guest underflows.
- **First official PASS (December 27, 2026, BusyVcpu active, 3000 ms HDA warm-up).** No underflows, and no capture discontinuities in the steady window. This is one laboratory run under artificial CPU load; it does not establish repeatability, unloaded operation or production readiness. See [the result](SmartQuietCinema.Driver.VirtualAudio/HYPER-V-VALIDATION.md#route-validation-result-december-27-2026).
- **MAUI application manually accepted (December 28, 2026).** The project owner accepted real-time processing in the VMware guest by subjective listening, once with BusyVcpu and once without it. This is not an instrumented transport result: the recorded transport failures without BusyVcpu remain valid and unresolved. See [the acceptance record](SmartQuietCinema.Driver.VirtualAudio/HYPER-V-VALIDATION.md#maui-application-manual-acceptance-december-28-2026).
- **Automatic Windows routing manually accepted (December 28, 2026).** In the VMware guest without BusyVcpu, the application switched and restored the Console and Multimedia outputs, recovered them after a forced termination, and kept a second instance from taking over; Communications stayed unchanged. Different original outputs, a disconnected original output, user changes while processing is active, rejected switches and damaged recovery files are covered only by deterministic tests with simulated outputs. Shutdown duration was not measured. See [the acceptance record](SmartQuietCinema.Driver.VirtualAudio/HYPER-V-VALIDATION.md#automatic-windows-routing-manual-acceptance-december-28-2026).
- **VB-CABLE support manually accepted (December 29, 2026).** The project owner accepted the application with VB-CABLE on the physical computer by subjective listening, including the default output switching, its restoration and the recovery after a forced termination. Device selection, rejections and the check for recording applications are covered by automated tests with simulated devices. See [the acceptance record](#application-acceptance-on-the-physical-host-december-29-2026) and [the transport measurements](#vb-cable-transport-validation).
- **Single application instance manually accepted (December 31, 2026).** On the physical computer with VB-CABLE and MIDDLETON, the project owner accepted repeated starts during active processing, the recovery after a forced termination by a start from another folder, and an immediate restart. See [the acceptance record](#manual-acceptance-on-the-physical-host-december-31-2026).
- **Not yet validated:** device removal under controlled conditions, long-run drift, end-to-end latency, playback above 48 kHz, multichannel playback, and any objective measurement of audio quality or DSP performance in the application.
- **Correction intensity manually accepted (December 29, 2026).** Automated tests cover it with synthetic signals at 48 kHz stereo. The project owner accepted the unchanged DSP parameters for the current prototype in the VMware guest without BusyVcpu, by subjective listening to the test clip and to the short film Sintel. This does not measure audio quality or latency. Intermittent crackling occurred in the guest, also in Windows test sounds with the application closed; its cause is unconfirmed. On the same day the owner also accepted the live adjustment on the physical computer; see [the acceptance record](#application-acceptance-on-the-physical-host-december-29-2026). For the guest, see [the acceptance record](SmartQuietCinema.Driver.VirtualAudio/HYPER-V-VALIDATION.md#correction-intensity-manual-acceptance-december-29-2026).
- **Not implemented:** hot-plug monitoring, automatic reconnection, and background output warm-up.

### VB-CABLE transport validation

All runs took place on December 29, 2026 with the official Pack46 and driver 3.5.2.0. They recorded a known sample sequence through WASAPI loopback of CABLE Input. They did not include the application, its DSP or its playback stream, so they are not measurements of the end-to-end latency. The limit of 100 ms applies to the 95th percentile of the transport delay in a 600-second recording.

| Environment | Setting | Audio integrity | Transport delay | Result |
| --- | --- | --- | --- | --- |
| VMware guest | Default | 4 of 5 native recordings contain inserted silence and skipped audio, without any WASAPI error flag | Not decisive | **FAIL** |
| Physical host | Current and Max Latency 7168 (default) | Exact in all 8 short recordings and in the 600-second recording | Median 128.02 ms, P95 129.29 ms, maximum 143.59 ms | **FAIL**, delay only |
| Physical host | Current Latency 3072, Max Latency 7168 | Exact in all 8 short recordings and in the 600-second recording: no missing, repeated or corrupted audio and no inserted silence | Median 80.07 ms, P95 81.32 ms, maximum 83.41 ms | **PASS** |
| Physical host after a Windows restart | The same, saved with the elevated official Control Panel | Exact in all 8 short recordings | Medians of the recordings 80.35 to 93.81 ms | **PASS**; the 600-second recording was not repeated |

- The VMware failure stays valid. The physical results do not replace it, and the short marker recordings that passed in the guest do not prove continuity.
- 3072 samples is a validated setting of this one computer, not a general requirement or recommendation. Other computers, drivers and loads are untested.
- The setup changed five of the six default roles on the host, which were restored. See [the installer requirements](INSTALLER-REQUIREMENTS.md#default-audio-devices-during-installation).
- The evidence is stored outside the repository: `F:\SQC\vbcable-host-v1-20261229`, `F:\SQC\vbcable-latency-3072-20261229` and `F:\SQC\vbcable-persistence-20261229` for the host, `F:\VM\Shared\sqc-vbcable-v1-20261229` for the guest.

### Application acceptance on the physical host (December 29, 2026)

The project owner accepted the application with VB-CABLE on a physical computer. The acceptance is subjective listening. It contains no measurement of audio quality, transport or latency.

| Item | Value |
| --- | --- |
| Computer | Physical laptop, Windows 11 Pro x64 |
| Application | Deployment package v5, started without administrator rights |
| Virtual device | VB-CABLE Pack46, driver 3.5.2.0, Current Latency 3072, Max Latency 7168 |
| Route format | 48000 Hz stereo float32 |
| Physical output | MIDDLETON, a Bluetooth speaker, 44100 Hz stereo |
| Communications output and all capture roles | Logitech G432 headset and its microphone |
| Artificial load | None (no BusyVcpu) |

**Confirmed by the owner through listening and observation:**

- The application started and detected VB-CABLE.
- Processed audio played in real time through MIDDLETON. Windows converted the 48000 Hz stream to the 44100 Hz output.
- The correction intensity changed live from 0 to 100 percent, without audible interruptions while the slider moved.
- The volume keys of the laptop and the volume buttons of the speaker worked.
- Quiet dialogue and loud scenes were comfortable, both in the test clip and in the horror film Insidious. The owner noticed no problem with audio and video synchronization.
- A forced termination interrupted the playback. After the next application start, the sound returned to MIDDLETON without any action by the owner.

**Recorded by the `Check-Roles.ps1` script of the package:**

- The script reads all six default roles and changes nothing. In three checks for active processing, Console and Multimedia named CABLE Input; Communications and all three capture roles were unchanged.
- In all four checks after the end of processing, all six roles named their original endpoints. The script does not record whether a deactivation, a closed window or a recovery preceded a check; the owner confirmed the restoration for each of these cases.
- The recovery is also visible in the times: the roles still named CABLE Input at 18:37:20, the application was started again at 18:37:57, and all six roles were restored in the check at 18:38:07.
- A fourth check for active processing failed at 18:37:09, because Console and Multimedia still named MIDDLETON. The same check passed 11 seconds later. All six roles were at their original values at that time, which fits a check before the activation, but the evidence does not record the state of the application.
- The recorded shared mix format of MIDDLETON was 44100 Hz with 2 channels.

**Limitations of this acceptance:**

- Playback through the built-in Realtek speakers was skipped by an explicit decision of the owner, because these speakers already had a hardware fault.
- Multichannel playback by the application remains unverified.
- The end-to-end latency of the application has not been measured objectively.
- Signature acceptance of the VB-CABLE driver under Secure Boot was verified in the VMware guest only. Secure Boot was off on the physical host when the driver was installed.
- Compatibility with Memory Integrity remains unverified. It was also off at that time.
- The earlier VMware transport failures remain valid.
- A current latency of 3072 samples is validated for this laptop only.

**Incident during the acceptance:** Windows Media Player had an explicit per-application output assignment to MIDDLETON in Windows, so its playback bypassed the processing. Setting the assignment back to Default resolved it. The application neither detects nor changes such assignments.

The evidence is stored outside the repository in `F:\SQC\sqc-maui-v5-20261229\evidence`.

### Opt-in route telemetry

`AudioRouteTelemetry` (Core) is a diagnostic recorder that is disabled unless a caller supplies it; `VirtualAudioProbe route-run --telemetry` is the only caller. It preallocates fixed 56-byte value records plus one commit flag per record (default 131,072 records: 7 MiB of records and 0.5 MiB of flags). A writer reserves a unique slot with one interlocked increment, writes the record, and publishes it with a release store of the slot's flag; it never allocates, locks, waits, logs or formats on an audio thread. Export copies only published slots (acquire read), so a partially written record is never exported. Recording never throws into routing code. Full-buffer drops, unpublished slots and failed recordings are counted, and any of them marks the snapshot incomplete. Each record has a `Stopwatch.GetTimestamp()` time (QueryPerformanceCounter counts on Windows, shared by all threads) and keeps the original WASAPI packet QPC (100 ns units). Export is sorted by timestamp. Equal timestamps keep reservation order only for determinism and imply no causal order.

| Source | Events |
| --- | --- |
| `WasapiRouteCapture` | Callback entry and exit, packet frames, device position, WASAPI QPC, Discontinuity/Silent/TimestampError flags |
| `AudioRouteSession` capture | DSP slice start and end, FIFO write offered/accepted with occupancy before and after, overflow |
| `AudioRouteSession` render | FIFO read requested/delivered with occupancy before and after, priming silence, primed transition, underflow |
| `WasapiRoutePlayback` | Callback entry and exit, requested frames, endpoint buffer capacity and padding derived from NAudio 3.3.0 behavior |
| `AudioRouteSession` lifecycle | Every state transition |

`AudioRouteSession.ExportTelemetry` returns a snapshot only before start or after a normal stop, a canceled start, a start failure or an endpoint failure has stopped both streams. It holds the lifecycle semaphore while it checks the state and copies the records, and refuses to export while a start, stop or disposal is in progress. Audio callbacks never take that semaphore. Terminal states are published after both endpoint stops returned, and each stop closes its callback gate and waits for callbacks already inside it. If an endpoint stop throws, export reports that a consistent snapshot cannot be obtained. `route-run` exports on every exit path after the route stop. It runs every cleanup step, reports cleanup, export and auxiliary stream failures separately, and rethrows the original route failure.

`WasapiPlayer` does not expose its `AudioClient`. In NAudio 3.3.0, `Init` never reads the provider, the first `PlayThread` fill requests `AudioClient.BufferSize` frames before the client starts, later wakes request `BufferSize - CurrentPadding`, and `WaveProvider32` forwards each request in one call. The capacity is therefore the first request, and padding is capacity minus each later request. Both are flagged as derived. The initial fill has no observed padding. Both values are reported as unavailable when the low-latency path is active or its state was not recorded, the derived flag is missing, or a request exceeds the first one. For truncated telemetry they cover only the retained events. Capture-side WASAPI padding (backlog) is not read.

`AudioRouteTelemetryAnalysis` reconstructs each underflow: request, delivered frames, occupancy before, inserted underflow and re-prime silence, time since the last capture packet and until the next, render interval, last packet position, flags and delivery delay, DSP durations, and flagged packets nearby. Render events are grouped into callbacks by their order on the render thread. Capture times are measured from the FIFO read, and a capture event with the same timestamp as the read is reported as ambiguous. The analysis lists missing essential records per timeline and never presents an incomplete timeline as complete. It reports coincident indicators (capture gap, render gap, slow processing, flagged capture, delayed delivery), not causes. The packet QPC-to-callback delay converts ticks to 100 ns exactly with 128-bit arithmetic. It covers the engine capture timestamp to user-mode callback entry and is not driver scheduling latency. Missing QPC, TimestampError, negative and implausible (> 10 s) values are classified, never clamped.

Host-side measurements (development PC, `MeasuresTelemetryOverheadOnThisMachine`, three runs, delegate-call harness) gave these medians:

- 74–78 ns per recorded event for one writer (single repetitions 67–85 ns);
- 4.1–4.3 ns per disabled call site against a 3.1–3.5 ns empty-loop baseline, so about 1 ns for the null check;
- 138–143 ns per event in wall time with four writers contending on the shared counter (single repetitions 88–162 ns);
- 28–30 ms against 20–21 ms for the simulated 20.75 s route, 38–47% relative overhead. This figure includes allocating and zeroing the 7.5 MiB buffer per run. The simulation does almost no other work, so it overstates the share of a real route.

Real-time audio performance in the VMware guest is unmeasured.

## Single application instance

On Windows, one application process operates per Windows session, regardless of the folder, the file name and the version. A second start shows the window of the running instance and ends without a window or message of its own. The implementation is limited to the Windows application (`SmartQuietCinema.Maui/Platforms/Windows`).

`Program.Main` replaces the entry point generated by WinUI (`DISABLE_XAML_GENERATED_MAIN`). `SingleInstanceGate` decides there, before XAML, the services, the settings, the audio devices and the routing recovery are initialized, so a second process never reaches them. It uses three named objects of Windows, which .NET limits to the current user and session (`NamedWaitHandleOptions`):

| Object | Type | Meaning |
| --- | --- | --- |
| `SmartQuietCinema.SingleInstance.Main` | Mutex | The only authority on who operates. It belongs to the main thread, which ends with the process. |
| `SmartQuietCinema.SingleInstance.Activation` | Event, automatic reset | A request to show the window. Several requests can merge. |
| `SmartQuietCinema.SingleInstance.Accepting` | Event, manual reset | Set while the owner handles requests, reset when it starts to close. |

**The names and meanings are a protocol between versions. Do not change them, and never put a path or a version into them.**

- **Start:** a process waits for the mutex and the accepting event together, without polling. The mutex has priority. With the mutex it operates. With the event it passes its right to set the foreground window, sends a request, and watches the owner for another 0.5 seconds. If the owner ends or starts to close meanwhile, the process waits for the mutex again.
- **Activation:** a pool thread receives the request and only schedules it for the window. A request that arrives before the window exists is kept. A minimized window is restored, a maximized one stays maximized. If Windows refuses the foreground, it highlights the taskbar button.
- **Closing:** the owner resets the accepting event before it releases the audio devices, and releases the mutex after the audio streams, the routing and the recovery file are released. If the release is not confirmed within its time limit, the mutex stays owned until the process ends. Waiting starts then see the free mutex; one operates and the others activate it.
- **Crash:** Windows releases the mutex with the process and reports it as abandoned to the next owner, which operates normally and runs the routing recovery. An accepting signal or a request left behind by the crash is harmless: the free mutex has priority, and an old request only shows the new window once more.
- **Failures:** if another instance does not end within 60 seconds, or Windows refuses the objects, the start shows a message in the interface language and exits with code 2. No failure lets a process operate without the mutex.

### Why not `AppInstance` of the Windows App SDK

The first implementation used `AppInstance` with activation redirection. It was replaced before its acceptance for two reasons, both confirmed by experiments with version 1.8.9 on December 31, 2026:

- **It could end the running application.** The data of a request lives in the memory of the process that sends it. If that process ends before the request is read, the SDK throws on a pool thread of the receiving process, where the application cannot catch it (exit code `0xC0000409`). A receiver suspended for more than 30 seconds ended this way after the regular time limit of the sender, and 58 of 667 senders that were terminated at the critical moment ended the receiver. A longer limit does not solve this. The code is the same in version 2.7.2.
- **It depends on the program path.** Copies in different folders do not find each other.

### Verification

The four kinds of evidence are separate. None of them replaces another.

- **Automated tests:** `SingleInstanceGateTests` uses the real Windows objects, with one thread for each simulated process. It covers the decision, activation, closing, a crash, old signals, refusals and repeated restarts. `MainWindowActivationTests`, `StartupErrorTextTests` and `LocalizationResourceTests` cover requests before the window exists and the messages. No test starts the application.
- **Isolated reliability experiments (December 31, 2026):** a disposable test program with the production gate, in separate processes and without audio. There was no wrong decision in 89 rounds of 12 simultaneous starts (45 of them from two folders with two versions), 39 rounds of starts during the initialization, 30 rounds of starts during the shutdown, 62 rounds in which the owner was terminated during other starts, and 355 consecutive restarts. The owner survived 920 forced terminations of later starts and a suspension of 34 seconds, after which it handled the waiting request.
- **Scripted check of the real application without audio processing (December 31, 2026):** ten simultaneous starts from two folders, normal, minimized and maximized window, foreground, immediate restart, the regular release of the mutex, and the message for a refused start. The preferences and the routing files did not change.
- **Manual acceptance on the physical computer (December 31, 2026):** see the next section.

### Manual acceptance on the physical host (December 31, 2026)

The project owner accepted application package v7 on the physical laptop, with VB-CABLE as the virtual device and MIDDLETON (Bluetooth) as the physical output. The owner confirmed all seven stages of the acceptance procedure, which required a start without administrator rights.

**Confirmed by the owner through observation and listening:**

- No application process existed at the beginning and at the end.
- Repeated starts, also from the second folder, activated the existing window. Window restoration and foreground activation worked.
- Ten simultaneous starts from two folders resulted in exactly one running instance.
- Repeated starts during active processing caused no audible clicks or interruptions.
- After a forced termination of the instance in one folder, a start from the other folder restored the original routing.
- A regular shutdown followed at once by another start worked. The new instance started with processing disabled.

The procedure also asked the owner to check during active processing that the language and the correction intensity stay the same. This belongs to the confirmed stage, but no separate result was recorded.

**Recorded by the `Check-Roles.ps1` script of the package (local time):**

| Time | Result | Meaning |
| --- | --- | --- |
| 01:57:53 | `OK: before` | The six original roles were recorded. |
| 02:02:08, 02:02:35 | `OK: on` | Console and Multimedia named CABLE Input, the other four roles were unchanged. |
| 02:05:31, 02:06:45, 02:07:29 | `OK: off` | All six roles named their original endpoints. |

The script reads the roles and changes nothing. It does not record the state of the application at these times.

The evidence is stored outside the repository in `F:\SQC\sqc-maui-v7-20261231\evidence`. The SHA-256 of the archive `sqc-maui-v7-20261231-win-x64.zip` is `466F812816A1078886D166BB206B5F9256B395F0FBF07091DC5C8A13C1DB06D5`.

### Limitations

- Application packages v5 and v6 do not take part in this protocol. They neither find a newer version nor are found by it. Only the routing ownership keeps two such instances from processing at the same time.
- **Not verified:** a start as administrator beside a normal one, two Windows sessions, and two Windows users. By design, sessions are independent, and a second user in the same session is refused with a message.
- The manual acceptance covers one computer, one Windows user and one session. It is no instrumented measurement of the audio during repeated starts.
- A program of the same user can occupy the names and thereby prevent the start. It cannot make a second instance operate.
- The second process cannot confirm that the window became visible. A suspended owner shows it as soon as it continues.
- The right to set the foreground window is passed to all processes for a moment, because the objects do not name the owner's process.

## Interface language

At startup the application uses the first supported language of this list:

1. the language that the user selected in the application;
2. the Windows interface language (`CultureInfo.CurrentUICulture`), not the regional format;
3. English.

- `LanguageCatalog` resolves a culture through its parents, so es-MX uses Spanish and uk-UA uses Ukrainian. The script is kept: be-BY uses Belarusian Cyrillic, be-Latn-BY uses Belarusian Latin.
- Only a selection in the language menu is stored. Without one, every start follows the Windows interface language. An invalid or unsupported stored code is ignored.
- The selection is stored through MAUI `Preferences`. The unpackaged Windows application keeps it in `%LOCALAPPDATA%\User Name\com.companyname.smartquietcinema.maui\Settings\preferences.dat`; `User Name` is the literal MAUI default for a missing publisher name. Changing the publisher name or `ApplicationId` moves the file, and the stored selection is lost.
- Earlier versions did not store a language, so there is no older preference to migrate.

The localization rules for contributors and coding agents are in [AGENTS.md](AGENTS.md#localization).
