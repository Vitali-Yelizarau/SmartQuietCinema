# Per-Application Audio Routing Requirements

Status: Task #014.3, requested by the project owner on December 29, 2026. The project owner finalized the behaviour below on December 29, 2026 (Task #014.3A). Not implemented. The implementation needs a separate approval by the project owner.

## Observed Problem

The project owner found this during the manual acceptance of Task #014.2 on the physical computer:

- Windows Media Player had an explicit per-application output assignment to MIDDLETON.
- Its playback bypassed SmartQuietCinema, although the automatic routing of the Windows default outputs had succeeded.
- After the owner set the player's output assignment back to Default, audio processing worked correctly.

This is an observation of one application on one computer. It is the motivation for this task and did not prevent the acceptance of Task #014.2; see [the acceptance record](README.md#application-acceptance-on-the-physical-host-december-29-2026).

## Goal

Detect applications that bypass processing through an explicit output assignment, and redirect the applications that the user selects for as long as processing is active. All existing audio processing behaviour stays unchanged.

## Required Behaviour

### Activation

- Look for relevant per-application output overrides only when the user enables audio processing.
- If every application uses the Windows Default output assignment, enable processing immediately without a dialog.
- If relevant overrides exist, show the routing selection dialog. Do not modify any Windows routing before the user confirms it.
- The dialog has two actions: **Enable processing** and **Cancel**.
- Confirming an empty selection enables the normal system-wide processing and changes no individual assignment.
- Cancelling leaves processing disabled.

### Routing Selection Dialog

- Show the application names and the output devices that are explicitly assigned to them, grouped by device.
- Each application has its own checkbox. Each device has a parent checkbox with three states:

  | State | Meaning | Click |
  | --- | --- | --- |
  | Checked | All child applications are selected. | Clears all children. |
  | Unchecked | No child application is selected. | Selects all children. |
  | Indeterminate | Only some child applications are selected. | Selects all children. |

- Tell the user explicitly that the original audio routing is restored when processing is disabled or the SmartQuietCinema window is closed.
- There is no **Remember my selection** checkbox and there are no permanent application rules.

### Lifetime of the Selection

- Keep the checkbox selections in memory only, for the lifetime of the SmartQuietCinema window. Forget them when the application closes.
- When processing is disabled and enabled again, preselect the previous choices for matching applications and ask for confirmation again when overrides exist.
- Keep the crash recovery information separate from these temporary preferences. It must survive an unexpected end of the process.

### Redirection and Restoration

- Redirect a selected application by temporarily returning it to the Windows Default output assignment.
- Never modify the routing of an individual application without explicit consent.
- Restore the original assignments when processing stops, the application closes, or crash recovery runs.
- Handle an application that ended or restarted with a different PID, as far as Windows allows it.
- If the original device is disconnected, try to restore the original explicit assignment anyway, if Windows supports this. Otherwise restore the Default assignment, so that the application follows the available physical Windows default after the system routing is restored.
- Never use a virtual transport endpoint as a physical fallback output, prevent feedback loops, and handle the absence of any physical output gracefully.

### Manual Changes by the User

- Never overwrite a routing change that the user makes after the redirection.
- Stop managing the affected application, while the other routes and the protection against feedback loops keep working.

### Applications with Their Own Device Selection

- Give simple, non-technical, localized guidance on how to select the Default output in the audio settings of the application itself.
- Do not claim that an application uses its own routing without sufficient evidence.

### Applications That Appear while Processing Is Active

- Do not show an intrusive modal dialog. Detect new audio sessions with event-driven mechanisms where possible.
- Show a compact notification window in the style of Windows 11 at the bottom right of the working area. It stays until the user closes it.
- It must not take the focus, play a sound or interrupt the playback.
- It has an explicit close button and an action that opens the routing selection dialog.
- Combine several detected applications in one notification. Do not notify again about an application that the user dismissed during the current processing session.
- Support light and dark themes, different DPI values and several monitors. The behaviour with fullscreen playback must be investigated.

### General Rules

