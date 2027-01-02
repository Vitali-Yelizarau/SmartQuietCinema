# Per-Application Audio Routing Requirements

Status: Task #014.3, requested by the project owner on December 29, 2026. On January 1, 2027 the owner approved the architecture and its three open points with the [decisions below](#decisions-of-january-1-2027), which take precedence over the older text. The function is **implemented and connected to the application**. On January 2, 2027 the owner completed the [physical acceptance](#physical-acceptance-january-2-2027) of application package v13 with one real application on one computer. Everything outside of that scope was tested with simulations only.

The sections [Implemented Behaviour](#implemented-behaviour) and [Limitations](#limitations) describe the present state. The requirements and findings before them are the history of the decisions.

## Decisions of January 1, 2027

- **Preselection:** only an application whose own active output is the output of processing for both roles. Different or unreadable outputs and every sign of a conversation prevent it. Program names are not a sufficient sign. The user can select every readable application.
- **Repeated activation:** a previous choice, selected or left out, lives only in memory until the application closes. It is repeated only for the same output, the same program and own outputs that were read again and did not change. Otherwise the normal rules decide, as for a new application. Recovery information is separate from it.
- **Destination:** the dialog names the output on which the selected applications will be heard. If that output changed or disappeared before the confirmation, nothing is applied and the user is asked again.
- **Empty selection:** a valid decision. Processing starts without changing any application.
- **After a sleep:** the confirmed selection is used again without a second dialog only for the same output, the same activation, the same programs and unchanged own outputs. New applications are never added. Otherwise the user is asked again if a selected application still bypasses processing.
- **Temporary routing strategy:** [strategy A](#routing-strategy) is approved. The selected applications use the Windows default output while processing is active. Strategy B is no automatic fallback, and production routing never assigns an application to the virtual endpoint. Applications that already use Default keep that setting; they cannot be excluded in this task.
- **Unfinished restorations** are stored without a time limit, for each application and role, until a verified restoration, the decision of the user to give one up, or a recognized newer choice of the user. Storing is no permission to restore: every attempt checks the program, the original output, the present output and the ownership again. An entry that is uncertain in any of these points waits for a decision of the user. Another program at the same path never inherits it.
- **Privacy:** an application is not preselected if its sound could reach people who did not hear it before: another output than processing, different outputs of both roles, a sign of a conversation, or a Windows default output that differs from processing. Selecting it by hand needs the confirmation of a warning. The change of the output for applications with Default is explained as well.
- **Notifications** about new applications wait until fullscreen playback has ended, are combined, are withdrawn when they become obsolete, and make no sound.
- **Dialog actions:** **Enable audio processing** and **Cancel** before processing starts; **Apply** and **Cancel** while it is active.
- **Automatic Windows fallback (Task #014.2.4):** the limitation is documented, and a neutral hint, which is implemented, points out that Windows plays to the virtual device while processing is off. It changes nothing and runs only inside the application. A fallback output that the user selects (option C) stays an experiment.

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

- The undocumented interface exists in two versions with different interface IDs: `2a59116d-6c4f-45e0-a74f-707e3fef9258` before build 21390 and `ab3d4648-e242-459f-b02f-541c70306324` from then on (Reference). `AudioSes.dll` on the owner's computer contains only the second one, and the class is registered (Observed). The application supports builds from 19041, so it would need both. Only the second one is implemented, because the first one could not be verified.
- The interface also has a method that clears the assignments of all applications, next to the methods for reading and writing one. A wrong method position could therefore delete user settings. Query the exact interface ID, never declare the clearing method as callable, and treat an unknown ID as "not available".
- EarTrumpet ignores the results of its write calls. SmartQuietCinema must check the result and read the assignment back.
- .NET no longer has [built-in WinRT activation](https://learn.microsoft.com/en-us/dotnet/core/compatibility/interop/5.0/built-in-support-for-winrt-removed), so the EarTrumpet declarations cannot be used unchanged. Its license is MIT with additional exclusions of named companies. Write an own implementation and do not copy its code.

### Assignments

- Windows applies a per-application preference only while its device is active. Otherwise the application follows the [system default](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/default-audio-endpoint-selection) (Documented). An override is therefore relevant only if its device is active and is not the virtual endpoint in use.
- The assignments belong to the application, not to the PID: a desktop application is identified by the full path of its executable, a packaged application by its application user model ID (Observed). A restart with another PID keeps the assignment, and all processes of a browser with the same executable share it. An update that changes the installation path creates a new identity.
- Assignments contain only the Console and Multimedia roles; none of the 123 observed entries names Communications (Observed). EarTrumpet writes only these two roles (Reference).
- The entry of the media player from the incident above has no values since the owner set it back to Default (Observed). A manual choice of Default therefore looks the same as a redirection to Default.
- The interface addresses an application through the PID of a running process (Reference). Overrides of applications that are not running cannot be listed through it.

### Multi-Process Applications (January 1, 2027)

Read-only queries on the owner's computer (build 26300). The stored outputs were identical before and after them.

- Windows stores one output for an application, not for a process. Every entry names an executable path or an application user model ID, and none names a process. Every explicit answer of the interface was identical to the entry of its application, and processes of one application never contradicted each other (Observed).
- The interface answers only through some processes. Every process with an audio session answered. Most others, including the six helpers of Spotify and nearly all browser processes, returned `0x80070057`, as does a process ID that does not exist. Integrity level and sandbox do not explain it. Some processes without a visible session also answered, so the exact condition is not known; an earlier use of audio is likely (Unverified).
- In Chromium applications the process that answers can be a helper and not the main process.

### Physical Experiment (January 1, 2027)

One packaged music player (Spotify from the Microsoft Store) on Windows build 26300, changed by the owner with a separate laboratory tool. SmartQuietCinema did not run, and the default outputs never changed. At the end both roles and the six default devices were the same as before. **One application does not represent others.**

Confirmed by the recorded measurements:

| Question | Result |
| --- | --- |
| Roles | Console and Multimedia are independent. The change of one did not change the other. |
| Explicit output or Default | Different stored values, also when both play on the same device. |
| Move while playing | The sound followed every change without a restart, in both directions, and stayed there after a pause. |
| Old session | After a change, the process keeps an inactive session on the former output. |
| Restart | The explicit output survived. The new process was refused with `0x80070057` at first and answered about 1.5 seconds later, several seconds before the first sound. |
| No session | The output was readable while the application had no audio session at all. |
| Application closed | Reading and writing through the ended process failed with `0x80070057`, with and without an open handle. The stored output did not change. After a restart the restoration succeeded. |
| Manual change | Visible immediately in the stored value. |
| Repeated choice of Default | No recorded change, neither of the value nor of its time. |

**No overlap was measured.** The tool listed two outputs at once for less than one second after two changes. It keeps an output in the list for one second after its last signal, so the last signal on the old output was older than the first one on the new output. The result therefore shows a clean change within its resolution of 0.1 to 0.3 seconds. A shorter overlap is not excluded. It gives no reason for a delay or a change of the processing.

Reported by the owner from the Windows volume mixer, not measured: after the output was changed, the mixer showed two entries for the application, with slightly different names and the same output. The reason is not established. The second session on another device is a plausible one.

### Consequences for the Implementation

- Group by the identity of the application, never by its name or its sessions. Sessions only help to find applications, and only an active one shows where an application plays.
- `0x80070057` means "this process cannot be asked". It is never the default output. One process that answers is enough, unless the playing process itself is silent, a query fails for another reason, or two processes contradict each other.
- A restoration looks for processes without requiring a session, and repeats the query for a limited time after a start.
- An application that was closed is restored when it runs again. No other way is known, which does not prove that there is none.
- A session that appears because of a redirection is not a new application.

### Assessment of the Requirements

| Requirement | Result |
| --- | --- |
| Detect overrides of applications with an audio session | Feasible with the undocumented interface. |
| Redirect to Default and restore | Feasible in principle. One application moved while playing (Observed). Others may need a restart of the playback or of the application (Unverified). |
| Restore an application that ended | Not possible through its ended process, also not with an open handle (Observed for one application). The restoration waits until the application runs again. |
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
- **Platform.Windows:** one isolated client for the undocumented interface, a session monitor, an application identity reader, and a separate recovery file next to the existing one, with its own lock.
- **MAUI:** the dialog, and the notification window in the Windows part only.
- **Activation:** find overrides, ask the user, take the ownership, start the route, store the recovery information, switch the default outputs, and redirect the selected applications last.
- **Deactivation:** restore the applications first, then the default outputs, then stop the route. Restore an application only if its assignment is still Default.
- A failed redirection of one application never ends the processing.

## Routing Strategy

Strategy A was approved on January 1, 2027. This section keeps the comparison that led to the decision.

**Strategy A** assigns Default to the selected applications while SmartQuietCinema controls the default output. **Strategy B** assigns them to the virtual endpoint.

| Situation | A: Default | B: virtual endpoint |
| --- | --- | --- |
| Application closed before processing ends, then started without processing | Plays on the default output. That can be another device than its own one. | Silent, without an explanation in the application, until it is restored. |
| SmartQuietCinema never starts again | The application works normally and only lost its own output. | The application stays silent until the user repairs it. |
| User chooses Default during processing | Invisible. The original output returns later. | Recognized. |
| User chooses the virtual endpoint during processing | Recognized. | Invisible. |
| Default outputs are restored, the application is not yet | It follows them. | Silent. |

The deciding point is the result of the experiment that a closed application cannot be restored. With B this common case leaves a silent application.

What is not proven for A:

- It was tested with active processing for one application only, in the [physical acceptance](#physical-acceptance-january-2-2027).
- An application can ignore a changed default output. `ApplicationRouteRules.FindOutside` recognizes that by its active session, without claiming a reason.

Remaining risks of A:

- **Private sound:** the own output can differ from the default output that returns after processing. An application that was closed meanwhile then plays on the other device until it is restored. Such an application is therefore not preselected, and the warning names that device.
- **Invisible choice:** a choice of Default is lost if Default is stored already. `ApplicationRouting.ReleaseChanged` reduces this: when it sees another output in between, the later Default is kept. After a restart of SmartQuietCinema the same value proves nothing, so the user decides.
- **Late restoration:** an entry can be old when the application starts again. In the run that created it, it is restored automatically; afterwards only after a review.

## Deferred Restoration of Applications

- The state is stored before the first change, in `application-recovery.json` next to the state of the default outputs, with its own lock. Both are written atomically and independently. It contains no selection of the user.
- Each role has its own entry with the original and the temporary output. The conversion to the stored form of Windows is exact in both directions. A role with Default or with a missing device is not changed, so it has no entry.
- Before every change the identity and the current output are checked, and after it the output is read again. A role is restored only while it still has the temporary output. Any other confirmed value is a decision of the user and ends the entry. An unconfirmed one changes nothing.
- Each finished role is stored at once, so an interrupted restoration continues with the rest.
- A closed application is listed with its name and its original output. It is tried again at the start of SmartQuietCinema, after processing, when a device returns and when an application starts to play. One more attempt follows directly after each registration for new sounds, because Windows does not report an application that began to play just before it. `DeferredApplicationRecovery` repeats the query for less than 16 seconds after such an event, and only while the application does not answer yet.
- While SmartQuietCinema does not run, nothing is restored. There is no service, helper process, scheduled task or automatic start.
- The user can give up an entry. This changes no output.
- A damaged state is moved aside. Nothing is restored from it, and `HasLostRecovery` lets the user interface say so.

### When a Restoration Needs the User

No entry expires. An automatic restoration needs all of these facts; otherwise the dialog shows the reason and waits:

| Fact | If it is missing |
| --- | --- |
| The application runs and answers | Waits. The application is never started. A background helper can remain after the user has closed the application, and does not answer. The text for that case therefore does not claim that the application is running. |
| The running program is the recorded one, or an update with the same verified publisher and product | **Restore device** or **Do not restore**. Another program at the same path can only be dismissed. |
| The original output is available | Waits for the device. |
| The role still has the temporary output | The entry ends, because the user made a newer choice. |
| This run of SmartQuietCinema wrote the temporary output | After a restart or crash, Default could be a later choice of the user. **Restore device** or **Do not restore**. |

## Implemented Behaviour

### Activation

1. Turning on the switch reads the applications outside of the user interface thread. Applications that do not answer yet are asked again for less than one second. This opens no audio stream.
2. A dialog appears only if an application has its own active output, or if processing plays on another device than Windows. The second case is explained once per run for the same devices. Otherwise processing starts at once.
3. The dialog groups the applications by their own outputs, with three-state groups. Unreadable applications are named and cannot be selected. An open warning replaces the list, so its buttons stay visible in a small window. **Cancel**, Escape, and closing the window change nothing.
4. After the confirmation the controller checks the output, the default outputs, the programs and their outputs again, and once more directly before each change. If something relevant changed, everything is undone and the dialog appears again with an explanation. Processing never starts with another selection than the confirmed one.
5. Order: start the route, take the default outputs, then redirect the applications. At the end: applications first, then the default outputs, then the route.
6. If Windows refuses single applications, processing continues without them, and a notification names them. To try again, the user turns processing off and on.

### While Processing Is Active

- New sessions wake one background task; nothing is polled. New applications with an own output are combined in one notification with **Review** and **Close**. They are not redirected without a confirmation, and not named again during the same activation.
- The notification is part of the main window, not a separate window at the edge of the screen as first requested. It therefore never covers a film, takes the focus or plays a sound. It waits while a fullscreen application is visible; Windows reports no end of that state, so this check alone repeats every five seconds.
- If the user changes the output of a redirected application in Windows, that choice is kept.

### Interruptions

- **Lost output:** redirected applications keep Default and stay silent with the default outputs. Continuing on another device asks again if applications are redirected. Applications that are not selected for the new device get their outputs back before it plays.
- **Sleep:** the applications get their outputs back together with the default outputs. **Resume audio processing** uses the earlier confirmation only if nothing relevant changed. Otherwise the selection dialog follows, and canceling it leaves processing off.
- **Closing:** the applications are restored within the same time limit as the default outputs. An application that cannot be restored never prevents the exit; its entry stays stored.

### Waiting Restorations

While entries exist and processing is off, one button in the main window shows their number. Its dialog lists the application, the original and the present output and the reason. It offers **Try again** for all entries, and for a single one **Do not restore** (with a second question) and, after a review, **Restore device**. Giving up an entry changes no setting of Windows. After a successful restoration the button disappears.

**Try again** reads the situation of every entry again and restores those that need no decision. It never restores an entry that needs one. The dialog therefore shows it only while at least one entry can be restored that way (`PendingApplicationRestoration.CanRetry`):

| Reason | Try again | Restore device |
| --- | --- | --- |
| The application does not run, does not answer yet, its output is missing, or Windows refused the change | Yes | No |
| The ownership or the identity of the application is uncertain | No | Yes |
| Another program is installed in its place | No | No |

If every entry needs a decision, an attempt could only notice that the user has selected another output in Windows meanwhile. Nothing is lost without the button: **Restore device** reads the output first and keeps a newer choice in the same way, and a new audio session, a changed device and the next start repeat the check. The button appears and disappears while the dialog is open, when the situation changes.

### Hint about the Virtual Output (Task #014.2.4)

If Windows plays to a virtual device that processing can use while processing is off, a neutral notification says so and can open the Windows sound settings. Nothing is changed. It appears once, and again only after another default output was seen. It is independent of the routing of applications.

## Limitations

- **Verification:** one packaged music player was accepted on one computer. Everything else ran against simulated applications and devices only. This is no statement about other applications or computers.
- **Same-value choice:** if the user selects Default in Windows for a redirected application, nothing distinguishes it from the redirection. In the same run the original output returns; after a restart the user is asked.
- **No atomicity:** Windows changes one role of one application at a time and offers no comparison together with a change. A foreign change directly in between can be lost. For a short time some applications are redirected and others are not; each of them is then heard on its own output.
- **Applications with Default** follow processing to its output. They cannot be excluded, so a change of the device is explained before the start. This includes applications that start later.
- **Signs of a conversation** are observable facts such as a communications session or an open recording. An application that shows none yet, or records later, is not recognized.
- **Applications that select their output themselves**, use the Communications role or exclusive mode can bypass processing in spite of Default. The application does not show this. `ApplicationRouteRules.FindOutside` recognizes some of them, but is not in use.
- **Playback:** a player can react to the change with a short gap or need a restart of the playback. Only one application was observed.
- **Applications running as administrator** and Windows before build 21390 are not supported. Processing works there as before, without the selection.
- **After SmartQuietCinema was closed** nothing is restored until its next start.

## Physical Acceptance (January 2, 2027)

Application package v13 on one physical Windows laptop (Windows build 26300) with Spotify from the Microsoft Store, MIDDLETON, Logitech G432 and VB-CABLE. Processing was turned on and off six times between 23:59 on January 1 and 00:13 on January 2, 2027.

Recorded by the read-only check scripts of the package:

- Before processing both Spotify roles named MIDDLETON. During processing both used Default, one restoration was stored, and the Console and Multimedia default outputs named CABLE Input. The Communications role and all recording roles never changed.
- After processing both Spotify roles named MIDDLETON again, and no restoration was waiting.
- After a manual change to Logitech G432 during processing both roles named that device, and no restoration was waiting.
- After Spotify was closed during processing exactly one restoration was waiting. At a later check, after Spotify had been started again, both roles named MIDDLETON and none was waiting. The checks were started by hand, so they do not show how long the restoration took.
- At the end all six default devices were the same as before, and the stored outputs of other applications never changed.

The application log contains the matching starts and ends of processing and no error, exception or failed restoration. It does not record the restoration of single applications. (Since Task #015 the log records it with the events `APR-004` to `APR-012` and `APR-020`; see `LOGGING.md`.)

Reported by the owner, not recorded:

- Ordinary processing worked, and a change of the correction intensity was audible. Spotify with Default needed no selection.
- Spotify with MIDDLETON was listed once and preselected. It was processed while it played, without a noticeable silence, echo or double playback. No unexpected notification appeared.
- **Cancel** and Escape changed no output. The manual choice of Logitech G432 was still set after processing had ended. The recorded check of that choice took place while processing was still active.
- Telegram Desktop was listed under Logitech G432 and not preselected. Selecting it showed the privacy warning, and processing could not be started before the warning was answered. Its sound was deliberately not redirected.
- After Spotify was closed through its notification area icon, the dialog still said that the application was running. Package v13.1 corrects this text. Nothing in the routing was changed for it.

## Remaining Work

- Never tested with a real device or application: the redirection of a desktop application or a browser, several applications at once, a disconnected own output, sleep or a lost Bluetooth output while an application is redirected, a restoration after a restart of Windows or a fatal error inside SmartQuietCinema, a fullscreen application, an application running as administrator, and another computer or Windows version.
- The texts of package v13.1 were checked with simulated windows only.
- A restoration after a forced termination was accepted later the same day with one application (packages v14.1 and v14.2 of Task #015): the next start asked for a decision, and **Restore device** returned both roles. See `LOGGING.md` (section Physical Acceptance).
- Option C of Task #014.2.4 stays an experiment in the virtual machine. Its restrictions are unchanged.

### Implemented Components

| Class | Responsibility |
| --- | --- |
| `ApplicationIdentity`, `ApplicationEvidence` | Who an application is, and whether the program behind a path is still the same. A changed file counts as an update only with the same verified publisher and product. |
| `ApplicationPreference` | The result of a query. A failure is never the default output. |
| `ApplicationAnswer` | The common answer of all processes of an application. |
| `ApplicationRouteRules` | Which applications bypass processing, which may be preselected, and which play outside in spite of Default. |
| `ApplicationRouteSelection`, `ConfirmedApplicationSelection` | The choice with three-state groups, the check of the destination, and the reuse after a sleep. |
| `ApplicationRouting`, `ApplicationRoutingState` | Redirection, verification, rollback, restoration, recognized changes of the user and the separate recovery state. |
| `DeferredApplicationRecovery` | The limited repetition after an event. |
| `ApplicationProcessing` | Connects these rules with the lifecycle of `AudioProcessingController`: check of the consent, order of the changes, background task and the status for the user interface. |
| `ApplicationNotices`, `VirtualOutputReminder` | When a notification or the hint about the virtual output is relevant. |
| `WindowsAudioApplicationSource`, `WindowsAudioApplication` | Search by sessions or by identity, with open processes that protect against a reused process ID. |
| `AudioPolicyConfigClient` | The only access to the undocumented interface. Recording devices and the Communications role cannot be written through it. |
| `StoredEndpointId`, `WindowsProcesses`, `ProgramFileEvidence`, `WindowsAudioSessions` | The stored form of an output, the identity of a process, the signature of a program, and the sessions. |
| `WindowsAudioSessionMonitor`, `WindowsFullscreenState` | Report new sessions and a fullscreen application. |
| `ApplicationSelectionPrompt`, `ApplicationRecoveryPrompt` | The state and the texts of both dialogs, without a user interface framework. |
| `ApplicationCoordinator` | Asks when necessary, repeats the question after a change, and keeps only one dialog open. |
| `ApplicationSelectionDialog`, `ApplicationRecoveryDialog` | The WinUI controls. |

- The components up to `ApplicationNotices` are in Core (`Interfaces`, `Models` and `Routing`), the Windows ones in `SmartQuietCinema.Platform.Windows` (`Applications` and `Power`), and the last three rows in the MAUI project.
- The adapter was compared with the real Windows by a read-only run on one computer. The stored outputs were identical before and after. Its write path ran against a simulation, and for one application in the physical acceptance.
- Windows before build 21390 has another interface ID and is reported as unsupported, because the position of its methods was never verified.
- Checking a signature can take several tenths of a second for a large program. It happens only for applications with an own output, and must stay outside of the user interface thread and the audio threads.
- Programs that are signed only through a Windows catalog have no publisher here. After their update, the user decides about a waiting restoration.
