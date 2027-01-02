# SmartQuietCinema

**Installation:** [Installer/README.md](Installer/README.md) describes the Windows installer, its build command and its limits. The version of all programs comes from `Directory.Build.props`.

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
| Core | `AudioProcessingController` | Turns the MAUI processing toggle into one new `AudioRouteSession` per activation, moves the Windows default outputs to it, reports state and failures, and undoes both on stop, failure and shutdown. Suspends and continues processing around a [lost output device](#lost-output-device), [returns the default outputs later](#deferred-restoration) when their device is missing, asks before it continues after a [sleep](#sleep-and-resume), and prepares [closing the application](#closing-the-application). |
| Core | `EndpointWatch`, `OutputReconnection`, `IAudioEndpointMonitor` | A wait for device changes without a time limit, one waiting period of 30 seconds for a lost output, and the signal that audio endpoints or default outputs may have changed. |
| Core | `SleepCycleTracker`, `ISystemPowerMonitor`, `IUserPresence` | Number every [sleep of the computer](#sleep-and-resume), recognize one that was not announced, and tell whether a user can answer a question. |
| Core | `IDiagnosticLog` | Receives the technical reasons of failures, which the user interface does not show. |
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
| Platform.Windows | `Devices/WindowsAudioEndpointMonitor` | Forwards the MMDevice notifications about endpoint states, new and removed endpoints, and default outputs. |
| Platform.Windows | `Power/WindowsPowerMonitor`, `Power/WindowsUserPresence` | Forward the suspend and resume notifications, measure the time in sleep, and observe whether the Windows session is locked. |
| Core | `Diagnostics/LogEvents` | The catalog of all log events with their stable identifiers and severities. |
| Platform.Windows | `Diagnostics/WindowsDiagnosticLog` | Writes the localized application log in `%LOCALAPPDATA%\SmartQuietCinema\Logs`, keeps ten days and at most 20 MiB. A failure to write never reaches a caller. See `LOGGING.md`. |
| Platform.Windows | `Diagnostics/SessionMarker` | Recognizes at the start that the previous session did not end normally. It never authorizes a change of an audio setting. |
| Maui | `ProcessingNotice`, `ProcessingMessages` | Decide which notification belongs to a status and build its localized texts. |
| Maui | `ExitCoordinator`, `ExitPrompt`, `ExitDialog` | Decide whether the application may close, hold the state of the dialog without a window, and show it. |
| Maui | `ResumeCoordinator`, `ResumePrompt`, `ResumeDialog` | Decide when the question after a sleep appears, hold its state without a window, and show it. `AppDialog` contains the appearance that both dialogs share. |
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
- When the virtual device cannot be used, a read-only inspection explains the reason in the log (`AUD-008`), for example a disabled device instead of a missing driver. It has no influence on the selection. The main window then offers the suitable action with one button: enable the device or CABLE Input, install VB-CABLE, or check again. An installation and an activation exclude processing, and the default devices that they move are returned. These functions were only tested with simulations. [VB-CABLE-INTEGRATION.md](VB-CABLE-INTEGRATION.md) describes the inspection, the official package and its installer, [VB-CABLE-LICENSING.md](VB-CABLE-LICENSING.md) the conditions for a distribution.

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

The earlier 80-90 ms estimate combines 12 ms of DSP lookahead, the nominal 30 ms FIFO target, a 40 ms playback buffer request, and period scheduling. The engine's actual queue depth, FIFO occupancy and schedule determine the route delay. End-to-end latency has not yet been measured.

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

The processing toggle moves the Windows **Console** and **Multimedia** default outputs to the virtual endpoint and returns them afterwards. The Communications role is read for verification and never written; `RoutedRenderRole` has no value for it. Capture endpoints are not touched. An application with its own output in the Windows volume mixer bypasses processing, unless the user selects it: see [Applications with their own output](#applications-with-their-own-output).

- **Activation:** take the routing ownership, start the route, read the original output of each role, store the recovery state, switch both roles, and verify all three roles through MMDevice. The toggle reports processing as active only after that. A failure at any step restores the changed roles and releases the route.
- **Deactivation, a failure other than a lost output, and closing the window:** restore each role to its own original output, verify it, then stop the route. A role is restored only while it still names the virtual endpoint. Any other output is treated as the user's choice and kept.
- **Verification:** a successful HRESULT is not trusted. A requested change must become visible within one second, otherwise it counts as failed.
- **Original output missing:** no replacement is guessed. The role stays on the virtual endpoint, the application says so, the recovery state is kept, and the role returns as soon as the device is back: see [Deferred restoration](#deferred-restoration). The next activation keeps the same original output, also when it uses the other virtual device.
- **Crash recovery:** `%LOCALAPPDATA%\SmartQuietCinema\Routing\routing-recovery.json` is written to a temporary file, flushed and renamed before the first role changes. It holds the original output and a pending flag per role, the virtual endpoint and the owning process. The next application start restores pending roles before it offers the toggle. An unusable file is renamed to `routing-recovery.invalid-<time>.json` and reported; no output is changed from it.
- **Several instances:** the open handle of `routing-recovery.lock` is the ownership. A second instance cannot activate processing or run the recovery meanwhile. Windows closes the handle when the process ends, also after a crash. The [single application instance](#single-application-instance) does not replace this lease, because application versions without that rule do not take part in it.
- **Manual fallback:** if Windows rejects the switch, processing stays off and the application names the alternative: select the virtual endpoint in the Windows sound settings, then turn processing on. Roles that already name the virtual endpoint need no change. They are not restored either, and the application says that sound stays silent after processing is turned off.

Limitations:

- `IPolicyConfig` is undocumented. Microsoft documents reading the default endpoints, not setting them, and any Windows update can break the interface. It is isolated in `PolicyConfigClient`. An unknown layout under another interface ID is rejected before any call.
- Closing the window waits at most five seconds for the audio devices, and the end of a Windows session at most three. What is not restored by then follows at the next application start. By decision of the project owner no service, helper process or scheduled task exists, so sound is silent until then.
- After a crash, the recovery cannot distinguish a role that the application switched from one that the user moved to the virtual endpoint manually afterwards. It restores both.
- **Different original outputs of Console and Multimedia may not both return.** On the examined computer both roles changed together, although the application had requested only Console. Other computers were not examined. If Windows behaves that way and the roles had different outputs before, one of them ends with the output of the other one. It can be selected again by hand in the Windows sound settings. By decision of the project owner (January 2, 2027) there is no warning before processing starts and no automatic correction. The result is never reported as a success: after an interrupted session the window asks the user to check the sound output, after a normal end of processing only the log shows it. Only simulations have covered this case. **This limitation belongs in the later documentation for end users.** See `LOGGING.md` (section Roles That Change Together).
- **Windows can select the silent virtual device by itself after processing has ended.** On December 31, 2026 all roles had been returned to the Bluetooth speaker, the application was closed and no recovery state existed. After the speaker was switched off, Console and Multimedia named CABLE Input. When the speaker was connected again, Windows returned both roles to it by itself, still without the application: 10:41:47 MIDDLETON, 10:42:41 CABLE Input, 10:44:15 MIDDLETON. The cause is not established. An undocumented device order of Windows, raised by every assignment, is a possible explanation that has not been verified. The running application points it out with a neutral hint while processing is off and changes nothing. After it was closed, nothing notices the situation. An automatic fallback output is not implemented, because it could change the order of other devices; it needs a decision of the project owner.

### Applications with their own output

Windows can assign an own output to an application, which then bypasses processing. Before processing starts, a dialog lists such applications, and the selected ones temporarily use the Windows default output. They get their own output back when processing ends. Nothing is changed without a confirmation, and applications with the default output see no dialog.

- **Preselection:** only applications whose sound stays on the device where it is heard already. Every other one, above all with signs of a conversation, needs the confirmation of a warning.
- **Other device:** if processing plays on another device than Windows, the dialog explains that all applications with the default output move there.
- **New applications** during processing are combined in one notification in the main window. They are never redirected by themselves.
- **Manual change:** if the user selects another device for a redirected application in Windows, that choice is kept. Selecting Default again cannot be recognized, because the application uses Default already; the original output then returns.
- **Application closed meanwhile:** Windows accepts a change only through a running process. The restoration stays stored without a time limit in `%LOCALAPPDATA%\SmartQuietCinema\Routing\application-recovery.json` and continues when the application runs again. No other application is started. A button in the main window lists what is waiting.
- **After a restart or crash** of SmartQuietCinema the user decides about a stored restoration, because a later choice of the user can look the same as the temporary output.
- **Interface:** the undocumented `IAudioPolicyConfigFactory`, isolated in `AudioPolicyConfigClient`. Before Windows build 21390 the function is not offered, and processing works as before.

[The requirements document](APPLICATION-ROUTING-REQUIREMENTS.md#implemented-behaviour) contains the rules, the decisions and the limitations. On January 2, 2027 the project owner accepted application package v13 with one application (Spotify from the Microsoft Store) on one computer. [That acceptance](APPLICATION-ROUTING-REQUIREMENTS.md#physical-acceptance-january-2-2027) says nothing about other applications; everything else was verified by simulation only.

### Lost output device

When the output of active processing disappears, the application suspends processing and waits. It never continues on another device by itself. The state is part of `AudioProcessingState`:

| State | Meaning | Ends by |
| --- | --- | --- |
| `Running` | A session plays to the selected output. | A lost output leads to `Reconnecting`. Every other failure turns processing off, as before. |
| `Reconnecting` | No session exists. For 30 seconds the application continues by itself when the same output returns. | Reconnection, a selection of the user, turning off, or the end of the period. |
| `Suspended` | No session exists and nothing happens by itself. | A selection of the user or turning off. |

- **Detection:** an error of the playback stream (`AudioRoutePlaybackException`), or an endpoint notification after which the selected output is no longer active. The second case matters because disabling a device in the Windows sound settings does not have to end its streams. Changes of other devices are ignored.
- **Routing while waiting:** Console and Multimedia keep naming the virtual endpoint, which nobody plays. This silence is what prevents sound from other speakers. The ownership and the recovery state are kept, and no default output is written. A role that the user changes meanwhile stays changed.
- **Reconnection:** the output is recognized by its endpoint ID only. A device with the same name and another ID is not used. Every attempt repeats the checks of an activation (hardware identity, format, use of the virtual device) and creates a new session with a new FIFO and new DSP state, so nothing recorded earlier is played. The correction intensity is shared and stays as selected.
- **Attempts:** notifications wake the wait; there is no fast polling. An attempt begins one second after a notification, because one returning device causes several notifications and can be listed before it accepts a stream. A present output that fails is tried again every second. While the output is absent, a check every five seconds covers a lost notification. One last attempt takes place when the period ends. `TimeProvider` timestamps measure the period, so changing the system clock has no effect.
- **Unstable connections:** a loss within five seconds after a reconnection continues the earlier period instead of starting a new one.
- **Selection by the user:** possible at any time. It ends the wait for the old output, also when that output returns at the same moment. Unlike the automatic reconnection, it takes default outputs again that were changed meanwhile, and restores those later.
- **Turning off:** performs the normal restoration. If another device was the default output before, sound returns to it, so the application names that device and asks for a confirmation first. If the original output is the missing device, no other device plays: see *Original output missing* above.
- **Closing the application:** see [below](#closing-the-application). **After a crash** the next start restores the default outputs, or waits for their device; processing does not start by itself.
- **Concurrency:** all transitions hold the lifecycle semaphore of `AudioProcessingController`. Stop, shutdown and a selection cancel the current `OutputReconnection` before they wait for the semaphore, and an attempt checks under the semaphore that its period is still the current one. Notifications arrive on a Windows thread and only signal or schedule.
- **Notification:** a panel above the page content names the device, shows the remaining seconds and offers both actions. The taskbar button is highlighted without activating the window. The texts are built when they are displayed, so they follow a language change.

`ProcessingNotice` selects the content from the status and from the currently listed devices, because a device can return without a new status. The border color comes from the theme resources in `Colors.xaml` and only supports the text:

| Situation | Border |
| --- | --- |
| The output is missing and the countdown runs, or the output is back and processing is about to continue | Orange |
| The period is over and the output is still missing | Red |
| The output returned after the period, or another usable output is selected: the application waits for the user | Purple, the color of the primary buttons |
| Processing could not continue, or a default output could not be returned to an available device | Red |
| Processing is off and a default output waits for its device | Orange |
| Processing continued, or all default outputs were returned | No notification |

- **Processing off:** the device list follows device changes. Nothing starts and no default output changes. A selected device that disappears leaves the selection empty and is selected again when it returns.

Limitations:

- Verified on one computer with one Bluetooth speaker only; see [the acceptance record](#lost-output-device-on-the-physical-host-december-31-2026). All other transitions are covered by tests with simulated devices, notifications and time, and the page was checked in a simulation without audio.
- Windows and other applications can change the default outputs or open a device directly at any time. The application cannot prevent that and does not promise silence.
- If a default output no longer names the virtual endpoint after an automatic reconnection, for example because Windows chose the returned device, the affected sound bypasses processing until the user turns processing off and on.
- Microsoft states that an endpoint ID survives a restart and, for USB, plugging the device in again, but names no such rule for Bluetooth, and says that the ID changes when the driver is reinstalled. With a changed ID the wait ends without a reconnection and the user has to select the device.
- Closing the application or a crash recovery can return sound to another device that was the default output before.
- Loss of the virtual device is not handled as a temporary interruption.

### Deferred restoration

Reconnecting processing and restoring the default outputs are separate operations. The first resumes processing within 30 seconds. The second only returns the normal Windows routing and never starts processing. It begins when processing ends, or an application start finds a recovery state, while an original output is missing.

- **Waiting:** there is no time limit and no polling. The watch sleeps until Windows reports a device change or a changed default output, then tries one second later. The recovery state stays stored during the whole wait, and the ownership lock is held only during an attempt.
- **Ownership:** every attempt reads the stored state and the current outputs. A role is written only while its recovery flag is pending and it still names the virtual endpoint. If the user selected another output in Windows, that role is resolved without a change, and its flag is cleared for good.
- **Partial restoration:** Console and Multimedia are resolved independently. With different original outputs, each returns with its own device, and the notification names only what is still missing. That needs a Windows that changes the roles independently. On the examined computer both change together; then the multimedia role ends with the output of the console role, which is recorded but not corrected. See `LOGGING.md` (section Roles That Change Together).
- **Rejected requests:** a device can be listed before Windows accepts it. A rejected change is repeated every second, at most ten times, and again after the next device change. A device that disappears during the request counts as missing, not as an error.
- **End:** everything restored, a new activation, which takes over the unfinished restoration, or the end of the application.

Limitations:

- Without endpoint notifications, which Windows can refuse, the restoration happens only at the next activation, when the application closes, or at the next start.
- If the original endpoint ID does not exist anymore, for example after its driver was reinstalled, the wait does not end by itself. The user can select another output in Windows or in the dialog before closing.
- While the application is closed, nothing can restore the outputs. The dialog before closing exists for this reason.

### Sleep and resume

Processing never continues by itself after the computer has slept or hibernated. Windows plays without processing, and a dialog asks the user. This rule takes precedence over the automatic reconnection of a [lost output device](#lost-output-device).

| State | Meaning | Ends by |
| --- | --- | --- |
| `SleepSuspended` | A sleep was announced or detected while processing was requested. The route is gone, and the default outputs still name the silent virtual endpoint. | The resume, followed by the check of the output. |
| `WaitingAfterSleep` | The output is not available after the resume. A new period of 30 seconds runs, with the same notification as for a lost output. | The return of the output, a selection of the user, turning off, or the end of the period, which leads to `Suspended`. |
| `AwaitingConfirmation` | The output is available, and the default outputs were given back. Processing is off, and the question is current. There is no time limit. | The answer of the user, a normal start with the switch, or the next sleep. |

What happens after a resume depends on the situation before the sleep:

| Before the sleep | After the resume |
| --- | --- |
| Processing off | Nothing changes, and no question appears. |
| Processing on, output available | The default outputs return, then the question appears. |
| Processing on, output missing | The 30 seconds begin again. When the output returns, also after this period, the default outputs return and the question appears. Meanwhile the user can select another output or turn processing off. |
| Reconnection of a lost output still running | Ended by the sleep, then as in the previous rows. |
| `Suspended` after an earlier waiting period | Unchanged: only a selection of the user continues. |
| [Deferred restoration](#deferred-restoration) | Continues without a time limit and without a question. Processing stays off. |
| Dialog before closing is open | The dialog stays and follows the devices. The question waits, and appears only if the user stays in the application. |

- **Notifications:** `WindowsPowerMonitor` registers a callback with `PowerRegisterSuspendResumeNotification`. It needs no window and no free UI thread, and it separates a resume by a user from an automatic one. The callback only counts and schedules, so it never delays a sleep, and the application cannot prevent one. Display off, a locked session and a minimized window cause none of these notifications.
- **Sleep clock:** Windows does not guarantee an announcement, for example when the battery fails, and allows only about two seconds. The application therefore also compares two Windows clocks, `GetTickCount64` with and `QueryUnbiasedInterruptTime` without the time in sleep. A difference of at least 500 ms since the route was opened is a sleep. The audio threads check it in every callback, without a lock or an allocation.
- **No old audio:** the first notification or the first callback after a sleep, whichever comes first, silences the route for good and releases it. Its FIFO, DSP state and streams are never used again. A confirmed start creates a new route, as every activation does; only the shared correction intensity stays.
- **One decision per sleep:** `SleepCycleTracker` numbers the sleeps. Repeated, missing and late notifications belong to the same number, and an answer is accepted only for the current one. All transitions compare this number under the lifecycle semaphore of `AudioProcessingController`, so their order does not matter and an older operation cannot change a newer state. If no resume is reported within ten seconds while the computer runs, it is assumed.
- **Checking the output:** by endpoint ID, and only an active physical output counts. Two successful checks one second apart are required, because Bluetooth and the audio services need some time after a resume. A failing query counts as unavailable. Notifications wake the wait; there is no fast polling.
- **Default outputs:** the rules of [Automatic Windows routing](#automatic-windows-routing) apply without exception. A role is written only if it still names the virtual endpoint. If Windows or the user has selected another output, it stays. Console and Multimedia are resolved independently, and Communications is never written. While the output is missing, the default outputs stay silent, as for a lost output, because another original output would otherwise play the sound.
- **The question** (`ResumeCoordinator`, `ResumePrompt`, `ResumeDialog`) names the device and follows its availability; without the device it cannot be confirmed. It appears when a user is present: after a resume by a user, an unlock or an activation of the window, and only in an unlocked, active session (`WindowsUserPresence`). The window is not brought to the foreground; the taskbar button is highlighted. The keyboard focus is on the button that changes nothing.
- **Applications with an own output** are restored together with the default outputs. The earlier selection is used again only if nothing relevant changed; otherwise the [selection dialog](#applications-with-their-own-output) follows. It also appears if the Windows default output was changed meanwhile.
- **Resume audio processing** repeats every check of a normal activation, including the search for applications that record from VB-CABLE. A temporary error is retried, at most three attempts one second apart. After a failure the dialog stays open with an explanation, the default outputs are the original ones, and the user can try again. While a start is running, the dialog accepts no other decision.
- **Keep processing disabled**, Escape and every other dismissal keep processing off, and this sleep is not asked about again. There is no option to remember the choice. The switch on the main page works as usual afterwards.
- **After a crash** or a normal restart no question appears and processing stays off. Only the default outputs are recovered, as before.

Limitations:

- Verified with five short sleeps (S3) on one computer only; see [the acceptance record](#sleep-and-resume-on-the-physical-host-december-31-2026), which also lists what was not tested. All other transitions are covered by tests with simulated notifications, clocks and devices.
- Microsoft does not document what happens to open WASAPI streams during a sleep. If Windows announces nothing, the audio that was already handed to Windows, at most one endpoint buffer, cannot be withdrawn.
- Modern Standby (S0 Low Power Idle) could not be tested; the computer of the project owner does not support it.
- Windows sends the same notifications for sleep and hibernation, so the text always says sleep.
- The dialog covers the page of the application until it is answered. The window can still be moved, minimized and closed, and Windows plays normally.
- If the original output disappears while the question is open, Windows selects the next output by itself; see [Automatic Windows routing](#automatic-windows-routing).

### Closing the application

When the user closes the window, `ExitCoordinator` first returns the outputs of redirected applications and the default outputs. An application that cannot be restored never prevents the exit. If the default outputs were returned, the application closes as before, without a question. If an original output is missing or was rejected, a dialog inside the window explains that Windows would stay silent:

| Decision | Effect |
| --- | --- |
| **Apply and exit** | The user selects a physical output; nothing is preselected and virtual devices are not listed. The output is checked again, assigned to the roles that still wait, and verified. Its selection replaces the original output, so no later start returns to the missing device. The application closes only after a success. After a failure the dialog stays open with an explanation, and the recovery state is kept. |
| **Exit without restoring audio** | Nothing is written. The recovery state stays for the next start. |
| **Cancel**, Escape | Nothing is written. The application continues, including a countdown that is still running. |

While the dialog is open, only a decision of the user closes the application. No device change, restoration or time limit does. Package v9 closed by itself when the original output returned; the project owner rejected this, because it looks like a crash. Now the same dialog changes its content instead, without a second dialog or a countdown (`ExitPromptState`):

| State | Shown when | Buttons |
| --- | --- | --- |
| `Pending` | Default outputs still wait for a device or were rejected. | The three decisions above |
| `Restored` | The restoration finished, and reading the outputs back confirmed that every role names its original output and that this output is active. | **Close application**, **Stay in application** (also Escape) |
| `Changed` | Nothing is left to restore, but this check failed: the user or Windows selected another output, the restored device disappeared again, or the outputs could not be read. The text asks the user to check the output in Windows and claims no success. | The same two buttons |

- **After the restoration** the recovery state and the ownership are gone and processing is off. The check is repeated after every device change, so the dialog can move between `Restored` and `Changed`, but it only reads. Neither the dialog nor the exit writes a role again, so a later selection of the user is kept. **Close application** ends the application normally. **Stay in application** withdraws the exit request; processing stays off until the user turns it on.
- **While the dialog is open** the device list follows the devices. Processing does not start or continue. The countdown keeps running, but makes no attempts.
- **A decision at the moment of the return** keeps its meaning: cancel stays, and exit closes. Only a selected output that is confirmed after the original one was restored is not used; the dialog then asks again.
- **Keyboard:** when the content changes, an open device list is closed and **Stay in application** receives the focus, so a key pressed for the previous content cannot close the application.
- **Active processing** is only ended by a decision, not by the question. If Windows rejects a selected output, processing is turned off and its default outputs wait, because one role may already have changed.
- **The question after a sleep** disappears while the application is asked to close, so two dialogs never overlap. It appears again if the user stays and it is still current.
- **Repeated requests** are ignored while one is being decided. A second application start brings the window with the dialog to the foreground. The application announces its end to later starts only after the decision, so the [single instance protocol](#single-application-instance) is unchanged.
- **End of the Windows session:** Windows asks with `WM_QUERYENDSESSION` and announces with `WM_ENDSESSION` instead of closing the window. The application answers the question at once, shows no dialog, and uses the announcement to restore what is possible within three seconds. An open dialog does not delay it. An unfinished restoration is in the recovery state, as after a crash.
- **Forced termination and crashes** run none of this. They rely only on the recovery state, which is stored before the first change.
- If the dialog cannot be shown, or a device does not respond for five seconds, the application closes and leaves the recovery state.

### Error messages

The interface shows only localized texts. Each `AudioProcessingFailure` has its own text, and an unexpected error has a general one. Exception messages, role names and error codes go to the diagnostic log. The only inserted values are device names, which come from Windows in its own language, and the names of applications that record from VB-CABLE (`AudioRoutingException.Detail`).

The log (`%LOCALAPPDATA%\SmartQuietCinema\Logs\application.log` with daily archives) is written in the selected language with language-neutral event identifiers. It contains state changes, device names, the names of applications that the user selected, and exceptions, no audio, and is never sent anywhere. `LOGGING.md` contains the event catalog, the identification of the version and the build, the meaning of the recovery numbers, the retention and privacy rules, and the limits. `SmartQuietCinema.Tools.AudioTestBench/Check-Log.ps1` checks a log without changing anything.

### Fatal errors and interrupted sessions

An exception that nobody handles ends the application. Before that it is written to the log, processing ends by the normal rules within five seconds, and one message tells whether the outputs are restored. The next start recognizes a session that did not end normally, carries out the same recovery as always, and shows its result: success only if everything is restored, and otherwise what is left. If only one of the two roles of Windows could be restored and the other one keeps another output, it asks the user to check the sound output instead of claiming a success. Without changed outputs there is no notification. Processing never starts by itself. Not every end can be intercepted, for example a process ended from outside; then only the next start can act. If applications still wait for their own output, this notification has a primary button that opens the same list as the button at the bottom of the window; **Close** is the secondary one. The list offers **Try again** only while at least one application can be restored without a decision. Closing the notification never ends the recovery: the lower button stays until nothing waits anymore. `LOGGING.md` (sections Fatal Errors and Interrupted Previous Session) describes the rules and the limits.

### Validation status

- **Confirmed by automated tests** (no devices): FIFO ordering, channel integrity, wraparound, bounds, concurrent producer/consumer, priming, underflow, overflow, capture flags, simulated independent clocks, start failures, cancellation, device-loss simulation, processor faults, disposal, repeated sessions without stale audio, format and endpoint rejection. Also routed output identical to the existing DSP order applied offline.
- **First guest run (December 9, 2026, BusyVcpu active): FAIL.** Frame counts were within tolerance and the HDA mix carried the DSP-processed stimulus, but six steady-window underflows inserted silence and three capture discontinuities were flagged. See [the route validation result](SmartQuietCinema.Driver.VirtualAudio/HYPER-V-VALIDATION.md#route-validation-result-december-9-2026). A deterministic shared-mode model (`SharedModeRouteModelTests`) documents the FIFO margin under regular scheduling: prefill minus one period remains after each read. The model does not establish the cause of the guest underflows.
- **First official PASS (December 27, 2026, BusyVcpu active, 3000 ms HDA warm-up).** No underflows, and no capture discontinuities in the steady window. This is one laboratory run under artificial CPU load; it does not establish repeatability, unloaded operation or production readiness. See [the result](SmartQuietCinema.Driver.VirtualAudio/HYPER-V-VALIDATION.md#route-validation-result-december-27-2026).
- **MAUI application manually accepted (December 28, 2026).** The project owner accepted real-time processing in the VMware guest by subjective listening, once with BusyVcpu and once without it. This is not an instrumented transport result: the recorded transport failures without BusyVcpu remain valid and unresolved. See [the acceptance record](SmartQuietCinema.Driver.VirtualAudio/HYPER-V-VALIDATION.md#maui-application-manual-acceptance-december-28-2026).
- **Automatic Windows routing manually accepted (December 28, 2026).** In the VMware guest without BusyVcpu, the application switched and restored the Console and Multimedia outputs, recovered them after a forced termination, and kept a second instance from taking over; Communications stayed unchanged. Different original outputs, a disconnected original output, user changes while processing is active, rejected switches and damaged recovery files are covered only by deterministic tests with simulated outputs. Shutdown duration was not measured. See [the acceptance record](SmartQuietCinema.Driver.VirtualAudio/HYPER-V-VALIDATION.md#automatic-windows-routing-manual-acceptance-december-28-2026).
- **VB-CABLE support manually accepted (December 29, 2026).** The project owner accepted the application with VB-CABLE on the physical computer by subjective listening, including the default output switching, its restoration and the recovery after a forced termination. Device selection, rejections and the check for recording applications are covered by automated tests with simulated devices. See [the acceptance record](#application-acceptance-on-the-physical-host-december-29-2026) and [the transport measurements](#vb-cable-transport-validation).
- **Single application instance manually accepted (December 31, 2026).** On the physical computer with VB-CABLE and MIDDLETON, the project owner accepted repeated starts during active processing, the recovery after a forced termination by a start from another folder, and an immediate restart. See [the acceptance record](#manual-acceptance-on-the-physical-host-december-31-2026).
- **Lost output device manually accepted for the primary scenarios (December 31, 2026, Task #014.2.2).** On one physical computer with VB-CABLE and MIDDLETON, the project owner accepted the reconnection, the deferred restoration, the notifications and the dialog before closing with application package v9, and the question after a restoration behind the open dialog with application package v10. See [the record](#lost-output-device-on-the-physical-host-december-31-2026), which also lists what was covered only by automated tests or by the simulation of the window, and [what remains open](#remaining-limitations-and-investigations).
- **Sleep and resume manually accepted within a reduced scope (December 31, 2026, Task #014.2.3).** On one physical computer with VB-CABLE and MIDDLETON, the project owner accepted application package v11 in five sleeps: with processing off, with a confirmation, with both ways to refuse, and with a speaker that was switched off during the sleep. See [the record](#sleep-and-resume-on-the-physical-host-december-31-2026). Hibernation, long sleeps and several sleeps without an answer were not tested. All transitions are covered by automated tests with simulated notifications, clocks and devices, and the dialog was checked in a simulation of the window in six languages and both themes.
- **Compact window, diagnostic mode and German interface manually accepted (December 31, 2026, Task #014.2.5).** On one physical computer the project owner accepted the compact window and `-Debug` with application package v12, `-NoDebug`, Ctrl+Shift+D and the end of a capture before its controls disappear with v12.1, and the German interface with v12.2. The scope was the short checklist of each package. [Main window](#main-window) lists what only automated tests and the simulation cover.
- **Application log and recovery after an interrupted session manually accepted (January 2, 2027, Task #015).** On one physical computer with VB-CABLE, one Bluetooth output and one application with its own output, the project owner accepted application package v14.2: one complete processing cycle, the recovery after a forced termination, the notification, the list of waiting applications and the normal end. `LOGGING.md` (section Physical Acceptance) lists the results and what was only simulated.
- **Not yet validated:** the selection of another physical device in the dialog, a manual output change in Windows while outputs wait, a real shutdown or sign-out of Windows while an output is missing, long-run drift, end-to-end latency, playback above 48 kHz, multichannel playback, and any objective measurement of audio quality or DSP performance in the application.
- **Correction intensity manually accepted (December 29, 2026).** Automated tests cover it with synthetic signals at 48 kHz stereo. The project owner accepted the unchanged DSP parameters for the current prototype in the VMware guest without BusyVcpu, by subjective listening to the test clip and to the short film Sintel. This does not measure audio quality or latency. Intermittent crackling occurred in the guest, also in Windows test sounds with the application closed; its cause is unconfirmed. On the same day the owner also accepted the live adjustment on the physical computer; see [the acceptance record](#application-acceptance-on-the-physical-host-december-29-2026). For the guest, see [the acceptance record](SmartQuietCinema.Driver.VirtualAudio/HYPER-V-VALIDATION.md#correction-intensity-manual-acceptance-december-29-2026).
- **Not implemented:** background output warm-up.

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

### Lost output device on the physical host (December 31, 2026)

The project owner tested application package v8 with VB-CABLE and the Bluetooth speaker MIDDLETON, the default Console and Multimedia output. `Check-Roles.ps1` recorded all six default roles.

Confirmed: normal processing, the automatic reconnection within 30 seconds, the silent routing during the loss, the manual continuation after the period, an unchanged correction intensity of 70 percent, and the restoration when the application was closed or started while the speaker was available. After the automatic reconnection the two roles still named CABLE Input, so Windows did not select the returned speaker by itself in this test.

Failed: in three situations the roles stayed on CABLE Input after the speaker had returned, so the computer had no sound.

| Situation | Recorded result | Cause |
| --- | --- | --- |
| Processing turned off during the countdown | 03:19:06 `OK: waiting`, 03:20:12 `ERROR: off`, 03:21:28 `OK: off` after closing the application | The restoration was tried once when processing ended. Afterwards nothing observed the devices. |
| Application closed during the countdown | 03:22:44 `OK: waiting`, 03:23:57 `ERROR: off`, 03:24:35 `OK: off` after the next start | The process ended with an unfinished restoration and without telling the user. |
| Application terminated, started again before the speaker returned | 03:25:54 `OK: waiting`, 03:26:55 `ERROR: off`, 03:27:36 `OK: off` after closing | The crash recovery ran once at the start. |

Two further defects: the notification still called the speaker unavailable after it had returned, and an English exception message appeared in the Belarusian interface. The corrected behavior is described in [Lost output device](#lost-output-device), [Deferred restoration](#deferred-restoration) and [Closing the application](#closing-the-application).

#### Acceptance of the correction (application package v9)

On the same day the project owner accepted application package v9 for the primary scenarios, on the same computer with VB-CABLE and MIDDLETON. `Check-Roles.ps1` recorded all six default roles; the number of application processes was read with a separate command. Local time:

| Time | Result | Situation |
| --- | --- | --- |
| 10:16:39 | `OK: before` | Before the test |
| 10:17:45 | `OK: on` | Processing active |
| 10:20:27 | `OK: waiting` | Speaker disconnected |
| 10:20:58 | `OK: on` | Automatic reconnection |
| 10:25:13 | `OK: on` | Processing active again |
| 10:27:38 | `OK: off` | Outputs restored |
| 10:30:24 | `OK: waiting` | Speaker disconnected |
| 10:31:51 | `OK: off` | Outputs restored |
| 10:36:24 | `OK: off` | Outputs restored |
| 10:39:28 | `OK: waiting` | Speaker disconnected |
| 10:40:22 | `ERROR: off` | Expected: the owner had chosen to exit without restoring |
| 10:41:04 | `OK: off` | Restored by the next start |
| 10:41:47 | `OK: off` | Application closed, no process left |
| 10:42:41 | `OK: waiting` | Application closed, speaker disconnected |
| 10:44:15 | `OK: off` | Speaker connected again, application still closed |

Confirmed by the owner:

- Normal processing, the automatic reconnection within 30 seconds without audible clicks, and the manual continuation after the period.
- The orange, red and purple borders of the notification, and its text after the device returned.
- The deferred restoration after processing was turned off, and after a forced termination and a start, both while the speaker was unavailable.
- Belarusian (Cyrillic) messages without English technical text.
- The dialog before closing: no automatically selected device, **Apply and exit** disabled without a selection, cancel with the button and with Escape, the restoration when the speaker returned behind the open dialog, the exit without restoring, and the recovery by the next start.
- A normal exit without remaining processes, and all six original roles at the end.

**Rejected:** the application closed by itself when the speaker returned behind the open dialog. The replacement is described in [Closing the application](#closing-the-application) and was accepted with [application package v10](#acceptance-of-the-question-after-a-restoration-application-package-v10).

Not performed: the selection of another physical device, output changes in Windows during the test, and a shutdown or sign-out of Windows. The last two rows of the table are a separate observation about Windows itself; see the limitations of [Automatic Windows routing](#automatic-windows-routing).

The evidence is stored outside the repository in `F:\SQC\sqc-maui-v9-20261231\evidence`.

#### Acceptance of the question after a restoration (application package v10)

On the same day the project owner accepted application package v10 in a focused test of the changed behavior, on the same computer with VB-CABLE and MIDDLETON. The archive has the SHA-256 `63D7CA3D7864362E4EE52E62E110C7A55380A0325DE26FFC3A4928086E0473E7`. Local time:

| Time | Roles | Processes | Situation reported by the owner |
| --- | --- | --- | --- |
| 11:33:00 | `OK: before` | 0 | Before the test |
| 11:34:30 | `OK: off` | 1 | The speaker returned behind the open dialog. The dialog changed to the confirmation, the sound returned, and the application stayed open. |
| 11:35:21 | `OK: on` | | **Stay in application**, then processing was turned on again |
| 11:36:28 | `OK: off` | 1 | Escape closed the confirmation. The application stayed open with processing off. |
| 11:38:22 | `OK: off` | 0 | **Close application** after another restoration |
| 11:39:35 | `OK: off` | 0 | Normal exit at the end. All six roles were the same as before the test. |

What supports these results:

- **Recorded:** the default roles, by `Check-Roles.ps1`. The owner read the number of processes with a separate command. The application log of that computer agrees: one process (ID 49684) handled all three losses from 11:33:37 to 11:38:06, each ended with processing off, and a new process followed at 11:39.
- **Observed by the owner only:** the content of the dialog, the buttons, the Escape key and the returning sound. The evidence contains no screenshot and no sound measurement.
- **Automated tests and simulation of the window only:** the `Changed` state of the dialog, a second loss behind the confirmation, rejected and partial restorations, a decision at the same moment as the return, repeated requests, a second application start during the question, the announcements of a Windows session end, and the new texts in all six languages and both themes.

The evidence is stored outside the repository in `F:\SQC\sqc-maui-v10-20261231\evidence`.

#### Remaining limitations and investigations

Tasks #014.2.2 and #014.2.3 are complete. Their physical acceptance covers one computer, one Bluetooth speaker (MIDDLETON) and VB-CABLE. The following is open, and no work on it has started:

- **Not verified on a physical computer:** the selection of another physical output, in the notification or in the dialog; output changes that the user makes in Windows during a recovery; a shutdown or sign-out of Windows.
- **Not verified with a real sleep:** the scenarios listed in [the record of Task #014.2.3](#sleep-and-resume-on-the-physical-host-december-31-2026).
- **Task #014.2.4:** the outputs that Windows selects by itself, including the silent virtual device. A hint exists; an automatic fallback does not. See [Automatic Windows routing](#automatic-windows-routing).
- **Task #014.3:** accepted for one application. The [remaining untested cases](APPLICATION-ROUTING-REQUIREMENTS.md#remaining-work) of [applications with their own output](#applications-with-their-own-output) include other applications, a disconnected own output, sleep, and a restoration after a crash.
- **WinUI hang in a simulation:** while several simulated application windows ran at the same time and UI Automation opened the device list of the main page, that window stopped responding. The scenario stopped at the same place with the sources of package v9. A memory dump shows an endless loop inside WinUI (`CPendingMessages`), entered from the MAUI `PickerHandler` while the list was opening. With one window at a time the list opened normally, by keyboard and by UI Automation. The trigger is not established, and whether it can happen in normal use is unknown.
- **Corrected in Task #014.2.5, an error of earlier packages, reproduced with v11:** the application could end without a message when the list of output devices was open at the moment a device disappeared. The list of WinUI remembers the index of the selected item when it opens and restores it when it closes. The application replaced the items about 0.5 seconds after the change, so the index could be invalid, and WinUI ends the process then (`0xC000027B` in `Selector::OnSelectedIndexChanged`, called from `ComboBox::OnClose`). In a simulation on a busy computer, packages v11 and the first state of v12 failed within four attempts; with the correction, 32 attempts passed. The main page and the dialog before closing now close the list before they replace its items. Whether the hang above has the same cause is not established.

### Sleep and resume on the physical host (December 31, 2026)

The project owner accepted application package v11 within a deliberately reduced scope: five manually started sleeps on one computer with VB-CABLE, MIDDLETON and a Logitech G432 headset for the Communications and recording roles. The archive has the SHA-256 `591A10EDF552F13837BA6AB88C1108DC616E1A8F3AD3364636BC1EBB5F82F949`. The interface was in Belarusian (Cyrillic) with the dark theme, the intensity was 100 percent, and hybrid sleep was disabled. Local time, from the application log:

| Sleep | Announced | Resumed | Asleep | Before | After the resume |
| --- | --- | --- | --- | --- | --- |
| 1 | 12:57:43 | 12:58:08 | 17 s | Processing off | No change and no question |
| 2 | 13:00:25 | 13:01:11 | 43 s | Processing on | The speaker was missing for a few seconds. Question at 13:01:16, open for more than three minutes, confirmed at 13:04:39 |
| 3 | 13:07:15 | 13:08:02 | 43 s | Processing on | Question at 13:08:04, refused at 13:08:22 |
| 4 | 13:09:19 | 13:09:56 | 33 s | Processing on | Question at 13:09:59, refused at 13:10:13 |
| 5 | 13:12:05 | 13:13:10 | 61 s | Processing on, speaker switched off during the sleep | Waiting until 13:13:40, then suspended. The speaker returned: question at 13:14:35, confirmed at 13:15:25 |

What supports these results:

- **Recorded by `Check-Roles.ps1`:** 14 checks from 12:53:57 to 13:15:44, all `OK`. Console and Multimedia named MIDDLETON whenever processing was off or the question was open, and CABLE Input while processing ran or the speaker was missing. The Communications and recording roles never changed. While the speaker was missing, every playback device had a level of 0.0000 for about three seconds. After the application had closed, all six roles were the same as at the beginning.
- **Recorded by the application log:** one process handled all five sleeps. Windows sent exactly one suspend, one resume and one user notification for each. No start of processing appears between a resume and the question, and the later starts match the decisions reported by the owner. The log contains no error, no failed attempt and no unfinished restoration. The sleep times agree with the System event log of Windows, which reports S3 for all five.
- **Observed by the owner only:** the content of the dialog and its buttons, one refusal with the button and one with the Escape key, the unchanged intensity, normal sound without processing before the decision, and no old sound, click, echo, volume jump or noticeable delay against the picture. The owner read the number of processes with a separate command: zero before and after the test, otherwise one.
- **Not established by this evidence:** how many audio streams existed at a time and when they were released, which the application does not record; uninterrupted audio at the level of samples; and whether the session was locked when the question appeared. Windows announced every sleep, and no notification was repeated or missing, so the handling of those cases was not exercised.

Not tested on the physical computer, by decision of the owner:

- a speaker that was switched off during the sleep and returns within the first 30 seconds. In sleep 2 the speaker was missing for a moment without having been switched off;
- several sleeps in a row without an answer to the question;
- sleeps longer than about one minute, hibernation and hybrid sleep;
- everything that is covered only by automated tests or by the simulation of the window, for example a sleep without an announcement, a sleep during a start or a reconnection, a failed confirmed start, a missing device or a dialog before closing at the moment of the sleep, and the other languages and the light theme.

Modern Standby is not supported by this computer. The evidence is stored outside the repository in `F:\SQC\sqc-maui-v11-20261231\evidence`.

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

- 74-78 ns per recorded event for one writer (single repetitions 67-85 ns);
- 4.1-4.3 ns per disabled call site against a 3.1-3.5 ns empty-loop baseline, so about 1 ns for the null check;
- 138-143 ns per event in wall time with four writers contending on the shared counter (single repetitions 88-162 ns);
- 28-30 ms against 20-21 ms for the simulated 20.75 s route, 38-47% relative overhead. This figure includes allocating and zeroing the 7.5 MiB buffer per run. The simulation does almost no other work, so it overstates the share of a real route.

Real-time audio performance in the VMware guest is unmeasured.

## Main window

The Windows application has one small window for daily use. It shows the output device, the correction intensity with its percentage, the processing toggle with its status, the language button, and notifications when there are any. There is no page title, because the title bar already names the application.

### Diagnostic mode

The diagnostic mode additionally shows the controls for the A/B capture of a device: starting and stopping a capture, its state, and the received bytes. The command line and the keyboard control it:

| Way | New instance | Running instance |
| --- | --- | --- |
| Start without arguments | normal window | shows its window, keeps the current mode |
| Start with `-Debug` | diagnostic mode | shows its window and the controls; repeating it changes nothing |
| Start with `-NoDebug` | normal window | shows its window and hides the controls; repeating it changes nothing |
| Ctrl+Shift+D in the main window | | changes to the other mode |

```powershell
Start-Process ".\SmartQuietCinema.Maui.exe"
Start-Process ".\SmartQuietCinema.Maui.exe" -ArgumentList "-Debug"
Start-Process ".\SmartQuietCinema.Maui.exe" -ArgumentList "-NoDebug"
```

- **A function of the application, not of the build.** Debug and Release builds behave the same, and no administrator rights are needed.
- **Arguments:** upper and lower case do not matter. The argument must match completely; `Debug`, `--debug`, `/debug` and unknown arguments are ignored. `-Debug` and `-NoDebug` together cancel each other in either order: a new instance is normal, a running one keeps its mode.
- **Shortcut:** it needs the focus in the main window and works with every control and keyboard layout, because it uses the virtual key code of the key D and not the typed character. One press changes the mode once, also when the keys are held. Ctrl+Shift+D with Alt or the Windows key does nothing. There is no system-wide hotkey and no keyboard hook. No visible element announces the shortcut.
- **Lifetime:** the mode ends with the process and is never stored. The next start without arguments is a normal one.
- **No side effects:** a change only shows or hides controls. It starts neither a capture nor processing, does not interrupt active processing, and changes no routing, device, intensity or language. It writes no additional log, except when a capture could not be stopped.
- **During a dialog:** the shortcut is ignored while a dialog waits for a decision. The request of a later start is not lost; it is done when the dialog has closed.

**A capture never continues without its controls.** Hiding them during a capture first stops it in the same way as the stop button. The controls disappear only after the capture has been released. As with the stop button, the A/B files exist only if the capture had already reached its full duration; an earlier end saves no files. If the capture cannot be released, the controls stay visible with the localized error, the details go to the diagnostic log, and hiding is refused until the application is closed, because the state of that capture is unknown. A request to show the controls while the capture is ending keeps them visible, but the capture still ends.

`StartupOptions` reads the arguments, `DiagnosticShortcut` recognizes the keys, and [Single application instance](#single-application-instance) describes how a later start reaches the running instance. All of them only send a request to `DiagnosticMode`, which holds the state and is the only place that changes it. Hidden controls take no space.

### Size and behavior

All values are device-independent pixels, so they mean the same at every display scaling.

| | Normal mode | Diagnostic mode | Before Task #014.2.5 |
| --- | --- | --- | --- |
| Width at the start | 800 | 800 | 1000 |
| Height at the start | the content, about 411 | the content, about 560 | 650 (750 requested) |
| Width | 760 to 1200 | 760 to 1200 | 760 to 1200 |
| Smallest height | the content | the content | 650 |
| Largest height | 650 | 750 | 650 |

- **The height follows the content.** `WindowSizer` measures the page after every WinUI layout, and `WindowSizePlanner` decides. A window that the user did not resize always fits its content. A notification or a dialog makes a window grow if it is too low, and afterwards the previous height returns. A height selected by the user is kept, also during a notification.
- The window is only touched if the result differs, so a countdown or a moving slider does not resize it. The status area reserves two lines for the same reason.
- **A change of the mode** adjusts the height and both limits, and keeps the width and the position. A height that the user selected before returns when the controls disappear. A height selected while they were visible belongs to the diagnostic mode, so no empty space remains.
- At the lower edge of the monitor the window moves up while it needs more space, and back afterwards. It never exceeds the work area. If the content needs more than that, for example with very large text, the content scrolls.
- **Limits:** `MainWindowProcedure` answers the size request of Windows with the scaling of the current monitor. The limits of MAUI were not usable: MAUI converts them once and keeps the physical values, so a window moved from 150 to 100 percent became half as large again and could not be made smaller.
- **No maximizing:** the maximize button is disabled, and a double click on the title bar and the system command have no effect. A window that another program or a shortcut maximizes is restored immediately. Windows still draws the disabled button, because it only removes both buttons together, and minimizing stays available. There is no full screen mode.
- **Long device names** can be cut off in the closed device box. The complete name appears as a tooltip, in the opened list and in the status of active processing.

### Verification of the window

- **Automated tests:** `StartupOptionsTests`, `WindowSizePlannerTests` and `MainPageLayoutTests` cover the arguments, the request to a running instance, the sizing rules, and which controls of the page belong to the diagnostic mode. `DiagnosticModeTests` covers the changes of the mode, the shortcut, held keys, overlapping requests and dialogs. `DiagnosticCaptureTests` runs the real view model and the real processing controller with simulated audio and covers the end of a capture, its failure, and undisturbed processing. For this purpose `MauiReplacements.cs` replaces the three MAUI types that the view model needs.
- **Simulation (December 31, 2026):** the real page with simulated audio in separate processes, one window at a time, at 150 and 100 percent scaling: six languages (German was added later and checked in the same way together with Russian and Spanish), light and dark, smallest and largest size, long device names, very large text, notifications, countdown, time limit, both dialogs, minimizing, and moving between two monitors. The changes of the mode were checked with real processes for the later starts and real key events: with active processing, during a capture that ends slowly or fails, with a notification and an open device list, behind a dialog, and at both scalings. The shortcut worked with the installed Russian and US layouts. The layout files of Windows for Ukrainian, Belarusian and Spanish assign the same key code, but were not used with a keyboard.
- **Limits:** the light theme was only selected inside the simulated application while Windows used the dark one. The text size setting of Windows was replaced by larger fonts in the application. Other scalings are only covered by calculation, and touch and screen readers were not tested. A capture that cannot be stopped, the German notifications and dialogs, and the change of the mode behind a dialog were only simulated; they were not part of the manual checklists.

### Removed button for applying settings

The page had a button with the caption Apply settings. It never had a command or an event handler, so it did nothing. The intensity takes effect and is stored while the slider moves, and the language is stored on selection. The button and its translations were removed.

## Single application instance

On Windows, one application process operates per Windows session, regardless of the folder, the file name and the version. A second start shows the window of the running instance and ends without a window or message of its own. The implementation is limited to the Windows application (`SmartQuietCinema.Maui/Platforms/Windows`).

`Program.Main` replaces the entry point generated by WinUI (`DISABLE_XAML_GENERATED_MAIN`). `SingleInstanceGate` decides there, before XAML, the services, the settings, the audio devices and the routing recovery are initialized, so a second process never reaches them. It uses three named objects of Windows, which .NET limits to the current user and session (`NamedWaitHandleOptions`):

| Object | Type | Meaning |
| --- | --- | --- |
| `SmartQuietCinema.SingleInstance.Main` | Mutex | The only authority on who operates. It belongs to the main thread, which ends with the process. |
| `SmartQuietCinema.SingleInstance.Activation` | Event, automatic reset | A request to show the window. Several requests can merge. |
| `SmartQuietCinema.SingleInstance.Accepting` | Event, manual reset | Set while the owner handles requests, reset when it starts to close. |

Two more events with automatic reset, `SmartQuietCinema.SingleInstance.Diagnostics` and `SmartQuietCinema.SingleInstance.NoDiagnostics`, only carry the wish of a later start to show or hide the controls of the [diagnostic mode](#diagnostic-mode). The later start withdraws an unread opposite wish, sets its event before the activation, and the running instance reads both when it shows its window. They take no part in the decision who operates. A third one, `SmartQuietCinema.SingleInstance.Close`, is the request of the installer to close like the user does; while `Global\SmartQuietCinema.Maintenance` exists, a start shows a message and ends. Older versions that do not know an event only show their window (package v12 knows only the first one), and without the events the start continues normally.

**The names and meanings are a protocol between versions. Do not change them, and never put a path or a version into them.**

- **Start:** a process waits for the mutex and the accepting event together, without polling. The mutex has priority. With the mutex it operates. With the event it passes its right to set the foreground window, sends a request, and watches the owner for another 0.5 seconds. If the owner ends or starts to close meanwhile, the process waits for the mutex again.
- **Activation:** a pool thread receives the request and only schedules it for the window. A request that arrives before the window exists is kept. A minimized window is restored. If Windows refuses the foreground, it highlights the taskbar button.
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

The application supports seven interface languages. The selector shows the captions in this order:

| Caption | Culture | Language |
| --- | --- | --- |
| BY-Ł | `be-Latn` | Belarusian, Latin script |
| BY-Ў | `be` | Belarusian, Cyrillic script |
| DE | `de` | German (Deutsch), Standard German for Germany |
| EN | `en` | English, the neutral language |
| ES | `es` | Spanish |
| UA | `uk` | Ukrainian |
| RU | `ru` | Russian, always last |

- `LanguageCatalog` resolves a culture through its parents, so es-MX uses Spanish, uk-UA uses Ukrainian and de-AT uses German. The script is kept: be-BY uses Belarusian Cyrillic, be-Latn-BY uses Belarusian Latin.
- Only a selection in the language menu is stored. Without one, every start follows the Windows interface language. An invalid or unsupported stored code is ignored.
- The selection is stored through MAUI `Preferences`. The unpackaged Windows application keeps it in `%LOCALAPPDATA%\User Name\com.companyname.smartquietcinema.maui\Settings\preferences.dat`; `User Name` is the literal MAUI default for a missing publisher name. Changing the publisher name or `ApplicationId` moves the file, and the stored selection is lost.
- Earlier versions did not store a language, so there is no older preference to migrate.
- **German (Task #014.2.5):** the texts use the formal address. Sleep is called "Standbymodus" as in the German support pages of Microsoft, because "Energiesparmodus" also names the energy saver of Windows 11. Before German was supported, a German Windows started the application in English; without a stored selection it now starts in German.

The localization rules for contributors and coding agents are in [AGENTS.md](AGENTS.md#localization).