- Localize every text in all supported languages, following the localization rules in [AGENTS.md](AGENTS.md#localization).
- Never modify recording device assignments or the Windows Communications roles.
- Do not directly modify undocumented registry storage, and do not require administrator rights.
- Provide a fallback that opens the Windows volume mixer if programmatic routing is unavailable.

## Feasibility Findings (December 29, 2026)

The investigation read documentation, the EarTrumpet source and the state of one computer (Windows 11 Pro 26H2, build 26300). It opened no audio stream, changed no assignment and did not call the undocumented interface. The findings are marked by their source:

- **Documented:** stated by Microsoft.
- **Reference:** taken from the EarTrumpet source, commit `cbb786862c25755b5fbbde574dd2423494583a8f`.
- **Observed:** read on the owner's computer without administrator rights.
- **Unverified:** an assumption that needs an experiment.

### Windows Interfaces

| Need | Interface | Source |
| --- | --- | --- |
| List audio sessions with process and state | `IAudioSessionManager2`, `IAudioSessionControl2` | Documented |
| Learn about new sessions and state changes | `IAudioSessionNotification`, `IAudioSessionEvents` | Documented. Needs a multithreaded COM apartment and one [`GetCount` call](https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessionmanager2-registersessionnotification) before events arrive. |
| Identify the application of a process | `QueryFullProcessImageName`, `GetApplicationUserModelId` | Documented |
| Read and change the assignment of an application | `IAudioPolicyConfigFactory` of `Windows.Media.Internal.AudioPolicyConfig` | Undocumented. No supported replacement was found. |
| Open the Windows volume mixer | [`ms-settings:apps-volume`](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings) | Documented |

- The undocumented interface exists in two versions with different interface IDs: `2a59116d-6c4f-45e0-a74f-707e3fef9258` before build 21390 and `ab3d4648-e242-459f-b02f-541c70306324` from then on (Reference). `AudioSes.dll` on the owner's computer contains only the second one, and the class is registered (Observed). The application supports builds from 19041, so it needs both.
- The interface also has a method that clears the assignments of all applications, next to the methods for reading and writing one. A wrong method position could therefore delete user settings. Query the exact interface ID, never declare the clearing method as callable, and treat an unknown ID as "not available".
- EarTrumpet ignores the results of its write calls. SmartQuietCinema must check the result and read the assignment back.
- .NET no longer has [built-in WinRT activation](https://learn.microsoft.com/en-us/dotnet/core/compatibility/interop/5.0/built-in-support-for-winrt-removed), so the EarTrumpet declarations cannot be used unchanged. Its license is MIT with additional exclusions of named companies. Write an own implementation and do not copy its code.

### Assignments

- Windows applies a per-application preference only while its device is active. Otherwise the application follows the [system default](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/default-audio-endpoint-selection) (Documented). An override is therefore relevant only if its device is active and is not the virtual endpoint in use.
- The assignments belong to the application, not to the PID: a desktop application is identified by the full path of its executable, a packaged application by its application user model ID (Observed). A restart with another PID keeps the assignment, and all processes of a browser with the same executable share it. An update that changes the installation path creates a new identity.
- Assignments contain only the Console and Multimedia roles; none of the 123 observed entries names Communications (Observed). EarTrumpet writes only these two roles (Reference).
- The entry of the media player from the incident above has no values since the owner set it back to Default (Observed). A manual choice of Default therefore looks the same as a redirection to Default.
- The interface addresses an application through the PID of a running process (Reference). Overrides of applications that are not running cannot be listed through it.

### Assessment of the Requirements

| Requirement | Result |
| --- | --- |
| Detect overrides of applications with an audio session | Feasible with the undocumented interface. |
| Redirect to Default and restore | Feasible in principle. Applications that follow the default device move while playing; others may need a restart of the playback or of the application (Unverified). |
| Restore an application that ended | Uncertain. The interface needs a PID. An ended process still reported its executable path while a handle to it was kept open (Observed), so keeping the handle may be sufficient (Unverified). Otherwise the restoration must wait until the application runs again. |
| Restore an assignment to a disconnected device | Probably feasible: Windows ignores the preference while the device is inactive (Documented). EarTrumpet warns that an application became silent after an assignment to an invalid device (Reference), so this needs an experiment first. |
| Keep later manual changes | Feasible for a change to another device: compare before every write. A manual choice of Default cannot be told from the redirection. |
| Recognize applications with their own device selection | Not reliably. An active session on a physical device without an override can also come from the Communications role or from an application that did not follow the change. The text must describe the observation only. |
| Work without administrator rights and without writing the registry | Feasible for normal applications: the EarTrumpet manifests request no elevation (Reference). Applications running as administrator are Unverified. |
| Three-state checkboxes | Feasible. The MAUI `CheckBox` has only two states; the WinUI `CheckBox` has three. The click order must be implemented, because the control has its own. |
| Notification window | Feasible with WinUI: `AppWindow.Show(false)` does not activate the window, `OverlappedPresenter.IsAlwaysOnTop` keeps it visible, and `DisplayArea.WorkArea` gives the position on each monitor (Documented). |
| Notification during fullscreen playback | Limited. `SHQueryUserNotificationState` reports fullscreen applications, and Microsoft advises against notifications in that state (Documented). A window over exclusive fullscreen is Unverified. |

Performance: listing five sessions on five devices with their processes took 5 to 7 ms, and 27 ms the first time (Observed). The cost of the undocumented calls is Unverified. All of this must run outside the audio threads.

### Recommended Architecture

- **Core:** the selection of relevant overrides, the redirection and restoration rules, the selections in memory and the list of dismissed applications, all behind interfaces and testable without Windows.
- **Platform.Windows:** one isolated client for the undocumented interface, a session monitor, an application identity reader, and a separate recovery file next to the existing one, protected by the existing ownership lock.
- **MAUI:** the dialog, and the notification window in the Windows part only.
- **Activation:** find overrides, ask the user, take the ownership, start the route, store the recovery information, switch the default outputs, and redirect the selected applications last.
- **Deactivation:** restore the applications first, then the default outputs, then stop the route. Restore an application only if its assignment is still Default.
- A failed redirection of one application never ends the processing.

### Proposed Stages

Each stage needs its own approval.

1. **Experiments in the VMware guest.** Hypotheses: reading works for desktop, packaged and browser applications without elevation; a redirection moves a playing stream; an assignment to a disconnected device does not silence the application; an ended process can be restored through a kept handle. Each result decides between two designs above.
2. **Rules in Core** with deterministic tests, without Windows calls.
3. **Detection only:** name the applications that bypass processing and offer the volume mixer. No assignment is changed.
4. **Dialog, redirection, restoration and crash recovery.**
5. **Session monitoring and the notification window.**

### Decisions Pending

- Whether the experiments of stage 1 may run in the VMware guest.
- Whether it is acceptable that a manual choice of Default during processing is replaced by the original assignment afterwards.
- Whether an unfinished restoration of a closed application stays stored until the application runs again, and for how long.
- Whether the notification appears over fullscreen playback or waits until it ends.
- The action names of the dialog when it is opened while processing is already active, because **Enable processing** does not fit there.
